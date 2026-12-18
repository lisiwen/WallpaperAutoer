using System.Text.Json.Serialization;

namespace WallpaperAutoer.Core.Models;

public enum SourceKind
{
    Local = 0,
    RemoteSmb = 1,
    RemoteWebDav = 2,
    Wallhaven = 3
}

public enum ImageSortMode
{
    Random = 0,
    RandomizeOnce = 1,
    Sorted = 2,
    SortedDesc = 3
}

public enum FitMode
{
    Cover = 0,
    Contain = 1,
    Stretch = 2,
    Tile = 3
}

public enum EasingCurve
{
    EaseInOut = 0,
    EaseIn = 1,
    EaseOut = 2,
    Linear = 3,
    Bounce = 4
}

public enum TransitionKind
{
    Opacity = 0,
    RectReveal = 1,
    EllipseReveal = 2,
    GridReveal = 3,
    // New GPU primitives (tr40-tr55), kept geometry-based for 4K performance.
    DepthZoom = 4,        // 40-42 zoom push with parallax
    Camera3D = 5,         // 43-44 pseudo-3D flip / cube
    Louver3D = 6,         // 45 3D louvers
    RadialWipe = 7,       // 46-49 sweep / iris / star / diagonal
    BlurDissolve = 8,     // 50 cross blur dissolve
    StaggeredSlide = 9,   // 51 odd/even counter-sliding slats
    ShaderFx = 10,        // 52-54 ripple / swirl / glitch (displacement simulation)
    Shatter = 11          // 55 shattering grid tiles
}

/// <summary>Sub-style selector shared by the new transition primitives.</summary>
public enum TransitionVariant
{
    None = 0,
    ZoomIn = 1,
    ZoomOut = 2,
    ParallaxPush = 3,
    Flip = 4,
    Cube = 5,
    Sweep = 6,
    Iris = 7,
    Star = 8,
    DiagonalWipe = 9,
    Ripple = 10,
    Swirl = 11,
    Glitch = 12,
    CenterSplit = 13,
    Diamond = 14,
    CrossReveal = 15,
    FilmPush = 16,
    WaveCurtain = 17,
    Pinwheel = 18,
    ElasticFocus = 19,
    CinemaCurtain = 20
}

public enum WidgetHideMode
{
    EdgePill = 0,
    FullHideHotZone = 1,
    ManualOnly = 2
}

public enum SnapEdge
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 3,
    Bottom = 4
}

public enum WidgetThemeMode
{
    Auto = 0,
    Dark = 1,
    Light = 2
}

public enum PerformanceMode
{
    PowerSaver = 0,
    Balanced = 1,
    HighRefresh = 2
}

public enum OrientationFilter
{
    All = 0,
    Landscape = 1,
    Portrait = 2
}

public enum RemoteDownloadPolicy
{
    AutoCreateFolder = 0,
    SameNameFolder = 1,
    SpecifiedFolder = 2
}

public sealed class RemoteServerConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public SourceKind Kind { get; set; } = SourceKind.RemoteSmb;
    public string Address { get; set; } = string.Empty;
    public string? Username { get; set; }
    public string? Password { get; set; }

    [JsonIgnore]
    public bool IsOffline { get; set; }

    [JsonIgnore]
    public string? LastError { get; set; }
}

public sealed class RemoteSourceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public SourceKind Kind { get; set; } = SourceKind.RemoteSmb;
    public string Address { get; set; } = string.Empty;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool IncludeSubfolders { get; set; } = true;

    // Runtime state only. Persisting it makes stale "offline" flags survive restarts,
    // so a source that is actually reachable shows offline until a scan runs.
    [JsonIgnore]
    public bool IsOffline { get; set; }

    [JsonIgnore]
    public string? LastError { get; set; }
}

public sealed class DetailMoveShortcutRule
{
    public string Key { get; set; } = "M";
    public string TargetFolder { get; set; } = string.Empty;
}

public sealed class PresetHotkeyRule
{
    public string Hotkey { get; set; } = string.Empty;
    public string? TargetMonitorId { get; set; }
    public List<string> TargetMonitorIds { get; set; } = new();
    public string PresetId { get; set; } = string.Empty;
}

public sealed class DetailShortcutsConfig
{
    public string PrevKey { get; set; } = "Left";
    public string NextKey { get; set; } = "Right";
    public string DeleteKey { get; set; } = "Delete";
    public List<DetailMoveShortcutRule> MoveRules { get; set; } = new();
}

public sealed class WallpaperFolder
{
    public long Id { get; set; }
    public string Path { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public SourceKind SourceKind { get; set; } = SourceKind.Local;
    public bool IncludeSubfolders { get; set; } = true;
    public bool IsEnabled { get; set; } = true;
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastScannedUtc { get; set; }
}

public sealed class WallpaperItem
{
    public long Id { get; set; }
    public long FolderId { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public SourceKind SourceKind { get; set; } = SourceKind.Local;
    public long FileSize { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
    public DateTime AddedAtUtc { get; set; }
    public int Rating { get; set; }
    public bool IsFavorite { get; set; }
    public string Tags { get; set; } = string.Empty;
    public string? ContentHash { get; set; }

    public string ResolutionText => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "未知";
}

public sealed class ScenePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "默认预设";
    public List<long> FolderIds { get; set; } = new();
    public List<string> RemoteSourceIds { get; set; } = new();
    public Dictionary<long, bool> FolderIncludeSubfolders { get; set; } = new();
    public Dictionary<string, bool> RemoteIncludeSubfolders { get; set; } = new();
    public ImageSortMode SortMode { get; set; } = ImageSortMode.Random;
    public int DisplayDurationSeconds { get; set; } = 30;
    public int TransitionDurationMs { get; set; } = 1500;
    public bool TransitionsEnabled { get; set; } = true;
    public List<string> EnabledTransitionIds { get; set; } =
        WallpaperAutoer.Core.Transitions.TransitionCatalog.AllIds.ToList();
    public List<EasingCurve> EnabledEasings { get; set; } = new()
    {
        EasingCurve.EaseInOut,
        EasingCurve.EaseIn,
        EasingCurve.EaseOut,
        EasingCurve.Linear
    };
    public FitMode FitMode { get; set; } = FitMode.Cover;
    public bool BlurBackgroundOnContain { get; set; } = true;
    public int KenBurnsPercent { get; set; } = 0;
    public string? Hotkey { get; set; }
    public string? HotkeyTargetMonitorId { get; set; }
    public bool ScheduleEnabled { get; set; }
    public string ScheduleStartTime { get; set; } = "08:00";
    public string ScheduleEndTime { get; set; } = "18:00";
    public OrientationFilter OrientationFilter { get; set; } = OrientationFilter.All;
}

public sealed class WidgetState
{
    public string MonitorId { get; set; } = string.Empty;
    public double Left { get; set; } = -1;
    public double Top { get; set; } = -1;
    public double DpiScale { get; set; } = 1.0;
    public SnapEdge SnapEdge { get; set; } = SnapEdge.Bottom;
    public WidgetHideMode HideMode { get; set; } = WidgetHideMode.EdgePill;
    public bool IsVisible { get; set; } = true;
    public string PositionPreset { get; set; } = "BottomCenter";
    public WidgetThemeMode ThemeMode { get; set; } = WidgetThemeMode.Auto;
}

public sealed class MonitorConfig
{
    public string MonitorId { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public string PresetId { get; set; } = string.Empty;
    public long? CurrentWallpaperId { get; set; }
    public WidgetState Widget { get; set; } = new();
}

public sealed class WallhavenSearchConfig
{
    public string Query { get; set; } = string.Empty;
    public string Sorting { get; set; } = "toplist";
    public string TopRange { get; set; } = "1w";
    public string Atleast { get; set; } = string.Empty;
    public string Ratios { get; set; } = string.Empty;
    public bool CatGeneral { get; set; } = true;
    public bool CatAnime { get; set; } = true;
    public bool CatPeople { get; set; } = true;
    public bool PurSfw { get; set; } = true;
    public bool PurSketchy { get; set; } = false;
    public bool PurNsfw { get; set; } = false;
    public bool OriginalRatio { get; set; } = true;
    /// <summary>1 = migrated default to full-image (Uniform) display.</summary>
    public int OriginalRatioVersion { get; set; }
    public bool OneClickDownload { get; set; } = true;
    public bool BlurDownloaded { get; set; } = false;
    public bool BlurViewed { get; set; } = false;
    public List<string> DownloadedIds { get; set; } = new();
    public List<string> ViewedIds { get; set; } = new();
}

public sealed class AppSettings
{
    public bool LaunchAtStartup { get; set; }
    public bool AutoHideWidgetOnFullscreen { get; set; } = true;
    public bool PausePlaybackOnFullscreen { get; set; } = true;
    public bool ConfirmBeforeDelete { get; set; } = true;
    public PerformanceMode PerformanceMode { get; set; } = PerformanceMode.Balanced;
    public int WidgetIdleHideSeconds { get; set; } = 4;
    public int EdgeHotZonePixels { get; set; } = 6;
    public bool FollowSystemTheme { get; set; } = true;
    public bool DarkTheme { get; set; } = true;
    /// <summary>Global UI theme: Auto (follow system) / Dark / Light. Applies to main window + widgets.</summary>
    public WidgetThemeMode ThemeMode { get; set; } = WidgetThemeMode.Dark;
    /// <summary>Whether the user explicitly chose a theme (false = first run / migrate to Dark).</summary>
    public bool ThemeModeSet { get; set; }
    /// <summary>Theme config schema version; <1 means migrate legacy Auto to Dark once.</summary>
    public int ThemeConfigVersion { get; set; }
    public string? ToggleAllWidgetsHotkey { get; set; } = "Ctrl+Alt+W";
    public string? WallhavenApiKey { get; set; }
    public string? WallhavenDownloadFolder { get; set; }
    public WallhavenSearchConfig WallhavenSearch { get; set; } = new();
    public string? ProxyUrl { get; set; }
    public DetailShortcutsConfig DetailShortcuts { get; set; } = new();
    public List<PresetHotkeyRule> PresetHotkeys { get; set; } = new();
    public List<ScenePreset> Presets { get; set; } = new();
    public Dictionary<string, MonitorConfig> Monitors { get; set; } = new();
    public List<RemoteServerConfig> RemoteServers { get; set; } = new();
    public List<RemoteSourceConfig> RemoteSources { get; set; } = new();
    public bool AutoDownloadRemoteWallpaper { get; set; }
    public RemoteDownloadPolicy RemoteDownloadPolicy { get; set; } = RemoteDownloadPolicy.AutoCreateFolder;
    public string? RemoteDownloadTargetFolder { get; set; }
    /// <summary>Ctrl+滚轮缩放的卡片尺寸倍率（1.0 = 默认）。</summary>
    public double LocalGridZoom { get; set; } = 1.0;
    public double WallhavenGridZoom { get; set; } = 1.0;
    public double LanGridZoom { get; set; } = 1.0;
    /// <summary>Floating widget visual style: DarkGlass or SystemFluent.</summary>
    public string WidgetStyle { get; set; } = "DarkGlass";
}

/// <summary>A wallpaper source entry shown in the widget's quick-switch list.</summary>
/// <summary>Target folder shown by the widget's "move current wallpaper" picker.</summary>
public sealed class WidgetMoveTarget
{
    public string Path { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int ItemCount { get; set; }
}

public sealed class QuickSourceInfo
{
    public bool IsRemote { get; set; }
    public string Id { get; set; } = string.Empty;       // folder id (long as string) or remote source id
    public string DisplayName { get; set; } = string.Empty;
    public SourceKind Kind { get; set; } = SourceKind.Local;
    public bool IsOffline { get; set; }
    public int ItemCount { get; set; }
    public bool IsCurrent { get; set; }
    public string KindLabel => Kind switch
    {
        SourceKind.RemoteSmb => "SMB",
        SourceKind.RemoteWebDav => "WebDAV",
        _ => "本地"
    };
}
