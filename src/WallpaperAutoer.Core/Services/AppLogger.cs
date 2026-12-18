using System.IO;

namespace WallpaperAutoer.Core.Services;

public static class AppLogger
{
    private static readonly object Gate = new();
    private static string? _logDir;

    public static string LogDirectory
    {
        get
        {
            if (_logDir == null)
            {
                _logDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WallpaperAutoer",
                    "logs");
                Directory.CreateDirectory(_logDir);
            }
            return _logDir;
        }
    }

    public static void Info(string category, string message) => Write("INFO", category, message);
    public static void Warn(string category, string message) => Write("WARN", category, message);
    public static void Error(string category, string message, Exception? ex = null)
    {
        // Log the full exception (inner exceptions + stack) so runtime XAML/NRE bugs
        // can be located without guessing.
        string detail = ex == null ? message : $"{message} | {ex}";
        Write("ERR ", category, detail);
    }

    private static void Write(string level, string category, string message)
    {
        try
        {
            string file = Path.Combine(LogDirectory, $"app-{DateTime.Now:yyyyMMdd}.log");
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] [{category}] {message}{Environment.NewLine}";
            lock (Gate)
            {
                File.AppendAllText(file, line);
            }
        }
        catch
        {
        }
    }
}
