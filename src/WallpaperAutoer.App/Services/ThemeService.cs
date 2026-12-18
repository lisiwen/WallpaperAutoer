using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WallpaperAutoer.Core.Models;
using WallpaperAutoer.Core.Services;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace WallpaperAutoer.App.Services;

/// <summary>
/// Central theme controller: applies Auto/Dark/Light across the whole app
/// (main window via WPF-UI resources + widgets via callback) and follows the
/// Windows theme at runtime when in Auto mode.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action<bool>? _onThemeChanged; // bool isDark
    private WidgetThemeMode _mode = WidgetThemeMode.Auto;
    private bool _applying; // guard against re-entrant Apply (theme Changed -> watcher -> Apply)

    public ThemeService(Dispatcher dispatcher, Action<bool>? onThemeChanged = null)
    {
        _dispatcher = dispatcher;
        _onThemeChanged = onThemeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public WidgetThemeMode Mode => _mode;
    public bool IsDarkEffective => _mode switch
    {
        WidgetThemeMode.Dark => true,
        WidgetThemeMode.Light => false,
        _ => !IsSystemLightTheme()
    };

    /// <summary>Apply a mode. Persist is handled by the caller via SaveSettings.</summary>
    public void Apply(WidgetThemeMode mode)
    {
        _mode = mode;
        ApplyEffective();
        AppLogger.Info("Theme", $"applied mode={mode} isDark={IsDarkEffective}");
    }

    /// <summary>Re-apply current mode (e.g. after settings reload).</summary>
    public void Refresh() => ApplyEffective();

    private void ApplyEffective()
    {
        // Reentrancy guard: ApplicationThemeManager.Apply can raise Changed events that
        // SystemThemeWatcher handles by applying again → infinite loop / UI freeze.
        if (_applying) return;
        _applying = true;
        try
        {
        bool isDark = IsDarkEffective;

        // WPF-UI global resources → main window + all WPF-UI controls.
        try
        {
            ApplicationThemeManager.Apply(isDark ? ApplicationTheme.Dark : ApplicationTheme.Light,
                WindowBackdropType.None, true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Theme", "WPF-UI theme apply failed", ex);
        }

        // Explicitly re-apply to every open window (resources merge per-window),
        // and force an opaque background — Mica/"None" backdrop otherwise shows a
        // system-tinted light grey even in Dark theme.
        var windowBg = new SolidColorBrush(isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Colors.White);
        foreach (Window w in Application.Current.Windows)
        {
            try
            {
                ApplicationThemeManager.Apply(w);
                if (w is Wpf.Ui.Controls.FluentWindow)
                    w.Background = windowBg;
            }
            catch { }
        }

        // Notify widgets so their custom brushes stay in sync.
        _onThemeChanged?.Invoke(isDark);
        }
        finally
        {
            _applying = false;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        if (_mode != WidgetThemeMode.Auto) return; // only follow system in Auto mode
        _dispatcher.InvokeAsync(ApplyEffective);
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

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
