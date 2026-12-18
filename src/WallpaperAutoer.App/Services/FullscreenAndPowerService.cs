using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;

namespace WallpaperAutoer.App.Services;

/// <summary>
/// Detects per-monitor fullscreen applications (games, borderless fullscreen videos, D3D exclusive)
/// and inspects AC/battery power state for dynamic wallpaper &amp; transition throttling.
/// </summary>
public sealed class FullscreenAndPowerService
{
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
    private const int QUNS_PRESENTATION_MODE = 4;

    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow"
    };

    public (bool GlobalFullscreen, HashSet<string> FullscreenMonitors) DetectFullscreen(
        IEnumerable<MonitorDisplayInfo> monitors)
    {
        var fsMonitors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool globalFs = false;

        try
        {
            if (SHQueryUserNotificationState(out int state) == 0 &&
                (state == QUNS_RUNNING_D3D_FULL_SCREEN || state == QUNS_PRESENTATION_MODE))
            {
                globalFs = true;
            }
        }
        catch { }

        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && IsWindowVisible(fg))
        {
            GetWindowThreadProcessId(fg, out uint pid);
            if (pid != (uint)Environment.ProcessId)
            {
                var sb = new StringBuilder(128);
                GetClassName(fg, sb, sb.Capacity);
                string cls = sb.ToString();

                if (!IgnoredWindowClasses.Contains(cls) && GetWindowRect(fg, out RECT r))
                {
                    int w = r.Right - r.Left;
                    int h = r.Bottom - r.Top;
                    if (w > 200 && h > 200)
                    {
                        foreach (var mon in monitors)
                        {
                            if (r.Left <= mon.Left + 2 &&
                                r.Top <= mon.Top + 2 &&
                                r.Right >= mon.Left + mon.Width - 2 &&
                                r.Bottom >= mon.Top + mon.Height - 2)
                            {
                                fsMonitors.Add(mon.DeviceName);
                            }
                        }
                    }
                }
            }
        }

        return (globalFs, fsMonitors);
    }

    public static bool IsOnBattery()
    {
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus ==
                   System.Windows.Forms.PowerLineStatus.Offline;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsLowBattery()
    {
        try
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            return ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline &&
                   ps.BatteryLifePercent >= 0f &&
                   ps.BatteryLifePercent <= 0.20f;
        }
        catch
        {
            return false;
        }
    }

    public static int GetTargetRenderFps(PerformanceMode mode)
    {
        bool onBattery = IsOnBattery();
        return mode switch
        {
            PerformanceMode.PowerSaver => onBattery ? 15 : 24,
            PerformanceMode.Balanced => onBattery ? 30 : 60,
            PerformanceMode.HighRefresh => 0, // 0 = native monitor refresh rate (VSync unthrottled)
            _ => 60
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
}
