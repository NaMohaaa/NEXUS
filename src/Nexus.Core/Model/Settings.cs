namespace Nexus.Core.Model;

/// <summary>System is the language Windows has, if NaRa speaks it.</summary>
public enum UiLanguage { System, English, Arabic }
public enum ThemeMode { Dark, Light, System }
public enum BackdropMode { Mica, Acrylic, Solid }
public enum IconScale { Small, Medium, Large }
public enum LibraryLayout { Grid, List }
public enum ClickMode { Single, Double }
public enum SortMode { Custom, Name, MostUsed, RecentlyUsed, RecentlyInstalled }
public enum HotkeyAction { QuickSearch, Dashboard }
public enum DesktopMode { Supplement, Replace }

/// <summary>Physical pixels, virtual-screen coordinates.</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized, string? Monitor, int Dpi);

/// <summary>settings.json. Immutable; change it through ISettingsService.Update(s => s with { … }).</summary>
public sealed record NexusSettings
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;

    // Appearance
    public UiLanguage Language { get; init; } = UiLanguage.System;
    public ThemeMode Theme { get; init; } = ThemeMode.Dark;
    /// <summary>"system" or #RRGGBB.</summary>
    public string Accent { get; init; } = "#5B8CFF";
    /// <summary>#RRGGBB, or null for the colour of the theme.</summary>
    public string? SidebarColor { get; init; }
    public string? HeadingColor { get; init; }
    public BackdropMode Backdrop { get; init; } = BackdropMode.Mica;
    public bool Animations { get; init; } = true;
    public IconScale IconScale { get; init; } = IconScale.Medium;
    public LibraryLayout Layout { get; init; } = LibraryLayout.Grid;
    public SortMode Sort { get; init; } = SortMode.Name;
    /// <summary>Parts of the window that the user doesn't want to see, see <see cref="ShownParts"/>. Everything else is shown, also what later versions add.</summary>
    public IReadOnlyList<string> HiddenParts { get; init; } = [];
    /// <summary>The flame in the window follows how hard the PC works.</summary>
    public bool FlameFollowsPc { get; init; } = true;
    /// <summary>A small flame on the desktop as well.</summary>
    public bool FlameOnDesktop { get; init; }

    // Behaviour
    public ClickMode GridClick { get; init; } = ClickMode.Double;
    public bool HotkeyEnabled { get; init; } = true;
    public string Hotkey { get; init; } = "Alt+Space";
    public HotkeyAction HotkeyAction { get; init; } = HotkeyAction.QuickSearch;
    public bool StartWithWindows { get; init; }
    public bool StartMinimized { get; init; } = true;
    public bool CloseToTray { get; init; } = true;
    public bool MinimizeToTray { get; init; } = true;
    public bool HideAfterLaunch { get; init; }
    public DesktopMode DesktopMode { get; init; } = DesktopMode.Supplement;

    // Discovery
    public bool WatchForChanges { get; init; } = true;
    /// <summary>0 turns the periodic safety-net rescan off.</summary>
    public int RescanMinutes { get; init; } = 60;
    public AppSources Sources { get; init; } = AppSources.All;
    public IReadOnlyList<string> ExtraFolders { get; init; } = [];
    public bool ShowHelpers { get; init; }
    public bool ShowSystemTools { get; init; } = true;
    public bool NotifyNewApps { get; init; } = true;

    // Updates
    public bool UpdateCheck { get; init; } = true;

    // State
    /// <summary>Where the flame on the desktop was put, in pixels of the whole desktop.</summary>
    public FlameSpot? FlameSpot { get; init; }
    public WindowPlacement? Placement { get; init; }
    public bool FirstRunDone { get; init; }
    /// <summary>The last time GitHub answered.</summary>
    public DateTimeOffset? LastUpdateCheck { get; init; }
    /// <summary>The version the tray told about, so that it does so once.</summary>
    public string? AnnouncedUpdate { get; init; }

    public bool Shows(string part) => !HiddenParts.Contains(part, StringComparer.OrdinalIgnoreCase);

    /// <summary>For comparing: what NaRa notes down for itself changes nothing the user sees.</summary>
    public NexusSettings WithoutNotes() => this with { Placement = null, FlameSpot = null, LastUpdateCheck = null, AnnouncedUpdate = null };
}

public sealed record FlameSpot(int X, int Y);
