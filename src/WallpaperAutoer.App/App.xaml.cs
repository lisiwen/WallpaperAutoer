using System.Windows;
using WallpaperAutoer.App.Services;
using WallpaperAutoer.App.Windows;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;
using WallpaperAutoer.Data;
using Wpf.Ui.Appearance;

namespace WallpaperAutoer.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private SettingsStore? _settingsStore;
    private AppDatabase? _db;
    private FolderScannerService? _scanner;
    private ThumbnailService? _thumbnails;
    private MonitorManager? _manager;
    private TrayService? _tray;
    private GlobalHotkeyService? _hotkeys;
    private MainWindow? _mainWindow;
    private ThemeService? _themeService;
    private UiDiagnostics? _diagnostics;
    public ThemeService? Theme => _themeService;
    private long _lastErrorDialogTick;
    private string? _lastErrorDialogKey;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "WallpaperAutoer_SingleInstance_Mutex", out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("WallpaperAutoer 已在后台托盘运行。", "WallpaperAutoer", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            AppLogger.Error("App", "Unhandled UI exception", ex.Exception);
            // Guard against a repeating exception spawning endless MessageBox loops that
            // freeze/crash the app: show each distinct message at most every 10 seconds.
            var now = Environment.TickCount64;
            string key = ex.Exception.GetType().Name + ":" + ex.Exception.Message;
            if (now - _lastErrorDialogTick > 10_000 || _lastErrorDialogKey != key)
            {
                _lastErrorDialogTick = now;
                _lastErrorDialogKey = key;
                MessageBox.Show($"发生未处理异常：{ex.Exception.Message}", "WallpaperAutoer", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            ex.Handled = true;
        };

        AppLogger.Info("App", "Application starting up");
        _diagnostics = new UiDiagnostics(Dispatcher);

        // Theme is synced when MainWindow opens via SystemThemeWatcher.Watch(_mainWindow)

        _settingsStore = new SettingsStore();
        _db = new AppDatabase(_settingsStore.DatabasePath);
        _scanner = new FolderScannerService(_db);
        _thumbnails = new ThumbnailService(_settingsStore.ThumbnailCacheDirectory);
        _manager = new MonitorManager(_settingsStore, _db, _scanner, _thumbnails, Dispatcher);
        _hotkeys = new GlobalHotkeyService();

        // Global theme: apply at startup and keep main window + all widgets in sync.
        _themeService = new ThemeService(Dispatcher, isDark =>
        {
            foreach (var unit in _manager.Units.Values)
                unit.Widget.ApplyGlobalTheme(isDark);
        });
        // One-time migration: earlier buggy builds wrote ThemeMode=Auto into configs.
        // Reset any Auto/Light legacy value back to the intended Dark default once.
        if (_manager.Settings.ThemeConfigVersion < 2 &&
            _manager.Settings.ThemeMode != WidgetThemeMode.Dark)
        {
            AppLogger.Info("Theme", $"migrating legacy theme {_manager.Settings.ThemeMode} -> Dark");
            _manager.Settings.ThemeMode = WidgetThemeMode.Dark;
            _manager.Settings.ThemeModeSet = true;
            _manager.Settings.ThemeConfigVersion = 2;
            _manager.SaveSettings();
        }
        _themeService.Apply(_manager.Settings.ThemeMode);

        // One-time migration: default to full-image (Uniform) thumbnails instead of cropped cover.
        var whCfg = _manager.Settings.WallhavenSearch ??= new WallhavenSearchConfig();
        if (whCfg.OriginalRatioVersion < 1)
        {
            whCfg.OriginalRatio = true;
            whCfg.OriginalRatioVersion = 1;
            _manager.SaveSettings();
        }

        _tray = new TrayService();
        _tray.OpenManagerClicked += (_, _) => ShowMainWindow();
        _tray.ToggleWidgetsClicked += (_, _) => _manager.ToggleAllWidgetsVisibility();
        _tray.TogglePauseAllClicked += (_, _) => _manager.TogglePauseAll();
        _tray.ExitClicked += (_, _) => ExitApplication();

        _manager.OpenMainWindowRequested += (_, monitor) => ShowMainWindow(monitor);
        _manager.OpenLibraryFolderRequested += (_, args) =>
        {
            ShowMainWindow(args.Monitor);
            // The window may have just been created/shown; defer locating until layout
            // is done, otherwise ScrollIntoView on the virtualized grid silently fails.
            var win = _mainWindow;
            if (win == null) return;
            // Background priority lets the window paint first; locating (which rebuilds the
            // library list) runs after, so the open action feels instant instead of freezing.
            win.Dispatcher.BeginInvoke(new Action(() => win.NavigateToWallpaperItem(args.Item)),
                System.Windows.Threading.DispatcherPriority.Background);
        };

        await _manager.StartAsync();

        RegisterAllHotkeys();

        // If first run (no folders yet), open MainWindow so user can add folders immediately.
        // --show-main forces the window open (useful for diagnostics/screenshots).
        if (_db.GetFolders().Count == 0 ||
            Environment.GetCommandLineArgs().Contains("--show-main"))
        {
            ShowMainWindow();
        }
    }

    public void RegisterAllHotkeys()
    {
        if (_hotkeys == null || _manager == null) return;
        _hotkeys.ClearAll();

        if (!string.IsNullOrWhiteSpace(_manager.Settings.ToggleAllWidgetsHotkey))
        {
            _hotkeys.TryRegister(_manager.Settings.ToggleAllWidgetsHotkey, _manager.ToggleAllWidgetsVisibility);
        }

        foreach (var rule in _manager.Settings.PresetHotkeys)
        {
            if (string.IsNullOrWhiteSpace(rule.Hotkey) || string.IsNullOrWhiteSpace(rule.PresetId)) continue;
            var captured = rule;
            _hotkeys.TryRegister(captured.Hotkey, () =>
            {
                if (captured.TargetMonitorIds.Count > 0)
                {
                    foreach (string mid in captured.TargetMonitorIds)
                        _manager.ApplyPresetToMonitor(mid, captured.PresetId);
                    return;
                }

                string? targetId = captured.TargetMonitorId;
                if (string.IsNullOrEmpty(targetId))
                {
                    var (cx, cy) = DesktopStateService.GetCursorPhysicalPosition();
                    targetId = MonitorService.FindMonitorAtPoint(cx, cy, MonitorService.GetMonitors())?.DeviceName;
                }
                if (!string.IsNullOrEmpty(targetId))
                {
                    _manager.ApplyPresetToMonitor(targetId, captured.PresetId);
                }
            });
        }
    }

    private void ShowMainWindow(MonitorDisplayInfo? targetMonitor = null)
    {
        if (_manager == null || _db == null || _scanner == null || _thumbnails == null || _settingsStore == null || _hotkeys == null)
            return;

        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(_manager, _db, _scanner, _thumbnails, _settingsStore, _hotkeys);
            SystemThemeWatcher.Watch(_mainWindow);
            _themeService?.Refresh(); // apply opaque themed background to the newly created window
        }

        if (targetMonitor == null)
        {
            var (cx, cy) = DesktopStateService.GetCursorPhysicalPosition();
            targetMonitor = MonitorService.FindMonitorAtPoint(cx, cy, MonitorService.GetMonitors());
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;

        if (targetMonitor != null)
            _mainWindow.CenterOnMonitor(targetMonitor);

        // Show at full opacity immediately. The old fade-in started from Opacity=0,
        // briefly exposing a translucent window (blue system tint showing through).
        _mainWindow.Opacity = 1.0;
        _mainWindow.Activate();
    }

    private void ExitApplication()
    {
        _hotkeys?.Dispose();
        _diagnostics?.Dispose();
        _themeService?.Dispose();
        _tray?.Dispose();
        _manager?.Dispose();
        _scanner?.Dispose();
        _db?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
