using System.Text.Json.Serialization;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Core.Diary;

public enum DiaryKind { Added, Updated, Removed, StartsWithWindows, NoLongerStarts }

/// <summary>One thing that changed on the PC.</summary>
public sealed record DiaryEntry
{
    public required DateTimeOffset When { get; init; }
    /// <summary>Only the day is known; When is its beginning.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DayOnly { get; init; }
    /// <summary>As the calendar on the wall had it then: a day stays the same day in another time zone.</summary>
    [JsonIgnore]
    public DateTime Day => DayOnly ? When.Date : When.LocalDateTime.Date;
    public required DiaryKind Kind { get; init; }
    /// <summary>The id in the catalog, if NaRa knows which app it is.</summary>
    public string? AppId { get; init; }
    public required string Name { get; init; }
    public string? Publisher { get; init; }
    public string? FromVersion { get; init; }
    public string? ToVersion { get; init; }
    /// <summary>"Get apps" or "Force uninstall" did it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ByNaRa { get; init; }
}

/// <summary>An app the diary knows about: what the next scan is compared with.</summary>
public sealed record KnownApp
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? Publisher { get; init; }
    public string? Version { get; init; }
    public string? PackageFamily { get; init; }
    public AppSources Sources { get; init; }
    /// <summary>The file that is gone once the app is. Null if there is none that would tell.</summary>
    public string? Proof { get; init; }
    /// <summary>First seen then and not written down yet.</summary>
    public DateTimeOffset? New { get; init; }
    /// <summary>The day it came, if that was before NaRa saw it.</summary>
    public DateTimeOffset? Came { get; init; }
    /// <summary>Not there since then.</summary>
    public DateTimeOffset? Missing { get; init; }
    /// <summary>Written down as removed. Kept a while longer, in case it was only being replaced.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsRemoved { get; init; }
}

/// <summary>Something registered to start with Windows, switched on or not.</summary>
public sealed record KnownStart
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? AppId { get; init; }
    public string? Path { get; init; }
    /// <summary>What the diary has it down as.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOn { get; init; }
    /// <summary>Different since then, and not written down yet.</summary>
    public DateTimeOffset? Changed { get; init; }
}

/// <summary>diary.json.</summary>
public sealed record DiaryData
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;
    /// <summary>From here on NaRa has watched itself. What is older comes from Windows.</summary>
    public DateTimeOffset? Since { get; init; }
    public DateTimeOffset LastScan { get; init; }
    /// <summary>Which sources, folders and version of NaRa the known apps come from. What another one finds is not new because of that.</summary>
    public AppSources Sources { get; init; }
    public IReadOnlyList<string> Folders { get; init; } = [];
    public string Reader { get; init; } = "";
    /// <summary>Newest first.</summary>
    public IReadOnlyList<DiaryEntry> Entries { get; init; } = [];
    public IReadOnlyList<KnownApp> Apps { get; init; } = [];
    /// <summary>Null until they were read for the first time.</summary>
    public IReadOnlyList<KnownStart>? Startup { get; init; }
}

/// <param name="Key">Where it is registered; stays the same while the program moves or is switched off.</param>
/// <param name="Name">What the registration is called, which only programmers care about.</param>
/// <param name="IsAllowed">Not switched off in Task Manager.</param>
public sealed record StartupProgram(string Key, string Name, string? Path, string? Arguments, bool IsAllowed);

/// <summary>What one scan has found, and what it could look at.</summary>
public sealed record DiaryScan
{
    public required DateTimeOffset Now { get; init; }
    public required IReadOnlyList<AppEntry> Apps { get; init; }
    /// <summary>Those the user wants searched.</summary>
    public required AppSources Enabled { get; init; }
    /// <summary>Those of them that answered.</summary>
    public required AppSources Sources { get; init; }
    public IReadOnlyList<string> Folders { get; init; } = [];
    /// <summary>The version of NaRa: a newer one may find more, or read names and versions from other places.</summary>
    public string Reader { get; init; } = "";
    /// <summary>Null if they could not be read.</summary>
    public IReadOnlyList<StartupProgram>? Startup { get; init; }
    public required IPathProbe Paths { get; init; }
    /// <summary>When a file came to this PC.</summary>
    public Func<string, DateTimeOffset?> CreatedAt { get; init; } = static _ => null;
    /// <summary>What a program calls itself. Only asked about programs that belong to no app.</summary>
    public Func<string, string?> Describe { get; init; } = static _ => null;
    /// <summary>Whether NaRa has just installed or removed an app of this name.</summary>
    public Func<string, bool> IsOwnWork { get; init; } = static _ => false;
}
