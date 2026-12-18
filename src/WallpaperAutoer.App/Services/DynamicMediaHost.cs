using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;

namespace WallpaperAutoer.App.Services;

/// <summary>
/// Hosts hardware-accelerated video (MediaElement) or webpage (WebBrowser) dynamic wallpapers
/// inside the desktop WorkerW layer behind desktop icons and PecoFence.
/// </summary>
public sealed class DynamicMediaHost : IDisposable
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const int WS_CHILD = 0x40000000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private static readonly IntPtr HWND_BOTTOM = new(1);

    private readonly IntPtr _desktopParentHwnd;
    private readonly Window _hostWindow;
    private readonly Grid _rootGrid;
    private readonly MediaElement _media;
    private WebBrowser? _browser;
    private MonitorDisplayInfo _monitor;
    private bool _isVideoActive;
    private bool _isPaused;
    private bool _disposed;

    public bool IsActive => _hostWindow.IsVisible;
    public string? ActiveSource { get; private set; }

    public DynamicMediaHost(IntPtr desktopParentHwnd, MonitorDisplayInfo monitor)
    {
        _desktopParentHwnd = desktopParentHwnd;
        _monitor = monitor;

        _media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Stop,
            Stretch = Stretch.UniformToFill,
            IsMuted = true,
            Volume = 0,
            Visibility = Visibility.Collapsed
        };
        _media.MediaEnded += (_, _) =>
        {
            if (_isVideoActive && !_isPaused && !_disposed)
            {
                _media.Position = TimeSpan.Zero;
                _media.Play();
            }
        };

        _rootGrid = new Grid { Background = new SolidColorBrush(Color.FromRgb(10, 11, 14)) };
        _rootGrid.Children.Add(_media);

        _hostWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            AllowsTransparency = false,
            Background = new SolidColorBrush(Color.FromRgb(10, 11, 14)),
            Content = _rootGrid,
            Left = -32000,
            Top = -32000,
            Width = 100,
            Height = 100
        };
        _hostWindow.SourceInitialized += (_, _) => AttachToDesktopLayer();
    }

    public void ShowVideo(string filePath, FitMode fitMode)
    {
        if (_disposed || !File.Exists(filePath)) return;
        EnsureWindowCreated();

        if (_browser != null)
            _browser.Visibility = Visibility.Collapsed;

        _media.Stretch = fitMode switch
        {
            FitMode.Contain => Stretch.Uniform,
            FitMode.Stretch => Stretch.Fill,
            _ => Stretch.UniformToFill
        };
        _media.Visibility = Visibility.Visible;
        _media.Source = new Uri(filePath, UriKind.Absolute);
        _isVideoActive = true;
        ActiveSource = filePath;

        PositionInDesktop();
        _hostWindow.Show();
        if (!_isPaused) _media.Play();
    }

    public void ShowWebpage(string urlOrPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(urlOrPath)) return;
        EnsureWindowCreated();

        _isVideoActive = false;
        _media.Stop();
        _media.Visibility = Visibility.Collapsed;

        if (_browser == null)
        {
            _browser = new WebBrowser { Visibility = Visibility.Visible };
            _rootGrid.Children.Add(_browser);
        }
        _browser.Visibility = Visibility.Visible;

        string target = urlOrPath.Trim();
        if (File.Exists(target))
            _browser.Navigate(new Uri(target, UriKind.Absolute));
        else if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            _browser.Navigate(uri);
        else if (Uri.TryCreate("https://" + target, UriKind.Absolute, out var httpsUri))
            _browser.Navigate(httpsUri);

        ActiveSource = target;
        PositionInDesktop();
        _hostWindow.Show();
    }

    public void SetPaused(bool paused)
    {
        if (_disposed || _isPaused == paused) return;
        _isPaused = paused;
        if (!_isVideoActive) return;

        if (paused) _media.Pause();
        else _media.Play();
    }

    public void StopAndHide()
    {
        if (_disposed) return;
        _isVideoActive = false;
        ActiveSource = null;
        _media.Stop();
        _media.Source = null;
        if (_browser != null)
            _browser.Visibility = Visibility.Collapsed;
        if (_hostWindow.IsVisible)
            _hostWindow.Hide();
    }

    public void UpdateBounds(MonitorDisplayInfo monitor)
    {
        _monitor = monitor;
        if (_hostWindow.IsVisible)
            PositionInDesktop();
    }

    private void EnsureWindowCreated()
    {
        var helper = new WindowInteropHelper(_hostWindow);
        if (helper.Handle == IntPtr.Zero)
            helper.EnsureHandle();
    }

    private void AttachToDesktopLayer()
    {
        IntPtr hwnd = new WindowInteropHelper(_hostWindow).Handle;
        if (hwnd == IntPtr.Zero || _desktopParentHwnd == IntPtr.Zero) return;

        int style = GetWindowLong(hwnd, GWL_STYLE);
        SetWindowLong(hwnd, GWL_STYLE, style | WS_CHILD);

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT);

        SetParent(hwnd, _desktopParentHwnd);
        PositionInDesktop();
    }

    private void PositionInDesktop()
    {
        IntPtr hwnd = new WindowInteropHelper(_hostWindow).Handle;
        if (hwnd == IntPtr.Zero) return;

        var pt = new POINT { X = _monitor.Left, Y = _monitor.Top };
        if (_desktopParentHwnd != IntPtr.Zero)
            ScreenToClient(_desktopParentHwnd, ref pt);

        SetWindowPos(hwnd, HWND_BOTTOM, pt.X, pt.Y, _monitor.Width, _monitor.Height, 0x0010 | 0x0004);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _media.Stop();
            _browser?.Dispose();
            _hostWindow.Close();
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
