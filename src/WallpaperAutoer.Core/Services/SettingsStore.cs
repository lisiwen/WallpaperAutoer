using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WallpaperAutoer.Core.Models;

namespace WallpaperAutoer.Core.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string AppDataDirectory { get; }
    public string SettingsPath { get; }
    public string DatabasePath { get; }
    public string ThumbnailCacheDirectory { get; }

    public SettingsStore()
    {
        AppDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WallpaperAutoer");
        Directory.CreateDirectory(AppDataDirectory);

        SettingsPath = Path.Combine(AppDataDirectory, "settings.json");
        DatabasePath = Path.Combine(AppDataDirectory, "library.db");
        ThumbnailCacheDirectory = Path.Combine(AppDataDirectory, "thumbnails");
        Directory.CreateDirectory(ThumbnailCacheDirectory);
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                {
                    EnsureDefaultPreset(settings);
                    return settings;
                }
            }
        }
        catch
        {
            // Fall through to default settings on corrupted file
        }

        var defaults = new AppSettings();
        EnsureDefaultPreset(defaults);
        Save(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        string tmp = SettingsPath + ".tmp";
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    public void ExportBackup(string destinationFile, AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(destinationFile, json);
    }

    public AppSettings? ImportBackup(string sourceFile)
    {
        string json = File.ReadAllText(sourceFile);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
        if (settings != null)
        {
            EnsureDefaultPreset(settings);
            Save(settings);
        }
        return settings;
    }

    private static void EnsureDefaultPreset(AppSettings settings)
    {
        if (settings.Presets.Count == 0)
        {
            settings.Presets.Add(new ScenePreset
            {
                Id = "default",
                Name = "默认轮播",
                DisplayDurationSeconds = 30,
                TransitionDurationMs = 1500,
                SortMode = ImageSortMode.Random,
                FitMode = FitMode.Cover
            });
        }
    }
}
