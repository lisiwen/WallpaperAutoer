using System.Runtime.InteropServices;
using System.Text;
using WallpaperAutoer.Core.Services;

namespace WallpaperAutoer.Rendering;

/// <summary>
/// Hosts a borderless, click-through Win32 child window embedded into the Windows desktop WorkerW layer,
/// strictly behind SHELLDLL_DefView (desktop icons) and PecoFence.
/// </summary>
public sealed class DesktopHostWindow : IDisposable
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPSIBLINGS = 0x04000000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const uint WM_NCHITTEST = 0x0084;
    private static readonly IntPtr HTTRANSPARENT = new(-1);
    private static readonly IntPtr HWND_BOTTOM = new(1);

    private readonly WndProcDelegate _wndProc;
    private readonly ushort _classAtom;
    private bool _disposed;

    public IntPtr Hwnd { get; private set; }
    public IntPtr DesktopParentHwnd { get; private set; }

    public DesktopHostWindow(MonitorDisplayInfo monitor)
    {
        _wndProc = WindowProc;
        string className = $"WallpaperAutoerHost_{Guid.NewGuid():N}";

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = className
        };
        _classAtom = RegisterClassEx(ref wc);

        DesktopParentHwnd = FindDesktopWorkerW(out bool isDirectChildOfProgman);
        var (relX, relY) = ScreenToParent(DesktopParentHwnd, monitor.Left, monitor.Top);

        // Diagnostic: verify parent covers the virtual desktop and coords map correctly.
        try
        {
            GetWindowRect(DesktopParentHwnd, out RECT pr);
            AppLogger.Info("HostWindow",
                $"{monitor.DeviceName} screen=({monitor.Left},{monitor.Top},{monitor.Width}x{monitor.Height}) " +
                $"parent={DesktopParentHwnd} progmanDirect={isDirectChildOfProgman} " +
                $"parentRect=({pr.Left},{pr.Top},{pr.Right - pr.Left}x{pr.Bottom - pr.Top}) " +
                $"rel=({relX},{relY}) dpi={monitor.DpiScale:F2}");
        }
        catch { }

        Hwnd = CreateWindowEx(
            WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOREDIRECTIONBITMAP,
            className,
            string.Empty,
            WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS,
            relX, relY, monitor.Width, monitor.Height,
            DesktopParentHwnd,
            IntPtr.Zero,
            wc.hInstance,
            IntPtr.Zero);

        if (Hwnd != IntPtr.Zero && isDirectChildOfProgman)
        {
            // Keep strictly at the bottom so SHELLDLL_DefView and PecoFence remain above us
            SetWindowPos(Hwnd, HWND_BOTTOM, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }

    public void UpdateBounds(MonitorDisplayInfo monitor)
    {
        if (Hwnd == IntPtr.Zero) return;

        // Hot-plug can momentarily expose a tiny transient WorkerW (e.g. 204x59).
        // Only adopt a re-resolved parent if it actually covers the virtual desktop;
        // otherwise keep the known-good parent to avoid reparenting onto a bogus layer
        // (which makes the wallpaper vanish and show the stock background).
        bool parentChanged = false;
        bool progmanDirect = false;
        var freshParent = FindDesktopWorkerW(out progmanDirect);
        bool oldAlive = IsWindow(DesktopParentHwnd);
        if (freshParent != IntPtr.Zero && IsWindow(freshParent) && ParentCoversMonitor(freshParent, monitor))
        {
            if (freshParent != DesktopParentHwnd)
            {
                parentChanged = true;
                DesktopParentHwnd = freshParent;
            }
        }
        else if (!oldAlive)
        {
            // Old parent is gone and no valid WorkerW yet: fall back to Progman
            // (always present) so the wallpaper host is never left detached.
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero && IsWindow(progman))
            {
                parentChanged = true;
                DesktopParentHwnd = progman;
            }
        }

        var (relX, relY) = ScreenToParent(DesktopParentHwnd, monitor.Left, monitor.Top);
        try
        {
            GetWindowRect(DesktopParentHwnd, out RECT pr);
            AppLogger.Info("HostWindowUpdate",
                $"{monitor.DeviceName} screen=({monitor.Left},{monitor.Top},{monitor.Width}x{monitor.Height}) " +
                $"parent={DesktopParentHwnd} adoptFresh={freshParent == DesktopParentHwnd} parentChanged={parentChanged} " +
                $"fresh={freshParent} parentRect=({pr.Left},{pr.Top},{pr.Right - pr.Left}x{pr.Bottom - pr.Top}) " +
                $"rel=({relX},{relY}) dpi={monitor.DpiScale:F2}");
        }
        catch { }

        // Reparent only when the desktop layer genuinely changed to another valid layer.
        if (parentChanged)
            SetParent(Hwnd, DesktopParentHwnd);

        SetWindowPos(Hwnd, HWND_BOTTOM, relX, relY, monitor.Width, monitor.Height, 0x0010 | 0x0004);
    }

    private static bool ParentCoversMonitor(IntPtr parent, MonitorDisplayInfo monitor)
    {
        if (!GetWindowRect(parent, out RECT pr)) return false;
        // Parent (virtual desktop) must be at least as large as this monitor's bounds.
        int pw = pr.Right - pr.Left;
        int ph = pr.Bottom - pr.Top;
        return pw >= monitor.Width && ph >= monitor.Height;
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_NCHITTEST)
            return HTTRANSPARENT;
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static (int X, int Y) ScreenToParent(IntPtr parentHwnd, int screenX, int screenY)
    {
        if (parentHwnd == IntPtr.Zero) return (screenX, screenY);
        var pt = new POINT { X = screenX, Y = screenY };
        ScreenToClient(parentHwnd, ref pt);
        return (pt.X, pt.Y);
    }

    /// <summary>
    /// Locates the WorkerW layer behind SHELLDLL_DefView (supporting both Win10/11 classic and Win11 24H2).
    /// </summary>
    private static IntPtr FindDesktopWorkerW(out bool isDirectChildOfProgman)
    {
        isDirectChildOfProgman = false;
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return IntPtr.Zero;

        // Ask Progman to spawn WorkerW behind desktop icons
        SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(0x1), 0x0000, 1000, out _);

        IntPtr workerW = IntPtr.Zero;
        EnumWindows((topHandle, _) =>
        {
            IntPtr shellView = FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shellView != IntPtr.Zero)
            {
                workerW = FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                if (workerW == IntPtr.Zero && topHandle == progman)
                {
                    // Windows 11 24H2 raised desktop: WorkerW may be a child of Progman
                    workerW = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
                }
                return false;
            }
            return true;
        }, IntPtr.Zero);

        if (workerW == IntPtr.Zero)
        {
            isDirectChildOfProgman = true;
            return progman;
        }

        return workerW;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Hwnd != IntPtr.Zero)
        {
            DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }
        if (_classAtom != 0)
        {
            UnregisterClass(new IntPtr(_classAtom), GetModuleHandle(null));
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll")]
    private static extern bool UnregisterClass(IntPtr lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }
}
