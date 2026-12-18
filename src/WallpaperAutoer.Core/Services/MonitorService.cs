using System.Runtime.InteropServices;

namespace WallpaperAutoer.Core.Services;

public sealed record MonitorDisplayInfo(
    string DeviceName,
    string FriendlyName,
    int Left,
    int Top,
    int Width,
    int Height,
    int WorkLeft,
    int WorkTop,
    int WorkWidth,
    int WorkHeight,
    double DpiScale,
    bool IsPrimary)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public int WorkRight => WorkLeft + WorkWidth;
    public int WorkBottom => WorkTop + WorkHeight;
    public double DipLeft => Left / DpiScale;
    public double DipTop => Top / DpiScale;
    public double DipWidth => Width / DpiScale;
    public double DipHeight => Height / DpiScale;
}

public static class MonitorService
{
    private const int MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;

    public static IReadOnlyList<MonitorDisplayInfo> GetMonitors()
    {
        var result = new List<MonitorDisplayInfo>();
        int index = 1;

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMonitor, ref mi))
            {
                uint dpiX = 96, dpiY = 96;
                try
                {
                    GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out dpiX, out dpiY);
                }
                catch
                {
                    dpiX = 96;
                }

                string deviceName = mi.szDevice?.TrimEnd('\0') ?? $"DISPLAY{index}";
                bool isPrimary = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
                int w = mi.rcMonitor.Right - mi.rcMonitor.Left;
                int h = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                int ww = mi.rcWork.Right - mi.rcWork.Left;
                int wh = mi.rcWork.Bottom - mi.rcWork.Top;

                result.Add(new MonitorDisplayInfo(
                    DeviceName: deviceName,
                    FriendlyName: isPrimary ? $"显示器 {index} (主屏)" : $"显示器 {index}",
                    Left: mi.rcMonitor.Left,
                    Top: mi.rcMonitor.Top,
                    Width: w,
                    Height: h,
                    WorkLeft: mi.rcWork.Left,
                    WorkTop: mi.rcWork.Top,
                    WorkWidth: ww,
                    WorkHeight: wh,
                    DpiScale: dpiX / 96.0,
                    IsPrimary: isPrimary));
                index++;
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public static MonitorDisplayInfo? FindMonitorAtPoint(int physicalX, int physicalY, IReadOnlyList<MonitorDisplayInfo> monitors)
    {
        foreach (var m in monitors)
        {
            if (physicalX >= m.Left && physicalX < m.Right && physicalY >= m.Top && physicalY < m.Bottom)
                return m;
        }
        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }
}
