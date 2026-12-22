using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using WallpaperAutoer.App;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using WallpaperAutoer.App.Windows;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Playback;
using WallpaperAutoer.Core.Services;
using WallpaperAutoer.Data;
using WallpaperAutoer.Rendering;

namespace WallpaperAutoer.App.Services;

public sealed class MonitorUnit : IDisposable
{
    public required MonitorDisplayInfo Display { get; set; }
    public required DesktopHostWindow HostWindow { get; init; }
    public required D2DWallpaperRenderer Renderer { get; init; }
    public required MonitorSession Session { get; init; }
    public required FloatingWidgetWindow Widget { get; init; }
    public required DynamicMediaHost DynamicHost { get; init; }

    public void Dispose()
    {
        Widget.Close();
        DynamicHost.Dispose();
        Renderer.Dispose();
        HostWindow.Dispose();
    }
}

public sealed class MonitorManager : IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly AppDatabase _db;
    private readonly FolderScannerService _scanner;
    private readonly ThumbnailService _thumbnails;
    private readonly RemoteSourceService _remoteService = new();
    private readonly FullscreenAndPowerService _fullscreenAndPower = new();
    private readonly HashSet<string> _autoPausedByFullscreen = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]> _remotePreloadCache = new();
    private readonly ConcurrentDictionary<string, Task<byte[]?>> _remotePreloadTasks = new();
    private readonly ConcurrentQueue<string> _remotePreloadLru = new();
    private readonly SemaphoreSlim _remotePreloadGate = new(1, 1);
    private int _foregroundRemoteFetchCount;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _remoteFetchCts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _remoteFailStreak = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _coordinatorTimer;
    private readonly DispatcherTimer _displayRebuildTimer;
    private readonly Dictionary<string, MonitorUnit> _units = new(StringComparer.OrdinalIgnoreCase);

    public AppSettings Settings { get; private set; }
    public IReadOnlyDictionary<string, MonitorUnit> Units => _units;
    public string? CurrentRemoteLoadStatus { get; private set; }

    public event EventHandler<MonitorDisplayInfo?>? OpenMainWindowRequested;
    public event EventHandler<(MonitorDisplayInfo? Monitor, WallpaperItem? Item)>? OpenLibraryFolderRequested;
    public event EventHandler? MonitorsChanged;
    public event EventHandler<string?>? RemoteLoadStatusChanged;

    private int _statusClearSeq;

    private void SetRemoteLoadStatus(string? status, int autoClearMs = 0)
    {
        int seq = Interlocked.Increment(ref _statusClearSeq);
        CurrentRemoteLoadStatus = status;
        _dispatcher.InvokeAsync(() => RemoteLoadStatusChanged?.Invoke(this, status));

        if (autoClearMs > 0 && !string.IsNullOrEmpty(status))
        {
            _ = Task.Delay(autoClearMs).ContinueWith(_ =>
            {
                if (Volatile.Read(ref _statusClearSeq) == seq)
                {
                    CurrentRemoteLoadStatus = null;
                    _dispatcher.InvokeAsync(() => RemoteLoadStatusChanged?.Invoke(this, null));
                }
            }, TaskScheduler.Default);
        }
    }

    public MonitorManager(
        SettingsStore settingsStore,
        AppDatabase db,
        FolderScannerService scanner,
        ThumbnailService thumbnails,
        Dispatcher dispatcher)
    {
        _settingsStore = settingsStore;
        _db = db;
        _scanner = scanner;
        _thumbnails = thumbnails;
        _dispatcher = dispatcher;
        Settings = _settingsStore.Load();

        _scanner.FolderChanged += (_, _) => _dispatcher.InvokeAsync(RefreshAllPlaylists);
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        // Hover detection must not be starved by background rendering work after
        // an unlock/idle period, so this timer runs at Input priority.
        _coordinatorTimer = new DispatcherTimer(DispatcherPriority.Input, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _coordinatorTimer.Tick += (_, _) => CoordinatorTick();

        // Hot-plug / primary-monitor switches briefly expose bogus WorkerW layers.
        // Debounce and fully rebuild all wallpaper units once the desktop settles.
        _displayRebuildTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _displayRebuildTimer.Tick += (_, _) =>
        {
            _displayRebuildTimer.Stop();
            HardRebuildMonitors();
        };
    }

    public Task StartAsync()
    {
        // Show cached wallpapers & tray immediately; scan disk folders in background so startup is instant
        RebuildMonitors();
        _coordinatorTimer.Start();
        _ = Task.Run(async () =>
        {
            await _scanner.ScanAllFoldersAsync();
            await _dispatcher.InvokeAsync(RefreshAllPlaylists);
        });
        return Task.CompletedTask;
    }

    public void RebuildMonitors()
    {
        var displays = MonitorService.GetMonitors();
        var activeIds = new HashSet<string>(displays.Select(d => d.DeviceName), StringComparer.OrdinalIgnoreCase);

        // Remove disconnected monitors
        foreach (string existingId in _units.Keys.ToList())
        {
            if (!activeIds.Contains(existingId))
            {
                _units[existingId].Dispose();
                _units.Remove(existingId);
            }
        }

        foreach (var display in displays)
        {
            if (!_units.TryGetValue(display.DeviceName, out var unit))
            {
                var monCfg = GetOrCreateMonitorConfig(display);
                var preset = ResolvePreset(monCfg.PresetId);
                monCfg.PresetId = preset.Id;

                var host = new DesktopHostWindow(display);
                var renderer = new D2DWallpaperRenderer(host.Hwnd, display.Width, display.Height, _dispatcher);
                var session = new MonitorSession(display.DeviceName, preset, display.Width);
                var widget = new FloatingWidgetWindow(this, session, display, monCfg.Widget);
                // Apply the app-wide theme immediately on creation. ThemeService.Apply()
                // ran before StartAsync created widgets, so without this the widget keeps
                // its own (often light/Auto) theme until the manager window is opened.
                try
                {
                    var svc = (Application.Current as App)?.Theme;
                    if (svc != null)
                        widget.ApplyGlobalTheme(svc.IsDarkEffective);
                }
                catch { }
                var dynamicHost = new DynamicMediaHost(host.DesktopParentHwnd, display);

                session.TransitionRequested += async (_, e) =>
                {
                    dynamicHost.StopAndHide();
                    monCfg.CurrentWallpaperId = e.TargetItem.Id;
                    SaveSettings();

                    // Cancel any in-flight remote fetch on this monitor so rapid clicks never flicker stale images
                    if (_remoteFetchCts.TryRemove(display.DeviceName, out var prevCts))
                    {
                        prevCts.Cancel();
                        prevCts.Dispose();
                    }

                    if (e.TargetItem.SourceKind is SourceKind.RemoteSmb or SourceKind.RemoteWebDav)
                    {
                        var remoteSrc = Settings.RemoteSources.FirstOrDefault(s => s.Id == e.TargetItem.ContentHash);
                        if (remoteSrc != null)
                        {
                            var cts = new CancellationTokenSource();
                            _remoteFetchCts[display.DeviceName] = cts;
                            string cacheKey = $"{remoteSrc.Id}|{e.TargetItem.FilePath}";
                            int fetchCompleted = 0;

                            try
                            {
                                byte[] bytes;
                                if (_remotePreloadCache.TryRemove(cacheKey, out var preloaded))
                                {
                                    bytes = preloaded;
                                }
                                else if (_remotePreloadTasks.TryGetValue(cacheKey, out var inFlightTask))
                                {
                                    widget.SetBuffering(true, $"正在等待预加载：{e.TargetItem.FileName}", 0.5);
                                    SetRemoteLoadStatus($"正在加载远程壁纸：{e.TargetItem.FileName}");
                                    var inFlightBytes = await inFlightTask.WaitAsync(cts.Token);
                                    if (inFlightBytes is { Length: > 0 })
                                    {
                                        _remotePreloadCache.TryRemove(cacheKey, out byte[]? _);
                                        bytes = inFlightBytes;
                                    }
                                    else
                                    {
                                        bytes = await FetchForegroundRemoteBytesAsync(remoteSrc, e.TargetItem, display.DeviceName, widget, cts, () => Volatile.Read(ref fetchCompleted) != 0);
                                    }
                                }
                                else
                                {
                                    bytes = await FetchForegroundRemoteBytesAsync(remoteSrc, e.TargetItem, display.DeviceName, widget, cts, () => Volatile.Read(ref fetchCompleted) != 0);
                                }

                                Interlocked.Exchange(ref fetchCompleted, 1);
                                if (cts.IsCancellationRequested) return;
                                widget.SetBuffering(false);
                                SetRemoteLoadStatus(null);

                                if (e.TargetItem.Width <= 0 || e.TargetItem.Height <= 0)
                                {
                                    try
                                    {
                                        using var ms = new MemoryStream(bytes, writable: false);
                                        var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                                            ms,
                                            System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                                            System.Windows.Media.Imaging.BitmapCacheOption.None);
                                        if (dec.Frames.Count > 0)
                                        {
                                            e.TargetItem.Width = dec.Frames[0].PixelWidth;
                                            e.TargetItem.Height = dec.Frames[0].PixelHeight;
                                            _remoteService.CacheImageDimensions(
                                                e.TargetItem.FilePath,
                                                _settingsStore.ThumbnailCacheDirectory,
                                                e.TargetItem.Width,
                                                e.TargetItem.Height);
                                            widget.RefreshInfo();
                                        }
                                    }
                                    catch { }
                                }

                                await renderer.ShowImageBytesAsync(
                                    bytes,
                                    e.Transition,
                                    e.FitMode,
                                    e.BlurBackgroundOnContain,
                                    () => session.NotifyTransitionCompleted());
                                _remoteFailStreak[display.DeviceName] = 0;
                                return;
                            }
                            catch (OperationCanceledException)
                            {
                                AppLogger.Info("Transition", $"{display.DeviceName} canceled remote fetch for {e.TargetItem.FileName}");
                                return;
                            }
                            catch (Exception ex)
                            {
                                AppLogger.Error("Transition", $"{display.DeviceName} failed remote fetch for {e.TargetItem.FileName}", ex);
                                string errText = ex.Message ?? "";
                                bool rateLimited = errText.Contains("429") || errText.Contains("限流");
                                if (rateLimited)
                                {
                                    // Not a dead file: keep the list intact and tell the user to wait.
                                    SetRemoteLoadStatus("远程服务器限流中，已暂停加载，请稍后再试", autoClearMs: 6000);
                                    await _dispatcher.InvokeAsync(() =>
                                    {
                                        widget.SetBuffering(false);
                                        widget.ShowErrorMessage("远程服务器限流中 (429)，请稍后再试");
                                    });
                                    return;
                                }
                                int streak = _remoteFailStreak.AddOrUpdate(display.DeviceName, 1, (_, v) => v + 1);
                                _remoteService.RemoveFromListCache(remoteSrc, e.TargetItem.FilePath);
                                if (streak < 5 && session.Playlist.Count > 1)
                                {
                                    SetRemoteLoadStatus($"跳过失效文件「{e.TargetItem.FileName}」，自动切换下一张...", autoClearMs: 3000);
                                    _ = _dispatcher.InvokeAsync(() => session.RemoveItemInPlaceAndAdvance(e.TargetItem.Id));
                                }
                                else
                                {
                                    string reason = string.IsNullOrWhiteSpace(errText) ? "未知错误" : errText;
                                    SetRemoteLoadStatus($"远程壁纸加载失败：{reason}", autoClearMs: 6000);
                                    await _dispatcher.InvokeAsync(() => widget.ShowErrorMessage($"远程加载失败：{reason}"));
                                    session.NotifyTransitionCompleted();
                                }
                                return;
                            }
                            finally
                            {
                                Interlocked.Exchange(ref fetchCompleted, 1);
                                if (_remoteFetchCts.TryGetValue(display.DeviceName, out var active) && active == cts)
                                {
                                    _remoteFetchCts.TryRemove(display.DeviceName, out CancellationTokenSource? _);
                                    widget.SetBuffering(false);
                                }
                            }
                        }
                    }

                    widget.SetBuffering(false);
                    await renderer.ShowImageAsync(
                        e.TargetItem.FilePath,
                        e.Transition,
                        e.FitMode,
                        e.BlurBackgroundOnContain,
                        () => session.NotifyTransitionCompleted());
                };

                session.InstantCompleteTransitionRequested += (_, _) =>
                {
                    renderer.CompleteTransitionImmediately();
                };

                unit = new MonitorUnit
                {
                    Display = display,
                    HostWindow = host,
                    Renderer = renderer,
                    Session = session,
                    Widget = widget,
                    DynamicHost = dynamicHost
                };

                _units[display.DeviceName] = unit;

                var items = QueryLocalItemsForPreset(preset);
                long? startupPreferredId = preset.SortMode is ImageSortMode.Random or ImageSortMode.RandomizeOnce
                    ? null
                    : monCfg.CurrentWallpaperId;
                session.UpdatePreset(preset, items, startupPreferredId);
                if (preset.RemoteSourceIds.Count > 0)
                    _ = LoadRemotePresetItemsAsync(unit, preset, items, startupPreferredId, updatePreset: true);
            }
            else
            {
                unit.Display = display;
                unit.Session.ScreenPixelWidth = display.Width;
                unit.HostWindow.UpdateBounds(display);
                unit.DynamicHost.UpdateBounds(display);
                unit.Renderer.Resize(display.Width, display.Height);
                unit.Widget.UpdateDisplay(display);
            }
        }

        SaveSettings();
        MonitorsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ApplyPresetToMonitor(string monitorId, string presetId)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return;
        var preset = ResolvePreset(presetId);
        var monCfg = GetOrCreateMonitorConfig(unit.Display);
        monCfg.PresetId = preset.Id;
        SaveSettings();

        unit.Session.SetTemporarySource(null); // explicit preset re-apply clears temp source
        var items = QueryLocalItemsForPreset(preset);
        unit.Session.UpdatePreset(preset, items, monCfg.CurrentWallpaperId);
        if (preset.RemoteSourceIds.Count > 0)
            _ = LoadRemotePresetItemsAsync(unit, preset, items, monCfg.CurrentWallpaperId, updatePreset: true);
    }

    /// <summary>Local folders offered by the widget's move-current-wallpaper picker.</summary>
    public IReadOnlyList<WidgetMoveTarget> GetWidgetMoveTargets()
    {
        var list = new List<WidgetMoveTarget>();
        foreach (var f in _db.GetFolders().Where(x => x.IsEnabled && x.SourceKind == SourceKind.Local).OrderBy(x => x.DisplayName))
        {
            int count;
            try { count = _db.QueryWallpapers([f.Id]).Count; } catch { count = 0; }
            list.Add(new WidgetMoveTarget
            {
                Path = f.Path,
                DisplayName = string.IsNullOrWhiteSpace(f.DisplayName) ? f.Path : f.DisplayName,
                ItemCount = count
            });
        }
        return list;
    }

    /// <summary>Toggle favorite for the wallpaper currently shown on a monitor.</summary>
    public bool ToggleWidgetFavorite(string monitorId)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return false;
        var item = unit.Session.CurrentItem;
        if (item == null) return false;
        bool next = !item.IsFavorite;
        item.IsFavorite = next;
        _db.SetFavorite(item.Id, next);
        return next;
    }

    private RemoteSourceConfig? ResolveRemoteSourceForItem(WallpaperItem item) =>
        item.SourceKind is SourceKind.RemoteSmb or SourceKind.RemoteWebDav
            ? Settings.RemoteSources.FirstOrDefault(s => s.Id == item.ContentHash)
            : null;

    private async Task RemoveItemFromWidgetPlaylistAsync(MonitorUnit unit, long itemId)
    {
        await _dispatcher.InvokeAsync(() =>
        {
            unit.Session.RemoveItemInPlaceAndAdvance(itemId);
            // Re-fill the prefetch queue with the new upcoming item.
            PreloadNextRemoteItemIfNeeded(unit);
        });
    }

    /// <summary>Move the current local wallpaper file to another library folder.</summary>
    public async Task<string?> MoveWidgetWallpaperAsync(string monitorId, string targetDir)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return "未找到对应显示器";
        var item = unit.Session.CurrentItem;
        if (item == null) return "当前没有壁纸";
        if (!Directory.Exists(targetDir)) return "目标文件夹不存在";

        var remoteSrc = ResolveRemoteSourceForItem(item);
        if (remoteSrc != null)
        {
            // Remote move = copy to the chosen local folder first, then delete the remote original.
            bool copied = await _remoteService.CopyToLocalAsync(remoteSrc, item.FilePath, targetDir, item.FileName);
            if (!copied) return "复制远程文件到本地失败";
            bool deleted = await _remoteService.DeleteRemoteFileAsync(remoteSrc, item.FilePath);
            _remoteService.RemoveFromListCache(remoteSrc, item.FilePath);
            await RemoveItemFromWidgetPlaylistAsync(unit, item.Id);
            return deleted ? null : "已复制到本地，但删除远程原文件失败";
        }

        if (item.SourceKind != SourceKind.Local || !File.Exists(item.FilePath)) return "仅支持移动本地或远程壁纸文件";

        try
        {
            string dest = Path.Combine(targetDir, item.FileName);
            if (string.Equals(Path.GetFullPath(item.FilePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                return "当前壁纸已在该文件夹中";
            if (File.Exists(dest))
            {
                string nameOnly = Path.GetFileNameWithoutExtension(item.FileName);
                string ext = Path.GetExtension(item.FileName);
                dest = Path.Combine(targetDir, $"{nameOnly}_{DateTime.Now:HHmmssfff}{ext}");
            }
            File.Move(item.FilePath, dest);
            await _scanner.ScanAllFoldersAsync();
            await _dispatcher.InvokeAsync(RefreshAllPlaylists);
            return null;
        }
        catch (Exception ex)
        {
            return $"移动失败：{ex.Message}";
        }
    }

    /// <summary>Delete the current local wallpaper file after the widget's in-place confirmation.</summary>
    public async Task<string?> DeleteWidgetWallpaperAsync(string monitorId)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return "未找到对应显示器";
        var item = unit.Session.CurrentItem;
        if (item == null) return "当前没有壁纸";

        var remoteSrc = ResolveRemoteSourceForItem(item);
        if (remoteSrc != null)
        {
            bool ok = await _remoteService.DeleteRemoteFileAsync(remoteSrc, item.FilePath);
            if (!ok) return "删除远程文件失败（可能无权限或文件已不存在）";
            _remoteService.RemoveFromListCache(remoteSrc, item.FilePath);
            await RemoveItemFromWidgetPlaylistAsync(unit, item.Id);
            return null;
        }

        if (item.SourceKind != SourceKind.Local) return "当前壁纸类型不支持删除";

        try
        {
            if (File.Exists(item.FilePath)) File.Delete(item.FilePath);
            _db.DeleteWallpaperRecord(item.Id);
            await _scanner.ScanAllFoldersAsync();
            await _dispatcher.InvokeAsync(RefreshAllPlaylists);
            await _dispatcher.InvokeAsync(() => unit.Session.NavigateNext());
            return null;
        }
        catch (Exception ex)
        {
            return $"删除失败：{ex.Message}";
        }
    }

    /// <summary>Build the quick-source list for the widget: all local folders + configured remote sources.</summary>
    public IReadOnlyList<QuickSourceInfo> GetQuickSources(string monitorId)
    {
        var list = new List<QuickSourceInfo>();
        var session = _units.TryGetValue(monitorId, out var u) ? u.Session : null;
        string? tempName = session?.TemporarySourceName;
        var current = session?.CurrentItem;

        foreach (var f in _db.GetFolders().Where(x => x.IsEnabled).OrderBy(x => x.DisplayName))
        {
            int count;
            try { count = _db.QueryWallpapers([f.Id]).Count; } catch { count = 0; }
            string name = string.IsNullOrWhiteSpace(f.DisplayName) ? f.Path : f.DisplayName;
            bool isCurrent = tempName != null
                ? string.Equals(tempName, name, StringComparison.OrdinalIgnoreCase)
                : (current != null && current.SourceKind == SourceKind.Local && current.FolderId == f.Id);
            list.Add(new QuickSourceInfo
            {
                IsRemote = false,
                Id = f.Id.ToString(),
                DisplayName = name,
                Kind = f.SourceKind,
                ItemCount = count,
                IsCurrent = isCurrent
            });
        }
        foreach (var r in Settings.RemoteSources)
        {
            int count = 0;
            try
            {
                if (_remoteService.TryGetCachedList(r, out var cached, out _, null) ||
                    _remoteService.TryGetCachedList(r, out cached, out _, true) ||
                    _remoteService.TryGetCachedList(r, out cached, out _, false))
                {
                    count = cached.Count;
                }
            }
            catch { }
            if (count == 0 && session != null)
            {
                count = session.Playlist.Count(x => string.Equals(x.ContentHash, r.Id, StringComparison.OrdinalIgnoreCase));
            }
            // Fallback: count already-downloaded images in this source's local cache folder.
            if (count == 0)
            {
                try
                {
                    string dir = RemoteSourceService.ResolveTargetDirectory(r, Settings.RemoteDownloadPolicy, Settings.RemoteDownloadTargetFolder);
                    var folder = _db.GetFolders().FirstOrDefault(f => string.Equals(f.Path, dir, StringComparison.OrdinalIgnoreCase));
                    if (folder != null) count = _db.QueryWallpapers([folder.Id]).Count;
                }
                catch { }
            }
            string name = string.IsNullOrWhiteSpace(r.Name) ? r.Address : r.Name;
            bool isCurrent = tempName != null
                ? string.Equals(tempName, name, StringComparison.OrdinalIgnoreCase)
                : (current != null && current.SourceKind == r.Kind && string.Equals(current.ContentHash, r.Id, StringComparison.OrdinalIgnoreCase));
            list.Add(new QuickSourceInfo
            {
                IsRemote = true,
                Id = r.Id,
                DisplayName = name,
                Kind = r.Kind,
                IsOffline = r.IsOffline,
                ItemCount = count,
                IsCurrent = isCurrent
            });
        }
        return list;
    }

    /// <summary>
    /// Temporarily switch a monitor's playlist to one source. Does NOT touch the saved
    /// preset/config, so a restart restores normal playback. Local switches are instant;
    /// remote uses the cached list, or triggers a background scan when no cache exists.
    /// </summary>
    public async Task QuickSwitchSourceAsync(string monitorId, QuickSourceInfo source)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return;
        var session = unit.Session;
        // Bump generation so any earlier background scan won't overwrite this newer switch.
        int gen = Interlocked.Increment(ref _quickSwitchGeneration);

        if (!source.IsRemote)
        {
            if (!long.TryParse(source.Id, out long folderId)) return;
            var items = _db.QueryWallpapers([folderId]);
            if (items.Count == 0)
            {
                await _dispatcher.InvokeAsync(() => unit.Widget.SetBuffering(false));
                SetRemoteLoadStatus("该文件夹暂无壁纸", autoClearMs: 3000);
                return;
            }
            await _dispatcher.InvokeAsync(() =>
            {
                session.SetTemporarySource(source.DisplayName);
                session.UpdateItems(items);
                // UpdateItems re-sorts/re-shuffles by the preset; Playlist[0] is the real first item.
                var first = session.Playlist.FirstOrDefault() ?? items[0];
                session.JumpToItemImmediate(first.Id);
            });
            SetRemoteLoadStatus($"已切换到「{source.DisplayName}」({items.Count} 张)", autoClearMs: 3000);
            return;
        }

        // Remote source: show immediate connecting feedback before any list/IO work.
        var remote = Settings.RemoteSources.FirstOrDefault(s => s.Id == source.Id);
        if (remote == null) return;
        await _dispatcher.InvokeAsync(() => unit.Widget.SetBuffering(true, $"正在连接「{source.DisplayName}」...", 0.04));

        if (_remoteService.TryGetCachedList(remote, out var entries, out _, null) && entries.Count > 0)
        {
            long sid = -1;
            var items = new List<WallpaperItem>(entries.Count);
            foreach (var e in entries)
            {
                items.Add(new WallpaperItem
                {
                    Id = sid--,
                    FilePath = e.RemotePathOrUrl,
                    FileName = e.FileName,
                    SourceKind = remote.Kind,
                    FileSize = e.FileSize,
                    ContentHash = remote.Id
                });
            }
            await _dispatcher.InvokeAsync(() =>
            {
                session.SetTemporarySource(source.DisplayName);
                session.UpdateItems(items);
                var first = session.Playlist.FirstOrDefault() ?? items[0];
                session.JumpToItemImmediate(first.Id);
            });
            SetRemoteLoadStatus($"已切换到「{source.DisplayName}」({items.Count} 张)", autoClearMs: 3000);
        }
        else
        {
            // No cache — scan progressively and switch as soon as the FIRST batch arrives.
            // Never block on a full (possibly slow/offline) scan: a short TaskCompletionSource
            // gate releases the first batch; after that the scan continues in the background
            // and keeps feeding the playlist. This avoids "click does nothing / stuck".

            long sid = -1;
            string? firstError = null;
            object itemsLock = new();
            var collected = new List<WallpaperItem>();
            bool firstApplied = false;
            bool switchedToSession = false;
            int lastStreamedCount = 0;
            long lastStreamedTicks = 0;
            var firstBatch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

            var progress = new Progress<RemoteScanProgress>(p =>
            {
                if (p.Batch.Count == 0) return;
                lock (itemsLock)
                {
                    foreach (var e in p.Batch)
                        collected.Add(new WallpaperItem
                        {
                            Id = sid--,
                            FilePath = e.RemotePathOrUrl,
                            FileName = e.FileName,
                            SourceKind = remote.Kind,
                            FileSize = e.FileSize,
                            ContentHash = remote.Id
                        });
                }
                if (!firstApplied)
                {
                    firstApplied = true;
                    firstBatch.TrySetResult(true);
                }
                else if (!switchedToSession && Volatile.Read(ref _quickSwitchGeneration) == gen)
                {
                    int curCount;
                    lock (itemsLock) curCount = collected.Count;
                    double ratio = Math.Clamp((double)p.ScannedFolders / Math.Max(1, p.ScannedFolders + p.PendingFolders), 0.08, 0.95);
                    _dispatcher.InvokeAsync(() =>
                    {
                        if (!switchedToSession && Volatile.Read(ref _quickSwitchGeneration) == gen)
                            unit.Widget.SetBuffering(true, $"正在扫描「{source.DisplayName}」({p.ScannedFolders}目录/{curCount}张)...", ratio);
                    });
                }
                else if (switchedToSession && Volatile.Read(ref _quickSwitchGeneration) == gen)
                {
                    int curCount;
                    lock (itemsLock) curCount = collected.Count;
                    long now = Environment.TickCount64;
                    if (curCount - lastStreamedCount >= 100 || (curCount > lastStreamedCount && now - lastStreamedTicks >= 3000))
                    {
                        List<WallpaperItem> snapshot;
                        lock (itemsLock)
                        {
                            lastStreamedCount = collected.Count;
                            lastStreamedTicks = now;
                            snapshot = collected.ToList();
                        }
                        _dispatcher.InvokeAsync(() =>
                        {
                            if (Volatile.Read(ref _quickSwitchGeneration) != gen) return;
                            session.UpdateItems(snapshot);
                        });
                    }
                }
            });

            // Start the scan (fire-and-forget); we only wait briefly for the first batch.
            _ = Task.Run(async () =>
            {
                try
                {
                    var scanned = await _remoteService.ListImagesProgressiveAsync(remote, progress, cts.Token, null, true).ConfigureAwait(false);
                    lock (itemsLock)
                    {
                        foreach (var e in scanned)
                        {
                            if (collected.Any(x => x.FilePath == e.RemotePathOrUrl)) continue;
                            collected.Add(new WallpaperItem
                            {
                                Id = sid--,
                                FilePath = e.RemotePathOrUrl,
                                FileName = e.FileName,
                                SourceKind = remote.Kind,
                                FileSize = e.FileSize,
                                ContentHash = remote.Id
                            });
                        }
                    }
                    var final = new List<WallpaperItem>();
                    lock (itemsLock) final.AddRange(collected);
                    // Only replace the playlist if this is still the active quick-switch
                    // generation (user may have switched again while scanning).
                    bool stillCurrent = Volatile.Read(ref _quickSwitchGeneration) == gen;
                    if (stillCurrent && final.Count > 0)
                    {
                        await _dispatcher.InvokeAsync(() =>
                        {
                            if (Volatile.Read(ref _quickSwitchGeneration) != gen) return;
                            if (!switchedToSession)
                            {
                                switchedToSession = true;
                                session.SetTemporarySource(source.DisplayName);
                                session.UpdateItems(final);
                                var firstFinal = session.Playlist.FirstOrDefault() ?? final[0];
                                session.JumpToItemImmediate(firstFinal.Id);
                            }
                            else
                            {
                                session.UpdateItems(final);
                                if (!_remoteFetchCts.ContainsKey(monitorId))
                                    unit.Widget.SetBuffering(false);
                            }
                        });
                        SetRemoteLoadStatus($"已加载「{source.DisplayName}」({final.Count} 张)", autoClearMs: 4000);
                    }
                    else
                    {
                        await _dispatcher.InvokeAsync(() => unit.Widget.SetBuffering(false));
                    }
                }
                catch (Exception ex)
                {
                    firstError ??= ex.Message;
                    AppLogger.Info("QuickSource", $"scan failed {source.DisplayName}: {ex.GetType().Name}:{ex.Message}");
                    await _dispatcher.InvokeAsync(() =>
                    {
                        unit.Widget.SetBuffering(false);
                        unit.Widget.ShowErrorMessage($"远程连接失败：{ex.Message}");
                    });
                    SetRemoteLoadStatus($"远程连接失败：{ex.Message}", autoClearMs: 6000);
                    firstBatch.TrySetResult(false);
                }
                finally
                {
                    cts.Dispose(); // background task owns it now
                }
            });

            // Wait up to 4s for the first batch; if still scanning, the background task will
            // still switch automatically when the first/final batch finishes.
            var completed = await Task.WhenAny(firstBatch.Task, Task.Delay(TimeSpan.FromSeconds(4))).ConfigureAwait(false);
            var first = new List<WallpaperItem>();
            lock (itemsLock) first.AddRange(collected);
            if (first.Count > 0 && Volatile.Read(ref _quickSwitchGeneration) == gen)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    if (Volatile.Read(ref _quickSwitchGeneration) != gen) return;
                    switchedToSession = true;
                    session.SetTemporarySource(source.DisplayName);
                    session.UpdateItems(first);
                    var firstBatchItem = session.Playlist.FirstOrDefault() ?? first[0];
                    session.JumpToItemImmediate(firstBatchItem.Id);
                });
                SetRemoteLoadStatus(completed == firstBatch.Task
                    ? $"已切换到「{source.DisplayName}」(持续加载中...)"
                    : $"正在后台加载「{source.DisplayName}」...", autoClearMs: 4000);
            }
            else if (Volatile.Read(ref _quickSwitchGeneration) == gen)
            {
                firstError ??= remote.LastError;
                string reason = string.IsNullOrWhiteSpace(firstError)
                    ? "服务器未返回图片列表"
                    : firstError;
                await _dispatcher.InvokeAsync(() =>
                {
                    unit.Widget.SetBuffering(false);
                    unit.Widget.ShowErrorMessage($"远程切换失败：{reason}");
                });
                SetRemoteLoadStatus($"远程切换失败：{reason}", autoClearMs: 6000);
            }
        }
    }

    public void SetWallpaperOnMonitor(string monitorId, WallpaperItem item)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return;

        // If item isn't in current playlist, inject it or jump directly
        if (unit.Session.Playlist.All(x => x.Id != item.Id))
        {
            var merged = unit.Session.Playlist.ToList();
            merged.Insert(0, item);
            unit.Session.UpdateItems(merged);
        }
        unit.Session.NavigateToItem(item.Id);
    }

    public async Task SetRemoteBytesOnMonitorAsync(string monitorId, byte[] imageBytes)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return;
        var preset = unit.Session.Preset;
        var spec = preset.TransitionsEnabled && preset.TransitionDurationMs > 0
            ? WallpaperAutoer.Core.Transitions.TransitionCatalog.Create(
                preset.EnabledTransitionIds.Count > 0 ? preset.EnabledTransitionIds[Random.Shared.Next(preset.EnabledTransitionIds.Count)] : "tr16",
                preset.TransitionDurationMs,
                preset.EnabledEasings.Count > 0 ? preset.EnabledEasings[Random.Shared.Next(preset.EnabledEasings.Count)] : EasingCurve.EaseInOut,
                screenPixelWidth: unit.Display.Width)
            : null;

        await unit.Renderer.ShowImageBytesAsync(
            imageBytes,
            spec,
            preset.FitMode,
            preset.BlurBackgroundOnContain,
            null);
    }

    public void RefreshAllPlaylists()
    {
        foreach (var unit in _units.Values)
        {
            // Do not overwrite a temporary quick-source playlist with preset items.
            if (unit.Session.IsTemporarySourceView) continue;
            var preset = unit.Session.Preset;
            var items = QueryLocalItemsForPreset(preset);
            unit.Session.UpdateItems(items);
            if (preset.RemoteSourceIds.Count > 0)
                _ = LoadRemotePresetItemsAsync(unit, preset, items, null, updatePreset: false);
        }
    }

    public void ApplyWidgetStyleToAll()
    {
        foreach (var unit in _units.Values)
            unit.Widget.ApplyWidgetStyle();
    }

    public void ToggleAllWidgetsVisibility()
    {
        bool anyVisible = _units.Values.Any(u => u.Widget.IsUserVisible);
        foreach (var unit in _units.Values)
        {
            unit.Widget.SetUserVisible(!anyVisible);
        }
    }

    public void TogglePauseAll()
    {
        bool anyPlaying = _units.Values.Any(u => !u.Session.IsPaused);
        foreach (var unit in _units.Values)
        {
            unit.Session.SetPaused(anyPlaying);
        }
    }

    public (bool IsAnimating, double Progress) GetTransitionState(string monitorId)
    {
        if (_units.TryGetValue(monitorId, out var unit))
            return (unit.Renderer.IsTransitionAnimating, unit.Renderer.TransitionProgress);
        return (false, 0.0);
    }

    public void RequestOpenMainWindow(MonitorDisplayInfo? monitor = null) =>
        OpenMainWindowRequested?.Invoke(this, monitor);

    public void RequestOpenLibraryFolder(MonitorDisplayInfo? monitor, WallpaperItem? item) =>
        OpenLibraryFolderRequested?.Invoke(this, (monitor, item));

    public void SaveSettings()
    {
        // Trace theme writes: catch any code path that persists Auto unexpectedly.
        AppLogger.Info("Cfg", $"SaveSettings ThemeMode={Settings.ThemeMode} ver={Settings.ThemeConfigVersion}" +
            (Settings.ThemeConfigVersion < 2 ? " | STACK: " + Environment.StackTrace.Replace(Environment.NewLine, " ") : ""));
        _settingsStore.Save(Settings);
    }

    public void ReloadSettings(AppSettings newSettings)
    {
        Settings = newSettings;
        SaveSettings();
        foreach (var unit in _units.Values)
        {
            var cfg = GetOrCreateMonitorConfig(unit.Display);
            var preset = ResolvePreset(cfg.PresetId);
            var items = QueryLocalItemsForPreset(preset);
            unit.Session.UpdatePreset(preset, items, cfg.CurrentWallpaperId);
            if (preset.RemoteSourceIds.Count > 0)
                _ = LoadRemotePresetItemsAsync(unit, preset, items, cfg.CurrentWallpaperId, updatePreset: true);
        }
    }

    private List<WallpaperItem> QueryLocalItemsForPreset(ScenePreset preset)
    {
        var list = new List<WallpaperItem>();
        if (preset.FolderIds.Count > 0 || preset.RemoteSourceIds.Count == 0)
        {
            list.AddRange(_db.QueryWallpapers(
                preset.FolderIds.Count > 0 ? preset.FolderIds : null,
                orientation: preset.OrientationFilter));
        }

        if (list.Count > 0 && preset.FolderIncludeSubfolders.Count > 0)
        {
            var topOnlyRoots = new Dictionary<long, string>();
            foreach (var f in _db.GetFolders())
            {
                if (preset.FolderIncludeSubfolders.TryGetValue(f.Id, out bool inc) && !inc)
                {
                    topOnlyRoots[f.Id] = f.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
            }

            if (topOnlyRoots.Count > 0)
            {
                list.RemoveAll(item =>
                {
                    if (!topOnlyRoots.TryGetValue(item.FolderId, out string? root)) return false;
                    string? dir = Path.GetDirectoryName(item.FilePath)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return !string.Equals(dir, root, StringComparison.OrdinalIgnoreCase);
                });
            }
        }

        return list;
    }

    private async Task LoadRemotePresetItemsAsync(
        MonitorUnit unit,
        ScenePreset preset,
        List<WallpaperItem> localItems,
        long? preferredWallpaperId,
        bool updatePreset)
    {
        if (localItems.Count == 0)
            await _dispatcher.InvokeAsync(() => unit.Widget.SetBuffering(true, "正在连接并扫描远程目录..."));
        SetRemoteLoadStatus($"正在加载预设「{preset.Name}」的远程目录...");

        bool firstBatchApplied = false;
        string? firstError = null;
        var remoteItems = new List<WallpaperItem>();
        var streamedLock = new object();
        long syntheticId = -1;
        int lastStreamedCount = 0;
        long lastStreamedTicks = 0;

        foreach (string rid in preset.RemoteSourceIds)
        {
            var remoteSrc = Settings.RemoteSources.FirstOrDefault(s => s.Id == rid);
            if (remoteSrc == null) continue;

            string srcLabel = string.IsNullOrWhiteSpace(remoteSrc.Name) ? remoteSrc.Address : remoteSrc.Name;
            bool? includeSubOverride = preset.RemoteIncludeSubfolders.TryGetValue(rid, out bool incSub)
                ? incSub
                : null;

            try
            {
                List<RemoteImageEntry> entries;
                if (_remoteService.TryGetCachedList(remoteSrc, out var cachedEntries, out _, includeSubOverride))
                {
                    entries = cachedEntries;
                }
                else
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                    long lastProgressTicks = 0;
                    int discoveredInSrc = 0;
                    double maxScanRatio = 0.05;
                    var streamedSoFar = new List<WallpaperItem>();

                    var progress = new Progress<RemoteScanProgress>(p =>
                    {
                        if (unit.Session.Preset.Id != preset.Id || unit.Session.IsTemporarySourceView) return;
                        discoveredInSrc += p.Batch.Count;

                        if (p.Batch.Count > 0)
                        {
                            lock (streamedLock)
                            {
                                foreach (var entry in p.Batch)
                                {
                                    streamedSoFar.Add(new WallpaperItem
                                    {
                                        Id = syntheticId--,
                                        FilePath = entry.RemotePathOrUrl,
                                        FileName = entry.FileName,
                                        SourceKind = remoteSrc.Kind,
                                        FileSize = entry.FileSize,
                                        ContentHash = remoteSrc.Id
                                    });
                                }
                            }
                        }

                        if (localItems.Count == 0 && !firstBatchApplied && streamedSoFar.Count > 0)
                        {
                            firstBatchApplied = true;
                            List<WallpaperItem> snapshot;
                            lock (streamedLock)
                            {
                                lastStreamedCount = streamedSoFar.Count;
                                lastStreamedTicks = Environment.TickCount64;
                                snapshot = streamedSoFar.ToList();
                            }
                            _dispatcher.InvokeAsync(() =>
                            {
                                if (unit.Session.Preset.Id != preset.Id || unit.Session.IsTemporarySourceView) return;
                                unit.Session.UpdatePreset(preset, snapshot, preferredWallpaperId);
                            });
                        }
                        else if (streamedSoFar.Count - lastStreamedCount >= 120 ||
                                 (streamedSoFar.Count > lastStreamedCount && Environment.TickCount64 - lastStreamedTicks >= 3000))
                        {
                            List<WallpaperItem> mergedSnapshot;
                            lock (streamedLock)
                            {
                                lastStreamedCount = streamedSoFar.Count;
                                lastStreamedTicks = Environment.TickCount64;
                                mergedSnapshot = new List<WallpaperItem>(localItems.Count + remoteItems.Count + streamedSoFar.Count);
                                mergedSnapshot.AddRange(localItems);
                                mergedSnapshot.AddRange(remoteItems);
                                mergedSnapshot.AddRange(streamedSoFar);
                            }
                            _dispatcher.InvokeAsync(() =>
                            {
                                if (unit.Session.Preset.Id != preset.Id || unit.Session.IsTemporarySourceView) return;
                                unit.Session.UpdateItems(mergedSnapshot);
                            });
                        }

                        long now = Environment.TickCount64;
                        if (now - lastProgressTicks >= 350)
                        {
                            lastProgressTicks = now;
                            string msg = $"正在扫描「{srcLabel}」：已扫描 {p.ScannedFolders} 个目录，发现 {discoveredInSrc} 张...";
                            SetRemoteLoadStatus(msg);
                            if (localItems.Count == 0 && !firstBatchApplied)
                            {
                                double rawRatio = (double)p.ScannedFolders / Math.Max(1, p.ScannedFolders + p.PendingFolders);
                                maxScanRatio = Math.Clamp(Math.Max(maxScanRatio, rawRatio), 0.05, 0.98);
                                _dispatcher.InvokeAsync(() => unit.Widget.SetBuffering(true, msg, maxScanRatio));
                            }
                        }
                    });

                    entries = await _remoteService.ListImagesProgressiveAsync(
                        remoteSrc, progress, cts.Token, includeSubOverride, shuffleTraversal: true).ConfigureAwait(false);
                }

                if (entries.Count == 0 && !string.IsNullOrWhiteSpace(remoteSrc.LastError))
                    firstError ??= remoteSrc.LastError;

                foreach (var entry in entries)
                {
                    remoteItems.Add(new WallpaperItem
                    {
                        Id = syntheticId--,
                        FilePath = entry.RemotePathOrUrl,
                        FileName = entry.FileName,
                        SourceKind = remoteSrc.Kind,
                        FileSize = entry.FileSize,
                        ContentHash = remoteSrc.Id
                    });
                }
            }
            catch (Exception ex)
            {
                firstError ??= ex.Message;
            }
        }

        await _dispatcher.InvokeAsync(() =>
        {
            if (!firstBatchApplied)
                unit.Widget.SetBuffering(false);
            if (unit.Session.Preset.Id != preset.Id || unit.Session.IsTemporarySourceView) return;

            if (remoteItems.Count == 0)
            {
                SetRemoteLoadStatus($"远程目录未找到图片{(firstError != null ? $"：{firstError}" : "（请检查路径或开启穿透子目录）")}", autoClearMs: 6000);
                return;
            }

            var merged = new List<WallpaperItem>(localItems.Count + remoteItems.Count);
            merged.AddRange(localItems);
            merged.AddRange(remoteItems);

            if (updatePreset && !firstBatchApplied)
                unit.Session.UpdatePreset(preset, merged, preferredWallpaperId);
            else
                unit.Session.UpdateItems(merged);

            SetRemoteLoadStatus($"已加载 {remoteItems.Count} 张远程图片（{preset.Name}）", autoClearMs: 4000);
        });
    }

    // Prefetch depth: keep the next few remote images in memory so switches are instant.
    private const int RemotePrefetchDepth = 2;
    private const int RemotePrefetchCacheMax = 8;
    private long _lastPreloadDiagTicks;
    private int _quickSwitchGeneration;
    private readonly ConcurrentDictionary<string, long> _remotePreloadCooldown = new();

    private void PreloadNextRemoteItemIfNeeded(MonitorUnit unit)
    {
        if (Volatile.Read(ref _foregroundRemoteFetchCount) > 0)
            return;

        // Look ahead and enqueue upcoming remote images sequentially (one download at a time,
        // starting with the very next wallpaper) so we never saturate NAS/WebDAV bandwidth.
        var upcoming = unit.Session.PeekUpcomingItems(RemotePrefetchDepth + 2);
        foreach (var item in upcoming)
        {
            if (item.SourceKind is not (SourceKind.RemoteSmb or SourceKind.RemoteWebDav))
                continue;

            var remoteSrc = Settings.RemoteSources.FirstOrDefault(s => s.Id == item.ContentHash);
            if (remoteSrc == null) continue;

            string key = $"{remoteSrc.Id}|{item.FilePath}";
            if (_remotePreloadCache.ContainsKey(key) || _remotePreloadTasks.ContainsKey(key))
                continue;
            if (_remotePreloadCooldown.TryGetValue(key, out var until) && Environment.TickCount64 < until)
                continue;

            var task = Task.Run<byte[]?>(async () =>
            {
                await _remotePreloadGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    // Small spacing keeps NAS/WebDAV from answering 429 under burst load.
                    await Task.Delay(250).ConfigureAwait(false);
                    if (_remotePreloadCache.TryGetValue(key, out var already))
                        return already;
                    if (Volatile.Read(ref _foregroundRemoteFetchCount) > 0)
                        return null;

                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    byte[] bytes = await _remoteService.FetchBytesAsync(remoteSrc, item.FilePath, cts.Token).ConfigureAwait(false);
                    if (bytes.Length > 0 && _remotePreloadCache.TryAdd(key, bytes))
                    {
                        _remotePreloadLru.Enqueue(key);
                        while (_remotePreloadCache.Count > RemotePrefetchCacheMax && _remotePreloadLru.TryDequeue(out var oldKey))
                            _remotePreloadCache.TryRemove(oldKey, out _);
                        AppLogger.Info("PreloadDiag", $"CACHED ok len={bytes.Length} key={key} cacheTotal={_remotePreloadCache.Count}");
                        return bytes;
                    }
                    AppLogger.Info("PreloadDiag", $"CACHED skip (empty or dup) len={bytes.Length} key={key}");
                    return bytes.Length > 0 ? bytes : null;
                }
                catch (Exception ex)
                {
                    string msg = ex.Message;
                    long cooldownMs = msg.Contains("429") ? 60_000 : 20_000;
                    _remotePreloadCooldown[key] = Environment.TickCount64 + cooldownMs;
                    AppLogger.Info("PreloadDiag", $"FETCH FAIL key={key} cooldown={cooldownMs}ms err={ex.GetType().Name}:{msg}");
                    return null;
                }
                finally
                {
                    _remotePreloadTasks.TryRemove(key, out _);
                    _remotePreloadGate.Release();
                }
            });

            _remotePreloadTasks.TryAdd(key, task);
        }
    }

    private async Task<byte[]> FetchForegroundRemoteBytesAsync(
        RemoteSourceConfig remoteSrc,
        WallpaperItem targetItem,
        string deviceName,
        FloatingWidgetWindow widget,
        CancellationTokenSource cts,
        Func<bool> isCompleted)
    {
        Interlocked.Increment(ref _foregroundRemoteFetchCount);
        try
        {
            widget.SetBuffering(true, $"正在加载远程壁纸：{targetItem.FileName}", 0.04);
            SetRemoteLoadStatus($"正在加载远程壁纸：{targetItem.FileName}");
            AppLogger.Info("Transition", $"{deviceName} fetching remote {targetItem.FileName}");
            var dlProgress = new Progress<double>(ratio =>
            {
                if (isCompleted() || cts.IsCancellationRequested)
                    return;
                if (_remoteFetchCts.TryGetValue(deviceName, out var active) && active == cts)
                    widget.SetBuffering(true, $"正在加载远程壁纸：{targetItem.FileName} ({Math.Round(ratio * 100)}%)", ratio);
            });
            byte[] bytes = await _remoteService.FetchBytesAsync(remoteSrc, targetItem.FilePath, cts.Token, dlProgress);
            AppLogger.Info("Transition", $"{deviceName} fetched {bytes.Length} bytes for {targetItem.FileName}");
            return bytes;
        }
        finally
        {
            Interlocked.Decrement(ref _foregroundRemoteFetchCount);
        }
    }

    /// <summary>
    /// Number of upcoming images for this monitor that are already cached, plus the
    /// in-flight prefetch count. Used by the widget's queue badge.
    /// </summary>
    public (int Ready, int Total) GetPreloadQueueStatus(string monitorId)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return (0, 0);
        var upcoming = unit.Session.PeekUpcomingItems(RemotePrefetchDepth + 2)
            .Where(x => x.SourceKind is SourceKind.RemoteSmb or SourceKind.RemoteWebDav)
            .Take(RemotePrefetchDepth)
            .ToList();
        int ready = upcoming.Count(item =>
        {
            var src = Settings.RemoteSources.FirstOrDefault(s => s.Id == item.ContentHash);
            return src != null && _remotePreloadCache.ContainsKey($"{src.Id}|{item.FilePath}");
        });

        // Diagnostic (throttled): why ready may stay 0.
        if (upcoming.Count > 0 && Environment.TickCount64 - _lastPreloadDiagTicks > 2000)
        {
            _lastPreloadDiagTicks = Environment.TickCount64;
            var first = upcoming[0];
            var firstSrc = Settings.RemoteSources.FirstOrDefault(s => s.Id == first.ContentHash);
            AppLogger.Info("PreloadDiag",
                $"ready={ready}/{upcoming.Count} cacheTotal={_remotePreloadCache.Count} preloading={_remotePreloadTasks.Count} " +
                $"firstSrc={(firstSrc == null ? "NULL" : firstSrc.Id)} hash={first.ContentHash} path={first.FilePath}");
        }
        return (ready, upcoming.Count);
    }

    private ScenePreset ResolvePreset(string? presetId)
    {
        return Settings.Presets.FirstOrDefault(p => p.Id == presetId)
               ?? Settings.Presets.First();
    }

    private MonitorConfig GetOrCreateMonitorConfig(MonitorDisplayInfo display)
    {
        if (!Settings.Monitors.TryGetValue(display.DeviceName, out var cfg))
        {
            cfg = new MonitorConfig
            {
                MonitorId = display.DeviceName,
                FriendlyName = display.FriendlyName,
                PresetId = Settings.Presets.First().Id,
                Widget = new WidgetState
                {
                    MonitorId = display.DeviceName,
                    DpiScale = display.DpiScale,
                    SnapEdge = SnapEdge.Bottom,
                    HideMode = WidgetHideMode.EdgePill
                }
            };
            Settings.Monitors[display.DeviceName] = cfg;
        }
        return cfg;
    }

    private DateTime _lastScheduleCheckUtc = DateTime.MinValue;
    private DateTime _lastEnvCheckUtc = DateTime.MinValue;
    private bool _cachedGlobalFs;
    private HashSet<string> _cachedFsMonitors = new(StringComparer.OrdinalIgnoreCase);
    private int _cachedIntervalMs = 16;
    private bool _cachedPowerSavePause;
    private readonly HashSet<IntPtr> _ownHwndsCache = new();

    public void SetDynamicWallpaperOnMonitor(string monitorId, string sourcePathOrUrl)
    {
        if (!_units.TryGetValue(monitorId, out var unit) || string.IsNullOrWhiteSpace(sourcePathOrUrl))
            return;

        string trimmed = sourcePathOrUrl.Trim();
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetExtension(trimmed), ".html", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetExtension(trimmed), ".htm", StringComparison.OrdinalIgnoreCase))
        {
            unit.Session.SetPaused(true);
            unit.DynamicHost.ShowWebpage(trimmed);
            return;
        }

        if (string.Equals(Path.GetExtension(trimmed), ".gif", StringComparison.OrdinalIgnoreCase))
        {
            unit.DynamicHost.StopAndHide();
            unit.Session.SetPaused(true);
            _ = unit.Renderer.ShowImageAsync(trimmed, null, unit.Session.Preset.FitMode, unit.Session.Preset.BlurBackgroundOnContain, null);
            return;
        }

        unit.Session.SetPaused(true);
        unit.DynamicHost.ShowVideo(trimmed, unit.Session.Preset.FitMode);
    }

    public void ClearDynamicWallpaperOnMonitor(string monitorId)
    {
        if (!_units.TryGetValue(monitorId, out var unit)) return;
        unit.DynamicHost.StopAndHide();
        unit.Session.SetPaused(false);
    }

    private void CoordinatorTick()
    {
        var nowUtc = DateTime.UtcNow;
        _ownHwndsCache.Clear();
        foreach (var u in _units.Values)
        {
            var hwnd = new WindowInteropHelper(u.Widget).Handle;
            if (hwnd != IntPtr.Zero) _ownHwndsCache.Add(hwnd);
        }

        if ((nowUtc - _lastEnvCheckUtc).TotalMilliseconds >= 500)
        {
            _lastEnvCheckUtc = nowUtc;
            (_cachedGlobalFs, _cachedFsMonitors) = _fullscreenAndPower.DetectFullscreen(_units.Values.Select(u => u.Display));
            int targetFps = FullscreenAndPowerService.GetTargetRenderFps(Settings.PerformanceMode);
            _cachedIntervalMs = targetFps <= 0 ? 0 : Math.Clamp(1000 / targetFps, 4, 100);
            _cachedPowerSavePause = FullscreenAndPowerService.IsLowBattery() ||
                                    (Settings.PerformanceMode == PerformanceMode.PowerSaver && FullscreenAndPowerService.IsOnBattery());
        }

        var (cursorX, cursorY) = DesktopStateService.GetCursorPhysicalPosition();
        bool anyHoveredOrShown = false;
        foreach (var u in _units.Values)
        {
            if (u.Widget.IsWidgetShown || u.Widget.IsPointInHoverZone(cursorX, cursorY))
            {
                anyHoveredOrShown = true;
                break;
            }
        }
        bool cursorOnDesktop = anyHoveredOrShown && DesktopStateService.IsCursorOnDesktop(cursorX, cursorY, _ownHwndsCache);

        // Evaluate hover FIRST: after a long idle/lock, Session.Tick() or preset
        // switching below can do heavy decode/IO work. The widget must never wait
        // behind that work to react to the mouse.
        foreach (var unit in _units.Values)
        {
            unit.Widget.EvaluateDesktopHover(
                Settings.AutoHideWidgetOnFullscreen && (_cachedGlobalFs || _cachedFsMonitors.Contains(unit.Display.DeviceName)),
                cursorX,
                cursorY,
                cursorOnDesktop);
        }

        if ((nowUtc - _lastScheduleCheckUtc).TotalSeconds >= 10)
        {
            _lastScheduleCheckUtc = nowUtc;
            EvaluateScheduledPresets();
        }

        foreach (var unit in _units.Values)
        {
            unit.Renderer.SetFrameIntervalMs(_cachedIntervalMs);

            bool fullscreen = _cachedGlobalFs ||
                              _cachedFsMonitors.Contains(unit.Display.DeviceName);

            if (Settings.PausePlaybackOnFullscreen)
            {
                if (fullscreen)
                {
                    if (!unit.Session.IsPaused)
                    {
                        unit.Session.SetPaused(true);
                        _autoPausedByFullscreen.Add(unit.Display.DeviceName);
                    }
                }
                else if (_autoPausedByFullscreen.Remove(unit.Display.DeviceName))
                {
                    if (!unit.DynamicHost.IsActive)
                        unit.Session.SetPaused(false);
                }
            }
            else if (_autoPausedByFullscreen.Remove(unit.Display.DeviceName))
            {
                if (!unit.DynamicHost.IsActive)
                    unit.Session.SetPaused(false);
            }

            bool pauseDynamic = (Settings.PausePlaybackOnFullscreen && fullscreen) || _cachedPowerSavePause;
            unit.Renderer.SetDynamicPaused(pauseDynamic);
            unit.DynamicHost.SetPaused(pauseDynamic);

            if (!fullscreen || !Settings.PausePlaybackOnFullscreen)
            {
                unit.Session.Tick();
                if (!unit.Session.IsPaused)
                {
                    // Keep the prefetch queue topped up well before the countdown ends,
                    // so remote switches are instant rather than waiting on network.
                    // IMPORTANT: never start prefetch downloads while a transition is animating
                    // — network + decode work steals render time and causes visible stutter.
                    bool isTransitionAnimating = unit.Renderer.IsTransitionAnimating;
                    if (!isTransitionAnimating)
                    {
                        var (ready, total) = GetPreloadQueueStatus(unit.Display.DeviceName);
                        // Fill the queue during normal playback — do NOT wait until the
                        // countdown is nearly over. Remote images can be large and need
                        // lead time; waiting for "near switch" left the badge stuck at 0/N.
                        if (total > 0 && ready < RemotePrefetchDepth)
                            PreloadNextRemoteItemIfNeeded(unit);
                    }
                }
            }

        }
    }

    private void EvaluateScheduledPresets()
    {
        var now = DateTime.Now.TimeOfDay;
        foreach (var preset in Settings.Presets)
        {
            if (!preset.ScheduleEnabled) continue;
            if (!TimeSpan.TryParse(preset.ScheduleStartTime, out var start) ||
                !TimeSpan.TryParse(preset.ScheduleEndTime, out var end))
                continue;

            bool inWindow = start <= end
                ? (now >= start && now <= end)
                : (now >= start || now <= end);

            if (!inWindow) continue;

            foreach (var unit in _units.Values)
            {
                if (unit.Session.Preset.Id != preset.Id)
                    ApplyPresetToMonitor(unit.Display.DeviceName, preset.Id);
            }
            break;
        }
    }

    private static int GetFrameIntervalMs(PerformanceMode mode) => mode switch
    {
        PerformanceMode.PowerSaver => 33,
        PerformanceMode.HighRefresh => 8,
        _ => 16
    };

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Debounce: Windows fires this multiple times during hot-plug and the desktop
        // WorkerW layer is momentarily invalid. Wait, then do a full clean rebuild.
        _dispatcher.InvokeAsync(() =>
        {
            // Refresh existing widgets immediately with the new monitor geometry so a
            // hover before the full rebuild still targets the correct physical position.
            try
            {
                var displays = MonitorService.GetMonitors();
                foreach (var display in displays)
                {
                    if (!_units.TryGetValue(display.DeviceName, out var unit)) continue;
                    unit.Display = display;
                    unit.Session.ScreenPixelWidth = display.Width;
                    unit.HostWindow.UpdateBounds(display);
                    unit.DynamicHost.UpdateBounds(display);
                    unit.Renderer.Resize(display.Width, display.Height);
                    unit.Widget.UpdateDisplay(display);
                }
            }
            catch { }
            _displayRebuildTimer.Stop();
            _displayRebuildTimer.Start();
        });
    }

    private void HardRebuildMonitors()
    {
        AppLogger.Info("Monitor", "Display layout changed — hard-rebuilding all wallpaper units");
        // Tear down every window/renderer/widget so they are recreated fresh against
        // the new virtual-desktop geometry (avoids stale WorkerW / negative coords).
        foreach (var unit in _units.Values)
            unit.Dispose();
        _units.Clear();
        RebuildMonitors();

        // Re-anchor widgets: saved absolute coords may be invalid in the new layout.
        foreach (var unit in _units.Values)
            unit.Widget.RepositionAfterLayoutChange();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect)
        {
            _dispatcher.InvokeAsync(() =>
            {
                foreach (var u in _units.Values) u.Widget.ForceCollapse();
            });
        }
    }

    public void Dispose()
    {
        _coordinatorTimer.Stop();
        _displayRebuildTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        foreach (var u in _units.Values) u.Dispose();
        _units.Clear();
    }
}
