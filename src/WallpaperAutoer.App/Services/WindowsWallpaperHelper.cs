using System.Runtime.InteropServices;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;

namespace WallpaperAutoer.App.Services;

public static class WindowsWallpaperHelper
{
    private static readonly Guid ClsidDesktopWallpaper = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(int position);
        int GetPosition();
        void SetSlideshow(IntPtr items);
        IntPtr GetSlideshow();
        void SetSlideshowOptions(int options, uint slideshowTick);
        void GetSlideshowOptions(out int options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorID, int direction);
        int GetStatus();
        bool Enable(bool enable);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);

    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    /// <summary>
    /// Clears Windows' native system wallpaper on the specified monitor (or all monitors if null).
    /// </summary>
    public static (bool Ok, string Message) ClearSystemWallpaper(MonitorDisplayInfo? targetMonitor)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidDesktopWallpaper);
            if (type == null)
                return (false, "无法初始化 IDesktopWallpaper 接口");

            var dw = (IDesktopWallpaper)Activator.CreateInstance(type)!;
            try
            {
                if (targetMonitor == null)
                {
                    uint count = dw.GetMonitorDevicePathCount();
                    for (uint i = 0; i < count; i++)
                    {
                        string path = dw.GetMonitorDevicePathAt(i);
                        dw.SetWallpaper(path, string.Empty);
                    }
                    dw.SetWallpaper(null, string.Empty);
                    SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, string.Empty, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                    return (true, "已将全部显示器的 Windows 系统壁纸设为空");
                }

                uint monCount = dw.GetMonitorDevicePathCount();
                string? matchedPath = null;
                for (uint i = 0; i < monCount; i++)
                {
                    string path = dw.GetMonitorDevicePathAt(i);
                    RECT rc = dw.GetMonitorRECT(path);
                    if (rc.Left == targetMonitor.Left &&
                        rc.Top == targetMonitor.Top &&
                        rc.Right == targetMonitor.Right &&
                        rc.Bottom == targetMonitor.Bottom)
                    {
                        matchedPath = path;
                        break;
                    }
                }

                if (string.IsNullOrEmpty(matchedPath))
                    return (false, $"未找到匹配的系统显示器：{targetMonitor.FriendlyName}");

                dw.SetWallpaper(matchedPath, string.Empty);
                return (true, $"已将「{targetMonitor.FriendlyName}」的 Windows 系统壁纸设为空");
            }
            finally
            {
                Marshal.ReleaseComObject(dw);
            }
        }
        catch (Exception ex)
        {
            return (false, $"移除系统壁纸失败：{ex.Message}");
        }
    }
}
