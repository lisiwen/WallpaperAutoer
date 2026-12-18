using System.Drawing;
using System.Drawing.Drawing2D;
using WinForms = System.Windows.Forms;

namespace WallpaperAutoer.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Icon _appIcon;

    public event EventHandler? OpenManagerClicked;
    public event EventHandler? ToggleWidgetsClicked;
    public event EventHandler? TogglePauseAllClicked;
    public event EventHandler? ExitClicked;

    public TrayService()
    {
        _appIcon = LoadAppIcon() ?? CreateDefaultIcon();
        var menu = new WinForms.ContextMenuStrip
        {
            Font = new Font("Microsoft YaHei UI", 9.5f),
            ShowImageMargin = false,
            AutoSize = true
        };
        // Dark palette matching the app's in-window menus (#2B2B31 surface, blue hover).
        menu.Renderer = new WinForms.ToolStripProfessionalRenderer(new DarkFluentMenuColors())
        {
            RoundedEdges = true
        };
        menu.Items.Add(BuildItem("打开壁纸管理器", (_, _) => OpenManagerClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(BuildItem("显示 / 隐藏所有浮窗", (_, _) => ToggleWidgetsClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(BuildItem("暂停 / 继续全部轮播", (_, _) => TogglePauseAllClicked?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(BuildItem("退出", (_, _) => ExitClicked?.Invoke(this, EventArgs.Empty)));

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "WallpaperAutoer 壁纸管理器",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenManagerClicked?.Invoke(this, EventArgs.Empty);
        // Left-click on the tray icon opens the app GUI (right-click keeps the context menu).
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left)
                OpenManagerClicked?.Invoke(this, EventArgs.Empty);
        };
    }

    private static WinForms.ToolStripMenuItem BuildItem(string text, EventHandler onClick)
    {
        var item = new WinForms.ToolStripMenuItem(text)
        {
            Padding = new WinForms.Padding(11, 8, 16, 8),
            Font = new Font("Microsoft YaHei UI", 9.5f),
            ForeColor = Color.FromArgb(235, 235, 240)
        };
        item.Click += onClick;
        return item;
    }

    private static Icon CreateDefaultIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new LinearGradientBrush(new Rectangle(0, 0, 32, 32),
            Color.FromArgb(0, 120, 212), Color.FromArgb(96, 205, 255), 45f);
        g.FillRectangle(brush, 2, 2, 28, 28);
        using var pen = new Pen(Color.White, 2.2f);
        g.DrawRectangle(pen, 8, 9, 16, 14);
        g.FillEllipse(Brushes.White, 11, 12, 4, 4);
        return Icon.FromHandle(bmp.GetHicon());
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && System.IO.File.Exists(exePath))
                return Icon.ExtractAssociatedIcon(exePath);
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _appIcon.Dispose();
    }
}

/// <summary>Dark color table for the tray menu, matching the in-app menus (#2B2B31).</summary>
internal sealed class DarkFluentMenuColors : WinForms.ProfessionalColorTable
{
    private static readonly Color Surface = Color.FromArgb(43, 43, 49);
    private static readonly Color Hover = Color.FromArgb(0, 120, 212);
    private static readonly Color Border = Color.FromArgb(69, 69, 78);

    public override Color ToolStripDropDownBackground => Surface;
    public override Color ImageMarginGradientBegin => Surface;
    public override Color ImageMarginGradientMiddle => Surface;
    public override Color ImageMarginGradientEnd => Surface;
    public override Color MenuStripGradientBegin => Surface;
    public override Color MenuStripGradientEnd => Surface;
    public override Color MenuItemSelected => Hover;
    public override Color MenuItemSelectedGradientBegin => Hover;
    public override Color MenuItemSelectedGradientEnd => Hover;
    public override Color MenuItemBorder => Hover;
    public override Color MenuBorder => Border;
    public override Color SeparatorDark => Border;
    public override Color SeparatorLight => Border;
}
