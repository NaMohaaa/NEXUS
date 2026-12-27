using Nexus.Core.Model;

namespace Nexus.Core.Uninstalling;

/// <summary>What an installer wrote about an app under "Uninstall" in the registry. Text from strangers: nothing in it is trusted.</summary>
public sealed record UninstallRecord
{
    /// <summary>Full path of the key, starting with HKEY_.</summary>
    public required string Key { get; init; }
    public string? Name { get; init; }
    public string? Publisher { get; init; }
    public string? InstallLocation { get; init; }
    /// <summary>The file of DisplayIcon, without the icon index.</summary>
    public string? Icon { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    /// <summary>SystemComponent=1: a part of something else that Windows does not list.</summary>
    public bool IsHidden { get; init; }
    public bool NoRemove { get; init; }

    public string KeyName => Key[(Key.LastIndexOf('\\') + 1)..];
}

/// <summary>An App Paths key or a Run value, and the program it starts.</summary>
public sealed record RegisteredProgram(string Key, string? ValueName, string Program);

/// <param name="Target">The program or address it opens; null when only Windows knows.</param>
/// <param name="ProductCode">For shortcuts made by Windows Installer: the product they belong to.</param>
public sealed record ShortcutFact(string Path, string? Target, string? Arguments = null, string? ProductCode = null);

/// <summary>What this PC says about its programs at one moment.</summary>
public sealed record PcFacts
{
    public IReadOnlyList<AppEntry> Entries { get; init; } = [];
    public IReadOnlyList<UninstallRecord> Records { get; init; } = [];
    public IReadOnlyList<RegisteredProgram> AppPaths { get; init; } = [];
    public IReadOnlyList<RegisteredProgram> RunEntries { get; init; } = [];
    public IReadOnlyList<ShortcutFact> Shortcuts { get; init; } = [];
}

/// <summary>
/// The few questions the rules ask the disk and the registry. Read only. Where Windows gives no answer, for example because access is denied,
/// the answer has to be the one that makes NaRa offer less; what that is stands with each question.
/// </summary>
public interface IPcView
{
    /// <summary>In doubt yes: what is not there any more takes its shortcuts and records along.</summary>
    bool Exists(string path);
    /// <summary>In doubt no.</summary>
    bool IsFile(string path);
    /// <summary>In doubt no.</summary>
    bool IsOnFixedDrive(string path);
    /// <summary>The path with 8.3 names such as "PROGRA~1" written out; the same text when there is nothing to write out.</summary>
    string LongPath(string path);
    /// <summary>Where Windows really ends up after following junctions, links and substituted drives; null when that cannot be told.</summary>
    string? RealPath(string path);
    /// <summary>Whether the path or a folder above it is a link of any kind or exists only in the cloud. In doubt yes.</summary>
    bool HasLink(string path);
    /// <summary>Full paths of the folders directly inside. Null when they cannot be listed.</summary>
    IReadOnlyList<string>? Folders(string path);
    /// <summary>Full paths of the keys directly inside, as far as they can be listed.</summary>
    IReadOnlyList<string> SubKeys(string key);
}

/// <summary>Another app on this PC, reduced to what tells whether it uses a folder too.</summary>
public sealed record OtherApp(string Name, IReadOnlyList<string> Paths, IReadOnlyList<string> Names, IReadOnlyList<string> Vendors, IReadOnlyList<string> Origins);

/// <summary>
/// Everything known about one app before its uninstaller runs, because that destroys the evidence. It names things;
/// what of them may be offered is decided by <see cref="UninstallPlanner.Leftovers"/>, each time anew.
/// </summary>
public sealed record UninstallPlan
{
    public required string Name { get; init; }
    public required AppEntry Entry { get; init; }
    /// <summary>Why this app is not NaRa's to remove. Everything else is empty then.</summary>
    public string? Refusal { get; init; }
    public string? Program { get; init; }
    /// <summary>Its uninstall records. Several only when they all run the same command.</summary>
    public IReadOnlyList<UninstallRecord> Records { get; init; } = [];
    /// <summary>Null when there is no uninstaller, or its program is gone.</summary>
    public UninstallCommand? Command { get; init; }
    /// <summary>Set for Store apps, which Windows itself removes.</summary>
    public string? PackageFamily { get; init; }
    public string? Folder { get; init; }
    /// <summary>The app's own record points into the folder, so it is not a guess.</summary>
    public bool FolderConfirmed { get; init; }
    /// <summary>Why no folder is named although the app has one.</summary>
    public string? FolderNote { get; init; }
    /// <summary>A single file someone put somewhere. What lies beside it is none of our business.</summary>
    public bool IsLoose { get; init; }
    /// <summary>A web page, script or game that another program starts: that program must stay.</summary>
    public bool IsHosted { get; init; }

    /// <summary>A web page that a browser shows as an app. It is nothing but its shortcuts and its entry in Windows.</summary>
    public bool IsWebApp { get; init; }
    public bool IsGame { get; init; }
    /// <summary>What a folder of this app may be called, reduced to letters and digits.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];
    public IReadOnlyList<string> Vendors { get; init; } = [];
    public IReadOnlyList<OtherApp> Others { get; init; } = [];
    /// <summary>Other entries of the same program, which go with it: Excel with Word.</summary>
    public IReadOnlyList<string> Together { get; init; } = [];
    /// <summary>Windows lists an app of this name, but nothing proves that it is this one.</summary>
    public string? Namesake { get; init; }
}

public enum LeftoverKind { InstallFolder, ProgramFile, Shortcut, UninstallRecord, AppPath, RunEntry, DataFolder, SoftwareKey }

/// <summary>One thing that can be removed.</summary>
/// <param name="Path">A file, a folder, or a registry key starting with HKEY_.</param>
/// <param name="ValueName">Set when only this value of the key is meant.</param>
/// <param name="Ticked">It certainly belongs to the program alone.</param>
/// <param name="MayHoldUserData">Settings, saves or documents may be in it.</param>
public sealed record Leftover(LeftoverKind Kind, string Path, string? ValueName = null, bool Ticked = false, bool MayHoldUserData = false)
{
    public bool IsRegistry => Kind is LeftoverKind.UninstallRecord or LeftoverKind.AppPath or LeftoverKind.RunEntry or LeftoverKind.SoftwareKey;
    public bool IsFolder => Kind is LeftoverKind.InstallFolder or LeftoverKind.DataFolder;

    public bool SameThing(Leftover other) =>
        Kind == other.Kind && string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && string.Equals(ValueName, other.ValueName, StringComparison.OrdinalIgnoreCase);
}

/// <param name="Notes">What was left alone on purpose, and why, as sentences for the user.</param>
public sealed record LeftoverList(IReadOnlyList<Leftover> Items, IReadOnlyList<string> Notes);
