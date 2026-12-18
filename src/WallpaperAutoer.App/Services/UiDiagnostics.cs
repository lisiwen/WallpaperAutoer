using System.Windows.Threading;
using WallpaperAutoer.Core.Services;

namespace WallpaperAutoer.App.Services;

/// <summary>
/// Self-diagnostics: watches UI-thread responsiveness and logs stalls so freezes can be
/// diagnosed from the log file alone, without manual reproduction. Also captures
/// first-chance signals for unobserved task exceptions.
/// </summary>
public sealed class UiDiagnostics : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly Timer _heartbeat;
    private volatile int _tick; // incremented on UI thread each heartbeat
    private volatile int _lastSeen;
    private int _stallLogged; // 0 = no stall logged yet for current episode
    private int _missedProbes; // consecutive probes with no UI tick
    private readonly DateTime _startTime = DateTime.Now;

    public UiDiagnostics(Dispatcher uiDispatcher)
    {
        _ui = uiDispatcher;
        // Probe every 1s. Skip the first 5s (startup does legitimate heavy init).
        // Report only after 3 consecutive missed probes (>3s truly blocked).
        _heartbeat = new Timer(Probe, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledDomain;
        AppLogger.Info("Diag", "UiDiagnostics started (heartbeat 1s)");
    }

    private void Probe(object? _)
    {
        // Give startup 5s of grace — DB/scanner/wallpaper host init is legitimately slow.
        if ((DateTime.Now - _startTime).TotalSeconds < 5) return;

        int current = _tick;
        if (current == _lastSeen)
        {
            _missedProbes++;
            // Only report after 3 consecutive misses (>3s genuinely blocked), and only once.
            if (_missedProbes >= 3 && Interlocked.Exchange(ref _stallLogged, 1) == 0)
                AppLogger.Warn("Diag", "UI thread STALLED >3s. Last [Nav] entry above shows which page. Check [ERR]/[Diag] exceptions.");
        }
        else
        {
            _lastSeen = current;
            _missedProbes = 0;
            Interlocked.Exchange(ref _stallLogged, 0);
        }

        // Post a tick to the UI thread; it only runs when the UI thread is free.
        try
        {
            // Normal priority: Background could be starved during legitimate startup work
            // and produce false "stalled" warnings. Only a truly blocked UI thread
            // (not processing even Normal-priority work) should be reported.
            _ui.BeginInvoke(new Action(() => Interlocked.Increment(ref _tick)),
                DispatcherPriority.Normal);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Diag", "heartbeat post failed", ex);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLogger.Error("Diag", "Unobserved task exception", e.Exception);
    }

    private void OnUnhandledDomain(object sender, UnhandledExceptionEventArgs e)
    {
        AppLogger.Error("Diag", $"Unhandled domain exception (terminating={e.IsTerminating})", e.ExceptionObject as Exception);
    }

    /// <summary>Log navigation/page-switch timing from the UI thread.</summary>
    public static void LogNav(string page)
    {
        AppLogger.Info("Nav", $"switch -> {page}");
    }

    public void Dispose()
    {
        _heartbeat.Dispose();
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledDomain;
    }
}
