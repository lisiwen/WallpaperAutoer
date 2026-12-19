using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WallpaperAutoer.App.Services;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;
using WallpaperAutoer.Core.Transitions;
using WallpaperAutoer.Data;
using WinForms = System.Windows.Forms;

namespace WallpaperAutoer.App.Windows;

public sealed record BreadcrumbSegment(string Label, string FullPath, bool IsFirst = false)
{
    public Visibility SeparatorVisibility => IsFirst ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class FolderSidebarItem
{
    public long? FolderId { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string SubText { get; init; } = string.Empty;
    public Visibility RemoveVisibility => FolderId.HasValue ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class LibraryItemViewModel : INotifyPropertyChanged
{
    private BitmapSource? _thumbnail;
    private bool _isSelected;
    private string _folderSubText = "本地文件夹";

    public WallpaperItem Item { get; }
    public bool IsFolder { get; }
    public string FolderPath { get; }
    public bool ThumbnailRequested { get; set; }

    public Visibility FolderVisibility => IsFolder ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ImageVisibility => IsFolder ? Visibility.Collapsed : Visibility.Visible;
    public string FolderSubText
    {
        get => _folderSubText;
        set { _folderSubText = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FolderSubText))); }
    }

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail))); }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
    }

    public string FavoriteStar => Item.IsFavorite ? "★" : string.Empty;
    public string DirectoryPath => Path.GetDirectoryName(Item.FilePath) ?? string.Empty;
    public string SizeText => Item.FileSize >= 1024 * 1024
        ? $"{Item.FileSize / (1024.0 * 1024.0):F2} MB"
        : $"{Item.FileSize / 1024.0:F0} KB";
    // Screenshot-style card labels
    public string SourceLabel => Item.SourceKind switch
    {
        SourceKind.RemoteSmb => "SMB",
        SourceKind.RemoteWebDav => "WebDAV",
        SourceKind.Wallhaven => "Wallhaven",
        _ => "本地"
    };
    public string DisplayName => string.IsNullOrWhiteSpace(Item.FileName)
        ? Path.GetFileName(Item.FilePath)
        : Item.FileName;

    public LibraryItemViewModel(WallpaperItem item)
    {
        Item = item;
        IsFolder = false;
        FolderPath = string.Empty;
    }

    public LibraryItemViewModel(string folderPath, string folderName)
    {
        IsFolder = true;
        FolderPath = folderPath;
        Item = new WallpaperItem
        {
            FilePath = folderPath,
            FileName = folderName,
            SourceKind = SourceKind.Local
        };
    }

    public void RefreshFavorite() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteStar)));
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class TransitionToggleViewModel : INotifyPropertyChanged
{
    private bool _isEnabled;
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsEnabled
    {
        get => _isEnabled;
        set { _isEnabled = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record WidgetPositionOption(string Key, string Label);

public sealed class MonitorRowViewModel : INotifyPropertyChanged
{
    private readonly MonitorManager _manager;
    private readonly MonitorUnit _unit;
    private readonly MonitorConfig _cfg;
    private readonly ThumbnailService _thumbnails;
    private BitmapSource? _currentThumb;
    private long? _loadedThumbId;

    public static IReadOnlyList<WidgetPositionOption> SharedPositionOptions { get; } =
    [
        new("BottomCenter", "底部居中"),
        new("TopCenter", "顶部居中"),
        new("BottomLeft", "左下角"),
        new("BottomRight", "右下角"),
        new("TopLeft", "左上角"),
        new("TopRight", "右上角"),
        new("Custom", "自定义拖拽位置")
    ];

    public string MonitorId => _unit.Display.DeviceName;
    public string FriendlyName => _unit.Display.FriendlyName;
    public string HardwareBadge => $"{_unit.Display.Width} × {_unit.Display.Height} • {Math.Round(_unit.Display.DpiScale * 100)}% DPI";
    public string WorkAreaInfo => $"设备：{_unit.Display.DeviceName}  |  可用工作区：{_unit.Display.WorkWidth} × {_unit.Display.WorkHeight}  |  坐标：({_unit.Display.Left}, {_unit.Display.Top})";
    public List<ScenePreset> AllPresets => _manager.Settings.Presets;
    public IReadOnlyList<WidgetPositionOption> PositionOptions => SharedPositionOptions;

    public BitmapSource? CurrentWallpaperThumb
    {
        get => _currentThumb;
        private set { _currentThumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentWallpaperThumb))); }
    }

    public string CurrentWallpaperText
    {
        get
        {
            var item = _unit.Session.CurrentItem;
            return item != null ? $"当前壁纸：{item.FileName}" : "当前壁纸：无（请先在「本地图库」添加文件夹）";
        }
    }

    public string ActiveConfigSummary
    {
        get
        {
            var p = _unit.Session.Preset;
            string state = _unit.Session.IsPaused ? "已暂停" : "轮播中";
            return $"生效预设：{p.Name}  •  {state}  •  间隔 {p.DisplayDurationSeconds}s  •  填充 {p.FitMode}  •  图库 {_unit.Session.Playlist.Count} 张";
        }
    }

    public string PlayPauseLabel => _unit.Session.IsPaused ? "▶" : "⏸";

    public ScenePreset? SelectedPreset
    {
        get => _manager.Settings.Presets.FirstOrDefault(p => p.Id == _cfg.PresetId);
        set
        {
            if (value != null)
            {
                _manager.ApplyPresetToMonitor(_unit.Display.DeviceName, value.Id);
                RefreshState();
            }
        }
    }

    public string SelectedPositionKey
    {
        get => _cfg.Widget.PositionPreset;
        set
        {
            if (!string.IsNullOrEmpty(value))
            {
                _unit.Widget.ApplyPositionPreset(value);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedPositionKey)));
            }
        }
    }

    public bool WidgetVisible
    {
        get => _unit.Widget.IsUserVisible;
        set => _unit.Widget.SetUserVisible(value);
    }

    public int ThemeModeIndex
    {
        get => (int)_cfg.Widget.ThemeMode;
        set
        {
            _unit.Widget.ApplyThemeMode((WidgetThemeMode)Math.Clamp(value, 0, 2));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThemeModeIndex)));
        }
    }

    public MonitorRowViewModel(MonitorManager manager, MonitorUnit unit, MonitorConfig cfg, ThumbnailService thumbnails)
    {
        _manager = manager;
        _unit = unit;
        _cfg = cfg;
        _thumbnails = thumbnails;
        _unit.Session.StateChanged += (_, _) => Application.Current.Dispatcher.InvokeAsync(RefreshState);
        RefreshThumb();
    }

    private void RefreshState()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentWallpaperText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveConfigSummary)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayPauseLabel)));
        RefreshThumb();
    }

    private async void RefreshThumb()
    {
        var item = _unit.Session.CurrentItem;
        if (item == null || item.Id == _loadedThumbId) return;
        _loadedThumbId = item.Id;
        var bmp = await _thumbnails.GetThumbnailAsync(item.FilePath);
        if (bmp != null)
            await Application.Current.Dispatcher.InvokeAsync(() => CurrentWallpaperThumb = bmp);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    // Grid card sizing — recomputed on resize so the row always fills the available width.
    public double GridCardWidth { get; private set; } = 280;
    // Cover is 9:16; +44 px for the compact info bar (name + resolution).
    public double GridCardHeight => GridCardWidth * 9.0 / 16.0 + 44;

    // Wallhaven card width/height — recomputed so each row fills the container with no big right gap.
    public double WallhavenCardWidth
    {
        get => _wallhavenCardWidth;
        private set
        {
            _wallhavenCardWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WallhavenCardWidth)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WallhavenCardHeight)));
        }
    }
    private double _wallhavenCardWidth = 244;
    public double WallhavenCardHeight => Math.Max(96, WallhavenCardWidth * 9.0 / 16.0);

    // LAN remote grid cards — same adaptive sizing/style as the local library.
    public double LanCardWidth
    {
        get => _lanCardWidth;
        private set
        {
            _lanCardWidth = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LanCardWidth)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LanCardHeight)));
        }
    }
    private double _lanCardWidth = 280;
    public double LanCardHeight => LanCardWidth * 9.0 / 16.0 + 44;

    // Ctrl+wheel card zoom per gallery (persisted in AppSettings).
    private double _localZoom = 1.0;
    private double _wallhavenZoom = 1.0;
    private double _lanZoom = 1.0;
    private double _gridAvailableWidth;
    private double _wallhavenAvailableWidth;
    private double _lanAvailableWidth;
    private static double ClampGridZoom(double z) => Math.Clamp(Math.Round(z, 3), 0.2, 4.0);

    public int WallhavenColumns
    {
        get => _wallhavenColumns;
        private set { _wallhavenColumns = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WallhavenColumns))); }
    }

    // Fixed set of placeholder cells for the loading skeleton (filled by UniformGrid).
    public System.Collections.IList SkeletonPlaceholders { get; } = new int[30];

    // True when the sidebar is the slim icon rail (labels hidden except the selected one).
    public bool IsRailMode
    {
        get => _isRailMode;
        private set { _isRailMode = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRailMode))); }
    }
    private bool _isRailMode = true;

    // When true, every card shows its resolution/size; otherwise only on hover.
    public bool ShowCardMeta
    {
        get => _showCardMeta;
        set { _showCardMeta = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowCardMeta))); }
    }
    private bool _showCardMeta;

    public Stretch LocalImageStretch => LocalOriginalRatioCheck?.IsChecked == true ? Stretch.Uniform : Stretch.UniformToFill;
    public Stretch WallhavenImageStretch => WallhavenOriginalRatioCheck?.IsChecked == true ? Stretch.Uniform : Stretch.UniformToFill;
    public Stretch LanImageStretch => LanOriginalRatioCheck?.IsChecked == true ? Stretch.Uniform : Stretch.UniformToFill;

    private void OriginalRatioChanged(object sender, RoutedEventArgs e)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LocalImageStretch)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(WallhavenImageStretch)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LanImageStretch)));
    }
    private readonly MonitorManager _manager;
    private readonly AppDatabase _db;
    private readonly FolderScannerService _scanner;
    private readonly ThumbnailService _thumbnails;
    private readonly SettingsStore _settingsStore;
    private readonly GlobalHotkeyService _hotkeys;
    private readonly ObservableCollection<LibraryItemViewModel> _libraryItems = new();
    private readonly ObservableCollection<List<LibraryItemViewModel>> _gridRows = new();
    private readonly ObservableCollection<TransitionToggleViewModel> _transitionToggles = new();

    private Point _boxStart;
    private bool _isBoxSelecting;
    private int _gridColumns = 4;
    private long? _selectedFolderId;
    private string? _localCurrentDir;
    private readonly List<LibraryItemViewModel> _localFolderItems = new();
    private readonly List<LanImageViewModel> _lanFolderItems = new();
    private bool _suppressFolderSelect;
    // Start suppressed: XAML parsing of GlobalThemeCombo (SelectedIndex=0) fires
    // SelectionChanged during InitializeComponent, before LoadSettingsPage runs.
    // Without this, that synthetic event writes Auto back over the migrated Dark.
    private bool _suppressThemeEvent = true;
    private ScenePreset? _editingPreset;
    private CancellationTokenSource? _splitPreviewCts;

    private int _minRatingFilter;
    private OrientationFilter _orientationFilter = OrientationFilter.All;
    private LibraryItemViewModel? _librarySelectionAnchor;
    private LanImageViewModel? _lanSelectionAnchor;
    private readonly Queue<LibraryItemViewModel> _localDeleteQueue = new();
    private readonly HashSet<long> _localQueuedIds = new();
    private int _localDeleteTotal;
    private int _localDeleteDone;
    private int _localDeleteFail;
    private bool _localDeleteRunning;

    private readonly Queue<LanImageViewModel> _remoteDeleteQueue = new();
    private readonly HashSet<string> _remoteQueuedKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _remoteDeleteTotal;
    private int _remoteDeleteDone;
    private int _remoteDeleteFail;
    private bool _remoteDeleteRunning;

    private TaskCompletionSource<bool>? _deleteConfirmTcs;

    public MainWindow(
        MonitorManager manager,
        AppDatabase db,
        FolderScannerService scanner,
        ThumbnailService thumbnails,
        SettingsStore settingsStore,
        GlobalHotkeyService hotkeys)
    {
        _manager = manager;
        _db = db;
        _scanner = scanner;
        _thumbnails = thumbnails;
        _settingsStore = settingsStore;
        _hotkeys = hotkeys;

        InitializeComponent();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        _localZoom = ClampGridZoom(_manager.Settings.LocalGridZoom);
        _wallhavenZoom = ClampGridZoom(_manager.Settings.WallhavenGridZoom);
        _lanZoom = ClampGridZoom(_manager.Settings.LanGridZoom);
        // XAML init is done; release the theme-combo suppression after this dispatcher pass.
        Dispatcher.BeginInvoke(new Action(() => _suppressThemeEvent = false),
            System.Windows.Threading.DispatcherPriority.Background);
        // Build tag derived from the exe's own timestamp — changes on every publish,
        // so the running build can be identified from the bottom-left corner.
        try
        {
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
            var stamp = System.IO.File.GetLastWriteTime(string.IsNullOrEmpty(exe) ? Environment.ProcessPath ?? " " : exe);
            BuildVersionText.Text = $"build {stamp:MMdd-HHmm}";
            BuildVersionText.ToolTip = $"程序文件时间: {stamp:yyyy-MM-dd HH:mm:ss}";
        }
        catch { BuildVersionText.Text = "build ??"; }
        ApplySidebarState();
        RestoreWallhavenFilters();
        AttachWallhavenFilterPersistence();

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            RefreshLibrary();
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2800) };
        _toastTimer.Tick += (_, _) => HideToast();

        // Delay one-click download so a double-click can be detected first (opens viewer).
        _whClickTimer.Tick += (_, _) =>
        {
            _whClickTimer.Stop();
            var vm = _whPendingClickVm;
            _whPendingClickVm = null;
            if (vm != null) _ = DownloadWallhavenAsync(vm, applyToPrimary: false);
        };

        GridRowsListBox.ItemsSource = _gridRows;
        SplitListBox.ItemsSource = _libraryItems;
        var treeCvs = new System.Windows.Data.CollectionViewSource { Source = _libraryItems };
        treeCvs.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(LibraryItemViewModel.DirectoryPath)));
        TreeItemsList.ItemsSource = treeCvs.View;

        AttachHotkeyRecorder(NewHotkeyInputBox, allowModifierCombos: true);
        AttachHotkeyRecorder(GlobalHotkeyBox, allowModifierCombos: true);
        AttachHotkeyRecorder(DetailPrevKeyBox, allowModifierCombos: false);
        AttachHotkeyRecorder(DetailNextKeyBox, allowModifierCombos: false);
        AttachHotkeyRecorder(DetailDeleteKeyBox, allowModifierCombos: false);
        AttachHotkeyRecorder(NewDetailMoveKeyBox, allowModifierCombos: false);

        _manager.MonitorsChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (string.IsNullOrEmpty(_manager.CurrentRemoteLoadStatus))
                SidebarStatusText.Text = $"{_manager.Units.Count} 块屏幕独立运行中";
            LoadMonitorsPage();
        });

        _manager.RemoteLoadStatusChanged += (_, status) => Dispatcher.InvokeAsync(() =>
        {
            SidebarStatusText.Text = string.IsNullOrEmpty(status)
                ? $"{_manager.Units.Count} 块屏幕独立运行中"
                : status;
        });

        Loaded += (_, _) =>
        {
            SidebarStatusText.Text = $"{_manager.Units.Count} 块屏幕独立运行中";
            Dispatcher.InvokeAsync(() =>
            {
                RefreshLeftFolders();
                RefreshLibrary();
                LoadPresetsPage();
                LoadMonitorsPage();
                LoadSettingsPage();
                // Diagnostic: --page=monitors|presets|lan opens that page directly for UI verification.
                foreach (var a in Environment.GetCommandLineArgs())
                {
                    if (a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))
                    {
                        var pg = a.Substring(7).Trim().ToLowerInvariant();
                        if (pg == "monitors") NavMonitorsBtn.IsChecked = true;
                        else if (pg == "presets") NavPresetsBtn.IsChecked = true;
                        else if (pg == "wallhaven") NavRemoteBtn.IsChecked = true;
                        else if (pg == "lan") NavLanBtn.IsChecked = true;
                        else if (pg == "transitions") NavTransitionsBtn.IsChecked = true;
                        else if (pg == "settings") NavSettingsBtn.IsChecked = true;
                    }
                }
            }, DispatcherPriority.Background);
        };
    }

    /// <summary>Return the monitor that currently contains this window (by its center point).</summary>
    private MonitorDisplayInfo? GetCurrentMonitor()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT rc)) return null;
            int cx = (rc.Left + rc.Right) / 2;
            int cy = (rc.Top + rc.Bottom) / 2;
            return MonitorService.FindMonitorAtPoint(cx, cy, MonitorService.GetMonitors());
        }
        catch { return null; }
    }

    public void CenterOnMonitor(MonitorDisplayInfo monitor)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // First move to target monitor without resizing so PerMonitorV2 DPI settles naturally
        SetWindowPos(hwnd, IntPtr.Zero, monitor.WorkLeft + 40, monitor.WorkTop + 40, 0, 0, 0x0001 | 0x0004);
        UpdateLayout();

        if (GetWindowRect(hwnd, out RECT rc))
        {
            int curW = rc.Right - rc.Left;
            int curH = rc.Bottom - rc.Top;
            int x = monitor.WorkLeft + Math.Max(0, (monitor.WorkWidth - curW) / 2);
            int y = monitor.WorkTop + Math.Max(0, (monitor.WorkHeight - curH) / 2);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004);
        }
    }

    public void NavigateToLibraryFolder(long? folderId)
    {
        NavLibraryBtn.IsChecked = true;
        var folder = folderId.HasValue ? _db.GetFolders().FirstOrDefault(f => f.Id == folderId.Value) : null;
        _localCurrentDir = folder?.SourceKind == SourceKind.Local ? folder.Path : null;
        RefreshLeftFolders(folderId);
        RefreshLibrary();
    }

    public async void NavigateToWallpaperItem(WallpaperItem? item)
    {
        if (item == null)
        {
            NavigateToLibraryFolder(null);
            return;
        }

        if (item.SourceKind is SourceKind.RemoteSmb or SourceKind.RemoteWebDav)
        {
            NavLanBtn.IsChecked = true;
            var remoteSrc = _manager.Settings.RemoteSources.FirstOrDefault(s => s.Id == item.ContentHash);

            // Compute exact parent directory of the current remote wallpaper
            string parentDir = GetRemoteParentFolder(item.FilePath, item.SourceKind);

            // Find matching server in RemoteServers to expand the left directory tree down to parentDir
            var matchedServer = _manager.Settings.RemoteServers.FirstOrDefault(srv =>
                IsRemotePathUnderPrefix(parentDir, srv.Address, srv.Kind));

            bool treeLocated = false;
            if (matchedServer != null)
            {
                LanTreeExpander.IsExpanded = true;
                LanServerPickerCombo.SelectedItem = matchedServer;
                treeLocated = await ExpandAndSelectLanTreePathAsync(matchedServer, parentDir);
            }
            else
            {
                var fallbackVm = _lanSources.FirstOrDefault(x => x.Config.Id == item.ContentHash);
                if (fallbackVm != null)
                {
                    LanFoldersExpander.IsExpanded = true;
                    _suppressLanSourceSelection = true;
                    try
                    {
                        LanSourcesList.SelectedItem = fallbackVm;
                        LanIncludeSubfoldersCheck.IsChecked = false;
                    }
                    finally { _suppressLanSourceSelection = false; }
                }
            }

            // Load only the exact parent folder directly (fast, <1s, guaranteed to contain this image)
            var dirPreviewSource = new RemoteSourceConfig
            {
                Id = remoteSrc?.Id ?? matchedServer?.Id ?? item.ContentHash ?? Guid.NewGuid().ToString("N"),
                Name = remoteSrc?.Name ?? matchedServer?.Name ?? "远程目录",
                Kind = item.SourceKind,
                Address = string.IsNullOrEmpty(parentDir) ? (remoteSrc?.Address ?? item.FilePath) : parentDir,
                Username = remoteSrc?.Username ?? matchedServer?.Username,
                Password = remoteSrc?.Password ?? matchedServer?.Password,
                IncludeSubfolders = false
            };

            _suppressLanSourceSelection = true;
            try { LanIncludeSubfoldersCheck.IsChecked = false; }
            finally { _suppressLanSourceSelection = false; }

            await LoadRemoteGridForSourceAsync(dirPreviewSource, null);

            var match = _lanImages.FirstOrDefault(x =>
                string.Equals(NormalizeRemotePath(x.Entry.RemotePathOrUrl, item.SourceKind),
                              NormalizeRemotePath(item.FilePath, item.SourceKind),
                              StringComparison.OrdinalIgnoreCase))
                ?? _lanImages.FirstOrDefault(x =>
                    string.Equals(x.Entry.FileName, item.FileName, StringComparison.OrdinalIgnoreCase));

            if (match != null)
            {
                foreach (var x in _lanImages) x.IsSelected = false;
                match.IsSelected = true;
                var row = _lanGridRows.FirstOrDefault(r => r.Contains(match));
                if (row != null)
                {
                    LanGridRowsListBox.UpdateLayout();
                    LanGridRowsListBox.ScrollIntoView(row);
                }
                ShowToast(treeLocated
                    ? $"已定位并展开目录树：{item.FileName}"
                    : $"已定位到远程壁纸：{item.FileName}");
            }
            else
            {
                ShowToast($"已打开所在目录，但未匹配到文件：{item.FileName}", ToastKind.Warning);
            }
            return;
        }

        NavLibraryBtn.IsChecked = true;
        _localCurrentDir = Path.GetDirectoryName(item.FilePath);
        RefreshLeftFolders(item.FolderId > 0 ? item.FolderId : null);
        RefreshLibrary();

        var localMatch = _libraryItems.FirstOrDefault(x =>
            x.Item.Id == item.Id ||
            string.Equals(x.Item.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));

        if (localMatch == null)
        {
            if (!string.IsNullOrWhiteSpace(LibrarySearchBox.Text) ||
                FavoritesOnlyCheck.IsChecked == true ||
                _minRatingFilter > 0 ||
                _orientationFilter != OrientationFilter.All)
            {
                LibrarySearchBox.Text = string.Empty;
                FavoritesOnlyCheck.IsChecked = false;
                _minRatingFilter = 0;
                _orientationFilter = OrientationFilter.All;
                RefreshLibrary();
                localMatch = _libraryItems.FirstOrDefault(x =>
                    x.Item.Id == item.Id ||
                    string.Equals(x.Item.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (localMatch != null)
        {
            foreach (var x in _libraryItems) x.IsSelected = false;
            localMatch.IsSelected = true;

            if (ViewGridBtn.IsChecked == true)
            {
                var row = _gridRows.FirstOrDefault(r => r.Contains(localMatch));
                if (row != null)
                {
                    GridRowsListBox.ScrollIntoView(row);
                }
            }
            else if (ViewSplitBtn.IsChecked == true)
            {
                SplitListBox.SelectedItem = localMatch;
                SplitListBox.ScrollIntoView(localMatch);
            }
            else if (ViewTreeBtn.IsChecked == true)
            {
                TreeItemsList.SelectedItem = localMatch;
                TreeItemsList.ScrollIntoView(localMatch);
            }
            ShowToast($"已定位到壁纸：{item.FileName}");
        }
    }

    private void FluentWindow_Closing(object sender, CancelEventArgs e)
    {
        e.Cancel = true;
        Hide();
    }

    private bool _sidebarCollapsed = false; // start expanded with labels (screenshot style)
    private readonly DispatcherTimer _searchDebounceTimer;
    private readonly DispatcherTimer _toastTimer;

    private enum ToastKind { Success, Info, Warning, Error }

    private void ShowToast(string message, ToastKind kind = ToastKind.Success)
    {
        if (GlobalToastBanner == null || ToastText == null || ToastDot == null) return;
        ToastText.Text = message;
        var accent = kind switch
        {
            ToastKind.Error => Color.FromRgb(239, 68, 68),
            ToastKind.Warning => Color.FromRgb(245, 158, 11),
            ToastKind.Info => Color.FromRgb(0, 120, 212),
            _ => Color.FromRgb(16, 185, 129)
        };
        ToastDot.Fill = new SolidColorBrush(accent);
        GlobalToastBanner.BorderBrush = new SolidColorBrush(accent);
        GlobalToastBanner.Visibility = Visibility.Visible;

        var fadeIn = new System.Windows.Media.Animation.DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160));
        GlobalToastBanner.BeginAnimation(OpacityProperty, fadeIn);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void AttachHotkeyRecorder(Wpf.Ui.Controls.TextBox box, bool allowModifierCombos)
    {
        box.IsReadOnly = true;
        box.Cursor = Cursors.Hand;
        string idleHint = box.PlaceholderText;

        box.GotKeyboardFocus += (_, _) =>
        {
            box.PlaceholderText = allowModifierCombos ? "请按下组合键 (Esc 清空)..." : "请按下单个按键...";
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            box.PlaceholderText = idleHint;
        };
        box.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                or Key.ImeProcessed or Key.DeadCharProcessed or Key.None)
            {
                return;
            }

            if (key == Key.Escape && allowModifierCombos)
            {
                box.Text = string.Empty;
                ShowToast("已清空快捷键", ToastKind.Info);
                return;
            }

            string keyName = (key >= Key.D0 && key <= Key.D9)
                ? ((char)('0' + (key - Key.D0))).ToString()
                : key.ToString();

            if (allowModifierCombos)
            {
                var parts = new List<string>(4);
                var mods = Keyboard.Modifiers;
                if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
                if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
                if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
                if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
                parts.Add(keyName);
                box.Text = string.Join("+", parts);
            }
            else
            {
                box.Text = key.ToString();
            }

            ShowToast($"已录入快捷键：{box.Text}", ToastKind.Info);
        };
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        if (GlobalToastBanner == null) return;
        var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220));
        fadeOut.Completed += (_, _) =>
        {
            if (GlobalToastBanner.Opacity < 0.05)
                GlobalToastBanner.Visibility = Visibility.Collapsed;
        };
        GlobalToastBanner.BeginAnimation(OpacityProperty, fadeOut);
    }

    private bool _folderPanelCollapsed;
    // LAN left tree starts collapsed to save space; toggle with the ◨ button.
    private bool _lanLeftPanelCollapsed = true;

    private void ToggleSidebarBtn_Click(object sender, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        ApplySidebarState();
    }

    private void ApplySidebarState()
    {
        IsRailMode = _sidebarCollapsed;
        SidebarColDef.Width = new GridLength(_sidebarCollapsed ? 56 : 188);
        SidebarBorder.Padding = _sidebarCollapsed ? new Thickness(6, 8, 6, 8) : new Thickness(10, 8, 10, 8);
        RailLogo.Visibility = _sidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;
        BrandLogo.Visibility = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;

        var labelVis = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
        BrandName.Visibility = labelVis;
        SidebarBrandPanel.Visibility = labelVis;
        NavHeaderSystem.Visibility = labelVis;
        NavHeaderSources.Visibility = labelVis;
        NavHeaderPlayback.Visibility = labelVis;
        NavHeaderMonitors.Visibility = labelVis;
        NavLabelSettings.Visibility = labelVis;
        NavLabelLibrary.Visibility = labelVis;
        NavLabelRemote.Visibility = labelVis;
        NavLabelLan.Visibility = labelVis;
        NavLabelPresets.Visibility = labelVis;
        NavLabelTransitions.Visibility = labelVis;
        NavLabelMonitors.Visibility = labelVis;
    }

    private void LanAccordion_Expanded(object sender, RoutedEventArgs e)
    {
        if (LanTreeExpander == null || LanFoldersExpander == null || LanTreeRow == null || LanFoldersRow == null || LanBottomSpacerRow == null)
            return;

        if (ReferenceEquals(sender, LanTreeExpander))
        {
            LanFoldersExpander.IsExpanded = false;
            LanTreeRow.Height = new GridLength(1, GridUnitType.Star);
            LanFoldersRow.Height = GridLength.Auto;
            LanBottomSpacerRow.Height = new GridLength(0);
        }
        else if (ReferenceEquals(sender, LanFoldersExpander))
        {
            LanTreeExpander.IsExpanded = false;
            LanTreeRow.Height = GridLength.Auto;
            LanFoldersRow.Height = new GridLength(1, GridUnitType.Star);
            LanBottomSpacerRow.Height = new GridLength(0);
        }
    }

    private void LanAccordion_Collapsed(object sender, RoutedEventArgs e)
    {
        if (LanTreeExpander == null || LanFoldersExpander == null || LanTreeRow == null || LanFoldersRow == null || LanBottomSpacerRow == null)
            return;

        if (!LanTreeExpander.IsExpanded && !LanFoldersExpander.IsExpanded)
        {
            LanTreeRow.Height = GridLength.Auto;
            LanFoldersRow.Height = GridLength.Auto;
            LanBottomSpacerRow.Height = new GridLength(1, GridUnitType.Star);
        }
    }

    private void NavBtn_Checked(object sender, RoutedEventArgs e)
    {
        if (LibraryPage == null || RemotePage == null || PresetsPage == null ||
            TransitionsPage == null || MonitorsPage == null || SettingsPage == null)
            return;

        string navTarget =
            NavLibraryBtn.IsChecked == true ? "Library" :
            NavRemoteBtn.IsChecked == true ? "Wallhaven" :
            NavLanBtn.IsChecked == true ? "LAN" :
            NavPresetsBtn.IsChecked == true ? "Presets" :
            NavTransitionsBtn.IsChecked == true ? "Transitions" :
            NavMonitorsBtn.IsChecked == true ? "Monitors" :
            NavSettingsBtn.IsChecked == true ? "Settings" : "?";
        AppLogger.Info("Nav", $">>> begin switch to {navTarget}");

        LibraryPage.Visibility = NavLibraryBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RemotePage.Visibility = NavRemoteBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LanPage.Visibility = NavLanBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PresetsPage.Visibility = NavPresetsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TransitionsPage.Visibility = NavTransitionsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        MonitorsPage.Visibility = NavMonitorsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettingsBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavMonitorsBtn.IsChecked == true) LoadMonitorsPage();
        if (NavPresetsBtn.IsChecked == true) LoadPresetsPage();
        if (NavTransitionsBtn.IsChecked == true) LoadTransitionsPage();
        if (NavSettingsBtn.IsChecked == true) LoadSettingsPage();
        if (NavLanBtn.IsChecked == true) LoadLanPage();
        else if (_lanGridCts != null && !_lanGridCts.IsCancellationRequested)
        {
            _lanGridCts.Cancel();
            LanCancelScanBtn.Visibility = Visibility.Collapsed;
            LanStatusText.Text = $"已切换页面，后台扫描已暂停（已加载 {_lanImages.Count} 张）";
        }
        if (NavRemoteBtn.IsChecked == true && _wallhavenItems.Count == 0)
            _ = LoadWallhavenPageAsync();
        AppLogger.Info("Nav", $"<<< end switch to {navTarget}");
    }

    private void ToggleFolderPanelBtn_Click(object sender, RoutedEventArgs e)
    {
        // Folder list is now a toolbar dropdown instead of a permanently docked column.
        FolderPanelPopup.IsOpen = !FolderPanelPopup.IsOpen;
        if (FolderPanelPopup.IsOpen)
            RefreshLeftFolders();
    }

    private void ToggleLanEditorBtn_Click(object sender, RoutedEventArgs e)
    {
        bool show = LanEditorDrawer.Visibility != Visibility.Visible;
        LanEditorDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleLanEditorBtn.Content = show ? "收起配置 ▴" : "编辑配置 ▾";
    }

    // Left remote-folder sidebar has been removed; source selection now lives in the
    // top-bar LanSourcePickerCombo. Method kept as a no-op for XAML/event compatibility.
    private void ToggleLanLeftPanelBtn_Click(object sender, RoutedEventArgs e) { }

    private void ToggleLanPolicyBtn_Click(object sender, RoutedEventArgs e)
    {
        bool show = LanPolicyDrawer.Visibility != Visibility.Visible;
        LanPolicyDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleLanPolicyBtn.Content = show ? "下载策略 ▴" : "下载策略 ▾";
    }

    private void ToggleWallhavenFilterBtn_Click(object sender, RoutedEventArgs e)
    {
        bool show = WallhavenFilterDrawer.Visibility != Visibility.Visible;
        WallhavenFilterDrawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleWallhavenFilterBtn.Content = show ? "筛选 ▴" : "筛选 ▾";
    }

    private void ViewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (GridViewHost == null || SplitViewHost == null || TreeViewHost == null) return;
        GridViewHost.Visibility = ViewGridBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SplitViewHost.Visibility = ViewSplitBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TreeViewHost.Visibility = ViewTreeBtn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        // Instant view switch without re-querying SQLite!
        if (ViewSplitBtn.IsChecked == true)
        {
            SplitTargetMonitorCombo.ItemsSource = _manager.Units.Values.Select(u => u.Display).ToList();
            SplitTargetMonitorCombo.DisplayMemberPath = "FriendlyName";
            if (SplitTargetMonitorCombo.Items.Count > 0 && SplitTargetMonitorCombo.SelectedIndex < 0)
                SplitTargetMonitorCombo.SelectedIndex = 0;

            if (_libraryItems.Count > 0 && SplitListBox.SelectedIndex < 0)
                SplitListBox.SelectedIndex = 0;
        }
    }

    private void RefreshLeftFolders(long? selectId = null)
    {
        _suppressFolderSelect = true;
        try
        {
            var list = new List<FolderSidebarItem>
            {
                new() { FolderId = null, DisplayName = "全部图片", SubText = "查看所有已入库文件夹" }
            };
            foreach (var f in _db.GetFolders())
            {
                string tag = f.SourceKind switch
                {
                    SourceKind.RemoteSmb => "[SMB] ",
                    SourceKind.RemoteWebDav => "[WebDAV] ",
                    SourceKind.Wallhaven => "[Wallhaven] ",
                    _ => "[本地] "
                };
                list.Add(new FolderSidebarItem
                {
                    FolderId = f.Id,
                    DisplayName = $"{tag}{f.DisplayName}",
                    SubText = f.Path
                });
            }
            LeftFoldersList.ItemsSource = list;
            _selectedFolderId = selectId;
            LeftFoldersList.SelectedItem = list.FirstOrDefault(x => x.FolderId == selectId) ?? list[0];

            var selectedFolder = selectId.HasValue ? _db.GetFolders().FirstOrDefault(x => x.Id == selectId.Value) : null;
            LocalIncludeSubfoldersCheck.IsChecked = selectedFolder?.IncludeSubfolders ?? true;
        }
        finally
        {
            _suppressFolderSelect = false;
        }
    }

    private void LeftFoldersList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFolderSelect) return;
        if (LeftFoldersList.SelectedItem is FolderSidebarItem item)
        {
            _selectedFolderId = item.FolderId;
            var selectedFolder = item.FolderId.HasValue ? _db.GetFolders().FirstOrDefault(x => x.Id == item.FolderId.Value) : null;
            _localCurrentDir = selectedFolder?.SourceKind == SourceKind.Local ? selectedFolder.Path : null;
            _suppressFolderSelect = true;
            try
            {
                LocalIncludeSubfoldersCheck.IsChecked = selectedFolder?.IncludeSubfolders ?? true;
            }
            finally { _suppressFolderSelect = false; }
            RefreshLibrary();
            FolderPanelPopup.IsOpen = false; // dismiss picker after choosing a folder
        }
    }

    private CancellationTokenSource? _localScanCts;

    private async void LocalIncludeSubfoldersCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressFolderSelect || !IsLoaded) return;
        bool include = LocalIncludeSubfoldersCheck.IsChecked == true;
        var folders = _db.GetFolders();
        var targets = _selectedFolderId.HasValue
            ? folders.Where(f => f.Id == _selectedFolderId.Value).ToList()
            : folders;

        _localScanCts?.Cancel();
        _localScanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _localScanCts = cts;

        LibraryStatusText.Text = "正在后台更新文件夹索引...";
        try
        {
            foreach (var f in targets)
            {
                cts.Token.ThrowIfCancellationRequested();
                f.IncludeSubfolders = include;
                _db.SetFolderIncludeSubfolders(f.Id, include);
                await _scanner.ScanFolderAsync(f, cts.Token);
            }

            if (!cts.IsCancellationRequested)
            {
                RefreshLibrary();
                _manager.RefreshAllPlaylists();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void RemoveSingleFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not long folderId) return;
        if (MessageBox.Show("确定从图库移除该文件夹吗？（不会删除硬盘上的图片文件）", "移除文件夹", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _db.RemoveFolder(folderId);
        if (_selectedFolderId == folderId) _localCurrentDir = null;
        RefreshLeftFolders(_selectedFolderId == folderId ? null : _selectedFolderId);
        RefreshLibrary();
        LoadPresetsPage();
        _manager.RefreshAllPlaylists();
    }

    private static readonly HashSet<string> LocalImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".avif"
    };

    private void RefreshLibrary()
    {
        UpdateLocalPathBar();

        var items = _db.QueryWallpapers(
            _selectedFolderId.HasValue ? [_selectedFolderId.Value] : null,
            LibrarySearchBox.Text,
            FavoritesOnlyCheck.IsChecked == true,
            _minRatingFilter,
            _orientationFilter);

        bool includeSub = LocalIncludeSubfoldersCheck?.IsChecked == true;
        if (!string.IsNullOrWhiteSpace(_localCurrentDir) && Directory.Exists(_localCurrentDir))
        {
            string normDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_localCurrentDir));
            string normPrefix = normDir + Path.DirectorySeparatorChar;
            items = items.Where(it =>
            {
                if (string.IsNullOrWhiteSpace(it.FilePath)) return false;
                if (includeSub)
                    return it.FilePath.StartsWith(normPrefix, StringComparison.OrdinalIgnoreCase);
                string? parent = Path.GetDirectoryName(it.FilePath);
                return parent != null && string.Equals(Path.TrimEndingDirectorySeparator(parent), normDir, StringComparison.OrdinalIgnoreCase);
            }).ToList();

            // If IncludeSubfolders is off and DB has no entries for this subfolder yet, list direct image files on disk
            if (items.Count == 0 &&
                string.IsNullOrWhiteSpace(LibrarySearchBox.Text) &&
                FavoritesOnlyCheck.IsChecked != true &&
                _minRatingFilter == 0 &&
                _orientationFilter == OrientationFilter.All)
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(normDir))
                    {
                        if (!LocalImageExtensions.Contains(Path.GetExtension(file))) continue;
                        var fi = new FileInfo(file);
                        items.Add(new WallpaperItem
                        {
                            FolderId = _selectedFolderId ?? 0,
                            FilePath = file,
                            FileName = fi.Name,
                            SourceKind = SourceKind.Local,
                            FileSize = fi.Exists ? fi.Length : 0
                        });
                    }
                }
                catch { }
            }
        }

        _localFolderItems.Clear();
        bool noFilter = string.IsNullOrWhiteSpace(LibrarySearchBox.Text)
            && FavoritesOnlyCheck.IsChecked != true
            && _minRatingFilter == 0
            && _orientationFilter == OrientationFilter.All;

        if (noFilter)
        {
            if (!string.IsNullOrWhiteSpace(_localCurrentDir) && Directory.Exists(_localCurrentDir))
            {
                try
                {
                    foreach (string dir in Directory.EnumerateDirectories(_localCurrentDir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                    {
                        var di = new DirectoryInfo(dir);
                        if ((di.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        _localFolderItems.Add(new LibraryItemViewModel(di.FullName, di.Name));
                    }
                }
                catch { }
            }
            else if (!_selectedFolderId.HasValue)
            {
                foreach (var f in _db.GetFolders().Where(x => x.SourceKind == SourceKind.Local && Directory.Exists(x.Path)))
                {
                    _localFolderItems.Add(new LibraryItemViewModel(f.Path, f.DisplayName));
                }
            }
        }

        _libraryItems.Clear();
        foreach (var it in items)
            _libraryItems.Add(new LibraryItemViewModel(it));

        RebuildGridRows();
        string folderSuffix = _localFolderItems.Count > 0 ? $" · {_localFolderItems.Count} 个文件夹" : string.Empty;
        LibraryStatusText.Text = $"共 {items.Count} 张壁纸{folderSuffix}";
        TitleBarCount.Text = $"共 {items.Count} 张";
        LibrarySubtitle.Text = $"共 {items.Count} 张{folderSuffix} · 双击卡片设为壁纸";
        UpdateSelectionTitle();

        if (ViewSplitBtn.IsChecked == true && _libraryItems.Count > 0)
            SplitListBox.SelectedIndex = 0;
    }

    private void RebuildGridRows()
    {
        _gridRows.Clear();
        int cols = Math.Max(1, _gridColumns);
        var combined = new List<LibraryItemViewModel>(_localFolderItems.Count + _libraryItems.Count);
        combined.AddRange(_localFolderItems);
        combined.AddRange(_libraryItems);
        for (int i = 0; i < combined.Count; i += cols)
        {
            int count = Math.Min(cols, combined.Count - i);
            var row = new List<LibraryItemViewModel>(count);
            for (int j = 0; j < count; j++)
                row.Add(combined[i + j]);
            _gridRows.Add(row);
        }
    }

    private void UpdateLocalPathBar()
    {
        if (LocalPathBar == null) return;
        if (string.IsNullOrWhiteSpace(_localCurrentDir) || !Directory.Exists(_localCurrentDir))
        {
            LocalPathBar.Visibility = Visibility.Collapsed;
            LocalBreadcrumbItems.ItemsSource = null;
            return;
        }

        LocalPathBar.Visibility = Visibility.Visible;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_localCurrentDir));
        var parent = Directory.GetParent(full);
        LocalUpDirBtn.IsEnabled = parent != null;

        var selectedRoot = _selectedFolderId.HasValue
            ? _db.GetFolders().FirstOrDefault(f => f.Id == _selectedFolderId.Value)?.Path
            : null;
        bool isRootFolder = selectedRoot != null &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedRoot)), full, StringComparison.OrdinalIgnoreCase);
        LocalDeleteCurrentDirBtn.IsEnabled = parent != null && !isRootFolder;

        var segments = new List<BreadcrumbSegment>();
        var stack = new Stack<(string Label, string FullPath)>();
        var cur = new DirectoryInfo(full);
        while (cur != null)
        {
            string label = cur.Parent == null ? cur.FullName.TrimEnd('\\') : cur.Name;
            stack.Push((label, cur.FullName));
            cur = cur.Parent;
        }
        bool first = true;
        while (stack.Count > 0)
        {
            var (label, path) = stack.Pop();
            segments.Add(new BreadcrumbSegment(label, path, first));
            first = false;
        }
        LocalBreadcrumbItems.ItemsSource = segments;
    }

    private void NavigateToLocalDirectory(string? dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath)) return;
        _localCurrentDir = Path.GetFullPath(dirPath);
        RefreshLibrary();
    }

    private void LocalUpDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_localCurrentDir)) return;
        var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(_localCurrentDir));
        if (parent == null)
        {
            _localCurrentDir = null;
            RefreshLibrary();
            return;
        }
        NavigateToLocalDirectory(parent.FullName);
    }

    private void LocalBreadcrumbBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path)
            NavigateToLocalDirectory(path);
    }

    private void LocalOpenCurrentDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_localCurrentDir) || !Directory.Exists(_localCurrentDir)) return;
        try { System.Diagnostics.Process.Start("explorer.exe", $"\"{_localCurrentDir}\""); }
        catch { }
    }

    private void LocalDeleteCurrentDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_localCurrentDir) || !Directory.Exists(_localCurrentDir)) return;
        DeleteLocalFolderWithConfirm(_localCurrentDir);
    }

    private void DeleteLocalFolderWithConfirm(string dirPath)
    {
        if (!Directory.Exists(dirPath)) return;
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(dirPath));
        if (MessageBox.Show($"确定将本地文件夹「{name}」及其内容移至回收站吗？", "删除本地文件夹",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(
                dirPath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

            if (!string.IsNullOrWhiteSpace(_localCurrentDir) &&
                string.Equals(Path.TrimEndingDirectorySeparator(_localCurrentDir), Path.TrimEndingDirectorySeparator(dirPath), StringComparison.OrdinalIgnoreCase))
            {
                _localCurrentDir = Directory.GetParent(Path.TrimEndingDirectorySeparator(dirPath))?.FullName;
            }
            _db.RemoveWallpapersUnderDirectory(dirPath);
            _manager.RefreshAllPlaylists();
            ShowToast($"已将文件夹移至回收站：{name}", ToastKind.Success);
            RefreshLibrary();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除文件夹失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void GridRowsListBox_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _gridAvailableWidth = e.NewSize.Width;
        RecalculateLocalGridColumns();
    }

    private void RecalculateLocalGridColumns()
    {
        if (_gridAvailableWidth <= 0) return;
        double available = Math.Max(200, _gridAvailableWidth - 12);
        const double gap = 10;               // Margin 5 + 5
        const double baseMinCard = 230;
        int baseCols = Math.Max(1, (int)Math.Floor((available + gap) / (baseMinCard + gap)));
        int maxCols = Math.Max(1, (int)Math.Floor((available + gap) / (110 + gap)));
        int newCols = Math.Clamp((int)Math.Round(baseCols / _localZoom, MidpointRounding.AwayFromZero), 1, maxCols);
        // Spread the row evenly across the full width so no big empty gutter remains.
        double newWidth = Math.Max(90, (available - gap * (newCols - 1)) / newCols);
        GridCardWidth = newWidth;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GridCardWidth)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GridCardHeight)));
        if (newCols != _gridColumns)
        {
            _gridColumns = newCols;
            RebuildGridRows();
        }
    }

    private void LocalGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        e.Handled = true;
        if (_gridAvailableWidth <= 0) return;
        double available = Math.Max(200, _gridAvailableWidth - 12);
        const double gap = 10, baseMinCard = 230;
        int baseCols = Math.Max(1, (int)Math.Floor((available + gap) / (baseMinCard + gap)));
        int maxCols = Math.Max(1, (int)Math.Floor((available + gap) / (110 + gap)));
        int curCols = Math.Clamp(_gridColumns, 1, maxCols);
        int nextCols = e.Delta > 0 ? Math.Max(1, curCols - 1) : Math.Min(maxCols, curCols + 1);
        if (nextCols == curCols) return;
        double next = ClampGridZoom(baseCols / (double)nextCols);
        _localZoom = next;
        _manager.Settings.LocalGridZoom = next;
        _manager.SaveSettings();
        RecalculateLocalGridColumns();
        ShowToast($"本地图库缩放：{nextCols} 列", ToastKind.Info);
    }

    private void LocalEditPathBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_localCurrentDir)) return;
        LocalBreadcrumbScroll.Visibility = Visibility.Collapsed;
        LocalPathEditBox.Text = _localCurrentDir;
        LocalPathEditBox.Visibility = Visibility.Visible;
        LocalPathEditBox.Focus();
        LocalPathEditBox.SelectAll();
    }

    private void LocalPathEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string target = LocalPathEditBox.Text.Trim();
            LocalPathEditBox.Visibility = Visibility.Collapsed;
            LocalBreadcrumbScroll.Visibility = Visibility.Visible;
            if (Directory.Exists(target))
                NavigateToLocalDirectory(target);
            else
                ShowToast($"路径不存在：{target}", ToastKind.Warning);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            LocalPathEditBox.Visibility = Visibility.Collapsed;
            LocalBreadcrumbScroll.Visibility = Visibility.Visible;
            e.Handled = true;
        }
    }

    private void LocalPathEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        LocalPathEditBox.Visibility = Visibility.Collapsed;
        LocalBreadcrumbScroll.Visibility = Visibility.Visible;
    }

    private async void Card_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LibraryItemViewModel vm || vm.ThumbnailRequested)
            return;

        if (vm.IsFolder)
        {
            vm.ThumbnailRequested = true;
            string dir = vm.FolderPath;
            string summary = await Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(dir)) return "本地文件夹";
                    int imgs = 0;
                    int dirs = 0;
                    foreach (var f in Directory.EnumerateFiles(dir))
                        if (LocalImageExtensions.Contains(Path.GetExtension(f))) imgs++;
                    foreach (var _ in Directory.EnumerateDirectories(dir))
                        dirs++;
                    if (imgs == 0 && dirs == 0) return "空文件夹";
                    if (dirs == 0) return $"{imgs} 张图片";
                    if (imgs == 0) return $"{dirs} 个子文件夹";
                    return $"{imgs} 张图片 · {dirs} 个子文件夹";
                }
                catch { return "本地文件夹"; }
            });
            await Dispatcher.InvokeAsync(() => vm.FolderSubText = summary);
            return;
        }

        vm.ThumbnailRequested = true;
        var bmp = await _thumbnails.GetThumbnailAsync(vm.Item.FilePath);
        if (bmp != null)
            await Dispatcher.InvokeAsync(() => vm.Thumbnail = bmp);
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DeleteConfirmOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                DeleteConfirmCancelBtn_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                DeleteConfirmOkBtn_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.System && e.SystemKey == Key.Up && (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
            if (LibraryPage.Visibility == Visibility.Visible && LocalPathBar.Visibility == Visibility.Visible)
            {
                LocalUpDirBtn_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (LanPage.Visibility == Visibility.Visible && LanPathBar.Visibility == Visibility.Visible)
            {
                LanUpDirBtn_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
        }

        if (e.Key != Key.Delete) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;

        if (LibraryPage.Visibility == Visibility.Visible)
        {
            var selectedFolder = _localFolderItems.FirstOrDefault(x => x.IsSelected);
            if (selectedFolder != null)
            {
                DeleteLocalFolderWithConfirm(selectedFolder.FolderPath);
                e.Handled = true;
                return;
            }
            List<LibraryItemViewModel> selected = GridViewHost.Visibility == Visibility.Visible
                ? _libraryItems.Where(x => x.IsSelected).ToList()
                : SplitViewHost.Visibility == Visibility.Visible
                    ? SplitListBox.SelectedItems.OfType<LibraryItemViewModel>().ToList()
                    : TreeItemsList.SelectedItems.OfType<LibraryItemViewModel>().ToList();
            if (selected.Count > 0)
            {
                _ = DeleteSelectedItemsAsync(selected);
                e.Handled = true;
            }
        }
        else if (LanPage.Visibility == Visibility.Visible)
        {
            var selectedFolder = _lanFolderItems.FirstOrDefault(x => x.IsSelected);
            if (selectedFolder != null)
            {
                _ = DeleteRemoteDirectoryWithConfirmAsync(selectedFolder.Source, selectedFolder.Entry.RemotePathOrUrl);
                e.Handled = true;
                return;
            }
            var selected = _lanImages.Where(x => x.IsSelected).ToList();
            if (selected.Count > 0)
            {
                _ = DeleteRemoteItemsAsync(selected);
                e.Handled = true;
            }
        }
    }

    private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.XButton1) return;
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
        if (LibraryPage.Visibility == Visibility.Visible && LocalPathBar.Visibility == Visibility.Visible)
        {
            LocalUpDirBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (LanPage.Visibility == Visibility.Visible && LanPathBar.Visibility == Visibility.Visible)
        {
            LanUpDirBtn_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LibraryItemViewModel vm) return;

        if (vm.IsFolder)
        {
            if (e.ClickCount == 2)
            {
                NavigateToLocalDirectory(vm.FolderPath);
                e.Handled = true;
                return;
            }
            foreach (var it in _localFolderItems) it.IsSelected = it == vm;
            foreach (var it in _libraryItems) it.IsSelected = false;
            UpdateSelectionTitle();
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            OpenDetailForItem(vm);
            e.Handled = true;
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (shift)
        {
            int targetIdx = _libraryItems.IndexOf(vm);
            var anchor = _librarySelectionAnchor ?? _libraryItems.FirstOrDefault(x => x.IsSelected);
            int anchorIdx = anchor != null ? _libraryItems.IndexOf(anchor) : -1;
            if (anchorIdx < 0) anchorIdx = targetIdx;
            if (!ctrl)
            {
                foreach (var it in _libraryItems) it.IsSelected = false;
            }
            int from = Math.Min(anchorIdx, targetIdx);
            int to = Math.Max(anchorIdx, targetIdx);
            for (int i = from; i <= to && i < _libraryItems.Count; i++)
                _libraryItems[i].IsSelected = true;
            if (_librarySelectionAnchor == null) _librarySelectionAnchor = vm;
        }
        else if (ctrl)
        {
            vm.IsSelected = !vm.IsSelected;
            _librarySelectionAnchor = vm;
        }
        else
        {
            foreach (var it in _localFolderItems) it.IsSelected = false;
            foreach (var it in _libraryItems)
                if (it != vm) it.IsSelected = false;
            vm.IsSelected = true;
            _librarySelectionAnchor = vm;
        }

        UpdateSelectionTitle();
        e.Handled = true;
    }

    private void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is LibraryItemViewModel vm)
            ShowHoverInfo(vm);
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e) => UpdateSelectionTitle();

    // Bottom status bar: keep the current selection visible even after the mouse leaves.
    // Title bar always shows the current image info. Bottom bar shows it only for
    // multi-selection (where batch actions appear), to avoid duplicate clutter.
    private void SetImageInfo(string text) => TitleBarImageInfo.Text = text;

    private void UpdateSelectionTitle()
    {
        var selected = _libraryItems.Where(x => x.IsSelected).ToList();
        if (selected.Count > 1)
            LibHoverInfo.Text = $"已选 {selected.Count} 张：{selected[0].Item.FileName} 等";
        else
            LibHoverInfo.Text = string.Empty;

        if (selected.Count == 1)
            TitleBarImageInfo.Text = $"已选：{selected[0].Item.FileName}";
        else if (selected.Count == 0)
            TitleBarImageInfo.Text = "悬停图片查看详细信息";
    }

    private void LibraryFilterBtn_Click(object sender, RoutedEventArgs e) => LibraryFilterPopup.IsOpen = !LibraryFilterPopup.IsOpen;

    private void ShowHoverInfo(LibraryItemViewModel vm)
    {
        var item = vm.Item;
        string size = item.FileSize >= 1024 * 1024
            ? $"{item.FileSize / (1024.0 * 1024.0):F2} MB"
            : $"{item.FileSize / 1024.0:F0} KB";
        string format = Path.GetExtension(item.FilePath).TrimStart('.').ToUpperInvariant();
        string source = item.SourceKind == SourceKind.Local ? "本地图库"
            : item.SourceKind == SourceKind.RemoteSmb ? "局域网(SMB)"
            : item.SourceKind == SourceKind.RemoteWebDav ? "局域网(WebDAV)" : "在线图库";
        string location = Path.GetDirectoryName(item.FilePath) ?? item.FilePath;
        SetImageInfo($"{item.FileName}    ·    {item.ResolutionText}    ·    {size}    ·    {format}    ·    {location}    ·    {source}");
    }

    private void Card_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LibraryItemViewModel vm) return;
        if (vm.IsFolder)
        {
            foreach (var it in _localFolderItems) it.IsSelected = it == vm;
            foreach (var it in _libraryItems) it.IsSelected = false;
            var folderMenu = new ContextMenu();
            var openMi = new MenuItem { Header = "📂 打开文件夹" };
            openMi.Click += (_, _) => NavigateToLocalDirectory(vm.FolderPath);
            folderMenu.Items.Add(openMi);

            var explorerMi = new MenuItem { Header = "📁 在资源管理器中打开" };
            explorerMi.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", $"\"{vm.FolderPath}\""); } catch { }
            };
            folderMenu.Items.Add(explorerMi);

            folderMenu.Items.Add(new Separator());
            var delMi = new MenuItem { Header = "🗑 删除文件夹（移至回收站）" };
            delMi.Click += (_, _) => DeleteLocalFolderWithConfirm(vm.FolderPath);
            folderMenu.Items.Add(delMi);

            folderMenu.PlacementTarget = fe;
            folderMenu.IsOpen = true;
            e.Handled = true;
            return;
        }
        if (!vm.IsSelected)
        {
            foreach (var it in _libraryItems) it.IsSelected = false;
            vm.IsSelected = true;
        }

        var selected = _libraryItems.Where(x => x.IsSelected).ToList();
        var menu = BuildItemContextMenu(selected);
        menu.PlacementTarget = fe;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private async void AddFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择壁纸文件夹" };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;

        LibraryStatusText.Text = "正在后台扫描文件夹...";
        var folder = _db.AddOrGetFolder(dlg.SelectedPath);
        int count = await _scanner.ScanFolderAsync(folder);
        RefreshLeftFolders(folder.Id);
        RefreshLibrary();
        LoadPresetsPage();
        _manager.RefreshAllPlaylists();
        LibraryStatusText.Text = $"已导入文件夹「{folder.DisplayName}」，共 {count} 张图片";
    }

    private async void RescanBtn_Click(object sender, RoutedEventArgs e)
    {
        var btn = sender as FrameworkElement;
        if (btn != null) btn.IsEnabled = false;
        try
        {
            LibraryStatusText.Text = "正在后台重新扫描...";
            await _scanner.ScanAllFoldersAsync();
            RefreshLibrary();
            _manager.RefreshAllPlaylists();
            ShowToast($"扫描完成，共 {_libraryItems.Count} 张壁纸");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Library", "RescanBtn_Click failed", ex);
            ShowToast($"扫描失败：{ex.Message}", ToastKind.Error);
        }
        finally
        {
            if (btn != null) btn.IsEnabled = true;
        }
    }

    private void LibrarySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }
    private void FilterChanged(object sender, RoutedEventArgs e) => RefreshLibrary();

    private void MinRatingFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MinRatingFilterCombo?.SelectedItem is ComboBoxItem cbi && int.TryParse(cbi.Tag?.ToString(), out int r))
        {
            _minRatingFilter = r;
            if (IsLoaded) RefreshLibrary();
        }
    }

    private void OrientationFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OrientationFilterCombo?.SelectedItem is ComboBoxItem cbi &&
            Enum.TryParse<OrientationFilter>(cbi.Tag?.ToString(), out var of))
        {
            _orientationFilter = of;
            if (IsLoaded) RefreshLibrary();
        }
    }

    private void DuplicateCleanupBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new DuplicateCleanupWindow(_db, _thumbnails) { Owner = this };
        dlg.ShowDialog();
        if (dlg.AnyDeleted)
        {
            RefreshLibrary();
            _manager.RefreshAllPlaylists();
        }
    }

    private void SelectAllImagesBtn_Click(object sender, RoutedEventArgs e)
    {
        bool anyUnselected = _libraryItems.Any(x => !x.IsSelected);
        foreach (var it in _libraryItems) it.IsSelected = anyUnselected;
        UpdateSelectionTitle();
    }

    private void BatchFavBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _libraryItems.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0) return;
        bool next = !selected[0].Item.IsFavorite;
        foreach (var vm in selected)
        {
            vm.Item.IsFavorite = next;
            _db.SetFavorite(vm.Item.Id, next);
            vm.RefreshFavorite();
        }
    }

    private void BatchDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        var selected = _libraryItems.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0) return;
        _ = DeleteSelectedItemsAsync(selected);
    }

    private async void SplitListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SplitListBox.SelectedItem is not LibraryItemViewModel vm) return;

        string sizeText = vm.Item.FileSize >= 1024 * 1024
            ? $"{vm.Item.FileSize / (1024.0 * 1024.0):F2} MB"
            : $"{vm.Item.FileSize / 1024.0:F0} KB";
        string orient = vm.Item.Width > 0 && vm.Item.Height > 0
            ? (vm.Item.Width >= vm.Item.Height ? "横屏" : "竖屏")
            : "未知方向";
        string folder = Path.GetFileName(vm.DirectoryPath);
        SplitMetaText.Text = $"{vm.Item.FileName}\n分辨率：{vm.Item.ResolutionText} ({orient})  •  大小：{sizeText}  •  目录：{folder}";
        _splitPreviewCts?.Cancel();
        _splitPreviewCts?.Dispose();
        var cts = new CancellationTokenSource();
        _splitPreviewCts = cts;

        var bmp = await Task.Run(() =>
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 1200;
                bi.UriSource = new Uri(vm.Item.FilePath, UriKind.Absolute);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }, cts.Token);

        if (!cts.IsCancellationRequested)
            SplitPreviewImage.Source = bmp;
    }

    private void SplitApplyMonitorBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SplitListBox.SelectedItem is not LibraryItemViewModel vm) return;
        if (SplitTargetMonitorCombo.SelectedItem is MonitorDisplayInfo disp)
            _manager.SetWallpaperOnMonitor(disp.DeviceName, vm.Item);
    }

    private void SplitToggleFavBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SplitListBox.SelectedItem is not LibraryItemViewModel vm) return;
        bool next = !vm.Item.IsFavorite;
        vm.Item.IsFavorite = next;
        _db.SetFavorite(vm.Item.Id, next);
        vm.RefreshFavorite();
    }

    private void SplitOpenDetailBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SplitListBox.SelectedItem is LibraryItemViewModel vm)
            OpenDetailForItem(vm);
    }

    private void ItemList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is LibraryItemViewModel vm)
            OpenDetailForItem(vm);
    }

    private void OpenDetailForItem(LibraryItemViewModel vm)
    {
        int idx = _libraryItems.IndexOf(vm);
        if (idx < 0) return;
        var items = _libraryItems.Select(x => x.Item).ToList();
        var detail = new ImageDetailWindow(items, idx, _manager, _db);
        if (IsVisible) detail.Owner = this;
        detail.ItemDeleted += (_, _) =>
        {
            RefreshLibrary();
            _manager.RefreshAllPlaylists();
        };
        detail.LibraryChanged += async (_, _) =>
        {
            await _scanner.ScanAllFoldersAsync();
            RefreshLibrary();
            _manager.RefreshAllPlaylists();
        };
        var targetMon = GetCurrentMonitor();
        if (targetMon != null)
            detail.ShowOnMonitor(targetMon);
        else
            detail.Show();
    }

    private void ItemList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        try
        {
            if (sender is not ListBox lb || lb.ContextMenu == null) return;
            var selected = lb.SelectedItems.Cast<LibraryItemViewModel>().ToList();
            if (selected.Count == 0)
            {
                e.Handled = true;
                return;
            }

            lb.ContextMenu.Items.Clear();
            foreach (object item in BuildItemContextMenu(selected).Items.Cast<object>().ToList())
            {
                lb.ContextMenu.Items.Add(item);
            }
            if (Application.Current?.Resources["FluentContextMenuStyle"] is Style cmStyle)
                lb.ContextMenu.Style = cmStyle;
        }
        catch (System.Exception ex)
        {
            // Don't let a context-menu build failure tear down the UI; log full stack.
            WallpaperAutoer.Core.Services.AppLogger.Error("ContextMenu", "Build gallery context menu failed", ex);
        }
    }

    private ContextMenu BuildItemContextMenu(List<LibraryItemViewModel> selected)
    {
        var menu = new ContextMenu();
        if (selected.Count == 1)
        {
            var single = selected[0];
            foreach (var unit in _manager.Units.Values)
            {
                var mi = new MenuItem { Header = $"设为 {unit.Display.FriendlyName} 壁纸" };
                mi.Click += (_, _) => _manager.SetWallpaperOnMonitor(unit.Display.DeviceName, single.Item);
                menu.Items.Add(mi);
            }
            menu.Items.Add(new Separator());
        }

        var favItem = new MenuItem { Header = selected[0].Item.IsFavorite ? "取消收藏" : "加入收藏" };
        favItem.Click += (_, _) =>
        {
            bool next = !selected[0].Item.IsFavorite;
            foreach (var vm in selected)
            {
                vm.Item.IsFavorite = next;
                _db.SetFavorite(vm.Item.Id, next);
                vm.RefreshFavorite();
            }
        };
        menu.Items.Add(favItem);

        var rateMenu = new MenuItem { Header = "设置评分" };
        for (int star = 0; star <= 5; star++)
        {
            int sVal = star;
            var rSub = new MenuItem { Header = star == 0 ? "清除评分" : new string('★', star) };
            rSub.Click += (_, _) =>
            {
                foreach (var vm in selected)
                {
                    vm.Item.Rating = sVal;
                    _db.UpdateTagsAndRating(vm.Item.Id, vm.Item.Tags, sVal);
                }
                LibraryStatusText.Text = $"已为 {selected.Count} 张图片设置评分：{sVal} 星";
            };
            rateMenu.Items.Add(rSub);
        }
        menu.Items.Add(rateMenu);

        var tagItem = new MenuItem { Header = $"编辑标签 ({selected.Count})..." };
        tagItem.Click += (_, _) => EditTagsForSelected(selected);
        menu.Items.Add(tagItem);

        if (selected.Count == 1)
        {
            var openLoc = new MenuItem { Header = "在资源管理器中显示" };
            openLoc.Click += (_, _) => Process.Start("explorer.exe", $"/select,\"{selected[0].Item.FilePath}\"");
            menu.Items.Add(openLoc);
        }

        // Move / Copy to folder submenus
        var moveMenu = new MenuItem { Header = $"移动到文件夹 ({selected.Count})" };
        var copyMenu = new MenuItem { Header = $"复制到文件夹 ({selected.Count})" };
        foreach (var f in _db.GetFolders())
        {
            var mSub = new MenuItem { Header = f.DisplayName };
            mSub.Click += async (_, _) => await TransferSelectedItemsAsync(selected, f.Path, move: true);
            moveMenu.Items.Add(mSub);

            var cSub = new MenuItem { Header = f.DisplayName };
            cSub.Click += async (_, _) => await TransferSelectedItemsAsync(selected, f.Path, move: false);
            copyMenu.Items.Add(cSub);
        }
        var mPick = new MenuItem { Header = "选择其他文件夹..." };
        mPick.Click += async (_, _) => await PickAndTransferAsync(selected, move: true);
        moveMenu.Items.Add(new Separator());
        moveMenu.Items.Add(mPick);

        var cPick = new MenuItem { Header = "选择其他文件夹..." };
        cPick.Click += async (_, _) => await PickAndTransferAsync(selected, move: false);
        copyMenu.Items.Add(new Separator());
        copyMenu.Items.Add(cPick);

        menu.Items.Add(moveMenu);
        menu.Items.Add(copyMenu);

        var delItem = new MenuItem { Header = $"删除选中 ({selected.Count})" };
        delItem.Click += (_, _) => _ = DeleteSelectedItemsAsync(selected);
        menu.Items.Add(delItem);
        ApplyFluentMenuStyle(menu);
        return menu;
    }

    private static void ApplyFluentMenuStyle(ContextMenu menu)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        if (res["FluentContextMenuStyle"] is Style cmStyle) menu.Style = cmStyle;
        var miStyle = res["FluentMenuItemStyle"] as Style;
        var sepStyle = res["FluentMenuSeparatorStyle"] as Style;
        ApplyMenuItemsStyle(menu.Items, miStyle, sepStyle);
    }

    private static void ApplyMenuItemsStyle(ItemCollection items, Style? miStyle, Style? sepStyle)
    {
        foreach (object raw in items)
        {
            if (raw is MenuItem mi)
            {
                if (miStyle != null) mi.Style = miStyle;
                ApplyMenuItemsStyle(mi.Items, miStyle, sepStyle);
            }
            else if (raw is Separator sep && sepStyle != null)
            {
                sep.Style = sepStyle;
            }
        }
    }

    private void EditTagsForSelected(List<LibraryItemViewModel> selected)
    {
        string initial = selected.Count == 1 ? selected[0].Item.Tags : string.Empty;
        string? input = Microsoft.VisualBasic.Interaction.InputBox(
            "请输入标签（多个标签用英文逗号分隔）：",
            $"编辑标签 ({selected.Count} 项)",
            initial);
        if (input == null) return;
        foreach (var vm in selected)
        {
            vm.Item.Tags = input.Trim();
            _db.UpdateTagsAndRating(vm.Item.Id, vm.Item.Tags, vm.Item.Rating);
        }
        LibraryStatusText.Text = $"已更新 {selected.Count} 张图片的标签";
    }

    private async Task PickAndTransferAsync(List<LibraryItemViewModel> selected, bool move)
    {
        using var dlg = new WinForms.FolderBrowserDialog { Description = move ? "选择移动目标文件夹" : "选择复制目标文件夹" };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
        await TransferSelectedItemsAsync(selected, dlg.SelectedPath, move);
    }

    private async Task TransferSelectedItemsAsync(List<LibraryItemViewModel> selected, string targetDir, bool move)
    {
        if (!Directory.Exists(targetDir)) return;
        int ok = 0;
        foreach (var vm in selected)
        {
            try
            {
                string dest = Path.Combine(targetDir, vm.Item.FileName);
                if (string.Equals(vm.Item.FilePath, dest, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(dest))
                {
                    string nameOnly = Path.GetFileNameWithoutExtension(vm.Item.FileName);
                    string ext = Path.GetExtension(vm.Item.FileName);
                    dest = Path.Combine(targetDir, $"{nameOnly}_{DateTime.Now:HHmmssfff}{ext}");
                }
                if (move) File.Move(vm.Item.FilePath, dest);
                else File.Copy(vm.Item.FilePath, dest);
                ok++;
            }
            catch { }
        }

        await _scanner.ScanAllFoldersAsync();
        RefreshLibrary();
        _manager.RefreshAllPlaylists();
        LibraryStatusText.Text = $"{(move ? "移动" : "复制")}完成：{ok} 个文件";
    }

    private async Task<bool> ShowDeleteConfirmAsync(string title, string detail)
    {
        if (!_manager.Settings.ConfirmBeforeDelete)
            return true;

        if (_deleteConfirmTcs != null)
            return false;

        _deleteConfirmTcs = new TaskCompletionSource<bool>();
        DeleteConfirmTitle.Text = title;
        DeleteConfirmDetail.Text = detail;
        DeleteDontAskAgainCheck.IsChecked = false;
        DeleteConfirmOverlay.Visibility = Visibility.Visible;
        DeleteConfirmOkBtn.Focus();
        return await _deleteConfirmTcs.Task;
    }

    private void DeleteConfirmOkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (DeleteDontAskAgainCheck.IsChecked == true)
        {
            _manager.Settings.ConfirmBeforeDelete = false;
            ConfirmDeleteCheck.IsChecked = false;
            _manager.SaveSettings();
        }
        DeleteConfirmOverlay.Visibility = Visibility.Collapsed;
        var tcs = _deleteConfirmTcs;
        _deleteConfirmTcs = null;
        tcs?.TrySetResult(true);
    }

    private void DeleteConfirmCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DeleteConfirmOverlay.Visibility = Visibility.Collapsed;
        var tcs = _deleteConfirmTcs;
        _deleteConfirmTcs = null;
        tcs?.TrySetResult(false);
    }

    private async Task DeleteSelectedItemsAsync(List<LibraryItemViewModel> selected)
    {
        if (selected.Count == 0) return;
        string detail = selected.Count == 1
            ? $"即将永久删除以下本地文件：\n{selected[0].Item.FilePath}"
            : $"即将永久删除选中的 {selected.Count} 个本地文件，例如：\n{selected[0].Item.FilePath}";
        if (!await ShowDeleteConfirmAsync("确认删除本地壁纸", detail))
            return;

        int added = 0;
        foreach (var vm in selected)
        {
            if (_localQueuedIds.Add(vm.Item.Id))
            {
                _localDeleteQueue.Enqueue(vm);
                added++;
            }
        }
        if (added == 0) return;

        _localDeleteTotal += added;
        LibraryDeleteProgressBar.Maximum = Math.Max(1, _localDeleteTotal);
        LibraryDeleteProgressBar.Visibility = Visibility.Visible;
        if (_localDeleteRunning)
        {
            LibraryStatusText.Text = $"已追加 {added} 个，正在删除 ({_localDeleteDone + _localDeleteFail}/{_localDeleteTotal})...";
            return;
        }

        _localDeleteRunning = true;
        try
        {
            while (_localDeleteQueue.Count > 0)
            {
                var vm = _localDeleteQueue.Dequeue();
                int currentIdx = _localDeleteDone + _localDeleteFail + 1;
                LibraryStatusText.Text = $"正在删除 ({currentIdx}/{_localDeleteTotal})：{vm.Item.FilePath}";
                bool ok = await Task.Run(() =>
                {
                    try
                    {
                        if (File.Exists(vm.Item.FilePath)) File.Delete(vm.Item.FilePath);
                        return true;
                    }
                    catch { return false; }
                });

                if (ok)
                {
                    _db.DeleteWallpaperRecord(vm.Item.Id);
                    _libraryItems.Remove(vm);
                    if (_librarySelectionAnchor == vm) _librarySelectionAnchor = null;
                    _localDeleteDone++;
                }
                else
                {
                    _localDeleteFail++;
                }
                _localQueuedIds.Remove(vm.Item.Id);
                LibraryDeleteProgressBar.Maximum = Math.Max(1, _localDeleteTotal);
                LibraryDeleteProgressBar.Value = _localDeleteDone + _localDeleteFail;
            }

            RefreshLibrary();
            _manager.RefreshAllPlaylists();
            string msg = _localDeleteFail == 0
                ? $"已删除 {_localDeleteDone} 个本地壁纸"
                : $"已删除 {_localDeleteDone} 个本地壁纸，{_localDeleteFail} 个失败";
            LibraryStatusText.Text = msg;
            ShowToast(msg);
        }
        finally
        {
            LibraryDeleteProgressBar.Visibility = Visibility.Collapsed;
            LibraryDeleteProgressBar.Value = 0;
            _localDeleteTotal = 0;
            _localDeleteDone = 0;
            _localDeleteFail = 0;
            _localDeleteRunning = false;
        }
    }

    private bool _didBoxDrag;

    private void GridViewHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsOverScrollBar(e.OriginalSource as DependencyObject)) return;

        _boxStart = e.GetPosition(GridViewHost);
        _isBoxSelecting = true;
        _didBoxDrag = false;
    }

    private void GridViewHost_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isBoxSelecting || e.LeftButton != MouseButtonState.Pressed) return;
        Point cur = e.GetPosition(GridViewHost);
        double dx = Math.Abs(cur.X - _boxStart.X);
        double dy = Math.Abs(cur.Y - _boxStart.Y);

        if (!_didBoxDrag && dx < 6 && dy < 6) return;

        if (!_didBoxDrag)
        {
            _didBoxDrag = true;
            SelectionRect.Visibility = Visibility.Visible;
            GridViewHost.CaptureMouse();
        }

        double x = Math.Min(_boxStart.X, cur.X);
        double y = Math.Min(_boxStart.Y, cur.Y);
        double w = dx;
        double h = dy;

        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = w;
        SelectionRect.Height = h;

        var selBox = new Rect(x, y, w, h);
        for (int r = 0; r < _gridRows.Count; r++)
        {
            if (GridRowsListBox.ItemContainerGenerator.ContainerFromIndex(r) is not ListBoxItem rowContainer)
                continue;
            // SelectionCanvas is a sibling of the list, not its ancestor; use the shared
            // parent GridViewHost as the coordinate reference to avoid "not an ancestor" errors.
            Point rowPos = rowContainer.TransformToAncestor(GridViewHost).Transform(new Point(0, 0));
            var rowRect = new Rect(rowPos, new Size(rowContainer.ActualWidth, rowContainer.ActualHeight));
            if (!selBox.IntersectsWith(rowRect))
            {
                foreach (var vm in _gridRows[r]) vm.IsSelected = false;
                continue;
            }

            var rowItems = _gridRows[r];
            for (int c = 0; c < rowItems.Count; c++)
            {
                if (rowItems[c].IsFolder)
                {
                    rowItems[c].IsSelected = false;
                    continue;
                }
                // Match the adaptive card template: dynamic width + 10 margin stride
                double stride = GridCardWidth + 10;
                double cardX = rowPos.X + c * stride + 5;
                var cardRect = new Rect(cardX, rowPos.Y + 5, GridCardWidth, GridCardHeight);
                rowItems[c].IsSelected = selBox.IntersectsWith(cardRect);
            }
        }
    }

    private void GridViewHost_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isBoxSelecting) return;
        _isBoxSelecting = false;
        SelectionRect.Visibility = Visibility.Collapsed;
        if (_didBoxDrag)
        {
            GridViewHost.ReleaseMouseCapture();
            UpdateSelectionTitle();
            e.Handled = true;
        }
    }

    private static bool IsOverScrollBar(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is System.Windows.Controls.Primitives.ScrollBar) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private void LoadPresetsPage()
    {
        PresetPickerCombo.ItemsSource = null;
        PresetPickerCombo.ItemsSource = _manager.Settings.Presets;
        if (PresetPickerCombo.Items.Count > 0 && PresetPickerCombo.SelectedIndex < 0)
            PresetPickerCombo.SelectedIndex = 0;
    }

    private void PresetPickerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetPickerCombo.SelectedItem is not ScenePreset p) return;
        _editingPreset = p;

        var usedOn = _manager.Units.Values
            .Where(u => u.Session.Preset.Id == p.Id)
            .Select(u => u.Display.FriendlyName)
            .ToList();
        PresetActiveUsageText.Text = usedOn.Count > 0
            ? $"当前生效屏幕：{string.Join("、", usedOn)}"
            : "当前生效屏幕：未绑定到任何屏幕（可在「多屏与浮窗」中绑定）";

        PresetNameBox.Text = p.Name;
        PresetDurationBox.Value = p.DisplayDurationSeconds;
        PresetTransitionMsBox.Value = p.TransitionDurationMs;
        PresetTransitionsEnabledCheck.IsChecked = p.TransitionsEnabled;
        PresetBlurBgCheck.IsChecked = p.BlurBackgroundOnContain;
        PresetScheduleCheck.IsChecked = p.ScheduleEnabled;
        PresetScheduleStartBox.Text = p.ScheduleStartTime;
        PresetScheduleEndBox.Text = p.ScheduleEndTime;

        foreach (ComboBoxItem item in PresetSortCombo.Items)
            if (item.Tag?.ToString() == p.SortMode.ToString()) PresetSortCombo.SelectedItem = item;
        foreach (ComboBoxItem item in PresetFitCombo.Items)
            if (item.Tag?.ToString() == p.FitMode.ToString()) PresetFitCombo.SelectedItem = item;
        foreach (ComboBoxItem item in PresetOrientationCombo.Items)
            if (item.Tag?.ToString() == p.OrientationFilter.ToString()) PresetOrientationCombo.SelectedItem = item;

        var folders = _db.GetFolders();
        PresetFoldersCheckList.Items.Clear();
        foreach (var f in folders)
        {
            var (badge, color) = f.SourceKind switch
            {
                SourceKind.RemoteSmb => ("SMB", Color.FromRgb(16, 185, 129)),
                SourceKind.RemoteWebDav => ("WebDAV", Color.FromRgb(139, 92, 246)),
                SourceKind.Wallhaven => ("Wallhaven", Color.FromRgb(245, 158, 11)),
                _ => ("本地", Color.FromRgb(0, 120, 212))
            };
            bool includeSub = p.FolderIncludeSubfolders.TryGetValue(f.Id, out bool fInc)
                ? fInc
                : f.IncludeSubfolders;
            PresetFoldersCheckList.Items.Add(BuildPresetFolderCheckBox(
                badge, color, f.DisplayName, f.Path, f.Id, p.FolderIds.Contains(f.Id), includeSub));
        }

        foreach (var remote in _manager.Settings.RemoteSources)
        {
            string badge = remote.Kind == SourceKind.RemoteWebDav ? "WebDAV" : "SMB";
            var color = remote.Kind == SourceKind.RemoteWebDav
                ? Color.FromRgb(139, 92, 246)
                : Color.FromRgb(16, 185, 129);
            string title = string.IsNullOrWhiteSpace(remote.Name) ? remote.Address : remote.Name;
            bool includeSub = p.RemoteIncludeSubfolders.TryGetValue(remote.Id, out bool rInc)
                ? rInc
                : remote.IncludeSubfolders;
            PresetFoldersCheckList.Items.Add(BuildPresetFolderCheckBox(
                badge, color, title, remote.Address, remote.Id, p.RemoteSourceIds.Contains(remote.Id), includeSub));
        }
        UpdatePresetFolderCount();
    }

    private sealed record PresetFolderRowTag(object TargetId, CheckBox MainCheck, CheckBox SubfolderCheck);

    private Grid BuildPresetFolderCheckBox(
        string badge,
        Color badgeColor,
        string title,
        string path,
        object tag,
        bool isChecked,
        bool includeSubfolders)
    {
        var row = new Grid { Margin = new Thickness(2, 1, 2, 1) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(36, badgeColor.R, badgeColor.G, badgeColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(110, badgeColor.R, badgeColor.G, badgeColor.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = badge,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(badgeColor)
            }
        };
        Grid.SetColumn(pill, 0);
        Grid.SetRowSpan(pill, 2);

        // Name and path stacked on two lines instead of sharing one row.
        var nameText = new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        Grid.SetColumn(nameText, 1);
        Grid.SetRow(nameText, 0);

        var pathText = new TextBlock
        {
            Text = path,
            FontSize = 11,
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 10, 0)
        };
        Grid.SetColumn(pathText, 1);
        Grid.SetRow(pathText, 1);

        row.Children.Add(pill);
        row.Children.Add(nameText);
        row.Children.Add(pathText);

        var cb = new CheckBox
        {
            Content = row,
            IsChecked = isChecked,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = $"{title}\n{path}",
            Margin = new Thickness(0, 1, 0, 1)
        };
        cb.Checked += (_, _) => UpdatePresetFolderCount();
        cb.Unchecked += (_, _) => UpdatePresetFolderCount();

        var subCb = new CheckBox
        {
            Content = "穿透子目录",
            IsChecked = includeSubfolders,
            FontSize = 11.5,
            Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 1, 4, 1),
            ToolTip = "开启后轮播时自动穿透读取该文件夹下的所有子目录图片"
        };

        var container = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(cb, 0);
        Grid.SetColumn(subCb, 1);
        container.Children.Add(cb);
        container.Children.Add(subCb);
        container.Tag = new PresetFolderRowTag(tag, cb, subCb);
        return container;
    }

    private void UpdatePresetFolderCount()
    {
        if (PresetFolderCountText == null) return;
        int total = PresetFoldersCheckList.Items.Count;
        int checkedCount = PresetFoldersCheckList.Items
            .OfType<Grid>()
            .Count(g => g.Tag is PresetFolderRowTag t && t.MainCheck.IsChecked == true);
        PresetFolderCountText.Text = total > 0 ? $"（已选 {checkedCount} / {total}）" : string.Empty;
    }

    private void PresetSelectAllFoldersBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in PresetFoldersCheckList.Items.OfType<Grid>())
            if (g.Tag is PresetFolderRowTag t) t.MainCheck.IsChecked = true;
        UpdatePresetFolderCount();
    }

    private void PresetClearFoldersBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in PresetFoldersCheckList.Items.OfType<Grid>())
            if (g.Tag is PresetFolderRowTag t) t.MainCheck.IsChecked = false;
        UpdatePresetFolderCount();
    }

    private void NewPresetBtn_Click(object sender, RoutedEventArgs e)
    {
        var np = new ScenePreset { Name = $"新预设 {_manager.Settings.Presets.Count + 1}" };
        _manager.Settings.Presets.Add(np);
        _manager.SaveSettings();
        LoadPresetsPage();
        PresetPickerCombo.SelectedItem = np;
    }

    private void DeletePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_editingPreset == null || _manager.Settings.Presets.Count <= 1) return;
        _manager.Settings.Presets.Remove(_editingPreset);
        _manager.SaveSettings();
        LoadPresetsPage();
        ShowToast($"已保存并应用预设「{_editingPreset.Name}」");
    }

    private void SavePresetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_editingPreset == null) return;
        _editingPreset.Name = string.IsNullOrWhiteSpace(PresetNameBox.Text) ? "未命名预设" : PresetNameBox.Text.Trim();
        _editingPreset.DisplayDurationSeconds = (int)(PresetDurationBox.Value ?? 30);
        double? msVal = PresetTransitionMsBox.Value;
        if (double.TryParse(PresetTransitionMsBox.Text?.Trim(), out var typedMs))
            msVal = typedMs;
        _editingPreset.TransitionDurationMs = Math.Clamp((int)(msVal ?? 1500), 0, 15000);
        _editingPreset.TransitionsEnabled = PresetTransitionsEnabledCheck.IsChecked == true;
        _editingPreset.BlurBackgroundOnContain = PresetBlurBgCheck.IsChecked == true;
        _editingPreset.ScheduleEnabled = PresetScheduleCheck.IsChecked == true;
        _editingPreset.ScheduleStartTime = string.IsNullOrWhiteSpace(PresetScheduleStartBox.Text) ? "08:00" : PresetScheduleStartBox.Text.Trim();
        _editingPreset.ScheduleEndTime = string.IsNullOrWhiteSpace(PresetScheduleEndBox.Text) ? "18:00" : PresetScheduleEndBox.Text.Trim();

        if (PresetSortCombo.SelectedItem is ComboBoxItem si && Enum.TryParse<ImageSortMode>(si.Tag?.ToString(), out var sm))
            _editingPreset.SortMode = sm;
        if (PresetFitCombo.SelectedItem is ComboBoxItem fi && Enum.TryParse<FitMode>(fi.Tag?.ToString(), out var fm))
            _editingPreset.FitMode = fm;
        if (PresetOrientationCombo.SelectedItem is ComboBoxItem oi && Enum.TryParse<OrientationFilter>(oi.Tag?.ToString(), out var of))
            _editingPreset.OrientationFilter = of;

        var rowTags = PresetFoldersCheckList.Items
            .OfType<Grid>()
            .Select(g => g.Tag as PresetFolderRowTag)
            .Where(t => t != null)
            .Cast<PresetFolderRowTag>()
            .ToList();

        _editingPreset.FolderIds = rowTags
            .Where(t => t.MainCheck.IsChecked == true && t.TargetId is long)
            .Select(t => (long)t.TargetId)
            .ToList();

        _editingPreset.RemoteSourceIds = rowTags
            .Where(t => t.MainCheck.IsChecked == true && t.TargetId is string)
            .Select(t => (string)t.TargetId)
            .ToList();

        _editingPreset.FolderIncludeSubfolders = rowTags
            .Where(t => t.TargetId is long)
            .ToDictionary(t => (long)t.TargetId, t => t.SubfolderCheck.IsChecked == true);

        _editingPreset.RemoteIncludeSubfolders = rowTags
            .Where(t => t.TargetId is string)
            .ToDictionary(t => (string)t.TargetId, t => t.SubfolderCheck.IsChecked == true);

        _manager.SaveSettings();
        foreach (var unit in _manager.Units.Values)
        {
            if (unit.Session.Preset.Id == _editingPreset.Id)
                _manager.ApplyPresetToMonitor(unit.Display.DeviceName, _editingPreset.Id);
        }
        LoadPresetsPage();
        ShowToast($"已保存并应用预设「{_editingPreset.Name}」");
    }

    private sealed record HotkeyMonitorOption(string? MonitorId, string Label);

    private sealed class PresetHotkeyRuleViewModel
    {
        public PresetHotkeyRule Rule { get; }
        public string SummaryText { get; }
        public PresetHotkeyRuleViewModel(PresetHotkeyRule rule, string monitorName, string presetName)
        {
            Rule = rule;
            SummaryText = $"{rule.Hotkey}  →  {monitorName} 切换到「{presetName}」";
        }
    }

    private void LoadMonitorsPage()
    {
        var rows = new List<MonitorRowViewModel>();
        foreach (var unit in _manager.Units.Values)
        {
            if (_manager.Settings.Monitors.TryGetValue(unit.Display.DeviceName, out var cfg))
                rows.Add(new MonitorRowViewModel(_manager, unit, cfg, _thumbnails));
        }
        MonitorsItemsControl.ItemsSource = rows;
        MonitorBannerItemsControl.ItemsSource = rows;
        LoadPresetHotkeyRules();

        var dynMonitors = _manager.Units.Values
            .Select(u => new HotkeyMonitorOption(u.Display.DeviceName, $"{u.Display.FriendlyName} ({u.Display.Width}x{u.Display.Height})"))
            .ToList();
        DynamicMonitorCombo.ItemsSource = dynMonitors;
        if (DynamicMonitorCombo.SelectedIndex < 0 && dynMonitors.Count > 0)
            DynamicMonitorCombo.SelectedIndex = 0;
    }

    private void PauseAllBtn_Click(object sender, RoutedEventArgs e)
    {
        _manager.TogglePauseAll();
    }

    private void BrowseDynamicWallpaperBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择动态壁纸文件（视频 / GIF / HTML）",
            Filter = "动态壁纸|*.mp4;*.mov;*.wmv;*.avi;*.mkv;*.webm;*.gif;*.html;*.htm|所有文件|*.*"
        };
        if (dlg.ShowDialog() == true)
            DynamicSourceBox.Text = dlg.FileName;
    }

    private void ApplyDynamicWallpaperBtn_Click(object sender, RoutedEventArgs e)
    {
        if (DynamicMonitorCombo.SelectedItem is not HotkeyMonitorOption mon || string.IsNullOrEmpty(mon.MonitorId))
            return;
        string src = DynamicSourceBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(src)) return;
        _manager.SetDynamicWallpaperOnMonitor(mon.MonitorId, src);
    }

    private void StopDynamicWallpaperBtn_Click(object sender, RoutedEventArgs e)
    {
        if (DynamicMonitorCombo.SelectedItem is not HotkeyMonitorOption mon || string.IsNullOrEmpty(mon.MonitorId))
            return;
        _manager.ClearDynamicWallpaperOnMonitor(mon.MonitorId);
    }

    private sealed class HotkeyMonitorCheckItem
    {
        public string MonitorId { get; }
        public string Label { get; }
        public bool IsChecked { get; set; }
        public HotkeyMonitorCheckItem(string monitorId, string label) { MonitorId = monitorId; Label = label; }
    }

    private void LoadPresetHotkeyRules()
    {
        var monChecks = _manager.Units.Values
            .Select(u => new HotkeyMonitorCheckItem(u.Display.DeviceName, u.Display.FriendlyName))
            .ToList();
        NewHotkeyMonitorsCheckList.ItemsSource = monChecks;

        NewHotkeyPresetCombo.ItemsSource = _manager.Settings.Presets;
        if (NewHotkeyPresetCombo.SelectedIndex < 0 && _manager.Settings.Presets.Count > 0)
            NewHotkeyPresetCombo.SelectedIndex = 0;

        var ruleVms = new List<PresetHotkeyRuleViewModel>();
        foreach (var r in _manager.Settings.PresetHotkeys)
        {
            string mName;
            if (r.TargetMonitorIds.Count > 0)
            {
                var names = r.TargetMonitorIds
                    .Select(id => _manager.Units.TryGetValue(id, out var u) ? u.Display.FriendlyName : id);
                mName = string.Join(" + ", names);
            }
            else if (!string.IsNullOrEmpty(r.TargetMonitorId))
            {
                mName = _manager.Units.TryGetValue(r.TargetMonitorId, out var u) ? u.Display.FriendlyName : r.TargetMonitorId;
            }
            else
            {
                mName = "鼠标所在屏";
            }
            string pName = _manager.Settings.Presets.FirstOrDefault(p => p.Id == r.PresetId)?.Name ?? r.PresetId;
            ruleVms.Add(new PresetHotkeyRuleViewModel(r, mName, pName));
        }
        PresetHotkeysItemsControl.ItemsSource = ruleVms;
    }

    private void AddPresetHotkeyRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        string hk = NewHotkeyInputBox.Text.Trim();
        if (string.IsNullOrEmpty(hk) || NewHotkeyPresetCombo.SelectedItem is not ScenePreset preset) return;

        var selectedIds = (NewHotkeyMonitorsCheckList.ItemsSource as IEnumerable<HotkeyMonitorCheckItem>)?
            .Where(x => x.IsChecked)
            .Select(x => x.MonitorId)
            .ToList() ?? new List<string>();

        _manager.Settings.PresetHotkeys.Add(new PresetHotkeyRule
        {
            Hotkey = hk,
            TargetMonitorId = selectedIds.Count == 1 ? selectedIds[0] : null,
            TargetMonitorIds = selectedIds,
            PresetId = preset.Id
        });
        NewHotkeyInputBox.Text = string.Empty;
        _manager.SaveSettings();
        (Application.Current as App)?.RegisterAllHotkeys();
        LoadPresetHotkeyRules();
        ShowToast($"已绑定快捷键 {hk} → {preset.Name}");
    }

    private void RemovePresetHotkeyRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is PresetHotkeyRuleViewModel vm)
        {
            _manager.Settings.PresetHotkeys.Remove(vm.Rule);
            _manager.SaveSettings();
            (Application.Current as App)?.RegisterAllHotkeys();
            LoadPresetHotkeyRules();
        }
    }

    private void MonitorPrevBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string id && _manager.Units.TryGetValue(id, out var u))
            u.Session.NavigatePrevious();
    }

    private void MonitorPauseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string id && _manager.Units.TryGetValue(id, out var u))
            u.Session.TogglePause();
    }

    private void MonitorNextBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string id && _manager.Units.TryGetValue(id, out var u))
            u.Session.NavigateNext();
    }

    private void MonitorOpenFileBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string id && _manager.Units.TryGetValue(id, out var u))
        {
            var item = u.Session.CurrentItem;
            if (item != null && File.Exists(item.FilePath))
                Process.Start("explorer.exe", $"/select,\"{item.FilePath}\"");
        }
    }

    private void LoadTransitionsPage()
    {
        TransPresetPickerCombo.ItemsSource = _manager.Settings.Presets;
        if (TransPresetPickerCombo.SelectedIndex < 0 && _manager.Settings.Presets.Count > 0)
            TransPresetPickerCombo.SelectedIndex = 0;
        TransitionsCheckItems.ItemsSource = _transitionToggles;
        BindTransitionPreset();
    }

    private void TransPresetPickerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => BindTransitionPreset();

    private void BindTransitionPreset()
    {
        if (TransPresetPickerCombo.SelectedItem is not ScenePreset p) return;
        // Back-compat: presets saved before tr40-tr55 won't list the new effects.
        // Add only the NEW ids so they appear enabled for first use; never re-enable
        // an old effect the user deliberately turned off.
        foreach (var t in TransitionCatalog.AvailableTransitions)
        {
            int num = int.TryParse(t.Id.AsSpan(2), out var n) ? n : -1;
            if (num >= 40 && !p.EnabledTransitionIds.Contains(t.Id))
                p.EnabledTransitionIds.Add(t.Id);
        }
        _transitionToggles.Clear();
        foreach (var t in TransitionCatalog.AvailableTransitions)
        {
            _transitionToggles.Add(new TransitionToggleViewModel
            {
                Id = t.Id,
                DisplayName = t.DisplayName,
                IsEnabled = p.EnabledTransitionIds.Contains(t.Id)
            });
        }
        EaseInOutCheck.IsChecked = p.EnabledEasings.Contains(EasingCurve.EaseInOut);
        EaseInCheck.IsChecked = p.EnabledEasings.Contains(EasingCurve.EaseIn);
        EaseOutCheck.IsChecked = p.EnabledEasings.Contains(EasingCurve.EaseOut);
        EaseLinearCheck.IsChecked = p.EnabledEasings.Contains(EasingCurve.Linear);
        EaseBounceCheck.IsChecked = p.EnabledEasings.Contains(EasingCurve.Bounce);
    }

    private void SelectAllTransitionsBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _transitionToggles) t.IsEnabled = true;
    }

    private void ClearAllTransitionsBtn_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _transitionToggles) t.IsEnabled = false;
    }

    private void SaveTransitionsBtn_Click(object sender, RoutedEventArgs e) => SaveTransitionsCore(skipApply: false);

    private void SaveTransitionsCore(bool skipApply)
    {
        if (TransPresetPickerCombo.SelectedItem is not ScenePreset p) return;
        p.EnabledTransitionIds = _transitionToggles.Where(t => t.IsEnabled).Select(t => t.Id).ToList();
        if (p.EnabledTransitionIds.Count == 0) p.EnabledTransitionIds.Add("tr16");

        p.EnabledEasings = new List<EasingCurve>();
        if (EaseInOutCheck.IsChecked == true) p.EnabledEasings.Add(EasingCurve.EaseInOut);
        if (EaseInCheck.IsChecked == true) p.EnabledEasings.Add(EasingCurve.EaseIn);
        if (EaseOutCheck.IsChecked == true) p.EnabledEasings.Add(EasingCurve.EaseOut);
        if (EaseLinearCheck.IsChecked == true) p.EnabledEasings.Add(EasingCurve.Linear);
        if (EaseBounceCheck.IsChecked == true) p.EnabledEasings.Add(EasingCurve.Bounce);
        if (p.EnabledEasings.Count == 0) p.EnabledEasings.Add(EasingCurve.EaseInOut);

        _manager.SaveSettings();
        if (!skipApply)
        {
            foreach (var u in _manager.Units.Values)
                if (u.Session.Preset.Id == p.Id)
                    _manager.ApplyPresetToMonitor(u.Display.DeviceName, p.Id);
            ShowToast($"已保存预设「{p.Name}」的 {p.EnabledTransitionIds.Count} 种动效配置");

            // Play one transition on the primary monitor so the saved effect is visible
            // immediately (otherwise ApplyPreset only re-shows the same image).
            var primary = _manager.Units.Values.FirstOrDefault(u => u.Display.IsPrimary)
                          ?? _manager.Units.Values.FirstOrDefault();
            primary?.Session.PlayTransitionDemo();
        }
    }

    private void TestTransitionNowBtn_Click(object sender, RoutedEventArgs e)
    {
        // Save the toggles WITHOUT re-applying the preset (that would fire an extra
        // immediate-show and swallow the demo transition), then force a demo step.
        SaveTransitionsCore(skipApply: true);
        var primary = _manager.Units.Values.FirstOrDefault(u => u.Display.IsPrimary) ?? _manager.Units.Values.FirstOrDefault();
        if (primary == null) return;
        primary.Session.PlayTransitionDemo();
        ShowToast("已在主屏播放所选动效");
    }

    private void PreviewWidgetBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string monitorId &&
            _manager.Units.TryGetValue(monitorId, out var unit))
        {
            unit.Widget.PreviewBriefly(TimeSpan.FromSeconds(3));
        }
    }

    private void GlobalThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThemeEvent || GlobalThemeCombo.SelectedIndex < 0) return;
        var mode = (WidgetThemeMode)Math.Clamp(GlobalThemeCombo.SelectedIndex, 0, 2);
        // Ignore load-time / programmatic changes that merely mirror the current setting.
        // Only act when the user actually picked a different mode. This prevents the
        // "open Settings -> theme jumps back to Auto" bug.
        if (mode == _manager.Settings.ThemeMode) return;
        _manager.Settings.ThemeMode = mode;
        _manager.Settings.ThemeModeSet = true;
        _manager.Settings.ThemeConfigVersion = 1;
        _manager.SaveSettings();
        (Application.Current as App)?.Theme?.Apply(mode); // instant switch, no need to press Save
    }

    private void LoadSettingsPage()
    {
        var s = _manager.Settings;
        _localZoom = ClampGridZoom(s.LocalGridZoom);
        _wallhavenZoom = ClampGridZoom(s.WallhavenGridZoom);
        _lanZoom = ClampGridZoom(s.LanGridZoom);
        RecalculateLocalGridColumns();
        RecalculateWallhavenGrid();
        RecalculateLanGridColumns();
        _suppressThemeEvent = true;
        GlobalThemeCombo.SelectedIndex = (int)s.ThemeMode;
        // SelectionChanged from the assignment can arrive queued; keep suppressing
        // until after this dispatcher pass so loading never writes theme back.
        Dispatcher.BeginInvoke(new Action(() => _suppressThemeEvent = false),
            System.Windows.Threading.DispatcherPriority.Background);
        StartupCheck.IsChecked = s.LaunchAtStartup;
        FullscreenHideCheck.IsChecked = s.AutoHideWidgetOnFullscreen;
        FullscreenPauseCheck.IsChecked = s.PausePlaybackOnFullscreen;
        ConfirmDeleteCheck.IsChecked = s.ConfirmBeforeDelete;
        PerformanceModeCombo.SelectedIndex = (int)s.PerformanceMode;
        WidgetStyleCombo.SelectedIndex = string.Equals(s.WidgetStyle, "SystemFluent", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        GlobalHotkeyBox.Text = s.ToggleAllWidgetsHotkey ?? string.Empty;
        WallhavenApiKeyBox.Text = s.WallhavenApiKey ?? string.Empty;
        WallhavenDownloadDirBox.Text = s.WallhavenDownloadFolder ?? GetDefaultWallhavenDownloadDir();
        ProxyUrlBox.Text = s.ProxyUrl ?? string.Empty;
        DetailPrevKeyBox.Text = s.DetailShortcuts.PrevKey;
        DetailNextKeyBox.Text = s.DetailShortcuts.NextKey;
        DetailDeleteKeyBox.Text = s.DetailShortcuts.DeleteKey;

        var folders = _db.GetFolders();
        NewDetailMoveFolderCombo.ItemsSource = folders;
        if (folders.Count > 0 && NewDetailMoveFolderCombo.SelectedIndex < 0)
            NewDetailMoveFolderCombo.SelectedIndex = 0;

        RefreshDetailMoveRulesList();
        RefreshClearWinWallpaperMonitors();
        UpdateCacheSizeText();
    }

    private void UpdateCacheSizeText()
    {
        if (CacheSizeText == null) return;
        long bytes = _thumbnails.GetDiskCacheBytes();
        CacheSizeText.Text = $"当前本地/远程缩略图磁盘缓存：{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private void ClearThumbCacheBtn_Click(object sender, RoutedEventArgs e)
    {
        int removed = _thumbnails.ClearAllCache();
        UpdateCacheSizeText();
        ShowToast($"已清理 {removed} 个缩略图缓存文件", ToastKind.Success);
    }

    private sealed record ClearWallpaperMonitorOption(MonitorDisplayInfo? Monitor, string Label);

    private void RefreshClearWinWallpaperMonitors()
    {
        if (ClearWinWallpaperMonitorCombo == null) return;
        var opts = new List<ClearWallpaperMonitorOption>
        {
            new(null, "全部显示器")
        };
        foreach (var unit in _manager.Units.Values)
        {
            opts.Add(new(unit.Display, $"{unit.Display.FriendlyName} ({unit.Display.Width}×{unit.Display.Height})"));
        }
        ClearWinWallpaperMonitorCombo.ItemsSource = opts;
        ClearWinWallpaperMonitorCombo.SelectedIndex = 0;
    }

    private void ClearWinWallpaperBtn_Click(object sender, RoutedEventArgs e)
    {
        var opt = ClearWinWallpaperMonitorCombo.SelectedItem as ClearWallpaperMonitorOption;
        var (ok, msg) = WindowsWallpaperHelper.ClearSystemWallpaper(opt?.Monitor);
        ShowToast(msg, ok ? ToastKind.Success : ToastKind.Error);
    }

    private void RefreshDetailMoveRulesList()
    {
        DetailMoveRulesList.ItemsSource = null;
        DetailMoveRulesList.ItemsSource = _manager.Settings.DetailShortcuts.MoveRules;
    }

    private void AddDetailMoveRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        string key = NewDetailMoveKeyBox.Text.Trim();
        if (string.IsNullOrEmpty(key) || NewDetailMoveFolderCombo.SelectedItem is not WallpaperFolder folder)
            return;

        _manager.Settings.DetailShortcuts.MoveRules.Add(new DetailMoveShortcutRule
        {
            Key = key,
            TargetFolder = folder.Path
        });
        NewDetailMoveKeyBox.Text = string.Empty;
        _manager.SaveSettings();
        RefreshDetailMoveRulesList();
    }

    private void RemoveDetailMoveRuleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DetailMoveShortcutRule rule)
        {
            _manager.Settings.DetailShortcuts.MoveRules.Remove(rule);
            _manager.SaveSettings();
            RefreshDetailMoveRulesList();
        }
    }

    private void BrowseWallhavenDirBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择 Wallhaven 壁纸下载根目录" };
        if (dlg.ShowDialog() == WinForms.DialogResult.OK)
        {
            WallhavenDownloadDirBox.Text = dlg.SelectedPath;
            _manager.Settings.WallhavenDownloadFolder = dlg.SelectedPath;
            _manager.SaveSettings();
            ShowToast($"Wallhaven 下载目录已设置为：{dlg.SelectedPath}");
        }
    }

    private void WidgetStyleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || WidgetStyleCombo.SelectedIndex < 0) return;
        _manager.Settings.WidgetStyle = WidgetStyleCombo.SelectedIndex == 1 ? "SystemFluent" : "DarkGlass";
        _manager.SaveSettings();
        _manager.ApplyWidgetStyleToAll();
    }

    private void SaveGeneralSettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        var s = _manager.Settings;
        s.LaunchAtStartup = StartupCheck.IsChecked == true;
        s.AutoHideWidgetOnFullscreen = FullscreenHideCheck.IsChecked == true;
        s.PausePlaybackOnFullscreen = FullscreenPauseCheck.IsChecked == true;
        s.ConfirmBeforeDelete = ConfirmDeleteCheck.IsChecked == true;
        // Theme: apply the chosen mode only when the user explicitly clicks Save.
        s.ThemeMode = (WidgetThemeMode)Math.Clamp(GlobalThemeCombo.SelectedIndex, 0, 2);
        s.ThemeModeSet = true;
        s.ThemeConfigVersion = 1;
        (Application.Current as App)?.Theme?.Apply(s.ThemeMode);
        s.PerformanceMode = (PerformanceMode)Math.Clamp(PerformanceModeCombo.SelectedIndex, 0, 2);
        s.WidgetStyle = WidgetStyleCombo.SelectedIndex == 1 ? "SystemFluent" : "DarkGlass";
        s.ToggleAllWidgetsHotkey = GlobalHotkeyBox.Text.Trim();
        s.WallhavenApiKey = string.IsNullOrWhiteSpace(WallhavenApiKeyBox.Text) ? null : WallhavenApiKeyBox.Text.Trim();
        s.WallhavenDownloadFolder = string.IsNullOrWhiteSpace(WallhavenDownloadDirBox.Text) ? null : WallhavenDownloadDirBox.Text.Trim();
        s.ProxyUrl = string.IsNullOrWhiteSpace(ProxyUrlBox.Text) ? null : ProxyUrlBox.Text.Trim();
        s.DetailShortcuts.PrevKey = string.IsNullOrWhiteSpace(DetailPrevKeyBox.Text) ? "Left" : DetailPrevKeyBox.Text.Trim();
        s.DetailShortcuts.NextKey = string.IsNullOrWhiteSpace(DetailNextKeyBox.Text) ? "Right" : DetailNextKeyBox.Text.Trim();
        s.DetailShortcuts.DeleteKey = string.IsNullOrWhiteSpace(DetailDeleteKeyBox.Text) ? "Delete" : DetailDeleteKeyBox.Text.Trim();

        ApplyStartupRegistry(s.LaunchAtStartup);
        _manager.SaveSettings();

        (Application.Current as App)?.RegisterAllHotkeys();
        ShowToast("全部通用设置已保存并生效");
    }

    private void OpenLogsDirBtn_Click(object sender, RoutedEventArgs e)
    {
        Process.Start("explorer.exe", AppLogger.LogDirectory);
    }

    private void ExportBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "JSON 备份 (*.json)|*.json", FileName = "WallpaperAutoer-Backup.json" };
        if (dlg.ShowDialog() == true)
        {
            _settingsStore.ExportBackup(dlg.FileName, _manager.Settings);
            ShowToast("配置备份已导出");
        }
    }

    private void ImportBackupBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "JSON 备份 (*.json)|*.json" };
        if (dlg.ShowDialog() == true)
        {
            var imported = _settingsStore.ImportBackup(dlg.FileName);
            if (imported != null)
            {
                _manager.ReloadSettings(imported);
                LoadPresetsPage();
                LoadMonitorsPage();
                LoadSettingsPage();
                ShowToast("配置备份已导入并应用");
            }
            else
            {
                ShowToast("导入失败：备份文件格式无效", ToastKind.Error);
            }
        }
    }

    // Wallhaven Online Browser (P2)
    private readonly WallhavenService _wallhaven = new();
    private readonly ObservableCollection<WallhavenResultViewModel> _wallhavenItems = new();
    private readonly ObservableCollection<List<WallhavenResultViewModel>> _wallhavenRows = new();
    private WallhavenResultViewModel? _whPendingClickVm;
    private readonly DispatcherTimer _whClickTimer = new() { Interval = TimeSpan.FromMilliseconds(230) };
    private int _wallhavenColumns = 4;
    private int _wallhavenPage = 1;
    private CancellationTokenSource? _wallhavenCts;
    private bool _isRestoringWallhavenFilters;
    private readonly HashSet<string> _whDownloadedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _whViewedIds = new(StringComparer.OrdinalIgnoreCase);

    private void RestoreWallhavenFilters()
    {
        _isRestoringWallhavenFilters = true;
        try
        {
            var cfg = _manager.Settings.WallhavenSearch ??= new WallhavenSearchConfig();
            WallhavenQueryBox.Text = cfg.Query ?? string.Empty;
            SelectComboByTag(WallhavenSortCombo, cfg.Sorting);
            SelectComboByTag(WallhavenTopRangeCombo, cfg.TopRange);
            SelectComboByTag(WallhavenResCombo, cfg.Atleast);
            SelectComboByTag(WallhavenRatioCombo, cfg.Ratios);
            WhCatGeneral.IsChecked = cfg.CatGeneral;
            WhCatAnime.IsChecked = cfg.CatAnime;
            WhCatPeople.IsChecked = cfg.CatPeople;
            WhPurSfw.IsChecked = cfg.PurSfw;
            WhPurSketchy.IsChecked = cfg.PurSketchy;
            WhPurNsfw.IsChecked = cfg.PurNsfw;
            WallhavenOriginalRatioCheck.IsChecked = cfg.OriginalRatio;
            WallhavenOneClickCheck.IsChecked = cfg.OneClickDownload;
            WhBlurDownloadedCheck.IsChecked = cfg.BlurDownloaded;
            WhBlurViewedCheck.IsChecked = cfg.BlurViewed;

            _whDownloadedIds.Clear();
            if (cfg.DownloadedIds != null)
                foreach (var id in cfg.DownloadedIds)
                    if (!string.IsNullOrWhiteSpace(id)) _whDownloadedIds.Add(id);

            _whViewedIds.Clear();
            if (cfg.ViewedIds != null)
                foreach (var id in cfg.ViewedIds)
                    if (!string.IsNullOrWhiteSpace(id)) _whViewedIds.Add(id);
        }
        finally
        {
            _isRestoringWallhavenFilters = false;
        }
    }

    private void WallhavenBlurOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isRestoringWallhavenFilters) return;
        bool blurDl = WhBlurDownloadedCheck.IsChecked == true;
        bool blurView = WhBlurViewedCheck.IsChecked == true;
        foreach (var item in _wallhavenItems)
            item.SetBlurOptions(blurDl, blurView);
        SaveWallhavenFilters();
    }

    private void ClearWallhavenViewedBtn_Click(object sender, RoutedEventArgs e)
    {
        _whViewedIds.Clear();
        foreach (var item in _wallhavenItems)
            item.IsViewed = false;
        SaveWallhavenFilters();
        ShowToast("已清空 Wallhaven 浏览记录", ToastKind.Info);
    }

    private static void SelectComboByTag(ComboBox combo, string? tag)
    {
        string target = tag ?? string.Empty;
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString() ?? string.Empty, target, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private void AttachWallhavenFilterPersistence()
    {
        WallhavenQueryBox.TextChanged += (_, _) => SaveWallhavenFilters();
        WallhavenSortCombo.SelectionChanged += (_, _) => SaveWallhavenFilters();
        WallhavenTopRangeCombo.SelectionChanged += (_, _) => SaveWallhavenFilters();
        WallhavenResCombo.SelectionChanged += (_, _) => SaveWallhavenFilters();
        WallhavenRatioCombo.SelectionChanged += (_, _) => SaveWallhavenFilters();

        foreach (var cb in new System.Windows.Controls.Primitives.ToggleButton[]
        {
            WhCatGeneral, WhCatAnime, WhCatPeople,
            WhPurSfw, WhPurSketchy, WhPurNsfw,
            WallhavenOriginalRatioCheck, WallhavenOneClickCheck
        })
        {
            cb.Checked += (_, _) => SaveWallhavenFilters();
            cb.Unchecked += (_, _) => SaveWallhavenFilters();
        }
    }

    private void SaveWallhavenFilters()
    {
        if (_isRestoringWallhavenFilters) return;
        var cfg = _manager.Settings.WallhavenSearch ??= new WallhavenSearchConfig();
        cfg.Query = WallhavenQueryBox.Text ?? string.Empty;
        cfg.Sorting = (WallhavenSortCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "toplist";
        cfg.TopRange = (WallhavenTopRangeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "1w";
        cfg.Atleast = (WallhavenResCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        cfg.Ratios = (WallhavenRatioCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        cfg.CatGeneral = WhCatGeneral.IsChecked == true;
        cfg.CatAnime = WhCatAnime.IsChecked == true;
        cfg.CatPeople = WhCatPeople.IsChecked == true;
        cfg.PurSfw = WhPurSfw.IsChecked == true;
        cfg.PurSketchy = WhPurSketchy.IsChecked == true;
        cfg.PurNsfw = WhPurNsfw.IsChecked == true;
        cfg.OriginalRatio = WallhavenOriginalRatioCheck.IsChecked == true;
        cfg.OneClickDownload = WallhavenOneClickCheck.IsChecked == true;
        cfg.BlurDownloaded = WhBlurDownloadedCheck.IsChecked == true;
        cfg.BlurViewed = WhBlurViewedCheck.IsChecked == true;
        cfg.DownloadedIds = _whDownloadedIds.Count > 5000
            ? _whDownloadedIds.Skip(_whDownloadedIds.Count - 5000).ToList()
            : _whDownloadedIds.ToList();
        cfg.ViewedIds = _whViewedIds.Count > 5000
            ? _whViewedIds.Skip(_whViewedIds.Count - 5000).ToList()
            : _whViewedIds.ToList();
        _manager.SaveSettings();
    }

    private async void WallhavenQueryBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _wallhavenPage = 1;
            await LoadWallhavenPageAsync();
        }
    }

    private async void WallhavenSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        _wallhavenPage = 1;
        await LoadWallhavenPageAsync();
    }

    private async void WallhavenNextPageBtn_Click(object sender, RoutedEventArgs e)
    {
        _wallhavenPage++;
        await LoadWallhavenPageAsync();
    }

    private async void WallhavenRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        int cleared = _wallhaven.ClearCache();
        ShowToast($"已清除 Wallhaven 缓存（{cleared} 个缩略图），正在刷新...", ToastKind.Info);
        await LoadWallhavenPageAsync(forceRefresh: true);
    }

    private async void WallhavenRetryBtn_Click(object sender, RoutedEventArgs e)
        => await LoadWallhavenPageAsync(forceRefresh: true);

    private static string GetDefaultWallhavenDownloadDir() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        "WallpaperAutoer",
        "Wallhaven");

    private string GetWallhavenDownloadDir() =>
        string.IsNullOrWhiteSpace(_manager.Settings.WallhavenDownloadFolder)
            ? GetDefaultWallhavenDownloadDir()
            : _manager.Settings.WallhavenDownloadFolder!;

    private async Task LoadWallhavenPageAsync(bool forceRefresh = false)
    {
        _wallhavenCts?.Cancel();
        _wallhavenCts?.Dispose();
        var cts = new CancellationTokenSource();
        _wallhavenCts = cts;

        WallhavenSearchBtn.IsEnabled = false;
        WallhavenNextBtn.IsEnabled = false;
        WallhavenRefreshBtn.IsEnabled = false;
        WallhavenErrorOverlay.Visibility = Visibility.Collapsed;
        if (_wallhavenItems.Count == 0 || forceRefresh)
            WallhavenSkeletonOverlay.Visibility = Visibility.Visible;

        try
        {
            SaveWallhavenFilters();
            _wallhaven.ConfigureProxy(_manager.Settings.ProxyUrl);
            WallhavenResultsList.ItemsSource = _wallhavenRows;
            WallhavenStatusText.Text = $"正在搜索 Wallhaven 第 {_wallhavenPage} 页...";
            string query = WallhavenQueryBox.Text;
            string sort = (WallhavenSortCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "toplist";
            string topRange = (WallhavenTopRangeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "1w";
            string atleast = (WallhavenResCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
            string ratios = (WallhavenRatioCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
            string cats = $"{(WhCatGeneral.IsChecked == true ? '1' : '0')}{(WhCatAnime.IsChecked == true ? '1' : '0')}{(WhCatPeople.IsChecked == true ? '1' : '0')}";
            if (cats == "000") cats = "111";
            string purity = $"{(WhPurSfw.IsChecked == true ? '1' : '0')}{(WhPurSketchy.IsChecked == true ? '1' : '0')}{(WhPurNsfw.IsChecked == true ? '1' : '0')}";
            if (purity == "000") purity = "100";

            var results = await _wallhaven.SearchAsync(
                query,
                sort,
                cats,
                _wallhavenPage,
                _manager.Settings.WallhavenApiKey,
                atleast,
                ratios,
                topRange,
                purity,
                forceRefresh,
                cts.Token);

            if (cts.IsCancellationRequested) return;

            string dlDir = GetWallhavenDownloadDir();
            bool blurDl = WhBlurDownloadedCheck.IsChecked == true;
            bool blurView = WhBlurViewedCheck.IsChecked == true;
            _wallhavenItems.Clear();
            foreach (var r in results)
            {
                bool exists = _whDownloadedIds.Contains(r.Id) || WallhavenService.IsAlreadyDownloaded(r.Id, dlDir);
                if (exists) _whDownloadedIds.Add(r.Id);
                bool wasViewed = _whViewedIds.Contains(r.Id);
                var vm = new WallhavenResultViewModel(r, exists)
                {
                    IsViewed = wasViewed
                };
                vm.SetBlurOptions(blurDl, blurView);
                _wallhavenItems.Add(vm);
            }

            // Record current page IDs as viewed so next time they appear they carry viewed state
            foreach (var r in results)
                _whViewedIds.Add(r.Id);
            SaveWallhavenFilters();

            RebuildWallhavenRows();
            FindVisualChild<ScrollViewer>(WallhavenResultsList)?.ScrollToTop();

            if (results.Count == 0)
            {
                WallhavenErrorTitle.Text = "未找到匹配壁纸";
                WallhavenErrorDetail.Text = "请尝试调整关键词或放宽分辨率/比例筛选条件";
                WallhavenErrorOverlay.Visibility = Visibility.Visible;
                WallhavenStatusText.Text = $"第 {_wallhavenPage} 页：暂无结果";
            }
            else
            {
                WallhavenStatusText.Text = $"第 {_wallhavenPage} 页：共 {results.Count} 张壁纸（已启用内存/磁盘缓存并预加载下一页）";
                _ = _wallhaven.PrefetchNextPageAsync(
                    query, sort, cats, _wallhavenPage + 1,
                    _manager.Settings.WallhavenApiKey, atleast, ratios, topRange, purity, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("Wallhaven", "LoadWallhavenPageAsync failed", ex);
            WallhavenStatusText.Text = $"搜索失败：{ex.Message}";
            if (_wallhavenItems.Count == 0)
            {
                WallhavenErrorTitle.Text = "Wallhaven 加载失败";
                WallhavenErrorDetail.Text = $"{ex.Message}\n提示：若国内直连超时，可在「设置」配置 HTTP 代理后点击重试。";
                WallhavenErrorOverlay.Visibility = Visibility.Visible;
            }
            ShowToast($"Wallhaven 请求失败：{ex.Message}", ToastKind.Error);
        }
        finally
        {
            if (ReferenceEquals(_wallhavenCts, cts))
            {
                WallhavenSkeletonOverlay.Visibility = Visibility.Collapsed;
                WallhavenSearchBtn.IsEnabled = true;
                WallhavenNextBtn.IsEnabled = true;
                WallhavenRefreshBtn.IsEnabled = true;
            }
        }
    }

    private void WallhavenResultsList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _wallhavenAvailableWidth = e.NewSize.Width;
        RecalculateWallhavenGrid(scrollToTopOnColChange: true);
    }

    private void RecalculateWallhavenGrid(bool scrollToTopOnColChange = false)
    {
        double width = _wallhavenAvailableWidth;
        if (width <= 0) return;
        // Choose a column count, then stretch cards so the row fills the width evenly
        // instead of leaving a large empty strip on the right.
        const double gap = 8, baseMinCard = 200;
        int baseCols = Math.Max(1, (int)Math.Floor((width + gap) / (baseMinCard + gap)));
        int maxCols = Math.Max(1, (int)Math.Floor((width + gap) / (110 + gap)));
        int newCols = Math.Clamp((int)Math.Round(baseCols / _wallhavenZoom, MidpointRounding.AwayFromZero), 1, maxCols);
        double cardW = Math.Max(90, (width - gap - gap * newCols) / newCols);
        WallhavenCardWidth = cardW;

        if (newCols != WallhavenColumns)
        {
            WallhavenColumns = newCols;
            RebuildWallhavenRows();
            if (scrollToTopOnColChange)
                FindVisualChild<ScrollViewer>(WallhavenResultsList)?.ScrollToTop();
        }
    }

    private void WallhavenGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        e.Handled = true;
        if (_wallhavenAvailableWidth <= 0) return;
        double width = _wallhavenAvailableWidth;
        const double gap = 8, baseMinCard = 200;
        int baseCols = Math.Max(1, (int)Math.Floor((width + gap) / (baseMinCard + gap)));
        int maxCols = Math.Max(1, (int)Math.Floor((width + gap) / (110 + gap)));
        int curCols = Math.Clamp(WallhavenColumns, 1, maxCols);
        int nextCols = e.Delta > 0 ? Math.Max(1, curCols - 1) : Math.Min(maxCols, curCols + 1);
        if (nextCols == curCols) return;
        double next = ClampGridZoom(baseCols / (double)nextCols);
        _wallhavenZoom = next;
        _manager.Settings.WallhavenGridZoom = next;
        _manager.SaveSettings();
        RecalculateWallhavenGrid();
        ShowToast($"Wallhaven 缩放：{nextCols} 列", ToastKind.Info);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void RebuildWallhavenRows()
    {
        _wallhavenRows.Clear();
        int cols = Math.Max(1, _wallhavenColumns);
        for (int i = 0; i < _wallhavenItems.Count; i += cols)
        {
            int count = Math.Min(cols, _wallhavenItems.Count - i);
            var row = new List<WallhavenResultViewModel>(count);
            for (int j = 0; j < count; j++)
                row.Add(_wallhavenItems[i + j]);
            _wallhavenRows.Add(row);
        }
    }

    private async void WallhavenCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is WallhavenResultViewModel vm && !vm.ThumbRequested)
        {
            vm.ThumbRequested = true;
            await vm.LoadThumbAsync(_wallhaven);
        }
    }

    private void WallhavenImage_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not WallhavenResultViewModel vm) return;

        if (e.ClickCount >= 2)
        {
            // Double-click: cancel any pending one-click download, open the lightbox.
            _whClickTimer.Stop();
            _whPendingClickVm = null;
            OpenWallhavenViewer(vm);
            return;
        }

        // Single click: defer so a double-click can take priority.
        if (WallhavenOneClickCheck.IsChecked == true)
        {
            _whPendingClickVm = vm;
            _whClickTimer.Stop();
            _whClickTimer.Start();
        }
    }

    private void OpenWallhavenViewer(WallhavenResultViewModel vm)
    {
        var index = _wallhavenItems.IndexOf(vm);
        if (index < 0) return;
        var sources = _wallhavenItems.Select(x => x.Source).ToList();
        var viewer = new WallhavenViewerWindow(
            sources,
            index,
            _wallhaven,
            item => _ = DownloadWallhavenAsync(_wallhavenItems.FirstOrDefault(x => x.Source == item) ?? vm, applyToPrimary: false));
        if (IsVisible) viewer.Owner = this;
        viewer.Show();
    }

    private void WallhavenViewBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is WallhavenResultViewModel vm)
            OpenWallhavenViewer(vm);
    }

    private void WallhavenSelectAllBtn_Click(object sender, RoutedEventArgs e)
    {
        bool anyUnchecked = _wallhavenItems.Any(x => !x.IsSelected);
        foreach (var item in _wallhavenItems) item.IsSelected = anyUnchecked;
    }

    private async void WallhavenBatchDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        var targets = _wallhavenItems.Where(x => x.IsSelected && !x.IsDownloaded).ToList();
        if (targets.Count == 0)
        {
            WallhavenStatusText.Text = "没有需要下载的新壁纸（已自动跳过已入库项目）";
            return;
        }

        int ok = 0;
        for (int i = 0; i < targets.Count; i++)
        {
            WallhavenStatusText.Text = $"正在批量下载 ({i + 1}/{targets.Count})：{targets[i].Source.Id}...";
            if (await DownloadWallhavenAsync(targets[i], applyToPrimary: false, skipRefresh: true))
            {
                targets[i].IsSelected = false;
                ok++;
            }
        }

        RefreshLeftFolders(_selectedFolderId);
        RefreshLibrary();
        _manager.RefreshAllPlaylists();
        WallhavenStatusText.Text = $"批量下载完成：成功 {ok} / {targets.Count} 张并已入库";
    }

    private async void WallhavenDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is WallhavenResultViewModel vm)
            await DownloadWallhavenAsync(vm, applyToPrimary: false);
    }

    private async void WallhavenApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is WallhavenResultViewModel vm)
            await DownloadWallhavenAsync(vm, applyToPrimary: true);
    }

    private int _whActiveDownloads;
    private int _whCompletedDownloads;
    private int _whTotalQueuedDownloads;

    private void UpdateWallhavenTotalProgress()
    {
        if (_whActiveDownloads <= 0)
        {
            WallhavenTotalProgressPanel.Visibility = Visibility.Collapsed;
            _whTotalQueuedDownloads = 0;
            _whCompletedDownloads = 0;
            return;
        }
        WallhavenTotalProgressPanel.Visibility = Visibility.Visible;
        int total = Math.Max(1, _whTotalQueuedDownloads);
        WallhavenTotalProgressText.Text = $"总进度 {_whCompletedDownloads}/{total}（进行中 {_whActiveDownloads}）";
        WallhavenTotalProgressBar.Value = Math.Clamp(_whCompletedDownloads * 100.0 / total, 0, 100);
    }

    private async Task<bool> DownloadWallhavenAsync(WallhavenResultViewModel vm, bool applyToPrimary, bool skipRefresh = false)
    {
        if (vm.IsDownloading) return false;
        if (vm.IsDownloaded && !applyToPrimary)
        {
            WallhavenStatusText.Text = $"{vm.Source.Id} 已在本地图库中，已跳过重复下载";
            return false;
        }

        _whActiveDownloads++;
        _whTotalQueuedDownloads++;
        UpdateWallhavenTotalProgress();

        try
        {
            vm.IsDownloading = true;
            vm.DownloadProgress = 5;
            WallhavenStatusText.Text = $"正在下载 {vm.Source.Id}（总进度 {_whCompletedDownloads}/{_whTotalQueuedDownloads}）...";
            string dir = GetWallhavenDownloadDir();

            var progress = new Progress<double>(pct => vm.DownloadProgress = pct);
            var saved = await _wallhaven.DownloadAndImportAsync(vm.Source, dir, _db, _manager.Settings.WallhavenApiKey, progress);
            vm.IsDownloading = false;
            vm.IsDownloaded = true;
            vm.IsViewed = true;
            _whDownloadedIds.Add(vm.Source.Id);
            _whViewedIds.Add(vm.Source.Id);
            SaveWallhavenFilters();

            if (!skipRefresh)
            {
                RefreshLeftFolders(_selectedFolderId);
                RefreshLibrary();
                _manager.RefreshAllPlaylists();
            }

            if (applyToPrimary && saved != null)
            {
                var primary = _manager.Units.Values.FirstOrDefault(u => u.Display.IsPrimary) ?? _manager.Units.Values.FirstOrDefault();
                if (primary != null)
                    _manager.SetWallpaperOnMonitor(primary.Display.DeviceName, saved);
            }

            _whCompletedDownloads++;
            if (!skipRefresh)
            {
                string purName = WallhavenService.GetPurityFolderName(vm.Source.Purity);
                WallhavenStatusText.Text = $"已下载并入库 [{purName}]：{vm.Source.Id} ({vm.Source.Resolution})";
                ShowToast($"已入库 [{purName}]：{vm.Source.Id}");
            }
            return true;
        }
        catch (Exception ex)
        {
            vm.IsDownloading = false;
            WallhavenStatusText.Text = $"下载失败：{ex.Message}";
            ShowToast($"下载失败 ({vm.Source.Id})：{ex.Message}", ToastKind.Error);
            return false;
        }
        finally
        {
            _whActiveDownloads = Math.Max(0, _whActiveDownloads - 1);
            UpdateWallhavenTotalProgress();
        }
    }

    public sealed class WallhavenResultViewModel : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        private bool _isSelected;
        private bool _isDownloading;
        private bool _isDownloaded;
        private bool _isViewed;
        private bool _blurDownloaded;
        private bool _blurViewed;
        private double _downloadProgress;

        public WallhavenSearchItem Source { get; }
        public bool ThumbRequested { get; set; }
        public string MetaText => $"{Source.Resolution}  •  {Source.Category}  •  {Source.FileSize / 1024.0:F0} KB";

        public bool IsViewed
        {
            get => _isViewed;
            set
            {
                if (_isViewed == value) return;
                _isViewed = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsViewed)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ViewedBadgeVisibility)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShouldBlur)));
            }
        }

        public bool ShouldBlur => (_isDownloaded && _blurDownloaded) || (_isViewed && _blurViewed);

        public Visibility ViewedBadgeVisibility => (_isViewed && !_isDownloaded && !_isDownloading)
            ? Visibility.Visible
            : Visibility.Collapsed;

        public void SetBlurOptions(bool blurDownloaded, bool blurViewed)
        {
            _blurDownloaded = blurDownloaded;
            _blurViewed = blurViewed;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShouldBlur)));
        }

        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
        }

        public bool IsDownloading
        {
            get => _isDownloading;
            set
            {
                _isDownloading = value;
                NotifyDownloadProps();
            }
        }

        public bool IsDownloaded
        {
            get => _isDownloaded;
            set
            {
                _isDownloaded = value;
                NotifyDownloadProps();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShouldBlur)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ViewedBadgeVisibility)));
            }
        }

        public double DownloadProgress
        {
            get => _downloadProgress;
            set
            {
                _downloadProgress = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadProgress)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            }
        }

        public string StatusText => _isDownloading ? $"下载中 {_downloadProgress:F0}%" : (_isDownloaded ? "✓ 已入库" : string.Empty);
        public Visibility StatusBadgeVisibility => (_isDownloading || _isDownloaded) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ProgressVisibility => _isDownloading ? Visibility.Visible : Visibility.Collapsed;
        public string DownloadBtnText => _isDownloaded ? "✓ 已入库" : (_isDownloading ? "下载中..." : "下载入库");
        public Brush StatusBadgeBrush => _isDownloaded
            ? new SolidColorBrush(Color.FromRgb(16, 163, 74))
            : new SolidColorBrush(Color.FromRgb(0, 120, 212));

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlaceholderVisibility)));
            }
        }

        public Visibility PlaceholderVisibility => _thumbnail == null ? Visibility.Visible : Visibility.Collapsed;

        public WallhavenResultViewModel(WallhavenSearchItem src, bool alreadyDownloaded)
        {
            Source = src;
            _isDownloaded = alreadyDownloaded;
        }

        private void NotifyDownloadProps()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDownloading)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDownloaded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusBadgeVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProgressVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DownloadBtnText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusBadgeBrush)));
        }

        public async Task LoadThumbAsync(WallhavenService wallhaven)
        {
            if (string.IsNullOrEmpty(Source.ThumbUrl)) return;
            try
            {
                byte[] bytes = await wallhaven.DownloadThumbnailBytesAsync(Source.ThumbUrl);
                await Task.Run(() =>
                {
                    using var ms = new MemoryStream(bytes);
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    Application.Current.Dispatcher.InvokeAsync(() => Thumbnail = bi);
                });
            }
            catch { }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    // LAN Remote Sources (P3: Server Tree + Virtualized Lazy Grid)
    private readonly RemoteSourceService _remoteService = new();
    private readonly ObservableCollection<LanTreeNodeViewModel> _lanTreeRoots = new();
    private readonly ObservableCollection<LanSourceViewModel> _lanSources = new();
    private readonly List<LanImageViewModel> _lanImages = new();
    private readonly ObservableCollection<List<LanImageViewModel>> _lanGridRows = new();
    private int _lanGridColumns = 4;
    private RemoteSourceConfig? _activeLanSource;

    public sealed class LanTreeNodeViewModel : INotifyPropertyChanged
    {
        public RemoteServerConfig Server { get; }
        public string FullPath { get; }
        public string DisplayName => _displayName;
        private string _displayName;
        public bool IsServerRoot { get; }
        public bool ChildrenLoaded { get; set; }
        public ObservableCollection<LanTreeNodeViewModel> Children { get; } = new();

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded == value) return;
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
            }
        }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public Visibility ServerDotVisibility => IsServerRoot ? Visibility.Visible : Visibility.Collapsed;
        public Brush StatusDotBrush => Server.IsOffline
            ? new SolidColorBrush(Color.FromRgb(180, 180, 180))
            : new SolidColorBrush(Color.FromRgb(16, 185, 129));

        public LanTreeNodeViewModel(RemoteServerConfig server, string fullPath, string displayName, bool isServerRoot, bool addPlaceholder = true)
        {
            Server = server;
            FullPath = fullPath;
            _displayName = displayName;
            IsServerRoot = isServerRoot;
            if (addPlaceholder)
            {
                Children.Add(new LanTreeNodeViewModel(server, string.Empty, "展开加载目录...", false, addPlaceholder: false));
            }
        }

        public void SetDisplayName(string name)
        {
            _displayName = name;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        }

        public void RefreshDot() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusDotBrush)));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class LanSourceViewModel : INotifyPropertyChanged
    {
        public RemoteSourceConfig Config { get; }
        public int CachedCount { get; set; }
        public long CachedTotalBytes { get; set; }
        public string DisplayTitle => $"[{(Config.Kind == SourceKind.RemoteSmb ? "SMB" : "WebDAV")}] {Config.Name}";
        public double CardOpacity => Config.IsOffline ? 0.5 : 1.0;
        public Brush StatusDotBrush => Config.IsOffline
            ? new SolidColorBrush(Color.FromRgb(180, 180, 180))
            : new SolidColorBrush(Color.FromRgb(16, 185, 129));
        public string StatusDetailText
        {
            get
            {
                if (Config.IsOffline) return $"离线 ({Config.LastError ?? "连接失败"})";
                if (CachedCount > 0)
                    return $"{CachedCount} 张 • {CachedTotalBytes / (1024.0 * 1024.0):F1} MB • {Config.Address}";
                return Config.Address;
            }
        }

        public LanSourceViewModel(RemoteSourceConfig cfg) => Config = cfg;
        public void Refresh()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTitle)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardOpacity)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusDotBrush)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusDetailText)));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed class LanImageViewModel : INotifyPropertyChanged
    {
        private BitmapSource? _thumbnail;
        private bool _isSelected;
        private int _pixelWidth;
        private int _pixelHeight;
        public RemoteSourceConfig Source { get; }
        public RemoteImageEntry Entry { get; }
        public bool IsFolder { get; }
        public bool ThumbRequested { get; set; }

        public Visibility FolderVisibility => IsFolder ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ImageVisibility => IsFolder ? Visibility.Collapsed : Visibility.Visible;

        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
        }

        public BitmapSource? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlaceholderVisibility)));
            }
        }

        public Visibility PlaceholderVisibility => !IsFolder && _thumbnail == null ? Visibility.Visible : Visibility.Collapsed;

        public string DisplayName => Entry.FileName;
        public string SourceLabel => Source.Kind == SourceKind.RemoteWebDav ? "WebDAV" : "SMB";
        public string SizeText => Entry.FileSize >= 1024 * 1024
            ? $"{Entry.FileSize / (1024.0 * 1024.0):F2} MB"
            : $"{Entry.FileSize / 1024.0:F0} KB";
        public string ResolutionText => _pixelWidth > 0 && _pixelHeight > 0
            ? $"{_pixelWidth} × {_pixelHeight}"
            : "未知";

        public void SetDimensions(int width, int height)
        {
            if (width <= 0 || height <= 0) return;
            _pixelWidth = width;
            _pixelHeight = height;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ResolutionText)));
        }

        public LanImageViewModel(RemoteSourceConfig src, RemoteImageEntry entry)
        {
            Source = src;
            Entry = entry;
            IsFolder = false;
        }

        public LanImageViewModel(RemoteSourceConfig src, RemoteDirectoryItem dir)
        {
            Source = src;
            IsFolder = true;
            Entry = new RemoteImageEntry(src.Id, dir.FullPath, dir.Name, 0, true, null);
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private RemoteServerConfig? _editingServer;

    private void LoadLanPage()
    {
        LanServerPickerCombo.ItemsSource = null;
        LanServerPickerCombo.ItemsSource = _manager.Settings.RemoteServers;
        if (_manager.Settings.RemoteServers.Count > 0)
        {
            LanServerPickerCombo.SelectedIndex = 0;
        }
        else
        {
            _editingServer = null;
            _lanTreeRoots.Clear();
        }
        LanServerTree.ItemsSource = _lanTreeRoots;

        _lanSources.Clear();
        foreach (var s in _manager.Settings.RemoteSources)
        {
            // Runtime state must not be trusted across launches: a stale offline flag
            // (from an old persisted config or a cancelled scan) would show "offline"
            // even though the source is reachable. Let the next scan decide the real state.
            s.IsOffline = false;
            s.LastError = null;
            _lanSources.Add(new LanSourceViewModel(s));
        }
        LanSourcesList.ItemsSource = _lanSources;
        // Top-bar source picker mirrors the (now hidden) sidebar list.
        // No auto-selection: user must pick a source explicitly to browse it.
        bool prevSuppress = _suppressLanSourceSelection;
        _suppressLanSourceSelection = true;
        LanSourcePickerCombo.ItemsSource = _lanSources;
        LanSourcePickerCombo.SelectedIndex = -1;
        if (LanSourcePickerHint != null) LanSourcePickerHint.Visibility = Visibility.Visible;
        _suppressLanSourceSelection = prevSuppress;
        LanGridRowsListBox.ItemsSource = _lanGridRows;
        UpdateLanSelectionCount();

        LanAutoDownloadCheck.IsChecked = _manager.Settings.AutoDownloadRemoteWallpaper;
        LanCustomFolderBox.Text = _manager.Settings.RemoteDownloadTargetFolder ?? string.Empty;
        foreach (ComboBoxItem item in LanDownloadPolicyCombo.Items)
            if (item.Tag?.ToString() == _manager.Settings.RemoteDownloadPolicy.ToString())
                LanDownloadPolicyCombo.SelectedItem = item;
    }

    private void LanServerPickerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanServerPickerCombo.SelectedItem is not RemoteServerConfig srv) return;
        _editingServer = srv;
        LanNameBox.Text = srv.Name;
        LanAddressBox.Text = srv.Address;
        LanUserBox.Text = srv.Username ?? string.Empty;
        LanPassBox.Text = srv.Password ?? string.Empty;
        foreach (ComboBoxItem item in LanKindCombo.Items)
            if (item.Tag?.ToString() == srv.Kind.ToString())
                LanKindCombo.SelectedItem = item;

        _lanTreeRoots.Clear();
        string tag = srv.Kind == SourceKind.RemoteSmb ? "[SMB]" : "[WebDAV]";
        _lanTreeRoots.Add(new LanTreeNodeViewModel(srv, srv.Address, $"{tag} {srv.Name}", isServerRoot: true));
    }

    private void NewLanServerBtn_Click(object sender, RoutedEventArgs e)
    {
        _editingServer = null;
        LanServerPickerCombo.SelectedIndex = -1;
        LanNameBox.Text = string.Empty;
        LanAddressBox.Text = string.Empty;
        LanUserBox.Text = string.Empty;
        LanPassBox.Text = string.Empty;
        LanEditorDrawer.Visibility = Visibility.Visible;
        ToggleLanEditorBtn.Content = "收起配置 ▴";
        LanStatusText.Text = "请输入新服务器信息，然后点击「保存修改」";
    }

    private void SaveLanServerBtn_Click(object sender, RoutedEventArgs e)
    {
        string addr = LanAddressBox.Text.Trim();
        if (string.IsNullOrEmpty(addr)) return;

        var kindTag = (LanKindCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        var kind = kindTag == "RemoteWebDav" ? SourceKind.RemoteWebDav : SourceKind.RemoteSmb;
        string name = string.IsNullOrWhiteSpace(LanNameBox.Text) ? addr : LanNameBox.Text.Trim();

        if (_editingServer == null)
        {
            _editingServer = new RemoteServerConfig();
            _manager.Settings.RemoteServers.Add(_editingServer);
        }

        _editingServer.Kind = kind;
        _editingServer.Name = name;
        _editingServer.Address = addr;
        _editingServer.Username = string.IsNullOrWhiteSpace(LanUserBox.Text) ? null : LanUserBox.Text.Trim();
        _editingServer.Password = string.IsNullOrWhiteSpace(LanPassBox.Text) ? null : LanPassBox.Text;

        _manager.SaveSettings();
        LanServerPickerCombo.ItemsSource = null;
        LanServerPickerCombo.ItemsSource = _manager.Settings.RemoteServers;
        LanServerPickerCombo.SelectedItem = _editingServer;
        LanStatusText.Text = $"已保存服务器配置「{name}」";
    }

    private void DeleteSelectedLanServerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_editingServer == null) return;
        _manager.Settings.RemoteServers.Remove(_editingServer);
        _manager.SaveSettings();
        _editingServer = null;
        _lanTreeRoots.Clear();
        LanClearSelectionBtn_Click(sender, e);
        LoadLanPage();
        LanStatusText.Text = "已删除选中的远程服务器配置";
    }

    private async void ConnectLanServerBtn_Click(object sender, RoutedEventArgs e)
    {
        SaveLanServerBtn_Click(sender, e);
        if (_lanTreeRoots.Count > 0)
        {
            var root = _lanTreeRoots[0];
            root.ChildrenLoaded = false;
            root.Children.Clear();
            root.Children.Add(new LanTreeNodeViewModel(root.Server, string.Empty, "展开加载目录...", false, addPlaceholder: false));
            await ExpandLanNodeAsync(root);
        }
    }

    private void RemoveLanServerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LanServerTree.SelectedItem is not LanTreeNodeViewModel node)
        {
            LanStatusText.Text = "请先在目录树中选中一个远程服务器";
            return;
        }
        var root = _lanTreeRoots.FirstOrDefault(r => r.Server.Id == node.Server.Id);
        if (root != null) _lanTreeRoots.Remove(root);
        _manager.Settings.RemoteServers.Remove(node.Server);
        _manager.SaveSettings();
        LanClearSelectionBtn_Click(sender, e);
        LanStatusText.Text = $"已移除远程服务器：{node.Server.Name}";
    }

    private async void ReconnectLanServerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LanServerTree.SelectedItem is not LanTreeNodeViewModel node) return;
        var root = _lanTreeRoots.FirstOrDefault(r => r.Server.Id == node.Server.Id);
        if (root == null) return;
        root.ChildrenLoaded = false;
        root.Children.Clear();
        root.Children.Add(new LanTreeNodeViewModel(root.Server, string.Empty, "展开加载目录...", false, addPlaceholder: false));
        await ExpandLanNodeAsync(root);
    }

    private void LanClearSelectionBtn_Click(object sender, RoutedEventArgs e)
    {
        _lanGridCts?.Cancel();
        _activeLanSource = null;
        _lanFolderItems.Clear();
        _lanImages.Clear();
        RebuildLanGridRows();
        UpdateLanPathBar(null);
        bool prevSuppress = _suppressLanSourceSelection;
        _suppressLanSourceSelection = true;
        try
        {
            if (LanSourcesList.SelectedItem != null)
                LanSourcesList.SelectedItem = null;
            LanSourcePickerCombo.SelectedIndex = -1;
        }
        finally { _suppressLanSourceSelection = prevSuppress; }
        if (LanSourcePickerHint != null) LanSourcePickerHint.Visibility = Visibility.Visible;
        UpdateLanSelectionCount();
        LanStatusText.Text = "已清空当前预览";
    }

    private async void LanServerTree_ItemExpanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not TreeViewItem tvi || tvi.DataContext is not LanTreeNodeViewModel node)
            return;
        await ExpandLanNodeAsync(node);
    }

    private async Task ExpandLanNodeAsync(LanTreeNodeViewModel node)
    {
        if (node.ChildrenLoaded || string.IsNullOrEmpty(node.FullPath))
            return;

        node.ChildrenLoaded = true;
        LanStatusText.Text = $"正在读取目录 {node.FullPath}...";
        try
        {
            var dirs = await _remoteService.BrowseDirectoriesAsync(
                node.Server.Kind, node.FullPath, node.Server.Username, node.Server.Password);

            node.Server.IsOffline = false;
            node.Server.LastError = null;
            node.RefreshDot();
            if (node.IsServerRoot)
            {
                string tag = node.Server.Kind == SourceKind.RemoteSmb ? "[SMB]" : "[WebDAV]";
                node.SetDisplayName($"{tag} {node.Server.Name}");
            }

            node.Children.Clear();
            foreach (var d in dirs)
            {
                node.Children.Add(new LanTreeNodeViewModel(node.Server, d.FullPath, $"📁 {d.Name}", isServerRoot: false));
            }
            LanStatusText.Text = $"已展开「{node.DisplayName}」，共 {dirs.Count} 个子目录";
        }
        catch (Exception ex)
        {
            node.Server.IsOffline = true;
            node.Server.LastError = ex.Message;
            node.RefreshDot();
            if (node.IsServerRoot)
            {
                string tag = node.Server.Kind == SourceKind.RemoteSmb ? "[SMB]" : "[WebDAV]";
                node.SetDisplayName($"{tag} {node.Server.Name} (离线)");
            }
            node.Children.Clear();
            LanStatusText.Text = $"连接失败（{node.Server.Name}）：{ex.Message}";
            MessageBox.Show($"连接远程服务器「{node.Server.Name}」失败：\n{ex.Message}", "连接失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool _suppressLanTreeSelection;

    private static string NormalizeRemotePath(string path, SourceKind kind)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (kind == SourceKind.RemoteWebDav)
        {
            try { return Uri.UnescapeDataString(path).TrimEnd('/'); }
            catch { return path.TrimEnd('/'); }
        }
        return path.Trim().TrimEnd('\\', '/');
    }

    private static string GetRemoteParentFolder(string filePath, SourceKind kind)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return string.Empty;
        if (kind == SourceKind.RemoteWebDav)
        {
            int idx = filePath.TrimEnd('/').LastIndexOf('/');
            return idx > 8 ? filePath[..idx] : filePath;
        }
        return Path.GetDirectoryName(filePath) ?? string.Empty;
    }

    private static bool IsRemotePathUnderPrefix(string fullPath, string prefix, SourceKind kind)
    {
        string normFull = NormalizeRemotePath(fullPath, kind);
        string normPrefix = NormalizeRemotePath(prefix, kind);
        if (string.IsNullOrEmpty(normFull) || string.IsNullOrEmpty(normPrefix)) return false;
        if (string.Equals(normFull, normPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        char sep = kind == SourceKind.RemoteWebDav ? '/' : '\\';
        return normFull.StartsWith(normPrefix + sep, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> ExpandAndSelectLanTreePathAsync(RemoteServerConfig srv, string targetFolderPath)
    {
        var current = _lanTreeRoots.FirstOrDefault(n => n.Server.Id == srv.Id);
        if (current == null) return false;

        _suppressLanTreeSelection = true;
        try
        {
            string normTarget = NormalizeRemotePath(targetFolderPath, srv.Kind);
            for (int depth = 0; depth < 16; depth++)
            {
                current.IsExpanded = true;
                await ExpandLanNodeAsync(current);

                if (string.Equals(NormalizeRemotePath(current.FullPath, srv.Kind), normTarget, StringComparison.OrdinalIgnoreCase))
                {
                    current.IsSelected = true;
                    return true;
                }

                var next = current.Children.FirstOrDefault(c =>
                    !string.IsNullOrEmpty(c.FullPath) &&
                    IsRemotePathUnderPrefix(normTarget, c.FullPath, srv.Kind));

                if (next == null)
                {
                    current.IsSelected = true;
                    return false;
                }
                current = next;
            }
            current.IsSelected = true;
            return false;
        }
        finally
        {
            _suppressLanTreeSelection = false;
        }
    }

    private async void LanServerTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_suppressLanTreeSelection) return;
        if (e.NewValue is not LanTreeNodeViewModel node || string.IsNullOrEmpty(node.FullPath))
            return;

        // Preview images in selected directory immediately (lazy-loaded!)
        var previewSource = new RemoteSourceConfig
        {
            Id = node.Server.Id,
            Name = node.DisplayName.Replace("📁 ", "").Trim(),
            Kind = node.Server.Kind,
            Address = node.FullPath,
            Username = node.Server.Username,
            Password = node.Server.Password,
            IncludeSubfolders = LanIncludeSubfoldersCheck.IsChecked == true
        };
        await LoadRemoteGridForSourceAsync(previewSource, null);
    }

    private async void AddSelectedTreeDirAsSourceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LanServerTree.SelectedItem is not LanTreeNodeViewModel node || string.IsNullOrEmpty(node.FullPath))
        {
            LanStatusText.Text = "请先在左侧远程目录树中选中一个文件夹";
            return;
        }

        var cfg = new RemoteSourceConfig
        {
            Name = node.DisplayName.Replace("📁 ", "").Trim(),
            Kind = node.Server.Kind,
            Address = node.FullPath,
            Username = node.Server.Username,
            Password = node.Server.Password,
            IncludeSubfolders = LanIncludeSubfoldersCheck.IsChecked == true
        };

        // Avoid duplicates: if this folder is already added, just select it.
        string normNew = NormalizeRemotePath(cfg.Address, cfg.Kind);
        var existing = _lanSources.FirstOrDefault(x => x.Config.Kind == cfg.Kind &&
            string.Equals(NormalizeRemotePath(x.Config.Address, cfg.Kind), normNew, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            LanSourcePickerCombo.SelectedItem = existing;
            if (LanSourcePickerHint != null) LanSourcePickerHint.Visibility = Visibility.Collapsed;
            LanStatusText.Text = $"该文件夹已在远程列表中，已切换到：{existing.Config.Name}";
            return;
        }

        _manager.Settings.RemoteSources.Add(cfg);
        _manager.SaveSettings();

        var vm = new LanSourceViewModel(cfg);
        _lanSources.Add(vm);
        LanSourcePickerCombo.SelectedItem = vm;
        if (LanSourcePickerHint != null) LanSourcePickerHint.Visibility = Visibility.Collapsed;
        LanStatusText.Text = $"已添加远程壁纸文件夹：{cfg.Name}（已在下拉框选中）";
        await Task.CompletedTask;
    }

    private bool _suppressLanSourceSelection;

    private async void LanSourcesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanSourceSelection) return;
        if (LanSourcesList.SelectedItem is LanSourceViewModel vm)
        {
            // Keep the top-bar picker in sync without re-entering its handler.
            if (LanSourcePickerCombo.SelectedItem != vm)
            {
                bool prev = _suppressLanSourceSelection;
                _suppressLanSourceSelection = true;
                LanSourcePickerCombo.SelectedItem = vm;
                _suppressLanSourceSelection = prev;
            }
            LanIncludeSubfoldersCheck.IsChecked = vm.Config.IncludeSubfolders;
            await LoadRemoteGridForSourceAsync(vm.Config, vm);
        }
    }

    private async void LanSourcePickerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanSourcePickerHint != null)
            LanSourcePickerHint.Visibility = LanSourcePickerCombo.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;
        if (_suppressLanSourceSelection) return;
        if (LanSourcePickerCombo.SelectedItem is LanSourceViewModel vm)
        {
            bool prev = _suppressLanSourceSelection;
            _suppressLanSourceSelection = true;
            LanSourcesList.SelectedItem = vm;
            _suppressLanSourceSelection = prev;
            LanIncludeSubfoldersCheck.IsChecked = vm.Config.IncludeSubfolders;
            await LoadRemoteGridForSourceAsync(vm.Config, vm);
        }
    }

    private async void LanIncludeSubfoldersCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressLanSourceSelection || !IsLoaded || _activeLanSource == null) return;
        _activeLanSource.IncludeSubfolders = LanIncludeSubfoldersCheck.IsChecked == true;
        _manager.SaveSettings();
        var vm = _lanSources.FirstOrDefault(x => x.Config.Id == _activeLanSource.Id);
        await LoadRemoteGridForSourceAsync(_activeLanSource, vm);
    }

    private async void ReconnectSelectedLanSourceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LanSourcesList.SelectedItem is LanSourceViewModel vm)
            await LoadRemoteGridForSourceAsync(vm.Config, vm);
    }

    private void RemoveSelectedLanSourceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (LanSourcesList.SelectedItem is LanSourceViewModel vm)
            RemoveLanSource(vm);
    }

    private void RemoveLanSourceItemBtn_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is LanSourceViewModel vm)
        {
            // Swallow the click so the dropdown item is not selected/reloaded before removal.
            e.Handled = true;
            LanSourcePickerCombo.IsDropDownOpen = false;
            RemoveLanSource(vm);
        }
    }

    private void RemoveLanSource(LanSourceViewModel vm)
    {
        _manager.Settings.RemoteSources.Remove(vm.Config);
        _lanSources.Remove(vm);
        _manager.SaveSettings();

        bool wasActive = _activeLanSource?.Id == vm.Config.Id || LanSourcePickerCombo.SelectedItem == vm;
        if (wasActive)
        {
            _lanGridCts?.Cancel();
            _activeLanSource = null;
            _lanImages.Clear();
            RebuildLanGridRows();
            LanErrorOverlay.Visibility = Visibility.Collapsed;
        }

        bool prevSuppress = _suppressLanSourceSelection;
        _suppressLanSourceSelection = true;
        try
        {
            if (LanSourcesList.SelectedItem == vm) LanSourcesList.SelectedItem = null;
            if (LanSourcePickerCombo.SelectedItem == vm) LanSourcePickerCombo.SelectedIndex = -1;
        }
        finally { _suppressLanSourceSelection = prevSuppress; }
        if (LanSourcePickerHint != null)
            LanSourcePickerHint.Visibility = LanSourcePickerCombo.SelectedItem == null ? Visibility.Visible : Visibility.Collapsed;

        UpdateLanSelectionCount();
        LanStatusText.Text = $"已移除远程壁纸文件夹：{vm.Config.Name}";
        ShowToast($"已移除远程文件夹：{vm.Config.Name}", ToastKind.Info);
    }

    private async void ToggleLanFolderPanelBtn_Click(object sender, RoutedEventArgs e)
    {
        bool show = LanLeftPanel.Visibility != Visibility.Visible;
        if (!show)
        {
            LanLeftPanel.Visibility = Visibility.Collapsed;
            LanLeftPanelColDef.Width = new GridLength(0);
            LanLeftPanelGapColDef.Width = new GridLength(0);
            ToggleLanFolderPanelBtn.Content = "目录管理 ▾";
            return;
        }

        LanLeftPanel.Visibility = Visibility.Visible;
        LanLeftPanelColDef.Width = new GridLength(248);
        LanLeftPanelGapColDef.Width = new GridLength(10);
        ToggleLanFolderPanelBtn.Content = "目录管理 ▴";
        LanTreeExpander.IsExpanded = true;
        LanFoldersExpander.IsExpanded = false;

        if (LanServerPickerCombo.SelectedItem is RemoteServerConfig srv)
        {
            if (!_lanTreeRoots.Any(r => r.Server.Id == srv.Id))
                LanServerPickerCombo_SelectionChanged(LanServerPickerCombo, null!);
            var root = _lanTreeRoots.FirstOrDefault(r => r.Server.Id == srv.Id);
            if (root != null)
            {
                root.IsExpanded = true;
                await ExpandLanNodeAsync(root);
                if (root.Children.Count > 0)
                    LanStatusText.Text = $"目录已展开：选择文件夹后点击左上角「+ 设为壁纸文件夹」即可添加";
            }
        }
        else
        {
            LanStatusText.Text = "请先在顶部选择或连接服务器，再在左侧目录树中选中文件夹并点击「+ 设为壁纸文件夹」";
        }
    }

    private CancellationTokenSource? _lanGridCts;
    private int _lanLoadedThumbs;

    private void LanCancelScanBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_lanGridCts != null && !_lanGridCts.IsCancellationRequested)
        {
            _lanGridCts.Cancel();
            LanCancelScanBtn.Visibility = Visibility.Collapsed;
            LanStatusText.Text = $"已手动停止扫描（保留已发现的 {_lanImages.Count} 张图片）";
        }
    }

    private async void LanRefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        int cleared = _remoteService.ClearCache(_settingsStore.ThumbnailCacheDirectory);
        if (_activeLanSource == null)
        {
            ShowToast($"已清除局域网缓存（{cleared} 个缩略图）", ToastKind.Info);
            return;
        }
        ShowToast("已清除目录与缩略图缓存，正在强制刷新...", ToastKind.Info);
        var vm = _lanSources.FirstOrDefault(x => x.Config.Id == _activeLanSource.Id);
        await LoadRemoteGridForSourceAsync(_activeLanSource, vm, forceRefresh: true);
    }

    private async void LanRetryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeLanSource == null) return;
        var vm = _lanSources.FirstOrDefault(x => x.Config.Id == _activeLanSource.Id);
        await LoadRemoteGridForSourceAsync(_activeLanSource, vm, forceRefresh: true);
    }

    private async Task LoadRemoteGridForSourceAsync(RemoteSourceConfig cfg, LanSourceViewModel? vm, bool forceRefresh = false)
    {
        _lanGridCts?.Cancel();
        _lanGridCts?.Dispose();
        var cts = new CancellationTokenSource();
        _lanGridCts = cts;

        _activeLanSource = cfg;
        _lanLoadedThumbs = 0;
        LanErrorOverlay.Visibility = Visibility.Collapsed;
        UpdateLanPathBar(cfg);

        // Fetch immediate subdirectories in the background so folder cards appear at the top of the grid
        var subdirsTask = FetchRemoteSubdirectoriesSafeAsync(cfg, cts.Token);

        if (!forceRefresh && _remoteService.TryGetCachedList(cfg, out var cachedEntries, out var fetchedAtUtc))
        {
            var subdirs = await subdirsTask;
            if (cts.IsCancellationRequested) return;
            LanCancelScanBtn.Visibility = Visibility.Collapsed;
            LanSkeletonOverlay.Visibility = Visibility.Collapsed;
            _lanFolderItems.Clear();
            foreach (var dir in subdirs)
                _lanFolderItems.Add(new LanImageViewModel(cfg, dir));
            _lanImages.Clear();
            foreach (var entry in cachedEntries)
                _lanImages.Add(new LanImageViewModel(cfg, entry));
            RebuildLanGridRows();

            long cachedBytes = cachedEntries.Sum(e => e.FileSize);
            if (cachedEntries.Count == 0 && subdirs.Count == 0)
            {
                LanErrorTitle.Text = "当前目录暂无图片";
                LanErrorDetail.Text = "若图片在子目录中，请开启「穿透子文件夹」后点击重试";
                LanErrorOverlay.Visibility = Visibility.Visible;
            }
            string dirSuffix = subdirs.Count > 0 ? $" · {subdirs.Count} 个文件夹" : string.Empty;
            LanStatusText.Text = $"已秒开缓存（{fetchedAtUtc.ToLocalTime():HH:mm:ss}）：共 {cachedEntries.Count} 张{dirSuffix}（{cachedBytes / (1024.0 * 1024.0):F1} MB），可点击「刷新/清缓存」同步最新文件";
            return;
        }

        LanCancelScanBtn.Visibility = Visibility.Visible;
        LanRefreshBtn.IsEnabled = false;
        LanSkeletonOverlay.Visibility = Visibility.Visible;
        LanStatusText.Text = $"正在后台广度优先扫描「{cfg.Name}」（已扫描 0 个文件夹 · 已发现 0 张）...";
        _lanFolderItems.Clear();
        _lanImages.Clear();
        RebuildLanGridRows();

        var loadedSubdirs = await subdirsTask;
        if (cts.IsCancellationRequested) return;
        if (loadedSubdirs.Count > 0)
        {
            foreach (var dir in loadedSubdirs)
                _lanFolderItems.Add(new LanImageViewModel(cfg, dir));
            LanSkeletonOverlay.Visibility = Visibility.Collapsed;
            RebuildLanGridRows();
        }

        long runningBytes = 0;
        var progress = new Progress<RemoteScanProgress>(p =>
        {
            if (cts.IsCancellationRequested || _activeLanSource?.Id != cfg.Id) return;
            if (p.Batch.Count > 0)
            {
                LanSkeletonOverlay.Visibility = Visibility.Collapsed;
                AppendLanGridBatch(cfg, p.Batch);
                foreach (var item in p.Batch) runningBytes += item.FileSize;
            }
            string dirName = Path.GetFileName(p.CurrentFolder.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(dirName)) dirName = p.CurrentFolder;
            LanStatusText.Text = $"扫描中「{cfg.Name}」：已扫描 {p.ScannedFolders} 个文件夹（队列待扫 {p.PendingFolders}）· 已发现 {_lanImages.Count} 张（{runningBytes / (1024.0 * 1024.0):F1} MB）· 当前：{dirName}";
        });

        try
        {
            var entries = await _remoteService.ListImagesProgressiveAsync(cfg, progress, cts.Token);
            if (cts.IsCancellationRequested) return;

            vm?.Refresh();
            _manager.SaveSettings();

            if (cfg.IsOffline)
            {
                LanStatusText.Text = $"连接失败（已置灰离线，不自动重连）：{cfg.LastError}";
                LanErrorTitle.Text = "无法连接远程目录";
                LanErrorDetail.Text = string.IsNullOrWhiteSpace(cfg.LastError) ? "请检查网络与共享权限后点击一键重试" : cfg.LastError;
                LanErrorOverlay.Visibility = Visibility.Visible;
                ShowToast($"远程目录连接失败：{cfg.LastError}", ToastKind.Error);
                return;
            }

            if (_lanImages.Count != entries.Count)
            {
                _lanImages.Clear();
                foreach (var entry in entries)
                    _lanImages.Add(new LanImageViewModel(cfg, entry));
                RebuildLanGridRows();
            }

            long totalBytes = entries.Sum(e => e.FileSize);
            if (vm != null)
            {
                vm.CachedCount = entries.Count;
                vm.CachedTotalBytes = totalBytes;
                vm.Refresh();
            }

            if (entries.Count == 0 && _lanFolderItems.Count == 0)
            {
                LanErrorTitle.Text = "当前目录暂无图片";
                LanErrorDetail.Text = "若图片在子目录中，请开启「穿透子文件夹」或点击重试";
                LanErrorOverlay.Visibility = Visibility.Visible;
            }

            string folderCountSuffix = _lanFolderItems.Count > 0 ? $" · {_lanFolderItems.Count} 个文件夹" : string.Empty;
            LanStatusText.Text = entries.Count > 0
                ? $"扫描完成：共 {entries.Count} 张图片{folderCountSuffix}（{totalBytes / (1024.0 * 1024.0):F1} MB），可视区域缩略图按需懒加载中"
                : _lanFolderItems.Count > 0
                    ? $"共 {_lanFolderItems.Count} 个子文件夹（双击文件夹进入）"
                    : $"「{cfg.Name}」当前目录下暂无图片（若图片在子目录中，请展开子目录或勾选「穿透子文件夹」）";
        }
        catch (OperationCanceledException)
        {
            // Cancelled by user or tab switch; keep already-loaded images
        }
        finally
        {
            if (ReferenceEquals(_lanGridCts, cts))
            {
                LanCancelScanBtn.Visibility = Visibility.Collapsed;
                LanSkeletonOverlay.Visibility = Visibility.Collapsed;
                LanRefreshBtn.IsEnabled = true;
            }
        }
    }

    private void AppendLanGridBatch(RemoteSourceConfig cfg, IReadOnlyList<RemoteImageEntry> batch)
    {
        int cols = Math.Max(1, _lanGridColumns);
        int idx = 0;
        foreach (var entry in batch)
            _lanImages.Add(new LanImageViewModel(cfg, entry));

        // Top up last partial row without clearing existing rows so scroll position stays stable
        if (_lanGridRows.Count > 0 && _lanGridRows[^1].Count < cols)
        {
            var last = new List<LanImageViewModel>(_lanGridRows[^1]);
            while (last.Count < cols && idx < batch.Count)
            {
                last.Add(_lanImages[_lanImages.Count - batch.Count + idx]);
                idx++;
            }
            _lanGridRows[^1] = last;
        }

        while (idx < batch.Count)
        {
            int take = Math.Min(cols, batch.Count - idx);
            var row = new List<LanImageViewModel>(take);
            for (int j = 0; j < take; j++)
            {
                row.Add(_lanImages[_lanImages.Count - batch.Count + idx]);
                idx++;
            }
            _lanGridRows.Add(row);
        }
    }

    private void RebuildLanGridRows()
    {
        _lanGridRows.Clear();
        int cols = Math.Max(1, _lanGridColumns);
        var combined = new List<LanImageViewModel>(_lanFolderItems.Count + _lanImages.Count);
        combined.AddRange(_lanFolderItems);
        combined.AddRange(_lanImages);
        for (int i = 0; i < combined.Count; i += cols)
        {
            int count = Math.Min(cols, combined.Count - i);
            var row = new List<LanImageViewModel>(count);
            for (int j = 0; j < count; j++)
                row.Add(combined[i + j]);
            _lanGridRows.Add(row);
        }
    }

    private async Task<List<RemoteDirectoryItem>> FetchRemoteSubdirectoriesSafeAsync(RemoteSourceConfig cfg, CancellationToken ct)
    {
        try
        {
            var dirs = await _remoteService.BrowseDirectoriesAsync(cfg.Kind, cfg.Address, cfg.Username, cfg.Password, ct);
            return dirs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return new List<RemoteDirectoryItem>();
        }
    }

    private string? GetRemoteParentDirectoryPath(RemoteSourceConfig cfg)
    {
        string addr = NormalizeRemotePath(cfg.Address, cfg.Kind);
        if (string.IsNullOrWhiteSpace(addr)) return null;

        if (cfg.Kind == SourceKind.RemoteSmb)
        {
            string withoutPrefix = addr.StartsWith(@"\\", StringComparison.Ordinal) ? addr[2..] : addr;
            int lastSlash = withoutPrefix.LastIndexOf('\\');
            if (lastSlash <= 0) return null; // Already at \\host
            return @"\\" + withoutPrefix[..lastSlash];
        }

        if (Uri.TryCreate(addr, UriKind.Absolute, out var uri))
        {
            string absPath = uri.AbsolutePath.TrimEnd('/');
            if (string.IsNullOrEmpty(absPath)) return null; // Already at http://host:port
            int lastSlash = absPath.LastIndexOf('/');
            string parentPath = lastSlash > 0 ? absPath[..lastSlash] : string.Empty;
            return $"{uri.Scheme}://{uri.Authority}{parentPath}";
        }
        return null;
    }

    private void UpdateLanPathBar(RemoteSourceConfig? cfg)
    {
        if (LanPathBar == null) return;
        if (cfg == null || string.IsNullOrWhiteSpace(cfg.Address))
        {
            LanPathBar.Visibility = Visibility.Collapsed;
            LanBreadcrumbItems.ItemsSource = null;
            return;
        }

        LanPathBar.Visibility = Visibility.Visible;
        string? parent = GetRemoteParentDirectoryPath(cfg);
        LanUpDirBtn.IsEnabled = parent != null;
        LanDeleteCurrentDirBtn.IsEnabled = parent != null;

        var segments = new List<BreadcrumbSegment>();
        string addr = NormalizeRemotePath(cfg.Address, cfg.Kind);

        if (cfg.Kind == SourceKind.RemoteSmb)
        {
            string withoutPrefix = addr.StartsWith(@"\\", StringComparison.Ordinal) ? addr[2..] : addr;
            var parts = withoutPrefix.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            string accum = @"\\";
            for (int i = 0; i < parts.Length; i++)
            {
                accum = i == 0 ? @"\\" + parts[0] : accum + "\\" + parts[i];
                segments.Add(new BreadcrumbSegment(i == 0 ? @"\\" + parts[0] : parts[i], accum, i == 0));
            }
        }
        else if (Uri.TryCreate(addr, UriKind.Absolute, out var uri))
        {
            string root = $"{uri.Scheme}://{uri.Authority}";
            segments.Add(new BreadcrumbSegment(root, root, true));
            var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            string accum = root;
            foreach (var p in parts)
            {
                accum += "/" + p;
                segments.Add(new BreadcrumbSegment(Uri.UnescapeDataString(p), accum, false));
            }
        }

        LanBreadcrumbItems.ItemsSource = segments;
    }

    private async Task NavigateToLanDirectoryAsync(string targetPathOrUrl)
    {
        if (_activeLanSource == null || string.IsNullOrWhiteSpace(targetPathOrUrl)) return;
        var nextCfg = new RemoteSourceConfig
        {
            Id = _activeLanSource.Id,
            Name = Path.GetFileName(targetPathOrUrl.TrimEnd('\\', '/')) is { Length: > 0 } n ? Uri.UnescapeDataString(n) : _activeLanSource.Name,
            Kind = _activeLanSource.Kind,
            Address = targetPathOrUrl,
            Username = _activeLanSource.Username,
            Password = _activeLanSource.Password,
            IncludeSubfolders = LanIncludeSubfoldersCheck.IsChecked == true
        };

        var matchedServer = _manager.Settings.RemoteServers.FirstOrDefault(srv =>
            IsRemotePathUnderPrefix(targetPathOrUrl, srv.Address, srv.Kind));
        if (matchedServer != null)
        {
            _ = ExpandAndSelectLanTreePathAsync(matchedServer, targetPathOrUrl);
        }

        await LoadRemoteGridForSourceAsync(nextCfg, null);
    }

    private void LanEditPathBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeLanSource == null) return;
        LanBreadcrumbScroll.Visibility = Visibility.Collapsed;
        LanPathEditBox.Text = _activeLanSource.Address;
        LanPathEditBox.Visibility = Visibility.Visible;
        LanPathEditBox.Focus();
        LanPathEditBox.SelectAll();
    }

    private async void LanPathEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string target = LanPathEditBox.Text.Trim();
            LanPathEditBox.Visibility = Visibility.Collapsed;
            LanBreadcrumbScroll.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(target))
                await NavigateToLanDirectoryAsync(target);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            LanPathEditBox.Visibility = Visibility.Collapsed;
            LanBreadcrumbScroll.Visibility = Visibility.Visible;
            e.Handled = true;
        }
    }

    private void LanPathEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        LanPathEditBox.Visibility = Visibility.Collapsed;
        LanBreadcrumbScroll.Visibility = Visibility.Visible;
    }

    private async void LanUpDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeLanSource == null) return;
        string? parent = GetRemoteParentDirectoryPath(_activeLanSource);
        if (parent != null)
            await NavigateToLanDirectoryAsync(parent);
    }

    private async void LanBreadcrumbBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path)
            await NavigateToLanDirectoryAsync(path);
    }

    private async void LanDeleteCurrentDirBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeLanSource == null) return;
        await DeleteRemoteDirectoryWithConfirmAsync(_activeLanSource, _activeLanSource.Address, isCurrentDir: true);
    }

    private async Task DeleteRemoteDirectoryWithConfirmAsync(RemoteSourceConfig cfg, string dirPathOrUrl, bool isCurrentDir = false)
    {
        string name = Path.GetFileName(dirPathOrUrl.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(name)) name = dirPathOrUrl;
        if (MessageBox.Show($"确定永久删除远程文件夹「{name}」及其中的所有文件吗？此操作不可撤销！", "删除远程文件夹",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            LanStatusText.Text = $"正在删除远程文件夹：{name}...";
            bool ok = await _remoteService.DeleteRemoteDirectoryAsync(cfg, dirPathOrUrl);
            if (!ok)
            {
                ShowToast($"远程文件夹不存在或无法删除：{name}", ToastKind.Warning);
                return;
            }

            _remoteService.InvalidateListCache(cfg);
            ShowToast($"已删除远程文件夹：{name}", ToastKind.Success);

            if (isCurrentDir)
            {
                string? parent = GetRemoteParentDirectoryPath(cfg);
                if (parent != null)
                    await NavigateToLanDirectoryAsync(parent);
            }
            else
            {
                _lanFolderItems.RemoveAll(x => string.Equals(x.Entry.RemotePathOrUrl, dirPathOrUrl, StringComparison.OrdinalIgnoreCase));
                RebuildLanGridRows();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"删除远程文件夹失败：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LanGridRowsListBox_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _lanAvailableWidth = e.NewSize.Width;
        RecalculateLanGridColumns();
    }

    private void RecalculateLanGridColumns()
    {
        if (_lanAvailableWidth <= 0) return;
        double available = Math.Max(200, _lanAvailableWidth - 12);
        const double gap = 10, baseMinCard = 230;
        int baseCols = Math.Max(1, (int)Math.Floor((available + gap) / (baseMinCard + gap)));
        int maxCols = Math.Max(1, (int)Math.Floor((available + gap) / (110 + gap)));
        int newCols = Math.Clamp((int)Math.Round(baseCols / _lanZoom, MidpointRounding.AwayFromZero), 1, maxCols);
        double newWidth = Math.Max(90, (available - gap * (newCols - 1)) / newCols);
        LanCardWidth = newWidth;
        if (newCols != _lanGridColumns)
        {
            _lanGridColumns = newCols;
            RebuildLanGridRows();
        }
    }

    private void LanGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        e.Handled = true;
        if (_lanAvailableWidth <= 0) return;
        double available = Math.Max(200, _lanAvailableWidth - 12);
        const double gap = 10, baseMinCard = 230;
        int baseCols = Math.Max(1, (int)Math.Floor((available + gap) / (baseMinCard + gap)));
        int maxCols = Math.Max(1, (int)Math.Floor((available + gap) / (110 + gap)));
        int curCols = Math.Clamp(_lanGridColumns, 1, maxCols);
        int nextCols = e.Delta > 0 ? Math.Max(1, curCols - 1) : Math.Min(maxCols, curCols + 1);
        if (nextCols == curCols) return;
        double next = ClampGridZoom(baseCols / (double)nextCols);
        _lanZoom = next;
        _manager.Settings.LanGridZoom = next;
        _manager.SaveSettings();
        RecalculateLanGridColumns();
        ShowToast($"局域网图库缩放：{nextCols} 列", ToastKind.Info);
    }

    private async void LanImageCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is LanImageViewModel vm && !vm.IsFolder && !vm.ThumbRequested)
        {
            vm.ThumbRequested = true;
            var token = _lanGridCts?.Token ?? CancellationToken.None;
            var info = await _remoteService.FetchThumbnailInfoAsync(
                vm.Source, vm.Entry.RemotePathOrUrl, _settingsStore.ThumbnailCacheDirectory, token);
            string? cachePath = info.Path;
            if (cachePath == null || token.IsCancellationRequested) return;

            var bmp = await Task.Run(() =>
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(cachePath, UriKind.Absolute);
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
                catch { return null; }
            }, token);

            if (!token.IsCancellationRequested && info.Width > 0 && info.Height > 0)
                vm.SetDimensions(info.Width, info.Height);

            if (bmp != null && !token.IsCancellationRequested)
            {
                vm.Thumbnail = bmp;
                int done = Interlocked.Increment(ref _lanLoadedThumbs);
                LanStatusText.Text = $"共 {_lanImages.Count} 张远程图片 • 已懒加载 {done} 张缩略图";
            }
        }
    }

    private async void LanImageCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LanImageViewModel vm) return;

        if (vm.IsFolder)
        {
            if (e.ClickCount == 2)
            {
                e.Handled = true;
                await NavigateToLanDirectoryAsync(vm.Entry.RemotePathOrUrl);
                return;
            }
            foreach (var it in _lanFolderItems) it.IsSelected = it == vm;
            foreach (var it in _lanImages) it.IsSelected = false;
            UpdateLanSelectionCount();
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2)
        {
            OpenRemoteDetail(vm);
            e.Handled = true;
            return;
        }

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (shift)
        {
            int targetIdx = _lanImages.IndexOf(vm);
            var anchor = _lanSelectionAnchor ?? _lanImages.FirstOrDefault(x => x.IsSelected);
            int anchorIdx = anchor != null ? _lanImages.IndexOf(anchor) : -1;
            if (anchorIdx < 0) anchorIdx = targetIdx;
            if (!ctrl)
            {
                foreach (var it in _lanImages) it.IsSelected = false;
            }
            int from = Math.Min(anchorIdx, targetIdx);
            int to = Math.Max(anchorIdx, targetIdx);
            for (int i = from; i <= to && i < _lanImages.Count; i++)
                _lanImages[i].IsSelected = true;
            if (_lanSelectionAnchor == null) _lanSelectionAnchor = vm;
        }
        else if (ctrl)
        {
            vm.IsSelected = !vm.IsSelected;
            _lanSelectionAnchor = vm;
        }
        else
        {
            foreach (var it in _lanFolderItems) it.IsSelected = false;
            foreach (var it in _lanImages)
                if (it != vm) it.IsSelected = false;
            vm.IsSelected = true;
            _lanSelectionAnchor = vm;
        }

        UpdateLanSelectionCount();
        e.Handled = true;
    }

    private void LanImageCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not LanImageViewModel vm) return;
        if (vm.IsFolder)
        {
            foreach (var it in _lanFolderItems) it.IsSelected = it == vm;
            foreach (var it in _lanImages) it.IsSelected = false;
            UpdateLanSelectionCount();
            return;
        }
        if (!vm.IsSelected)
        {
            foreach (var it in _lanImages) it.IsSelected = false;
            vm.IsSelected = true;
            UpdateLanSelectionCount();
        }
    }

    private void UpdateLanSelectionCount()
    {
        var selFolder = _lanFolderItems.FirstOrDefault(x => x.IsSelected);
        if (selFolder != null)
        {
            LanSelectedText.Text = $"已选文件夹：{selFolder.DisplayName}";
            LanSelectedText.Visibility = Visibility.Visible;
            return;
        }
        int count = _lanImages.Count(x => x.IsSelected);
        LanSelectedText.Text = count > 0 ? $"已选 {count} 张" : string.Empty;
        LanSelectedText.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- LAN box-selection (drag rectangle across cards) ---
    private Point _lanBoxStart;
    private bool _lanBoxSelecting;
    private bool _lanDidBoxDrag;

    private void LanGridViewHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsOverScrollBar(e.OriginalSource as DependencyObject)) return;
        if (_lanImages.Count == 0) return;
        _lanBoxStart = e.GetPosition(LanGridViewHost);
        _lanBoxSelecting = true;
        _lanDidBoxDrag = false;
    }

    private void LanGridViewHost_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_lanBoxSelecting || e.LeftButton != MouseButtonState.Pressed) return;
        Point cur = e.GetPosition(LanGridViewHost);
        double dx = Math.Abs(cur.X - _lanBoxStart.X);
        double dy = Math.Abs(cur.Y - _lanBoxStart.Y);
        if (!_lanDidBoxDrag && dx < 6 && dy < 6) return;

        if (!_lanDidBoxDrag)
        {
            _lanDidBoxDrag = true;
            LanSelectionRect.Visibility = Visibility.Visible;
            LanGridViewHost.CaptureMouse();
        }

        double x = Math.Min(_lanBoxStart.X, cur.X);
        double y = Math.Min(_lanBoxStart.Y, cur.Y);
        Canvas.SetLeft(LanSelectionRect, x);
        Canvas.SetTop(LanSelectionRect, y);
        LanSelectionRect.Width = dx;
        LanSelectionRect.Height = dy;

        var selBox = new Rect(x, y, dx, dy);
        for (int r = 0; r < _lanGridRows.Count; r++)
        {
            if (LanGridRowsListBox.ItemContainerGenerator.ContainerFromIndex(r) is not ListBoxItem rowContainer)
                continue;
            Point rowPos = rowContainer.TransformToAncestor(LanGridViewHost).Transform(new Point(0, 0));
            var rowRect = new Rect(rowPos, new Size(rowContainer.ActualWidth, rowContainer.ActualHeight));
            if (!selBox.IntersectsWith(rowRect))
            {
                foreach (var vm in _lanGridRows[r]) vm.IsSelected = false;
                continue;
            }
            var rowItems = _lanGridRows[r];
            for (int c = 0; c < rowItems.Count; c++)
            {
                if (rowItems[c].IsFolder)
                {
                    rowItems[c].IsSelected = false;
                    continue;
                }
                double stride = LanCardWidth + 10;
                double cardX = rowPos.X + c * stride + 5;
                var cardRect = new Rect(cardX, rowPos.Y + 5, LanCardWidth, LanCardHeight);
                rowItems[c].IsSelected = selBox.IntersectsWith(cardRect);
            }
        }
        UpdateLanSelectionCount();
    }

    private void LanGridViewHost_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_lanBoxSelecting) return;
        _lanBoxSelecting = false;
        LanSelectionRect.Visibility = Visibility.Collapsed;
        if (_lanDidBoxDrag)
        {
            LanGridViewHost.ReleaseMouseCapture();
            UpdateLanSelectionCount();
            e.Handled = true;
        }
    }

    private void OpenRemoteDetail(LanImageViewModel vm)
    {
        if (_activeLanSource == null) return;
        var entries = _lanImages.Select(x => x.Entry).ToList();
        int idx = _lanImages.IndexOf(vm);
        if (idx < 0) return;

        var detail = new ImageDetailWindow(_activeLanSource, entries, idx, _remoteService, _manager, _db);
        if (IsVisible) detail.Owner = this;
        detail.LibraryChanged += async (_, _) =>
        {
            RefreshLeftFolders(_selectedFolderId);
            RefreshLibrary();
            _manager.RefreshAllPlaylists();
            var srcVm = _lanSources.FirstOrDefault(x => x.Config.Id == _activeLanSource.Id);
            await LoadRemoteGridForSourceAsync(_activeLanSource, srcVm);
        };
        var targetMon = GetCurrentMonitor();
        if (targetMon != null)
            detail.ShowOnMonitor(targetMon);
        else
            detail.Show();
    }

    private void LanImageCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.ContextMenu == null || fe.DataContext is not LanImageViewModel vm)
            return;

        var menu = fe.ContextMenu;
        menu.Items.Clear();

        if (vm.IsFolder)
        {
            var openDirMi = new MenuItem { Header = "📂 打开文件夹" };
            openDirMi.Click += async (_, _) => await NavigateToLanDirectoryAsync(vm.Entry.RemotePathOrUrl);
            menu.Items.Add(openDirMi);

            var addSourceMi = new MenuItem { Header = "➕ 设为壁纸文件夹" };
            addSourceMi.Click += (_, _) =>
            {
                var newCfg = new RemoteSourceConfig
                {
                    Name = vm.DisplayName,
                    Kind = vm.Source.Kind,
                    Address = vm.Entry.RemotePathOrUrl,
                    Username = vm.Source.Username,
                    Password = vm.Source.Password,
                    IncludeSubfolders = LanIncludeSubfoldersCheck.IsChecked == true
                };
                string normNew = NormalizeRemotePath(newCfg.Address, newCfg.Kind);
                if (_lanSources.Any(x => x.Config.Kind == newCfg.Kind &&
                    string.Equals(NormalizeRemotePath(x.Config.Address, x.Config.Kind), normNew, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowToast($"「{vm.DisplayName}」已在远程壁纸文件夹列表中", ToastKind.Info);
                    return;
                }
                _manager.Settings.RemoteSources.Add(newCfg);
                _manager.SaveSettings();
                var addedVm = new LanSourceViewModel(newCfg);
                _lanSources.Add(addedVm);
                LanSourcePickerCombo.ItemsSource = null;
                LanSourcePickerCombo.ItemsSource = _lanSources;
                _manager.RefreshAllPlaylists();
                ShowToast($"已添加远程壁纸文件夹：{vm.DisplayName}", ToastKind.Success);
            };
            menu.Items.Add(addSourceMi);

            menu.Items.Add(new Separator());
            var delDirMi = new MenuItem { Header = "🗑 删除远程文件夹" };
            delDirMi.Click += async (_, _) => await DeleteRemoteDirectoryWithConfirmAsync(vm.Source, vm.Entry.RemotePathOrUrl);
            menu.Items.Add(delDirMi);
            return;
        }

        var detailMi = new MenuItem { Header = "大图浏览" };
        detailMi.Click += (_, _) => OpenRemoteDetail(vm);
        menu.Items.Add(detailMi);

        var applyMi = new MenuItem { Header = "设为主屏壁纸" };
        applyMi.Click += async (_, _) => await ApplyLanItemAsync(vm);
        menu.Items.Add(applyMi);

        var dlMenu = new MenuItem { Header = "快捷下载到本地..." };
        var autoDl = new MenuItem { Header = "按默认下载策略保存" };
        autoDl.Click += async (_, _) => await DownloadLanItemAsync(vm, null);
        dlMenu.Items.Add(autoDl);
        dlMenu.Items.Add(new Separator());

        foreach (var f in _db.GetFolders().Where(x => x.SourceKind == SourceKind.Local))
        {
            var sub = new MenuItem { Header = f.DisplayName };
            sub.Click += async (_, _) => await DownloadLanItemAsync(vm, f.Path);
            dlMenu.Items.Add(sub);
        }
        menu.Items.Add(dlMenu);

        if (vm.Source.Kind == SourceKind.RemoteSmb)
        {
            menu.Items.Add(new Separator());
            var moveSmbMi = new MenuItem { Header = "移动到远程其他文件夹..." };
            moveSmbMi.Click += async (_, _) => await MoveRemoteSmbItemAsync(vm);
            menu.Items.Add(moveSmbMi);
        }

        var selected = _lanImages.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0) selected.Add(vm);
        menu.Items.Add(new Separator());
        var delRemoteMi = new MenuItem { Header = selected.Count > 1 ? $"删除选中的 {selected.Count} 个远程文件" : "删除远程文件" };
        delRemoteMi.Click += async (_, _) => await DeleteRemoteItemsAsync(selected);
        menu.Items.Add(delRemoteMi);
    }

    private async Task DownloadLanItemAsync(LanImageViewModel vm, string? specificDir)
    {
        var saved = specificDir == null
            ? await _remoteService.DownloadToLocalAsync(vm.Source, vm.Entry, _manager.Settings.RemoteDownloadPolicy, _manager.Settings.RemoteDownloadTargetFolder, _db)
            : await _remoteService.DownloadToSpecificDirectoryAsync(vm.Source, vm.Entry, specificDir, _db);

        RefreshLeftFolders(_selectedFolderId);
        RefreshLibrary();
        _manager.RefreshAllPlaylists();
        LanStatusText.Text = saved != null ? $"已下载到本地：{saved.FilePath}" : "下载完成";
    }

    private async Task ApplyLanItemAsync(LanImageViewModel vm)
    {
        var primary = _manager.Units.Values.FirstOrDefault(u => u.Display.IsPrimary) ?? _manager.Units.Values.FirstOrDefault();
        if (primary == null) return;

        if (_manager.Settings.AutoDownloadRemoteWallpaper)
        {
            var saved = await _remoteService.DownloadToLocalAsync(
                vm.Source, vm.Entry, _manager.Settings.RemoteDownloadPolicy,
                _manager.Settings.RemoteDownloadTargetFolder, _db);
            if (saved != null)
            {
                _manager.SetWallpaperOnMonitor(primary.Display.DeviceName, saved);
                RefreshLeftFolders(_selectedFolderId);
                RefreshLibrary();
                _manager.RefreshAllPlaylists();
            }
        }
        else
        {
            byte[] bytes = await _remoteService.FetchBytesAsync(vm.Source, vm.Entry.RemotePathOrUrl);
            await _manager.SetRemoteBytesOnMonitorAsync(primary.Display.DeviceName, bytes);
            LanStatusText.Text = $"已从网络流直接应用壁纸（未落地缓存）：{vm.Entry.FileName}";
        }
    }

    private async Task MoveRemoteSmbItemAsync(LanImageViewModel vm)
    {
        using var dlg = new WinForms.FolderBrowserDialog { Description = "选择移动目标文件夹" };
        if (dlg.ShowDialog() != WinForms.DialogResult.OK) return;
        try
        {
            string dest = Path.Combine(dlg.SelectedPath, vm.Entry.FileName);
            File.Move(vm.Entry.RemotePathOrUrl, dest);
            _lanImages.Remove(vm);
            RebuildLanGridRows();
            LanStatusText.Text = $"已移动远程文件到：{dest}";
        }
        catch (Exception ex)
        {
            LanStatusText.Text = $"移动失败：{ex.Message}";
        }
        await Task.CompletedTask;
    }

    private Task DeleteRemoteSmbItemAsync(LanImageViewModel vm) => DeleteRemoteItemsAsync([vm]);

    private async Task DeleteRemoteItemsAsync(List<LanImageViewModel> items)
    {
        if (items.Count == 0) return;
        string detail = items.Count == 1
            ? $"即将永久删除以下远程文件：\n{items[0].Entry.RemotePathOrUrl}"
            : $"即将永久删除选中的 {items.Count} 个远程文件，例如：\n{items[0].Entry.RemotePathOrUrl}";
        if (!await ShowDeleteConfirmAsync("确认删除远程文件", detail))
            return;

        int added = 0;
        foreach (var vm in items)
        {
            string key = $"{vm.Source.Id}|{vm.Entry.RemotePathOrUrl}";
            if (_remoteQueuedKeys.Add(key))
            {
                _remoteDeleteQueue.Enqueue(vm);
                added++;
            }
        }
        if (added == 0) return;

        _remoteDeleteTotal += added;
        LanDeleteProgressBar.Maximum = Math.Max(1, _remoteDeleteTotal);
        LanDeleteProgressBar.Visibility = Visibility.Visible;
        if (_remoteDeleteRunning)
        {
            LanStatusText.Text = $"已追加 {added} 个，正在删除远程 ({_remoteDeleteDone + _remoteDeleteFail}/{_remoteDeleteTotal})...";
            return;
        }

        _remoteDeleteRunning = true;
        try
        {
            while (_remoteDeleteQueue.Count > 0)
            {
                var vm = _remoteDeleteQueue.Dequeue();
                string key = $"{vm.Source.Id}|{vm.Entry.RemotePathOrUrl}";
                int currentIdx = _remoteDeleteDone + _remoteDeleteFail + 1;
                LanStatusText.Text = $"正在删除远程 ({currentIdx}/{_remoteDeleteTotal})：{vm.Entry.RemotePathOrUrl}";
                try
                {
                    bool ok = await _remoteService.DeleteRemoteFileAsync(vm.Source, vm.Entry.RemotePathOrUrl);
                    if (ok)
                    {
                        _remoteService.RemoveFromListCache(vm.Source, vm.Entry.RemotePathOrUrl);
                        _lanImages.Remove(vm);
                        if (_lanSelectionAnchor == vm) _lanSelectionAnchor = null;
                        _remoteDeleteDone++;
                    }
                    else
                    {
                        _remoteDeleteFail++;
                    }
                }
                catch
                {
                    _remoteDeleteFail++;
                }
                _remoteQueuedKeys.Remove(key);
                LanDeleteProgressBar.Maximum = Math.Max(1, _remoteDeleteTotal);
                LanDeleteProgressBar.Value = _remoteDeleteDone + _remoteDeleteFail;
            }

            if (_remoteDeleteDone > 0)
            {
                RebuildLanGridRows();
                UpdateLanSelectionCount();
            }

            string msg = _remoteDeleteFail == 0
                ? $"已删除 {_remoteDeleteDone} 个远程文件"
                : $"已删除 {_remoteDeleteDone} 个远程文件，{_remoteDeleteFail} 个失败（可能无权限或文件不存在）";
            LanStatusText.Text = msg;
            ShowToast(msg);
        }
        finally
        {
            LanDeleteProgressBar.Visibility = Visibility.Collapsed;
            LanDeleteProgressBar.Value = 0;
            _remoteDeleteTotal = 0;
            _remoteDeleteDone = 0;
            _remoteDeleteFail = 0;
            _remoteDeleteRunning = false;
        }
    }

    private void LanPolicyChanged(object sender, RoutedEventArgs e) => SaveLanPolicy();
    private void SaveLanPolicyBtn_Click(object sender, RoutedEventArgs e) => SaveLanPolicy();

    private void SaveLanPolicy()
    {
        if (!IsLoaded) return;
        _manager.Settings.AutoDownloadRemoteWallpaper = LanAutoDownloadCheck.IsChecked == true;
        _manager.Settings.RemoteDownloadTargetFolder = string.IsNullOrWhiteSpace(LanCustomFolderBox.Text) ? null : LanCustomFolderBox.Text.Trim();
        if (LanDownloadPolicyCombo.SelectedItem is ComboBoxItem cbi &&
            Enum.TryParse<RemoteDownloadPolicy>(cbi.Tag?.ToString(), out var pol))
            _manager.Settings.RemoteDownloadPolicy = pol;
        _manager.SaveSettings();
    }

    private static void ApplyStartupRegistry(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            const string appName = "WallpaperAutoer";
            if (enable)
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue(appName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(appName, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
}
