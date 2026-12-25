namespace Nexus.Core.Model;

/// <summary>What the user decided about one app. Survives uninstall/reinstall of the app.</summary>
public sealed record AppUserData
{
    public static readonly AppUserData Default = new();

    public bool Favorite { get; init; }
    public bool Hidden { get; init; }
    /// <summary>"Remove from launcher": gone everywhere until restored from Settings.</summary>
    public bool Removed { get; init; }
    public string? Name { get; init; }
    public string? CategoryId { get; init; }
    public string? IconPath { get; init; }
    /// <summary>#RRGGBB for its name; null for the colour of the theme.</summary>
    public string? NameColor { get; init; }
    public string? Target { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public bool AlwaysAdmin { get; init; }
    public int LaunchCount { get; init; }
    public DateTimeOffset? LastLaunched { get; init; }
    /// <summary>Newest first, capped; feeds the "frequently used" ranking.</summary>
    public IReadOnlyList<DateTimeOffset> RecentLaunches { get; init; } = [];
    /// <summary>Copy of the entry's identity keys, so data re-attaches if the catalog is rebuilt with other ids.</summary>
    public IReadOnlyList<string> Keys { get; init; } = [];
    /// <summary>Last known name, for lists that mention apps that are no longer installed.</summary>
    public string? LastKnownName { get; init; }
}

/// <summary>The fields the "Edit details" dialog can change. Null or empty means "use the discovered value".</summary>
public sealed record AppEdits(string? Name, string? CategoryId, string? IconPath, string? Target, string? Arguments, string? WorkingDirectory, bool AlwaysAdmin);

public sealed record AppCollection
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Glyph { get; init; } = "\uE8B7";
    /// <summary>#RRGGBB</summary>
    public string Color { get; init; } = "#7C8CFF";
    public IReadOnlyList<string> AppIds { get; init; } = [];
}

public sealed record ManualApp
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Path of an .exe/.lnk/.bat/any file, or a URI.</summary>
    public required string Target { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public DateTimeOffset AddedAt { get; init; }
}

/// <summary>A desktop shortcut that "Tidy desktop" moved away, with what is needed to put it back.</summary>
public sealed record ArchivedShortcut(string OriginalPath, string ArchivedPath, DateTimeOffset MovedAt);

/// <summary>library.json: the only file whose loss would hurt. Immutable; replaced as a whole on each change.</summary>
public sealed record LibraryData
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;
    public IReadOnlyDictionary<string, AppUserData> Apps { get; init; } = new Dictionary<string, AppUserData>();
    public IReadOnlyList<string> FavoriteOrder { get; init; } = [];
    public IReadOnlyList<string> CustomOrder { get; init; } = [];
    public IReadOnlyList<AppCollection> Collections { get; init; } = [];
    public IReadOnlyList<CategoryInfo> CustomCategories { get; init; } = [];
    public IReadOnlyList<ManualApp> ManualApps { get; init; } = [];
    public IReadOnlyList<ArchivedShortcut> ArchivedShortcuts { get; init; } = [];
}
