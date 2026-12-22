using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using WallpaperAutoer.App.Services;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Playback;
using WallpaperAutoer.Core.Services;
using Wpf.Ui.Controls;

namespace WallpaperAutoer.App.Windows;

public partial class FloatingWidgetWindow : Window
{
    private static readonly SolidColorBrush DarkBgBrush = CreateFrozenBrush(28, 31, 38);
    private static readonly SolidColorBrush DarkFgBrush = CreateFrozenBrush(242, 244, 248);
    private static readonly SolidColorBrush LightBgBrush = CreateFrozenBrush(244, 246, 250);
    private static readonly SolidColorBrush LightFgBrush = CreateFrozenBrush(26, 28, 34);
    private static readonly SolidColorBrush DarkBorderBrush = CreateFrozenBrush(42, 255, 255, 255);
    private static readonly SolidColorBrush LightBorderBrush = CreateFrozenBrush(45, 0, 0, 0);
    private static readonly SolidColorBrush ProgressDarkBrush = CreateFrozenBrush(46, 96, 205, 255);
    private static readonly SolidColorBrush ProgressLightBrush = CreateFrozenBrush(40, 0, 120, 212);
    private static readonly SolidColorBrush TransDarkBrush = CreateFrozenBrush(92, 96, 205, 255);
    private static readonly SolidColorBrush TransLightBrush = CreateFrozenBrush(80, 0, 120, 212);
    private static readonly SolidColorBrush BufferBrush = CreateFrozenBrush(245, 158, 11);
    private static readonly SolidColorBrush GlassPanelBrush = CreateFrozenBrush(35, 40, 50);
    private static readonly SolidColorBrush GlassBorderBrush = CreateFrozenBrush(58, 66, 80);
    private static readonly SolidColorBrush GlassPrimaryBrush = CreateFrozenBrush(245, 247, 251);
    private static readonly SolidColorBrush GlassSecondaryBrush = CreateFrozenBrush(170, 180, 196);
    private static readonly SolidColorBrush GlassBadgeBrush = CreateFrozenBrush(46, 66, 93);
    private static readonly SolidColorBrush GlassAccentBrush = CreateFrozenBrush(120, 200, 255);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static SolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }

    private readonly MonitorManager _manager;
    private readonly MonitorSession _session;
    private readonly WidgetState _state;
    private readonly DispatcherTimer _uiTimer;
    private readonly ScaleTransform _countdownScale = new(0, 1);

    private bool _cachedIsDark = true;
    private bool _themeInitialized;
    private bool? _globalThemeOverride; // null = use widget's own ThemeMode setting

    private MonitorDisplayInfo _display;
    private bool _isShown;
    private bool _isBuffering;
    private double _bufferProgress;
    private DateTime _previewUntilUtc = DateTime.MinValue;
    private bool _lastShouldShow;
    private bool _confirmOpen;
    private string? _bufferMessage;
    private bool InteractionOpen => _confirmOpen ||
        (QuickSourcePopup != null && QuickSourcePopup.IsOpen) ||
        (MoveTargetPopup != null && MoveTargetPopup.IsOpen);

    private int _targetPhysX;
    private int _targetPhysY;

    public bool IsUserVisible { get; private set; } = true;
    public bool IsWidgetShown => _isShown;

    public FloatingWidgetWindow(
        MonitorManager manager,
        MonitorSession session,
        MonitorDisplayInfo display,
        WidgetState state)
    {
        _manager = manager;
        _session = session;
        _display = display;
        _state = state;
        IsUserVisible = state.IsVisible;

        InitializeComponent();
        CountdownProgressBar.RenderTransformOrigin = new Point(0, 0.5);
        CountdownProgressBar.RenderTransform = _countdownScale;
        ComputeTargetPhysicalPosition();
        SyncFromSession();

        _session.StateChanged += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            SyncFromSession();
            UpdateTempSourceIndicator();
        });

        _uiTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _uiTimer.Tick += (_, _) => UpdateCountdownProgress();

        ApplyTheme(refreshSystemTheme: true);
        ApplyWidgetStyle();
        UpdateTempSourceIndicator();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                style = (style & ~(WS_CAPTION | WS_BORDER | WS_DLGFRAME | WS_THICKFRAME)) | unchecked((int)WS_POPUP);
                SetWindowLong(hwnd, GWL_STYLE, style);

                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);

                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

                ApplyWin11BorderlessRoundCorners(hwnd);
            }
        };

        DpiChanged += (_, _) =>
        {
            ComputeTargetPhysicalPosition();
            if (_isShown) ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
        };

        // Re-center when the widget size changes (e.g. 296 -> 340 after a UI update).
        SizeChanged += (_, _) =>
        {
            ComputeTargetPhysicalPosition();
            if (_isShown) ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
        };

        Loaded += (_, _) =>
        {
            ApplyTheme(refreshSystemTheme: false);
            UpdateLayout();
            ComputeTargetPhysicalPosition();
            if (_isShown) ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
            SyncFromSession();
        };
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General)
            Dispatcher.InvokeAsync(() =>
            {
                ApplyTheme(refreshSystemTheme: true);
                ApplyWidgetStyle();
            });
    }

    private static void ApplyWin11BorderlessRoundCorners(IntPtr hwnd)
    {
        try
        {
            int cornerPref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));
            uint noBorder = 0xFFFFFFFE; // DWMWA_COLOR_NONE
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, sizeof(uint));
        }
        catch { }
    }

    public void ApplyTheme(bool refreshSystemTheme = false)
    {
        if (refreshSystemTheme || !_themeInitialized)
        {
            _cachedIsDark = _globalThemeOverride ?? (_state.ThemeMode switch
            {
                WidgetThemeMode.Dark => true,
                WidgetThemeMode.Light => false,
                _ => !IsSystemLightTheme()
            });
            _themeInitialized = true;
        }

        if (_cachedIsDark)
        {
            Foreground = DarkFgBrush;
            Background = DarkBgBrush;
            ExpandedBar.Background = DarkBgBrush;
            ExpandedBar.BorderThickness = new Thickness(0);
        }
        else
        {
            Foreground = LightFgBrush;
            Background = LightBgBrush;
            ExpandedBar.Background = LightBgBrush;
            ExpandedBar.BorderThickness = new Thickness(0);
        }
    }

    /// <summary>Apply the user-selectable widget style (dark glass or system Fluent).</summary>
    public void ApplyWidgetStyle()
    {
        try
        {
            bool glass = string.Equals(_manager.Settings.WidgetStyle, "DarkGlass", StringComparison.OrdinalIgnoreCase);
            Brush Find(string key, Brush fallback) =>
                Application.Current?.TryFindResource(key) as Brush ?? fallback;

            var panel = glass ? GlassPanelBrush : Find("CardBackgroundFillColorDefaultBrush", LightBgBrush);
            var border = glass ? GlassBorderBrush : Find("CardStrokeColorDefaultBrush", LightBorderBrush);
            var primary = glass ? GlassPrimaryBrush : Find("TextFillColorPrimaryBrush", LightFgBrush);
            var secondary = glass ? GlassSecondaryBrush : Find("TextFillColorSecondaryBrush", LightFgBrush);
            var accent = glass ? GlassAccentBrush : Find("AccentFillColorDefaultBrush", GlassAccentBrush);

            Background = panel;
            Foreground = primary;
            ExpandedBar.Background = panel;
            ExpandedBar.BorderThickness = new Thickness(0);
            ExpandedBar.CornerRadius = new CornerRadius(0);
            FolderTypeText.Foreground = accent;
            PreloadQueueBadge.Foreground = accent;
            PresetNameRun.Foreground = primary;
            FolderPathRun.Foreground = secondary;
            FileMetaText.Foreground = primary;
            WallpaperInfoText.Foreground = secondary;
            ConfirmText.Foreground = primary;
        }
        catch { }
    }

    private void SetDwmBorderColor(uint bgrColor)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                DwmSetWindowAttribute(hwnd, 34, ref bgrColor, sizeof(uint));
        }
        catch { }
    }

    private static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// After a monitor hot-plug / layout change the saved Custom position (absolute
    /// physical coords) may now point outside the current screen. Re-anchor it to a
    /// valid preset so the widget always lands inside the visible work area.
    /// </summary>
    public void RepositionAfterLayoutChange()
    {
        var (w, h) = GetPhysicalSize();
        if (_state.PositionPreset == "Custom")
        {
            bool stillValid = _state.Left >= _display.WorkLeft && _state.Left <= _display.WorkRight - w &&
                              _state.Top >= _display.WorkTop && _state.Top <= _display.WorkBottom - h;
            if (!stillValid)
            {
                // Old absolute coords no longer fit this layout — fall back to default anchor.
                _state.PositionPreset = "BottomCenter";
                _state.Left = -1;
                _state.Top = -1;
            }
        }
        ComputeTargetPhysicalPosition();
        if (_isShown) ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
        _manager.SaveSettings();
    }

    public void UpdateDisplay(MonitorDisplayInfo display)
    {
        _display = display;
        ComputeTargetPhysicalPosition();
        if (_isShown) ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
    }

    public void ApplyPositionPreset(string presetKey)
    {
        _state.PositionPreset = presetKey;
        ComputeTargetPhysicalPosition();
        if (_isShown) ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
        _manager.SaveSettings();
    }

    public void ApplyThemeMode(WidgetThemeMode mode)
    {
        _state.ThemeMode = mode;
        ApplyTheme(refreshSystemTheme: true);
        _manager.SaveSettings();
    }

    /// <summary>Apply the app-wide theme to this widget (global setting takes precedence).</summary>
    public void ApplyGlobalTheme(bool isDark)
    {
        _globalThemeOverride = isDark;
        ApplyTheme(refreshSystemTheme: true);
        ApplyWidgetStyle();
    }

    public bool IsPointInHoverZone(int physX, int physY) => IsCursorInWidgetHoverZone(physX, physY);

    public void PreviewBriefly(TimeSpan duration)
    {
        _previewUntilUtc = DateTime.UtcNow + duration;
        ComputeTargetPhysicalPosition();
        ShowAnimated();
    }

    public void SetUserVisible(bool visible)
    {
        IsUserVisible = visible;
        _state.IsVisible = visible;
        _manager.SaveSettings();
        if (!visible)
        {
            CloseWidgetOverlays();
            HideAnimated();
        }
    }

    public void ForceCollapse()
    {
        CloseWidgetOverlays();
        HideAnimated();
    }

    public void EvaluateDesktopHover(
        bool fullscreenActive,
        int cursorPhysX,
        int cursorPhysY,
        bool cursorOnDesktop)
    {
        if (!IsUserVisible || fullscreenActive)
        {
            if (_isShown) HideAnimated();
            return;
        }

        bool inHoverZone = cursorOnDesktop && IsCursorInWidgetHoverZone(cursorPhysX, cursorPhysY);
        bool shouldShow = DateTime.UtcNow < _previewUntilUtc || inHoverZone || InteractionOpen;

        if (shouldShow != _lastShouldShow)
        {
            _lastShouldShow = shouldShow;
            WallpaperAutoer.Core.Services.AppLogger.Info("WidgetHover",
                $"{_display.DeviceName} show={shouldShow} inZone={inHoverZone} cursorOnDesktop={cursorOnDesktop} cursor=({cursorPhysX},{cursorPhysY}) widget=({_targetPhysX},{_targetPhysY}) shown={_isShown}");
        }

        if (shouldShow)
        {
            if (!_isShown || !IsVisible)
                ShowAnimated();
        }
        else
        {
            if (_isShown) HideAnimated();
        }
    }

    private (int W, int H) GetPhysicalSize()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out RECT rc) && rc.Right > 10 && rc.Bottom > 10)
        {
            return (rc.Right - rc.Left, rc.Bottom - rc.Top);
        }
        return ((int)Math.Round(Width * _display.DpiScale), (int)Math.Round(Height * _display.DpiScale));
    }

    private static bool IsCursorInOpenPopup(Popup? popup, int physX, int physY)
    {
        if (popup == null || !popup.IsOpen || popup.Child is not UIElement element)
            return false;
        try
        {
            var hwnd = (HwndSource.FromVisual(element) as HwndSource)?.Handle ?? IntPtr.Zero;
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT rc))
                return physX >= rc.Left && physX <= rc.Right && physY >= rc.Top && physY <= rc.Bottom;
            var origin = element.PointToScreen(new Point(0, 0));
            var size = element.RenderSize;
            return physX >= origin.X && physX <= origin.X + size.Width &&
                   physY >= origin.Y && physY <= origin.Y + size.Height;
        }
        catch
        {
            return false;
        }
    }

    // --- Global outside-click hook: closes widget menus when the user clicks elsewhere. ---
    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    private static LowLevelMouseProc? _mouseHookProc;
    private static IntPtr _mouseHookHandle;
    private static int _mouseHookRefs;

    private static void AttachOutsideClickHook()
    {
        try
        {
            if (_mouseHookHandle == IntPtr.Zero)
            {
                _mouseHookProc ??= OnLowLevelMouse;
                _mouseHookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, GetModuleHandle(null), 0);
            }
            if (_mouseHookHandle != IntPtr.Zero) Interlocked.Increment(ref _mouseHookRefs);
        }
        catch { }
    }

    private static void DetachOutsideClickHook()
    {
        try
        {
            if (_mouseHookHandle != IntPtr.Zero && Interlocked.Decrement(ref _mouseHookRefs) <= 0)
            {
                UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
                _mouseHookRefs = 0;
            }
        }
        catch { }
    }

    private static IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)WM_LBUTTONDOWN)
        {
            try
            {
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                foreach (var w in Application.Current.Windows.OfType<FloatingWidgetWindow>())
                    w.CloseOverlaysIfOutside(info.Pt.X, info.Pt.Y);
            }
            catch { }
        }
        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private void CloseOverlaysIfOutside(int x, int y)
    {
        if (!InteractionOpen) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        bool inWidget = hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT own) &&
                        x >= own.Left && x <= own.Right && y >= own.Top && y <= own.Bottom;
        bool inMenu = IsCursorInOpenPopup(QuickSourcePopup, x, y) || IsCursorInOpenPopup(MoveTargetPopup, x, y);
        if (!inWidget && !inMenu)
            Dispatcher.InvokeAsync(CloseWidgetOverlays);
    }

    private bool IsCursorInWidgetHoverZone(int physX, int physY)
    {
        if (physX < _display.Left || physX >= _display.Right || physY < _display.Top || physY >= _display.Bottom)
            return false;

        var (w, h) = GetPhysicalSize();
        int pad = (int)Math.Round(8 * _display.DpiScale);

        return physX >= _targetPhysX - pad && physX <= _targetPhysX + w + pad &&
               physY >= _targetPhysY - pad && physY <= _targetPhysY + h + pad;
    }

    private void ComputeTargetPhysicalPosition()
    {
        var (w, h) = GetPhysicalSize();
        int marginX = (int)Math.Round(20 * _display.DpiScale);
        int marginY = (int)Math.Round(16 * _display.DpiScale);

        if (_state.PositionPreset == "Custom" && _state.Left >= 0 && _state.Top >= 0)
        {
            _targetPhysX = Math.Clamp((int)Math.Round(_state.Left), _display.WorkLeft, _display.WorkRight - w);
            _targetPhysY = Math.Clamp((int)Math.Round(_state.Top), _display.WorkTop, _display.WorkBottom - h);
            return;
        }

        // Position strictly inside rcWork so taskbar NEVER overlaps the widget at any DPI
        (_targetPhysX, _targetPhysY) = _state.PositionPreset switch
        {
            "TopCenter" => (_display.WorkLeft + (_display.WorkWidth - w) / 2, _display.WorkTop + marginY),
            "TopLeft" => (_display.WorkLeft + marginX, _display.WorkTop + marginY),
            "TopRight" => (_display.WorkRight - w - marginX, _display.WorkTop + marginY),
            "BottomLeft" => (_display.WorkLeft + marginX, _display.WorkBottom - h - marginY),
            "BottomRight" => (_display.WorkRight - w - marginX, _display.WorkBottom - h - marginY),
            _ => (_display.WorkLeft + (_display.WorkWidth - w) / 2, _display.WorkBottom - h - marginY)
        };
    }

    private void ApplyPhysicalPosition(int x, int y)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private void ShowAnimated()
    {
        if (_isShown && IsVisible) return;

        _isShown = true;
        if (!_uiTimer.IsEnabled)
        {
            SyncFromSession();
            _uiTimer.Start();
        }
        UpdateCountdownProgress();

        if (!IsVisible)
        {
            ComputeTargetPhysicalPosition();
            Left = _targetPhysX / _display.DpiScale;
            Top = _targetPhysY / _display.DpiScale;
            Show();
            ComputeTargetPhysicalPosition();
            ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
        }
        else
        {
            ComputeTargetPhysicalPosition();
            ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
        }
    }

    private void HideAnimated()
    {
        if (!_isShown && !IsVisible) return;
        _isShown = false;
        _uiTimer.Stop();
        if (IsVisible)
            Hide();
    }

    private void SyncFromSession()
    {
        PlayPauseIcon.Symbol = _session.IsPaused ? SymbolRegular.Play20 : SymbolRegular.Pause20;
        UpdateCountdownProgress();
    }

    private void InnerClipGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        InnerClipGrid.Clip = null;
    }

    public void SetBuffering(bool buffering, string? message = null, double? progress = null)
    {
        if (!buffering)
        {
            _bufferProgress = 0;
            _bufferMessage = null;
            if (_isBuffering)
            {
                _isBuffering = false;
                LoadingProgressBar.Visibility = Visibility.Collapsed;
                LoadingProgressBar.Width = 0;
            }
            UpdateTempSourceIndicator();
            if (!_isShown && _uiTimer.IsEnabled) _uiTimer.Stop();
            UpdateCountdownProgress();
            return;
        }

        _bufferMessage = string.IsNullOrWhiteSpace(message) ? "正在加载远程壁纸..." : message;
        if (!_isBuffering)
            _bufferProgress = progress ?? 0.05;
        else if (progress.HasValue)
            _bufferProgress = Math.Clamp(progress.Value, 0.0, 1.0);

        _isBuffering = true;
        LoadingProgressBar.Visibility = Visibility.Visible;
        if (!_uiTimer.IsEnabled) _uiTimer.Start();
        UpdateTempSourceIndicator();
        UpdateCountdownProgress();
    }

    public void RefreshInfo() => UpdateTempSourceIndicator();

    /// <summary>Show a short status message in the widget's bottom-right info area.</summary>
    public void ShowMessage(string message) => ShowBriefMessage(message);

    private void UpdateTempSourceIndicator()
    {
        if (_briefMessageActive) return; // 错误提示优先，不被来源信息覆盖
        var item = _session.CurrentItem;
        string? tempName = _session.TemporarySourceName;

        bool fileOps = item != null && item.SourceKind is SourceKind.Local or SourceKind.RemoteSmb or SourceKind.RemoteWebDav;
        FavoriteBtn.IsEnabled = item != null;
        MoveFileBtn.IsEnabled = fileOps;
        DeleteFileBtn.IsEnabled = fileOps;
        SetFavoriteIcon(item?.IsFavorite == true);
        FavoriteBtn.ToolTip = item?.IsFavorite == true ? "取消收藏当前壁纸" : "收藏当前壁纸";

        string kind = item?.SourceKind switch
        {
            SourceKind.RemoteSmb => "SMB",
            SourceKind.RemoteWebDav => "WebDAV",
            SourceKind.Wallhaven => "Wallhaven",
            _ => "本地"
        };
        string folderPath = item?.SourceKind switch
        {
            SourceKind.Local => Path.GetDirectoryName(item.FilePath) ?? tempName ?? "",
            SourceKind.RemoteSmb or SourceKind.RemoteWebDav => FormatRemoteFolderPath(item, tempName),
            _ => tempName ?? item?.ContentHash ?? "预设列表"
        };
        string presetName = _session.IsTemporarySourceView
            ? "临时"
            : (_session.Preset?.Name ?? "默认预设");
        PresetNameRun.Text = Truncate(presetName, 16);
        PresetNameRun.Visibility = item == null && string.IsNullOrEmpty(tempName)
            ? Visibility.Collapsed : Visibility.Visible;
        FolderTypeText.Text = kind;
        _fullFolderPath = folderPath;
        UpdateFolderPathDisplay();
        TempSourceIndicator.Visibility = string.IsNullOrWhiteSpace(folderPath) && item == null
            ? Visibility.Collapsed : Visibility.Visible;

        if (item == null)
        {
            FileMetaText.Visibility = Visibility.Collapsed;
            WallpaperInfoText.Visibility = Visibility.Collapsed;
            return;
        }

        FileMetaText.Text = item.FileName;
        FileMetaText.Visibility = Visibility.Visible;
        if (_isBuffering)
        {
            WallpaperInfoText.Text = $"{_bufferMessage} {Math.Round(_bufferProgress * 100)}%";
            WallpaperInfoText.Visibility = Visibility.Visible;
            return;
        }

        string size = item.FileSize >= 1024 * 1024
            ? $"{item.FileSize / (1024.0 * 1024.0):F1} MB"
            : $"{Math.Max(1, item.FileSize / 1024):F0} KB";
        string dims = item.Width > 0 && item.Height > 0 ? $"{item.Width}×{item.Height}" : "分辨率未知";
        WallpaperInfoText.Text = $"{dims} · {size}";
        WallpaperInfoText.Visibility = Visibility.Visible;
    }

    private void SetFavoriteIcon(bool isFavorite)
    {
        FavoriteIcon.Symbol = isFavorite ? SymbolRegular.Star24 : SymbolRegular.Star20;
        FavoriteIcon.Foreground = isFavorite ? System.Windows.Media.Brushes.Gold : Foreground;
    }

    private string _fullFolderPath = "";

    private void FolderPathRun_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 1.0)
            UpdateFolderPathDisplay();
    }

    private void UpdateFolderPathDisplay()
    {
        if (string.IsNullOrWhiteSpace(_fullFolderPath))
        {
            FolderPathRun.Text = "";
            return;
        }
        double avail = FolderPathRun.ActualWidth;
        if (avail <= 16)
        {
            FolderPathRun.Text = MiddleTruncate(_fullFolderPath, 32);
            return;
        }
        FolderPathRun.Text = MiddleTruncateToWidth(_fullFolderPath, avail);
    }

    private string MiddleTruncateToWidth(string s, double maxWidth)
    {
        if (MeasurePathWidth(s) <= maxWidth) return s;
        int lo = 4, hi = s.Length - 1, best = 4;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            string candidate = MiddleTruncate(s, mid);
            if (MeasurePathWidth(candidate) <= maxWidth)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return MiddleTruncate(s, best);
    }

    private double MeasurePathWidth(string text)
    {
        var dpi = VisualTreeHelper.GetDpi(FolderPathRun).PixelsPerDip;
        var ft = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(FolderPathRun.FontFamily, FolderPathRun.FontStyle, FolderPathRun.FontWeight, FolderPathRun.FontStretch),
            FolderPathRun.FontSize,
            Brushes.White,
            dpi);
        return ft.Width;
    }

    private string FormatRemoteFolderPath(WallpaperItem item, string? fallbackName)
    {
        string? rawParent = item.SourceKind == SourceKind.RemoteWebDav
            ? GetWebDavParentFolder(item.FilePath)
            : Path.GetDirectoryName(item.FilePath);
        if (string.IsNullOrWhiteSpace(rawParent))
            return fallbackName ?? "";

        string normalizedParent = rawParent.Replace('\\', '/').TrimEnd('/');
        var remoteSrc = _manager.Settings.RemoteSources.FirstOrDefault(s => s.Id == item.ContentHash);
        if (remoteSrc != null && !string.IsNullOrWhiteSpace(remoteSrc.Address))
        {
            string root = Uri.UnescapeDataString(remoteSrc.Address).Replace('\\', '/').TrimEnd('/');
            int lastSlash = root.LastIndexOf('/');
            string rootFolder = lastSlash >= 0 && lastSlash < root.Length - 1
                ? root[(lastSlash + 1)..]
                : (string.IsNullOrWhiteSpace(remoteSrc.Name) ? root : remoteSrc.Name);

            if (normalizedParent.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                string sub = normalizedParent[root.Length..].TrimStart('/');
                return string.IsNullOrEmpty(sub) ? rootFolder : $"{rootFolder}/{sub}";
            }
        }

        // Fallback: strip scheme://host or //server so only folder path remains
        if (Uri.TryCreate(normalizedParent, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
        if (normalizedParent.StartsWith("//", StringComparison.Ordinal))
        {
            var trimmed = normalizedParent.TrimStart('/');
            int slash = trimmed.IndexOf('/');
            if (slash >= 0 && slash < trimmed.Length - 1)
                return trimmed[(slash + 1)..];
        }
        return normalizedParent;
    }

    private static string? GetWebDavParentFolder(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        int idx = url.LastIndexOf('/');
        if (idx <= 8) return Uri.UnescapeDataString(url);
        return Uri.UnescapeDataString(url[..idx]);
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "…");

    /// <summary>Keep the beginning and end of a path visible, ellipsising only the middle.</summary>
    private static string MiddleTruncate(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
        int keep = Math.Max(4, (max - 1) / 2);
        return s[..keep] + "…" + s[^keep..];
    }

    private long _lastQueueBadgeUpdateTicks;

    private void UpdateCountdownProgress()
    {
        // Refresh the remote prefetch queue badge (throttled to ~4Hz).
        long nowTicks = Environment.TickCount64;
        if (nowTicks - _lastQueueBadgeUpdateTicks >= 250)
        {
            _lastQueueBadgeUpdateTicks = nowTicks;
            var (queueReady, queueTotal) = _manager.GetPreloadQueueStatus(_display.DeviceName);
            if (queueTotal > 0)
            {
                PreloadQueueBadge.Text = $"⇣{queueReady}/{queueTotal}";
                PreloadQueueBadge.Visibility = Visibility.Visible;
            }
            else
            {
                PreloadQueueBadge.Visibility = Visibility.Collapsed;
            }
        }

        double trackWidth = Math.Max(0, InnerClipGrid.ActualWidth > 0 ? InnerClipGrid.ActualWidth : ActualWidth);
        if (trackWidth <= 0) return;

        if (_isBuffering)
        {
            WallpaperInfoText.Text = $"{_bufferMessage} {Math.Round(_bufferProgress * 100)}%";
            WallpaperInfoText.Visibility = Visibility.Visible;
            LoadingProgressBar.Background = BufferBrush;
            LoadingProgressBar.Margin = new Thickness(0);
            LoadingProgressBar.Width = trackWidth * Math.Clamp(_bufferProgress, 0.04, 1.0);
        }

        var (isAnimating, animProgress) = _manager.GetTransitionState(_display.DeviceName);
        if (isAnimating)
        {
            CountdownProgressBar.Background = _cachedIsDark ? TransDarkBrush : TransLightBrush;
            if (Math.Abs(CountdownProgressBar.Width - trackWidth) > 0.5)
                CountdownProgressBar.Width = trackWidth;
            _countdownScale.ScaleX = Math.Clamp(animProgress, 0.0, 1.0);
            return;
        }

        if (_session.IsTransitioning)
        {
            // Waiting for image download/decode before the D2D transition animation starts
            CountdownProgressBar.Background = _cachedIsDark ? TransDarkBrush : TransLightBrush;
            if (Math.Abs(CountdownProgressBar.Width - trackWidth) > 0.5)
                CountdownProgressBar.Width = trackWidth;
            _countdownScale.ScaleX = 0.0;
            return;
        }

        CountdownProgressBar.Background = _cachedIsDark ? ProgressDarkBrush : ProgressLightBrush;
        double total = Math.Max(1.0, _session.Preset.DisplayDurationSeconds);
        double rem = _session.RemainingTime.TotalSeconds;
        double ratio = Math.Clamp(1.0 - (rem / total), 0.0, 1.0);
        if (Math.Abs(CountdownProgressBar.Width - trackWidth) > 0.5)
            CountdownProgressBar.Width = trackWidth;
        _countdownScale.ScaleX = ratio;
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isShown) ShowAnimated();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
    }

    private void ExpandedBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        RECT before = default;
        bool hadRect = hwnd != IntPtr.Zero && GetWindowRect(hwnd, out before);
        DragMove();
        // A plain click must not silently switch the widget to "Custom" position.
        if (hadRect && hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT after) &&
            Math.Abs(after.Left - before.Left) + Math.Abs(after.Top - before.Top) < 3)
        {
            SetWindowPos(hwnd, IntPtr.Zero, before.Left, before.Top, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            return;
        }

        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT rc))
        {
            var (w, h) = GetPhysicalSize();
            _targetPhysX = Math.Clamp(rc.Left, _display.WorkLeft, _display.WorkRight - w);
            _targetPhysY = Math.Clamp(rc.Top, _display.WorkTop, _display.WorkBottom - h);
            _state.PositionPreset = "Custom";
            _state.Left = _targetPhysX;
            _state.Top = _targetPhysY;
            _state.DpiScale = _display.DpiScale;
            ApplyPhysicalPosition(_targetPhysX, _targetPhysY);
            _manager.SaveSettings();
        }
    }

    private void CloseWidgetOverlays()
    {
        if (ActionConfirmOverlay != null) ActionConfirmOverlay.Visibility = Visibility.Collapsed;
        _confirmOpen = false;
        if (MoveTargetPopup != null) MoveTargetPopup.IsOpen = false;
        if (QuickSourcePopup != null) QuickSourcePopup.IsOpen = false;
        _previewUntilUtc = DateTime.MinValue;
    }

    private void FavoriteBtn_Click(object sender, RoutedEventArgs e)
    {
        bool fav = _manager.ToggleWidgetFavorite(_display.DeviceName);
        SetFavoriteIcon(fav);
        FavoriteBtn.ToolTip = fav ? "取消收藏当前壁纸" : "收藏当前壁纸";
    }

    private void MoveFileBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = _session.CurrentItem;
        if (item == null) return;
        if (QuickSourcePopup != null) QuickSourcePopup.IsOpen = false;
        var targets = _manager.GetWidgetMoveTargets();
        if (targets.Count == 0)
        {
            ShowBriefMessage("尚未添加本地壁纸文件夹");
            return;
        }
        MoveSourceText.Text = item.FileName;
        MoveTargetList.ItemsSource = targets;
        MoveTargetPopup.PlacementTarget = ExpandedBar;
        MoveTargetPopup.IsOpen = true;
    }

    private void MoveTargetPopup_Opened(object sender, EventArgs e)
    {
        AttachOutsideClickHook();
        ShowAnimated();
    }

    private void MoveTargetPopup_Closed(object sender, EventArgs e)
    {
        DetachOutsideClickHook();
        if (!_isShown && !InteractionOpen) HideAnimated();
    }

    private async void MoveTargetItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: WidgetMoveTarget target })
        {
            MoveTargetPopup.IsOpen = false;
            string? error = await _manager.MoveWidgetWallpaperAsync(_display.DeviceName, target.Path);
            ShowBriefMessage(error ?? $"已移动到：{target.DisplayName}");
        }
    }

    private void DeleteFileBtn_Click(object sender, RoutedEventArgs e)
    {
        var item = _session.CurrentItem;
        if (item == null) return;
        if (QuickSourcePopup != null) QuickSourcePopup.IsOpen = false;
        if (MoveTargetPopup != null) MoveTargetPopup.IsOpen = false;
        ConfirmText.Text = $"确定删除「{Truncate(item.FileName, 14)}」？";
        ActionConfirmOverlay.Visibility = Visibility.Visible;
        _confirmOpen = true;
        ShowAnimated();
    }

    private void CancelDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        ActionConfirmOverlay.Visibility = Visibility.Collapsed;
        _confirmOpen = false;
    }

    private async void ConfirmDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        ActionConfirmOverlay.Visibility = Visibility.Collapsed;
        _confirmOpen = false;
        string? error = await _manager.DeleteWidgetWallpaperAsync(_display.DeviceName);
        if (!string.IsNullOrEmpty(error) || !_isBuffering)
            ShowBriefMessage(error ?? "已删除当前壁纸");
    }

    private bool _briefMessageActive;
    private readonly DispatcherTimer _briefTimer = new(DispatcherPriority.Normal)
    {
        Interval = TimeSpan.FromSeconds(2)
    };

    public void ShowErrorMessage(string message) => ShowBriefMessage(message, 8);

    private void ShowBriefMessage(string message, int seconds = 2)
    {
        _briefMessageActive = true;
        FileMetaText.Visibility = Visibility.Collapsed;
        WallpaperInfoText.Text = message;
        WallpaperInfoText.Visibility = Visibility.Visible;
        _briefTimer.Stop();
        _briefTimer.Interval = TimeSpan.FromSeconds(seconds);
        _briefTimer.Tick -= BriefTimerExpired;
        _briefTimer.Tick += BriefTimerExpired;
        _briefTimer.Start();
        ShowAnimated();
    }

    private void BriefTimerExpired(object? sender, EventArgs e)
    {
        _briefTimer.Stop();
        _briefTimer.Tick -= BriefTimerExpired;
        _briefMessageActive = false;
        UpdateTempSourceIndicator();
    }

    private void FirstBtn_Click(object sender, RoutedEventArgs e) => _session.NavigateFirst();
    private void PrevBtn_Click(object sender, RoutedEventArgs e) => _session.NavigatePrevious();
    private void PlayPauseBtn_Click(object sender, RoutedEventArgs e) => _session.TogglePause();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => _session.NavigateNext();
    private void LastBtn_Click(object sender, RoutedEventArgs e) => _session.NavigateLast();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => _manager.RequestOpenMainWindow(_display);

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        _manager.RequestOpenLibraryFolder(_display, _session.CurrentItem);
    }

    private void QuickSourceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (QuickSourcePopup.IsOpen)
        {
            QuickSourcePopup.IsOpen = false;
            return;
        }
        QuickSourceList.ItemsSource = _manager.GetQuickSources(_display.DeviceName);
        string? cur = _session.TemporarySourceName;
        CurrentSourceText.Text = string.IsNullOrEmpty(cur)
            ? "当前：预设播放列表"
            : $"当前临时来源：{cur}";
        QuickSourcePopup.PlacementTarget = ExpandedBar;
        QuickSourcePopup.IsOpen = true;
    }

    private void QuickSourcePopup_Opened(object sender, EventArgs e)
    {
        AttachOutsideClickHook();
        // Keep the widget visible and fully opaque while the picker is open.
        _previewUntilUtc = DateTime.UtcNow.AddHours(1);
        ShowAnimated();
    }

    private void QuickSourcePopup_Closed(object sender, EventArgs e)
    {
        DetachOutsideClickHook();
        // Release the forced-visible hold so normal hover auto-hide resumes.
        _previewUntilUtc = DateTime.MinValue;
    }

    private async void QuickSourceItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: QuickSourceInfo src })
        {
            QuickSourcePopup.IsOpen = false;
            await _manager.QuickSwitchSourceAsync(_display.DeviceName, src);
        }
    }

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT Pt;
        public int MouseData;
        public int Flags;
        public int Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const uint WS_POPUP = 0x80000000;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_BORDER = 0x00800000;
    private const int WS_DLGFRAME = 0x00400000;
    private const int WS_THICKFRAME = 0x00040000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
}
