using System.Text.Json.Serialization;

namespace Nexus.Core.Model;

[Flags]
public enum AppSources
{
    None = 0,
    AppsFolder = 1,       // shell:AppsFolder: Store/UWP apps and every registered Start entry
    StartMenu = 2,        // .lnk/.url files of both Start Menu folders
    Desktop = 4,          // .lnk/.url/.exe/.bat of both desktops, plus the NEXUS shortcut archive
    Registry = 8,         // Uninstall keys (HKLM 64/32-bit, HKCU)
    AppPaths = 16,        // App Paths keys
    ProgramFolders = 32,  // shallow look at Program Files, Program Files (x86), AppData, extra folders
    Games = 64,           // Steam / Epic library manifests
    Manual = 128,         // added by the user
    All = AppsFolder | StartMenu | Desktop | Registry | AppPaths | ProgramFolders | Games | Manual,
}

public enum EntryKind
{
    App,
    Game,
    SystemTool,
    // Kinds below are "helpers": kept in the catalog but not shown unless the user asks for them.
    WebLink,
    Document,
    Uninstaller,
    Helper,
}

/// <summary>One raw finding of one source, before merging.</summary>
public sealed record AppCandidate
{
    /// <summary>Exactly one flag.</summary>
    public required AppSources Source { get; init; }
    public required string Name { get; init; }
    /// <summary>Null only when <see cref="EnrichOnly"/> is true.</summary>
    public LaunchSpec? Launch { get; init; }
    public EntryKind Kind { get; init; } = EntryKind.App;
    /// <summary>Short human reason when Kind is a helper, e.g. "Uninstaller", "Web link".</summary>
    public string? KindReason { get; init; }

    /// <summary>Where it was found: .lnk path, registry key path, manifest path.</summary>
    public string? OriginPath { get; init; }
    /// <summary>Resolved full path of the program that ends up running, when there is one.</summary>
    public string? TargetPath { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? Aumid { get; init; }
    public string? PackageFamilyName { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public string? Description { get; init; }
    public string? InstallLocation { get; init; }
    public string? IconPath { get; init; }
    public int IconIndex { get; init; }
    public DateTimeOffset? InstalledAt { get; init; }

    /// <summary>Registry only: the program and arguments that remove this app, in the form of an "exe:" identity key.</summary>
    public string? UninstallKey { get; init; }

    /// <summary>Only adds metadata to an entry another source found; never creates an entry by itself.</summary>
    public bool EnrichOnly { get; init; }

    /// <summary>The file was in use or only in the cloud, so this is just its name. An earlier result for it is better.</summary>
    [JsonIgnore]
    public bool IsUnread { get; init; }
}

/// <summary>One application after merging all candidates that describe it.</summary>
public sealed record AppEntry
{
    /// <summary>Stable across rescans, app updates and reinstalls. User data hangs off it.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required LaunchSpec Launch { get; init; }
    public EntryKind Kind { get; init; } = EntryKind.App;
    public string? KindReason { get; init; }
    public string? TargetPath { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? Aumid { get; init; }
    public string? PackageFamilyName { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public string? Description { get; init; }
    public string? InstallLocation { get; init; }
    public string? IconPath { get; init; }
    public int IconIndex { get; init; }
    /// <summary>A built-in category id, see <see cref="BuiltInCategories"/>.</summary>
    public string AutoCategory { get; init; } = BuiltInCategories.Other;
    /// <summary>Identity keys ("aumid:…", "exe:…", "lnk:…"); any overlap means "same app" on the next scan.</summary>
    public IReadOnlyList<string> Keys { get; init; } = [];
    public IReadOnlyList<string> OriginPaths { get; init; } = [];
    public AppSources Sources { get; init; }
    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset? InstalledAt { get; init; }

    [JsonIgnore]
    public bool IsPackaged => PackageFamilyName is not null;

    [JsonIgnore]
    public bool IsHelper => Kind >= EntryKind.WebLink;
}

/// <summary>Rebuildable cache of everything discovered. Never holds user choices.</summary>
public sealed record Catalog
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;
    public DateTimeOffset LastScan { get; init; }
    public IReadOnlyList<AppEntry> Entries { get; init; } = [];

    public static readonly Catalog Empty = new();
}

public sealed record SourceReport(AppSources Source, int Found, double DurationMs, bool FromCache, string? Error = null);

public sealed record CatalogChange(
    Catalog Catalog,
    IReadOnlyList<AppEntry> Added,
    IReadOnlyList<AppEntry> Removed,
    IReadOnlyList<AppEntry> Updated,
    IReadOnlyList<SourceReport> Reports,
    double DurationMs)
{
    public bool HasChanges => Added.Count + Removed.Count + Updated.Count > 0;
}
