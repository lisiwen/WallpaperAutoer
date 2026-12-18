using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;
using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Data;

public sealed class FolderScannerService : IDisposable
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tiff", ".tif", ".jfif"
    };

    private static readonly HashSet<string> SkippedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN", "System Volume Information", "Windows", "ProgramData", "Recovery", ".git", "node_modules"
    };

    private readonly AppDatabase _db;
    private readonly ConcurrentDictionary<long, FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<long, CancellationTokenSource> _debounceTokens = new();

    public event EventHandler<long>? FolderChanged;

    public FolderScannerService(AppDatabase db)
    {
        _db = db;
    }

    public Task<int> ScanFolderAsync(WallpaperFolder folder, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (!Directory.Exists(folder.Path))
                return 0;

            var items = new List<WallpaperItem>();
            foreach (string file in EnumerateImagesSafe(folder.Path, folder.IncludeSubfolders, ct))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var fi = new FileInfo(file);
                    items.Add(new WallpaperItem
                    {
                        FolderId = folder.Id,
                        FilePath = fi.FullName,
                        FileName = fi.Name,
                        SourceKind = SourceKind.Local,
                        FileSize = fi.Length,
                        Width = 0,
                        Height = 0,
                        CreatedAtUtc = fi.CreationTimeUtc,
                        ModifiedAtUtc = fi.LastWriteTimeUtc
                    });
                    if (items.Count >= 25000) break;
                }
                catch
                {
                }
            }

            _db.SyncFolderItems(folder.Id, items);
            EnsureWatcher(folder);
            _ = PopulateMissingDimensionsAsync(folder.Id);
            return items.Count;
        }, ct);
    }

    private Task PopulateMissingDimensionsAsync(long folderId)
    {
        return Task.Run(() =>
        {
            var items = _db.QueryWallpapers([folderId]).Where(x => x.Width == 0 || x.Height == 0).ToList();
            if (items.Count == 0) return;

            var batch = new List<(long Id, int Width, int Height)>(100);
            foreach (var item in items)
            {
                var (w, h) = ReadImageDimensionsFast(item.FilePath);
                if (w > 0 && h > 0)
                    batch.Add((item.Id, w, h));

                if (batch.Count >= 100)
                {
                    _db.UpdateDimensionsBatch(batch);
                    batch.Clear();
                }
            }
            if (batch.Count > 0)
                _db.UpdateDimensionsBatch(batch);
        });
    }

    public async Task ScanAllFoldersAsync(CancellationToken ct = default)
    {
        var folders = _db.GetFolders();
        foreach (var f in folders)
        {
            if (f.IsEnabled)
                await ScanFolderAsync(f, ct);
        }
    }

    private void EnsureWatcher(WallpaperFolder folder)
    {
        if (_watchers.ContainsKey(folder.Id) || !Directory.Exists(folder.Path))
            return;

        try
        {
            var watcher = new FileSystemWatcher(folder.Path)
            {
                IncludeSubdirectories = folder.IncludeSubfolders,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };

            void OnFsEvent(object s, FileSystemEventArgs e)
            {
                string ext = Path.GetExtension(e.FullPath);
                if (!string.IsNullOrEmpty(ext) && !SupportedExtensions.Contains(ext))
                    return;
                ScheduleRescan(folder);
            }

            watcher.Created += OnFsEvent;
            watcher.Deleted += OnFsEvent;
            watcher.Renamed += (s, e) => ScheduleRescan(folder);

            if (!_watchers.TryAdd(folder.Id, watcher))
                watcher.Dispose();
        }
        catch
        {
            // Ignore watcher failures on restricted paths
        }
    }

    private void ScheduleRescan(WallpaperFolder folder)
    {
        if (_debounceTokens.TryRemove(folder.Id, out var oldCts))
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        var cts = new CancellationTokenSource();
        _debounceTokens[folder.Id] = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cts.Token);
                await ScanFolderAsync(folder, cts.Token);
                FolderChanged?.Invoke(this, folder.Id);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private static IEnumerable<string> EnumerateImagesSafe(string root, bool recurse, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); }
            catch { continue; }

            foreach (string f in files)
            {
                if (SupportedExtensions.Contains(Path.GetExtension(f)))
                    yield return f;
            }

            if (!recurse) continue;
            IEnumerable<string> subDirs;
            try { subDirs = Directory.EnumerateDirectories(dir); }
            catch { continue; }

            foreach (string sub in subDirs)
            {
                try
                {
                    var di = new DirectoryInfo(sub);
                    if (SkippedDirNames.Contains(di.Name)) continue;
                    if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden)) != 0) continue;
                    stack.Push(sub);
                }
                catch { }
            }
        }
    }

    private static (int Width, int Height) ReadImageDimensionsFast(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count > 0)
            {
                var frame = decoder.Frames[0];
                return (frame.PixelWidth, frame.PixelHeight);
            }
        }
        catch
        {
        }
        return (0, 0);
    }

    public void Dispose()
    {
        foreach (var w in _watchers.Values) w.Dispose();
        _watchers.Clear();
        foreach (var c in _debounceTokens.Values)
        {
            c.Cancel();
            c.Dispose();
        }
        _debounceTokens.Clear();
    }
}
