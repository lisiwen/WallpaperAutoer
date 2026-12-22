using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;

namespace WallpaperAutoer.Data;

public sealed record RemoteImageEntry(
    string SourceId,
    string FileName,
    string RemotePathOrUrl,
    long FileSize,
    bool IsCachedLocally,
    string? LocalCachePath);

public sealed record RemoteDirectoryItem(string Name, string FullPath);

public sealed record RemoteScanProgress(
    IReadOnlyList<RemoteImageEntry> Batch,
    int ScannedFolders,
    int PendingFolders,
    string CurrentFolder);

/// <summary>
/// Lazy-loading client for LAN SMB shares (\\host or \\host\share) and WebDAV servers.
/// Never auto-reconnects when offline; requires explicit user reconnect.
/// </summary>
public sealed class RemoteSourceService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff", ".tif"
    };

    private static readonly HttpClient Http = CreateWebDavClient();
    private static long _webDavRateLimitedUntil;
    private readonly SemaphoreSlim _thumbGate = new(2);

    private static HttpClient CreateWebDavClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WallpaperAutoer/1.0");
        return client;
    }

    public async Task<string?> FetchThumbnailFilePathAsync(RemoteSourceConfig source, string remotePathOrUrl, string cacheDir, CancellationToken ct = default)
    {
        var info = await FetchThumbnailInfoAsync(source, remotePathOrUrl, cacheDir, ct);
        return info.Path;
    }

    /// <summary>
    /// Returns the cached thumbnail path plus the original image pixel dimensions.
    /// Dimensions are stored in a small sidecar file next to the thumbnail cache.
    /// </summary>
    public async Task<(string? Path, int Width, int Height)> FetchThumbnailInfoAsync(
        RemoteSourceConfig source, string remotePathOrUrl, string cacheDir, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(remotePathOrUrl)))[..24];
            string cachePath = Path.Combine(cacheDir, $"rem_{key}.jpg");
            string dimPath = Path.Combine(cacheDir, $"rem_{key}.dim");

            if (File.Exists(cachePath))
            {
                if (TryReadDim(dimPath, out int cachedW, out int cachedH))
                    return (cachePath, cachedW, cachedH);
                // Legacy cached thumbnail without dimension sidecar: fetch original once to read its size.
                try
                {
                    byte[] rawDim = await FetchBytesAsync(source, remotePathOrUrl, ct);
                    var (dw, dh) = ReadImageDimensions(rawDim);
                    if (dw > 0 && dh > 0) TryWriteDim(dimPath, dw, dh);
                    return (cachePath, dw, dh);
                }
                catch
                {
                    return (cachePath, 0, 0);
                }
            }

            await _thumbGate.WaitAsync(ct);
            try
            {
                if (File.Exists(cachePath))
                {
                    TryReadDim(dimPath, out int w0, out int h0);
                    return (cachePath, w0, h0);
                }

                byte[] raw = await FetchBytesAsync(source, remotePathOrUrl, ct);
                var (width, height) = ReadImageDimensions(raw);
                bool ok = await Task.Run(() =>
                {
                    try
                    {
                        using var ms = new MemoryStream(raw);
                        var bi = new System.Windows.Media.Imaging.BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 280;
                        bi.StreamSource = ms;
                        bi.EndInit();
                        bi.Freeze();

                        var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 78 };
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bi));
                        using var fs = new FileStream(cachePath, FileMode.Create, FileAccess.Write, FileShare.None);
                        enc.Save(fs);
                        return true;
                    }
                    catch { return false; }
                }, ct);

                if (!ok) return (null, 0, 0);
                if (width > 0 && height > 0) TryWriteDim(dimPath, width, height);
                return (cachePath, width, height);
            }
            finally
            {
                _thumbGate.Release();
            }
        }
        catch
        {
            return (null, 0, 0);
        }
    }

    private static (int Width, int Height) ReadImageDimensions(byte[] raw)
    {
        try
        {
            using var ms = new MemoryStream(raw);
            var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                ms,
                System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                System.Windows.Media.Imaging.BitmapCacheOption.None);
            if (dec.Frames.Count == 0) return (0, 0);
            var frame = dec.Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static bool TryReadDim(string path, out int w, out int h)
    {
        w = h = 0;
        try
        {
            if (!File.Exists(path)) return false;
            string[] parts = File.ReadAllText(path).Trim().Split('x', 'X');
            return parts.Length == 2 && int.TryParse(parts[0], out w) && int.TryParse(parts[1], out h) && w > 0 && h > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void TryWriteDim(string path, int w, int h)
    {
        try { File.WriteAllText(path, $"{w}x{h}"); } catch { }
    }

    public async Task<List<RemoteDirectoryItem>> BrowseDirectoriesAsync(
        SourceKind kind,
        string pathOrUrl,
        string? username = null,
        string? password = null,
        CancellationToken ct = default)
    {
        if (kind == SourceKind.RemoteSmb)
            return await BrowseSmbDirectoriesAsync(pathOrUrl, username, password, ct);

        return await BrowseWebDavDirectoriesAsync(pathOrUrl, username, password, ct);
    }

    private static async Task<List<RemoteDirectoryItem>> BrowseWebDavDirectoriesAsync(
        string url,
        string? username,
        string? password,
        CancellationToken ct)
    {
        string baseUrl = url.TrimEnd('/') + "/";
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), baseUrl);
        req.Headers.Add("Depth", "1");
        if (!string.IsNullOrWhiteSpace(username))
        {
            string token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password ?? string.Empty}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        req.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:propfind xmlns:D=\"DAV:\"><D:prop><D:resourcetype/></D:prop></D:propfind>",
            Encoding.UTF8,
            "text/xml");

        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        string xml = await resp.Content.ReadAsStringAsync(ct);

        var result = new List<RemoteDirectoryItem>();
        var doc = XDocument.Parse(xml);
        var baseUri = new Uri(baseUrl);
        string baseAbsPath = Uri.UnescapeDataString(baseUri.AbsolutePath).TrimEnd('/');

        foreach (var responseEl in doc.Descendants().Where(e => e.Name.LocalName == "response"))
        {
            bool isCollection = responseEl.Descendants().Any(e => e.Name.LocalName == "collection");
            if (!isCollection) continue;

            string? href = responseEl.Elements().FirstOrDefault(e => e.Name.LocalName == "href")?.Value;
            if (string.IsNullOrWhiteSpace(href)) continue;

            var itemUri = new Uri(baseUri, href);
            string itemAbsPath = Uri.UnescapeDataString(itemUri.AbsolutePath).TrimEnd('/');
            if (string.Equals(itemAbsPath, baseAbsPath, StringComparison.OrdinalIgnoreCase)) continue;

            string full = itemUri.ToString().TrimEnd('/');
            string name = Uri.UnescapeDataString(Path.GetFileName(itemAbsPath));
            if (!string.IsNullOrEmpty(name))
                result.Add(new RemoteDirectoryItem(name, full));
        }
        AppLogger.Info("WebDAV", $"Browse '{baseUrl}' -> {result.Count} subdirectories");
        return result;
    }

    public Task<List<RemoteDirectoryItem>> BrowseSmbDirectoriesAsync(
        string uncPath,
        string? username = null,
        string? password = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            string trimmed = uncPath.Trim().TrimEnd('\\');
            if (!trimmed.StartsWith(@"\\", StringComparison.Ordinal))
                throw new ArgumentException("SMB 路径必须以 \\\\ 开头，例如 \\\\192.168.1.x 或 \\\\NAS\\Photos");

            if (!string.IsNullOrWhiteSpace(username))
            {
                TryConnectNetResource(trimmed, username, password);
            }

            string withoutPrefix = trimmed[2..];
            var result = new List<RemoteDirectoryItem>();

            if (!withoutPrefix.Contains('\\'))
            {
                // Server root (\\host): enumerate shares via NetShareEnum
                foreach (string share in EnumerateServerShares(withoutPrefix))
                {
                    ct.ThrowIfCancellationRequested();
                    result.Add(new RemoteDirectoryItem(share, $@"\\{withoutPrefix}\{share}"));
                }
            }
            else
            {
                if (!Directory.Exists(trimmed))
                    throw new DirectoryNotFoundException($"无法访问目录：{trimmed}");

                foreach (string dir in Directory.EnumerateDirectories(trimmed))
                {
                    ct.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(dir);
                    if (!string.IsNullOrEmpty(name))
                        result.Add(new RemoteDirectoryItem(name, dir));
                }
            }

            return result;
        }, ct);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (List<RemoteImageEntry> Items, DateTime FetchedAtUtc)> _listCache = new();
    private readonly string _listCacheDir;

    public RemoteSourceService(string? listCacheDir = null)
    {
        _listCacheDir = listCacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WallpaperAutoer", "remote_list_cache");
        try { Directory.CreateDirectory(_listCacheDir); } catch { }
    }

    private static string BuildListCacheKey(RemoteSourceConfig source, bool? includeSubfoldersOverride = null)
        => $"{source.Id}|{(includeSubfoldersOverride ?? source.IncludeSubfolders)}";

    private string BuildListDiskPath(RemoteSourceConfig source, bool? includeSubfoldersOverride)
    {
        bool inc = includeSubfoldersOverride ?? source.IncludeSubfolders;
        string addr = (source.Address ?? string.Empty).Trim().TrimEnd('\\', '/').ToLowerInvariant();
        string raw = $"{source.Id}|{source.Kind}|{addr}|{inc}";
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..24];
        return Path.Combine(_listCacheDir, $"list_{hash}.json");
    }

    private sealed class DiskListCache
    {
        public DateTime FetchedAtUtc { get; set; }
        public List<RemoteImageEntry>? Entries { get; set; }
    }

    private bool TryLoadDiskCache(RemoteSourceConfig source, bool? includeSubfoldersOverride, out List<RemoteImageEntry> items, out DateTime fetchedAtUtc)
    {
        items = new List<RemoteImageEntry>();
        fetchedAtUtc = DateTime.MinValue;
        try
        {
            string path = BuildListDiskPath(source, includeSubfoldersOverride);
            if (!File.Exists(path)) return false;
            var dto = JsonSerializer.Deserialize<DiskListCache>(File.ReadAllText(path, Encoding.UTF8));
            if (dto?.Entries == null) return false;
            items = dto.Entries;
            fetchedAtUtc = dto.FetchedAtUtc;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TrySaveDiskCache(RemoteSourceConfig source, bool? includeSubfoldersOverride, List<RemoteImageEntry> entries, DateTime fetchedAtUtc)
    {
        try
        {
            string path = BuildListDiskPath(source, includeSubfoldersOverride);
            var dto = new DiskListCache { FetchedAtUtc = fetchedAtUtc, Entries = entries };
            string json = JsonSerializer.Serialize(dto);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    /// <summary>
    /// Returns the cached listing for a source. Cache survives application restarts
    /// (persisted under %LOCALAPPDATA%\WallpaperAutoer\remote_list_cache) and stays valid
    /// until the user explicitly clicks Refresh / Clear cache.
    /// </summary>
    public bool TryGetCachedList(
        RemoteSourceConfig source,
        out List<RemoteImageEntry> items,
        out DateTime fetchedAtUtc,
        bool? includeSubfoldersOverride = null)
    {
        string key = BuildListCacheKey(source, includeSubfoldersOverride);
        if (_listCache.TryGetValue(key, out var cached))
        {
            items = cached.Items;
            fetchedAtUtc = cached.FetchedAtUtc;
            return true;
        }

        if (TryLoadDiskCache(source, includeSubfoldersOverride, out var diskItems, out var diskAt))
        {
            _listCache[key] = (diskItems, diskAt);
            items = diskItems;
            fetchedAtUtc = diskAt;
            return true;
        }

        items = new List<RemoteImageEntry>();
        fetchedAtUtc = DateTime.MinValue;
        return false;
    }

    public int ClearCache(string? thumbCacheDir = null)
    {
        _listCache.Clear();
        int deleted = 0;
        try
        {
            if (Directory.Exists(_listCacheDir))
            {
                foreach (var f in Directory.EnumerateFiles(_listCacheDir, "list_*.json"))
                {
                    try { File.Delete(f); deleted++; } catch { }
                }
            }
        }
        catch { }
        if (!string.IsNullOrWhiteSpace(thumbCacheDir) && Directory.Exists(thumbCacheDir))
        {
            foreach (var f in Directory.EnumerateFiles(thumbCacheDir, "rem_*.*"))
            {
                try { File.Delete(f); deleted++; } catch { }
            }
        }
        return deleted;
    }

    /// <summary>Read cached original image dimensions written alongside the thumbnail.</summary>
    public bool TryGetCachedImageDimensions(string remotePathOrUrl, string cacheDir, out int width, out int height)
    {
        width = height = 0;
        try
        {
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(remotePathOrUrl)))[..24];
            return TryReadDim(Path.Combine(cacheDir, $"rem_{key}.dim"), out width, out height);
        }
        catch
        {
            return false;
        }
    }

    public void CacheImageDimensions(string remotePathOrUrl, string cacheDir, int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        try
        {
            Directory.CreateDirectory(cacheDir);
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(remotePathOrUrl)))[..24];
            File.WriteAllText(Path.Combine(cacheDir, $"rem_{key}.dim"), $"{width}x{height}");
        }
        catch { }
    }

    public void RemoveFromListCache(RemoteSourceConfig source, string remotePathOrUrl)
    {
        foreach (var key in _listCache.Keys.Where(k => k.StartsWith(source.Id + "|", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            if (_listCache.TryGetValue(key, out var cached))
            {
                var filtered = cached.Items
                    .Where(x => !string.Equals(x.RemotePathOrUrl, remotePathOrUrl, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                _listCache[key] = (filtered, cached.FetchedAtUtc);
            }
        }
    }

    /// <summary>Drop this source's persisted list cache after a file was deleted/moved.</summary>
    public void InvalidateListCache(RemoteSourceConfig source)
    {
        foreach (var key in _listCache.Keys.Where(k => k.StartsWith(source.Id + "|", StringComparison.OrdinalIgnoreCase)).ToList())
            _listCache.TryRemove(key, out _);
        try
        {
            foreach (bool inc in new[] { false, true })
            {
                string path = BuildListDiskPath(source, inc);
                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch { }
    }

    /// <summary>Copy a remote image to a local folder (used by the widget's "move" action).</summary>
    public async Task<bool> CopyToLocalAsync(
        RemoteSourceConfig source, string remotePathOrUrl, string targetDir, string fileName, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(targetDir);
            string dest = Path.Combine(targetDir, Path.GetFileName(fileName));
            if (string.Equals(dest, remotePathOrUrl, StringComparison.OrdinalIgnoreCase)) return false;
            if (File.Exists(dest))
            {
                string nameOnly = Path.GetFileNameWithoutExtension(fileName);
                string ext = Path.GetExtension(fileName);
                dest = Path.Combine(targetDir, $"{nameOnly}_{DateTime.Now:HHmmssfff}{ext}");
            }

            if (source.Kind == SourceKind.RemoteSmb)
            {
                await Task.Run(() => File.Copy(remotePathOrUrl, dest, overwrite: false), ct);
            }
            else
            {
                byte[] bytes = await FetchBytesAsync(source, remotePathOrUrl, ct);
                await File.WriteAllBytesAsync(dest, bytes, ct);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Task<List<RemoteImageEntry>> ListImagesAsync(
        RemoteSourceConfig source,
        CancellationToken ct = default,
        bool? includeSubfoldersOverride = null,
        bool shuffleTraversal = false) =>
        ListImagesProgressiveAsync(source, null, ct, includeSubfoldersOverride, shuffleTraversal);

    public async Task<List<RemoteImageEntry>> ListImagesProgressiveAsync(
        RemoteSourceConfig source,
        IProgress<RemoteScanProgress>? progress,
        CancellationToken ct = default,
        bool? includeSubfoldersOverride = null,
        bool shuffleTraversal = false)
    {
        try
        {
            if (source.Kind == SourceKind.RemoteSmb && !string.IsNullOrWhiteSpace(source.Username))
            {
                TryConnectNetResource(source.Address.Trim().TrimEnd('\\'), source.Username, source.Password);
            }

            bool includeSubfolders = includeSubfoldersOverride ?? source.IncludeSubfolders;
            List<RemoteImageEntry> entries = source.Kind == SourceKind.RemoteSmb
                ? await ListSmbAsync(source, includeSubfolders, shuffleTraversal, progress, ct)
                : await ListWebDavAsync(source, includeSubfolders, shuffleTraversal, progress, ct);

            source.IsOffline = false;
            source.LastError = null;
            var fetchedAt = DateTime.UtcNow;
            _listCache[BuildListCacheKey(source, includeSubfoldersOverride)] = (entries, fetchedAt);
            TrySaveDiskCache(source, includeSubfoldersOverride, entries, fetchedAt);
            AppLogger.Info("Remote", $"Listed {entries.Count} images from {source.Kind} '{source.Name}' ({source.Address})");
            return entries;
        }
        catch (OperationCanceledException)
        {
            // Cancelled (e.g. preset switch, page switch, user abort) or a per-request
            // timeout is NOT a network failure. Keep the source marked online so the UI
            // never shows a false "offline" for a reachable server.
            return new List<RemoteImageEntry>();
        }
        catch (Exception ex)
        {
            // A timeout wrapped as TaskCanceledException can surface here on some paths.
            // Treat it as transient, not a hard offline state.
            if (ex is TaskCanceledException || ex.InnerException is TimeoutException)
                return new List<RemoteImageEntry>();

            source.IsOffline = true;
            source.LastError = ex.Message;
            AppLogger.Error("Remote", $"ListImagesAsync failed for '{source.Name}' ({source.Address})", ex);
            return new List<RemoteImageEntry>();
        }
    }

    public async Task<bool> DeleteRemoteFileAsync(RemoteSourceConfig source, string remotePathOrUrl, CancellationToken ct = default)
    {
        if (source.Kind == SourceKind.RemoteSmb)
        {
            if (!string.IsNullOrWhiteSpace(source.Username))
                TryConnectNetResource(source.Address.Trim().TrimEnd('\\'), source.Username, source.Password);
            if (!File.Exists(remotePathOrUrl))
                return false;
            await Task.Run(() => File.Delete(remotePathOrUrl), ct);
            return true;
        }

        using var req = new HttpRequestMessage(HttpMethod.Delete, remotePathOrUrl);
        ApplyBasicAuth(req, source);
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<bool> DeleteRemoteDirectoryAsync(RemoteSourceConfig source, string remoteDirPathOrUrl, CancellationToken ct = default)
    {
        if (source.Kind == SourceKind.RemoteSmb)
        {
            if (!string.IsNullOrWhiteSpace(source.Username))
                TryConnectNetResource(source.Address.Trim().TrimEnd('\\'), source.Username, source.Password);
            string dir = remoteDirPathOrUrl.Trim().TrimEnd('\\');
            if (!Directory.Exists(dir))
                return false;
            await Task.Run(() => Directory.Delete(dir, recursive: true), ct);
            return true;
        }

        string url = remoteDirPathOrUrl.TrimEnd('/') + "/";
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        ApplyBasicAuth(req, source);
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return true;
    }

    public async Task<byte[]> FetchBytesAsync(
        RemoteSourceConfig source,
        string remotePathOrUrl,
        CancellationToken ct = default,
        IProgress<double>? progress = null)
    {
        if (source.Kind == SourceKind.RemoteSmb)
        {
            // 锁屏/休眠后 Windows 会丢弃已建立的 SMB 会话，读文件前必须用配置账号重新认证。
            EnsureSmbConnection(source);
            await using var fs = new FileStream(
                remotePathOrUrl,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            long totalLen = fs.Length;
            using var ms = totalLen > 0 && totalLen <= int.MaxValue ? new MemoryStream((int)totalLen) : new MemoryStream();
            byte[] buf = new byte[65536];
            long readTotal = 0;
            int n;
            while ((n = await fs.ReadAsync(buf.AsMemory(0, buf.Length), ct).ConfigureAwait(false)) > 0)
            {
                await ms.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                readTotal += n;
                if (progress != null && totalLen > 0)
                    progress.Report(Math.Clamp((double)readTotal / totalLen, 0.0, 1.0));
            }
            progress?.Report(1.0);
            return ms.ToArray();
        }

        if (Environment.TickCount64 < _webDavRateLimitedUntil)
            throw new HttpRequestException("远程服务器限流中，请稍后再试 (429)");

        HttpResponseMessage? resp = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, remotePathOrUrl);
            ApplyBasicAuth(req, source);
            resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int status = (int)resp.StatusCode;
            if (status == 429)
            {
                // Server-wide cooldown: stop all WebDAV reads for a while instead of
                // hammering it with retries (which made foreground fetches fail too).
                _webDavRateLimitedUntil = Environment.TickCount64 + 60_000;
                resp.Dispose();
                resp = null;
                throw new HttpRequestException("远程服务器限流中，请稍后再试 (429)");
            }
            if ((status == 401 || status >= 500) && attempt < 2)
            {
                resp.Dispose();
                resp = null;
                await Task.Delay(700 * (attempt + 1), ct).ConfigureAwait(false);
                continue;
            }
            break;
        }
        using (resp)
        {
        resp.EnsureSuccessStatusCode();

        long? contentLength = resp.Content.Headers.ContentLength;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var outMs = contentLength is > 0 and <= int.MaxValue ? new MemoryStream((int)contentLength.Value) : new MemoryStream();
        byte[] buffer = new byte[65536];
        long totalRead = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            await outMs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            totalRead += read;
            if (progress != null)
            {
                double ratio = contentLength is > 0
                    ? Math.Clamp((double)totalRead / contentLength.Value, 0.0, 1.0)
                    : 1.0 - 1.0 / (1.0 + totalRead / (512.0 * 1024.0));
                progress.Report(ratio);
            }
        }
        progress?.Report(1.0);
        return outMs.ToArray();
        }
    }

    public Task<WallpaperItem?> DownloadToLocalAsync(
        RemoteSourceConfig source,
        RemoteImageEntry entry,
        RemoteDownloadPolicy policy,
        string? customFolder,
        AppDatabase db,
        CancellationToken ct = default)
    {
        string targetDir = ResolveTargetDirectory(source, policy, customFolder);
        return DownloadToSpecificDirectoryAsync(source, entry, targetDir, db, ct);
    }

    public async Task<WallpaperItem?> DownloadToSpecificDirectoryAsync(
        RemoteSourceConfig source,
        RemoteImageEntry entry,
        string targetDir,
        AppDatabase db,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(targetDir);

        string destPath = Path.Combine(targetDir, entry.FileName);
        if (!File.Exists(destPath))
        {
            byte[] bytes = await FetchBytesAsync(source, entry.RemotePathOrUrl, ct);
            await File.WriteAllBytesAsync(destPath, bytes, ct);
        }

        var folder = db.AddOrGetFolder(targetDir, Path.GetFileName(targetDir), sourceKind: SourceKind.Local);
        var fi = new FileInfo(destPath);
        var item = new WallpaperItem
        {
            FolderId = folder.Id,
            FilePath = fi.FullName,
            FileName = fi.Name,
            SourceKind = source.Kind,
            FileSize = fi.Length,
            CreatedAtUtc = fi.CreationTimeUtc,
            ModifiedAtUtc = fi.LastWriteTimeUtc,
            Tags = $"remote,{source.Name}"
        };
        db.UpsertDownloadedWallpaper(folder.Id, item);
        return db.QueryWallpapers([folder.Id], entry.FileName).FirstOrDefault();
    }

    public static string ResolveTargetDirectory(RemoteSourceConfig source, RemoteDownloadPolicy policy, string? customFolder)
    {
        string basePictures = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "WallpaperAutoer",
            "Remote");

        return policy switch
        {
            RemoteDownloadPolicy.SameNameFolder => Path.Combine(basePictures, SanitizeName(source.Name)),
            RemoteDownloadPolicy.SpecifiedFolder when !string.IsNullOrWhiteSpace(customFolder) => customFolder,
            _ => Path.Combine(basePictures, $"{SanitizeName(source.Name)}_{source.Id[..6]}")
        };
    }

    private static string SanitizeName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "RemoteShare" : name.Trim();
    }

    private static Task<List<RemoteImageEntry>> ListSmbAsync(
        RemoteSourceConfig source,
        bool includeSubfolders,
        bool shuffleTraversal,
        IProgress<RemoteScanProgress>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            const int maxScanDepth = 12;
            string addr = source.Address.Trim().TrimEnd('\\');
            if (!Directory.Exists(addr))
                throw new DirectoryNotFoundException($"无法访问共享目录：{addr}");

            var list = new List<RemoteImageEntry>();
            var batch = new List<RemoteImageEntry>(32);
            var pending = new List<(string Dir, int Depth)> { (addr, 0) };
            int scannedFolders = 0;

            try
            {
                while (pending.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int pickIdx = shuffleTraversal && pending.Count > 1 ? Random.Shared.Next(pending.Count) : 0;
                    var (dir, depth) = pending[pickIdx];
                    if (pickIdx == 0 && !shuffleTraversal)
                    {
                        pending.RemoveAt(0);
                    }
                    else
                    {
                        int lastIdx = pending.Count - 1;
                        pending[pickIdx] = pending[lastIdx];
                        pending.RemoveAt(lastIdx);
                    }
                    scannedFolders++;

                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(dir); }
                    catch { continue; }

                    foreach (string file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!SupportedExtensions.Contains(Path.GetExtension(file))) continue;
                        try
                        {
                            var fi = new FileInfo(file);
                            var entry = new RemoteImageEntry(source.Id, fi.Name, fi.FullName, fi.Length, false, null);
                            list.Add(entry);
                            if (progress != null)
                            {
                                batch.Add(entry);
                                if (batch.Count >= 30)
                                {
                                    progress.Report(new RemoteScanProgress(batch.ToArray(), scannedFolders, pending.Count, dir));
                                    batch.Clear();
                                }
                            }
                        }
                        catch { }
                    }

                    if (includeSubfolders && depth < maxScanDepth)
                    {
                        List<string> subDirs;
                        try { subDirs = Directory.EnumerateDirectories(dir).ToList(); }
                        catch { subDirs = new List<string>(); }

                        if (shuffleTraversal && subDirs.Count > 1)
                            ShuffleInPlace(subDirs);

                        foreach (string sub in subDirs)
                        {
                            try
                            {
                                var di = new DirectoryInfo(sub);
                                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                                pending.Add((sub, depth + 1));
                            }
                            catch { }
                        }
                    }

                    if (progress != null && (batch.Count > 0 || scannedFolders % 5 == 0 || pending.Count == 0))
                    {
                        progress.Report(new RemoteScanProgress(batch.ToArray(), scannedFolders, pending.Count, dir));
                        batch.Clear();
                    }
                }
            }
            catch (OperationCanceledException) when (list.Count > 0)
            {
                // Keep partial results discovered before timeout/cancellation
            }
            return list;
        }, ct);
    }

    private static void ShuffleInPlace<T>(IList<T> items)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    private static async Task<List<RemoteImageEntry>> ListWebDavAsync(
        RemoteSourceConfig source,
        bool includeSubfolders,
        bool shuffleTraversal,
        IProgress<RemoteScanProgress>? progress,
        CancellationToken ct)
    {
        var list = new List<RemoteImageEntry>();
        var batch = new List<RemoteImageEntry>(32);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<(string Url, int Depth)> { (source.Address.TrimEnd('/') + "/", 0) };
        int scannedFolders = 0;

        try
        {
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                int pickIdx = shuffleTraversal && pending.Count > 1 ? Random.Shared.Next(pending.Count) : 0;
                var (curUrl, depth) = pending[pickIdx];
                if (pickIdx == 0 && !shuffleTraversal)
                {
                    pending.RemoveAt(0);
                }
                else
                {
                    int lastIdx = pending.Count - 1;
                    pending[pickIdx] = pending[lastIdx];
                    pending.RemoveAt(lastIdx);
                }
                if (!visited.Add(curUrl)) continue;
                scannedFolders++;

                using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), curUrl);
                req.Headers.Add("Depth", "1");
                ApplyBasicAuth(req, source);
                req.Content = new StringContent(
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?><D:propfind xmlns:D=\"DAV:\"><D:prop><D:getcontentlength/><D:resourcetype/></D:prop></D:propfind>",
                    Encoding.UTF8,
                    "text/xml");

                using var resp = await Http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                string xml = await resp.Content.ReadAsStringAsync(ct);

                var doc = XDocument.Parse(xml);
                var baseUri = new Uri(curUrl);
                var childDirs = new List<string>();

                foreach (var responseEl in doc.Descendants().Where(e => e.Name.LocalName == "response"))
                {
                    string? href = responseEl.Elements().FirstOrDefault(e => e.Name.LocalName == "href")?.Value;
                    if (string.IsNullOrWhiteSpace(href)) continue;

                    var itemUri = new Uri(baseUri, href);
                    string itemUrl = itemUri.ToString();
                    bool isCollection = responseEl.Descendants().Any(e => e.Name.LocalName == "collection");

                    string itemAbsPath = Uri.UnescapeDataString(itemUri.AbsolutePath).TrimEnd('/');
                    string curAbsPath = Uri.UnescapeDataString(baseUri.AbsolutePath).TrimEnd('/');

                    if (isCollection)
                    {
                        if (includeSubfolders && depth < 8 && !string.Equals(itemAbsPath, curAbsPath, StringComparison.OrdinalIgnoreCase))
                            childDirs.Add(itemUrl.TrimEnd('/') + "/");
                        continue;
                    }

                    string fileName = Uri.UnescapeDataString(Path.GetFileName(itemUri.AbsolutePath));
                    if (string.IsNullOrEmpty(fileName) || !SupportedExtensions.Contains(Path.GetExtension(fileName)))
                        continue;

                    long size = 0;
                    var lenEl = responseEl.Descendants().FirstOrDefault(e => e.Name.LocalName == "getcontentlength");
                    if (lenEl != null) long.TryParse(lenEl.Value, out size);

                    var entry = new RemoteImageEntry(source.Id, fileName, itemUrl, size, false, null);
                    list.Add(entry);
                    if (progress != null)
                    {
                        batch.Add(entry);
                        if (batch.Count >= 30)
                        {
                            progress.Report(new RemoteScanProgress(batch.ToArray(), scannedFolders, pending.Count, curAbsPath));
                            batch.Clear();
                        }
                    }
                }

                if (childDirs.Count > 0)
                {
                    if (shuffleTraversal && childDirs.Count > 1)
                        ShuffleInPlace(childDirs);
                    foreach (string subUrl in childDirs)
                        pending.Add((subUrl, depth + 1));
                }

                if (progress != null && (batch.Count > 0 || scannedFolders % 5 == 0 || pending.Count == 0))
                {
                    string shortDir = Uri.UnescapeDataString(baseUri.AbsolutePath).TrimEnd('/');
                    progress.Report(new RemoteScanProgress(batch.ToArray(), scannedFolders, pending.Count, shortDir));
                    batch.Clear();
                }
            }
        }
        catch (OperationCanceledException) when (list.Count > 0)
        {
            // Keep partial results discovered before timeout/cancellation
        }
        return list;
    }

    private static void ApplyBasicAuth(HttpRequestMessage req, RemoteSourceConfig source)
    {
        if (!string.IsNullOrWhiteSpace(source.Username))
        {
            string token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{source.Username}:{source.Password ?? string.Empty}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
    }

    private static bool TryConnectNetResource(string remoteName, string username, string? password)
    {
        try
        {
            var nr = new NETRESOURCE
            {
                dwType = 1, // RESOURCETYPE_DISK
                lpRemoteName = remoteName
            };
            int rc = WNetAddConnection2(ref nr, password ?? string.Empty, username, 0);
            if (rc != 0)
            {
                AppLogger.Error("Remote", $"SMB connect failed rc={rc} to {remoteName} as {username}");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Remote", $"SMB connect threw for {remoteName}", ex);
            return false;
        }
    }

    /// <summary>Re-authenticate an SMB share before reading (sessions die after lock/sleep).</summary>
    private static void EnsureSmbConnection(RemoteSourceConfig source)
    {
        if (string.IsNullOrWhiteSpace(source.Username)) return;
        string remote = source.Address.Trim().TrimEnd('\\');
        // Drop a stale session first, otherwise re-auth can fail with ERROR_SESSION_CREDENTIAL_CONFLICT.
        try { WNetCancelConnection2(remote, 0, 1); } catch { }
        if (!TryConnectNetResource(remote, source.Username, source.Password))
            throw new IOException($"无法连接远程共享 {remote}（用户名或密码不正确，或网络不可达）");
    }

    private static List<string> EnumerateServerShares(string serverName)
    {
        var shares = new List<string>();
        IntPtr bufPtr = IntPtr.Zero;
        try
        {
            int entriesRead = 0, totalEntries = 0, resumeHandle = 0;
            int status = NetShareEnum(serverName, 1, out bufPtr, -1, out entriesRead, out totalEntries, ref resumeHandle);
            if (status == 0 && bufPtr != IntPtr.Zero)
            {
                int structSize = Marshal.SizeOf<SHARE_INFO_1>();
                for (int i = 0; i < entriesRead; i++)
                {
                    var item = Marshal.PtrToStructure<SHARE_INFO_1>(IntPtr.Add(bufPtr, i * structSize));
                    // 0 = STYPE_DISKTREE (normal file share, skip IPC$/ADMIN$)
                    if ((item.shi1_type & 0xFF) == 0 && !string.IsNullOrEmpty(item.shi1_netname) && !item.shi1_netname.EndsWith('$'))
                    {
                        shares.Add(item.shi1_netname);
                    }
                }
            }
        }
        finally
        {
            if (bufPtr != IntPtr.Zero) NetApiBufferFree(bufPtr);
        }
        return shares;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref NETRESOURCE lpNetResource, string lpPassword, string lpUserName, int dwFlags);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetCancelConnection2(string lpName, int dwFlags, int fForce);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(string servername, int level, out IntPtr bufptr, int prefmaxlen,
        out int entriesread, out int totalentries, ref int resume_handle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr Buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NETRESOURCE
    {
        public int dwScope, dwType, dwDisplayType, dwUsage;
        public string? lpLocalName, lpRemoteName, lpComment, lpProvider;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHARE_INFO_1
    {
        public string shi1_netname;
        public uint shi1_type;
        public string shi1_remark;
    }
}
