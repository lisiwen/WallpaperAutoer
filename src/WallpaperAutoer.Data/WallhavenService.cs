using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Data;

public sealed record WallhavenSearchItem(
    string Id,
    string Url,
    string ImagePath,
    string ThumbUrl,
    int Width,
    int Height,
    long FileSize,
    string Category,
    string Resolution,
    string Purity = "sfw");

public sealed class WallhavenService
{
    private static readonly TimeSpan SearchCacheTtl = TimeSpan.FromMinutes(5);
    private HttpClient _http;
    private string? _configuredProxy;
    private readonly string _thumbCacheDir;
    private readonly ConcurrentDictionary<string, (List<WallhavenSearchItem> Items, DateTime FetchedAtUtc)> _searchCache = new();
    private readonly ConcurrentDictionary<string, byte[]> _thumbMemCache = new();
    private readonly ConcurrentQueue<string> _thumbLru = new();
    private readonly SemaphoreSlim _thumbGate = new(4);
    private readonly SemaphoreSlim _downloadGate = new(2);

    public WallhavenService(string? proxyUrl = null)
    {
        _http = CreateClient(proxyUrl);
        _configuredProxy = proxyUrl;
        _thumbCacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WallpaperAutoer", "Cache", "WallhavenThumbs");
        Directory.CreateDirectory(_thumbCacheDir);
    }

    public void ConfigureProxy(string? proxyUrl)
    {
        if (string.Equals(_configuredProxy, proxyUrl, StringComparison.OrdinalIgnoreCase))
            return;
        _configuredProxy = proxyUrl;
        _http = CreateClient(proxyUrl);
    }

    private static HttpClient CreateClient(string? proxyUrl)
    {
        var handler = new HttpClientHandler();
        if (!string.IsNullOrWhiteSpace(proxyUrl))
        {
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(proxyUrl.Trim());
        }
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WallpaperAutoer/1.0");
        return client;
    }

    public async Task<byte[]> DownloadThumbnailBytesAsync(string thumbUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(thumbUrl))
            return Array.Empty<byte>();

        if (_thumbMemCache.TryGetValue(thumbUrl, out var memBytes))
            return memBytes;

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(thumbUrl)))[..24];
        string diskPath = Path.Combine(_thumbCacheDir, $"wh_{hash}.jpg");
        if (File.Exists(diskPath))
        {
            try
            {
                byte[] diskBytes = await File.ReadAllBytesAsync(diskPath, ct);
                CacheThumbInMemory(thumbUrl, diskBytes);
                return diskBytes;
            }
            catch { }
        }

        await _thumbGate.WaitAsync(ct);
        try
        {
            if (_thumbMemCache.TryGetValue(thumbUrl, out memBytes))
                return memBytes;

            byte[] bytes = await _http.GetByteArrayAsync(thumbUrl, ct);
            CacheThumbInMemory(thumbUrl, bytes);
            _ = Task.Run(async () =>
            {
                try { await File.WriteAllBytesAsync(diskPath, bytes); } catch { }
            });
            return bytes;
        }
        finally
        {
            _thumbGate.Release();
        }
    }

    // Download a full-resolution image for the lightbox viewer. Uses the same
    // configured HttpClient (proxy support) but no disk cache, since originals are large.
    public async Task<byte[]> DownloadFullImageBytesAsync(string imageUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageUrl)) throw new ArgumentException("Image URL is empty", nameof(imageUrl));
        return await _http.GetByteArrayAsync(imageUrl, ct);
    }

    private void CacheThumbInMemory(string key, byte[] bytes)
    {
        if (_thumbMemCache.TryAdd(key, bytes))
        {
            _thumbLru.Enqueue(key);
            while (_thumbMemCache.Count > 400 && _thumbLru.TryDequeue(out var oldKey))
                _thumbMemCache.TryRemove(oldKey, out _);
        }
    }

    public int ClearCache()
    {
        _searchCache.Clear();
        _thumbMemCache.Clear();
        while (_thumbLru.TryDequeue(out _)) { }
        int deleted = 0;
        try
        {
            if (Directory.Exists(_thumbCacheDir))
            {
                foreach (var f in Directory.EnumerateFiles(_thumbCacheDir, "wh_*.*"))
                {
                    try { File.Delete(f); deleted++; } catch { }
                }
            }
        }
        catch { }
        return deleted;
    }

    private static string BuildSearchKey(
        string query, string sorting, string categories, int page,
        string? atleast, string? ratios, string? topRange, string purity)
        => $"{query?.Trim()}|{sorting}|{categories}|{purity}|{page}|{atleast}|{ratios}|{topRange}";

    public Task<List<WallhavenSearchItem>> SearchAsync(
        string query,
        string sorting = "toplist",
        string categories = "111",
        int page = 1,
        string? apiKey = null,
        string? atleast = null,
        string? ratios = null,
        string? topRange = null,
        string purity = "100",
        CancellationToken ct = default) =>
        SearchAsync(query, sorting, categories, page, apiKey, atleast, ratios, topRange, purity, forceRefresh: false, ct);

    public async Task<List<WallhavenSearchItem>> SearchAsync(
        string query,
        string sorting,
        string categories,
        int page,
        string? apiKey,
        string? atleast,
        string? ratios,
        string? topRange,
        string purity,
        bool forceRefresh,
        CancellationToken ct = default)
    {
        string cacheKey = BuildSearchKey(query, sorting, categories, page, atleast, ratios, topRange, purity);
        if (!forceRefresh && _searchCache.TryGetValue(cacheKey, out var cached) &&
            DateTime.UtcNow - cached.FetchedAtUtc <= SearchCacheTtl)
        {
            return cached.Items;
        }

        string url = $"https://wallhaven.cc/api/v1/search?q={Uri.EscapeDataString(query ?? string.Empty)}&sorting={Uri.EscapeDataString(sorting)}&categories={categories}&purity={purity}&page={page}";
        if (sorting == "toplist" && !string.IsNullOrWhiteSpace(topRange))
            url += $"&topRange={Uri.EscapeDataString(topRange)}";
        if (!string.IsNullOrWhiteSpace(atleast))
            url += $"&atleast={Uri.EscapeDataString(atleast)}";
        if (!string.IsNullOrWhiteSpace(ratios))
            url += $"&ratios={Uri.EscapeDataString(ratios)}";
        if (!string.IsNullOrWhiteSpace(apiKey))
            url += $"&apikey={Uri.EscapeDataString(apiKey.Trim())}";

        using var resp = await _http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        var list = new List<WallhavenSearchItem>();
        if (!doc.RootElement.TryGetProperty("data", out var dataArr))
            return list;

        foreach (var el in dataArr.EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? "";
            string webUrl = el.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            string fullPath = el.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            int w = el.TryGetProperty("dimension_x", out var dx) ? dx.GetInt32() : 0;
            int h = el.TryGetProperty("dimension_y", out var dy) ? dy.GetInt32() : 0;
            long size = el.TryGetProperty("file_size", out var fs) ? fs.GetInt64() : 0;
            string cat = el.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "";
            string res = el.TryGetProperty("resolution", out var r) ? r.GetString() ?? $"{w}x{h}" : $"{w}x{h}";
            string pur = el.TryGetProperty("purity", out var pu) ? pu.GetString() ?? "sfw" : "sfw";

            string thumb = "";
            if (el.TryGetProperty("thumbs", out var thumbs))
            {
                thumb = thumbs.TryGetProperty("large", out var lg) ? lg.GetString() ?? "" :
                        thumbs.TryGetProperty("original", out var og) ? og.GetString() ?? "" : "";
            }

            if (!string.IsNullOrEmpty(fullPath))
            {
                list.Add(new WallhavenSearchItem(id, webUrl, fullPath, thumb, w, h, size, cat, res, pur));
            }
        }
        _searchCache[cacheKey] = (list, DateTime.UtcNow);
        return list;
    }

    public async Task PrefetchNextPageAsync(
        string query, string sorting, string categories, int nextPage,
        string? apiKey, string? atleast, string? ratios, string? topRange, string purity,
        CancellationToken ct = default)
    {
        try
        {
            var items = await SearchAsync(query, sorting, categories, nextPage, apiKey, atleast, ratios, topRange, purity, forceRefresh: false, ct);
            foreach (var item in items.Take(6))
            {
                if (ct.IsCancellationRequested) break;
                if (!string.IsNullOrWhiteSpace(item.ThumbUrl))
                    _ = DownloadThumbnailBytesAsync(item.ThumbUrl, ct);
            }
        }
        catch { }
    }

    public static string GetPurityFolderName(string? purity) => purity?.ToLowerInvariant() switch
    {
        "sketchy" => "Sketchy",
        "nsfw" => "NSFW",
        _ => "SFW"
    };

    public static bool IsAlreadyDownloaded(string wallhavenId, string targetDirectory)
    {
        if (Directory.Exists(targetDirectory) &&
            Directory.EnumerateFiles(targetDirectory, $"wallhaven-{wallhavenId}.*").Any())
            return true;

        foreach (string sub in new[] { "SFW", "Sketchy", "NSFW" })
        {
            string subDir = Path.Combine(targetDirectory, sub);
            if (Directory.Exists(subDir) && Directory.EnumerateFiles(subDir, $"wallhaven-{wallhavenId}.*").Any())
                return true;
        }
        return false;
    }

    public async Task<WallpaperItem?> DownloadAndImportAsync(
        WallhavenSearchItem item,
        string targetDirectory,
        AppDatabase db,
        string? apiKey = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        string purityFolder = GetPurityFolderName(item.Purity);
        string actualDir = Path.Combine(targetDirectory, purityFolder);
        Directory.CreateDirectory(actualDir);
        var folder = db.AddOrGetFolder(actualDir, $"Wallhaven ({purityFolder})");

        string ext = Path.GetExtension(new Uri(item.ImagePath).AbsolutePath);
        if (string.IsNullOrEmpty(ext)) ext = ".jpg";
        string fileName = $"wallhaven-{item.Id}{ext}";
        string destPath = Path.Combine(actualDir, fileName);

        if (!File.Exists(destPath))
        {
            await _downloadGate.WaitAsync(ct);
            string tmpPath = destPath + ".tmp";
            try
            {
                if (!File.Exists(destPath))
                {
                    string url = item.ImagePath;
                    if (!string.IsNullOrWhiteSpace(apiKey))
                        url += (url.Contains('?') ? "&" : "?") + $"apikey={Uri.EscapeDataString(apiKey.Trim())}";

                    using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();
                    long totalBytes = resp.Content.Headers.ContentLength ?? item.FileSize;
                    await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                    await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        byte[] buffer = new byte[81920];
                        long readTotal = 0;
                        int read;
                        double lastReportedPct = -5; // throttle: only report every ~2% or 120ms
                        long lastReportTick = Environment.TickCount64;
                        while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                        {
                            await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                            readTotal += read;
                            if (totalBytes > 0)
                            {
                                double pct = Math.Clamp((double)readTotal / totalBytes * 100.0, 0, 100);
                                long now = Environment.TickCount64;
                                if (pct - lastReportedPct >= 2 || now - lastReportTick >= 120)
                                {
                                    progress?.Report(pct);
                                    lastReportedPct = pct;
                                    lastReportTick = now;
                                }
                            }
                        }
                    }
                    File.Move(tmpPath, destPath, overwrite: true);
                    progress?.Report(100);
                }
                else
                {
                    progress?.Report(100);
                }
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
            finally
            {
                _downloadGate.Release();
            }
        }
        else
        {
            progress?.Report(100);
        }

        var fi = new FileInfo(destPath);
        var entity = new WallpaperItem
        {
            FolderId = folder.Id,
            FilePath = fi.FullName,
            FileName = fi.Name,
            SourceKind = SourceKind.Wallhaven,
            FileSize = fi.Length,
            Width = item.Width,
            Height = item.Height,
            CreatedAtUtc = fi.CreationTimeUtc,
            ModifiedAtUtc = fi.LastWriteTimeUtc,
            Tags = $"wallhaven,{item.Category},{item.Id}"
        };

        db.UpsertDownloadedWallpaper(folder.Id, entity);
        return db.QueryWallpapers([folder.Id], fileName).FirstOrDefault();
    }
}
