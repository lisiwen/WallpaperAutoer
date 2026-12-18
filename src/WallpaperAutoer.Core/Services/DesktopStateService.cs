using System.Runtime.InteropServices;
using System.Text;

namespace WallpaperAutoer.Core.Services;

/// <summary>
/// Detects fullscreen apps/games, user idle duration, and whether the Windows desktop is currently visible
/// (so edge hot-zones only activate when the user is actually on the desktop).
/// </summary>
public static class DesktopStateService
{
    public static TimeSpan GetUserIdleTime()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii))
            return TimeSpan.Zero;

        uint idleTicks = unchecked((uint)Environment.TickCount - lii.dwTime);
        return TimeSpan.FromMilliseconds(idleTicks);
    }

    public static bool IsCursorOnDesktop(int physicalX, int physicalY, IReadOnlySet<IntPtr> ownWindowHandles)
    {
        IntPtr hwnd = WindowFromPoint(new POINT { X = physicalX, Y = physicalY });
        if (hwnd == IntPtr.Zero) return true;

        IntPtr root = GetAncestor(hwnd, GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;
        if (ownWindowHandles.Contains(root)) return true;

        string cls = GetWindowClassName(root);
        return cls is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32";
    }

    public static bool IsFullscreenAppActive(MonitorDisplayInfo monitor, IReadOnlySet<IntPtr> ownWindowHandles)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || ownWindowHandles.Contains(fg))
            return false;

        string cls = GetWindowClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        if (!GetWindowRect(fg, out RECT rc))
            return false;

        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        bool coversMonitor = rc.Left <= monitor.Left + 2 &&
                             rc.Top <= monitor.Top + 2 &&
                             rc.Right >= monitor.Right - 2 &&
                             rc.Bottom >= monitor.Bottom - 2 &&
                             w >= monitor.Width - 4 &&
                             h >= monitor.Height - 4;
        return coversMonitor;
    }

    public static (int X, int Y) GetCursorPhysicalPosition()
    {
        GetCursorPos(out POINT pt);
        return (pt.X, pt.Y);
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private const uint GA_ROOT = 2;

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT Point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }
}
