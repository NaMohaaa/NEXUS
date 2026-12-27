using Nexus.Core.Discovery;

namespace Nexus.Core.Uninstalling;

/// <summary>Folders that belong to Windows, to the user or to several programs. Injected, so tests never see the real ones.</summary>
public sealed record ProtectedPlaces
{
    /// <summary>Where installers put programs: Program Files, Program Files (x86), AppData\Local\Programs.</summary>
    public IReadOnlyList<string> ProgramRoots { get; init; } = [];
    /// <summary>Where programs keep their data: Roaming, Local, LocalLow, ProgramData.</summary>
    public IReadOnlyList<string> DataRoots { get; init; } = [];
    /// <summary>Never offered themselves, nor any folder above them. What is inside may be.</summary>
    public IReadOnlyList<string> Shared { get; init; } = [];
    /// <summary>Like <see cref="Shared"/>, and nothing inside is offered either.</summary>
    public IReadOnlyList<string> Sealed { get; init; } = [];
    /// <summary>The user's own folders: Desktop, Documents, OneDrive and so on. Sealed as well.</summary>
    public IReadOnlyList<string> Personal { get; init; } = [];
    /// <summary>The folder with all user profiles.</summary>
    public string? Users { get; init; }
    public string? Profile { get; init; }
    public string? AppData { get; init; }

    public IEnumerable<string> All => [.. ProgramRoots, .. DataRoots, .. Shared, .. Sealed, .. Personal, .. new[] { Users, Profile, AppData }.OfType<string>()];

    /// <summary>Such a place, or a folder that has one in it.</summary>
    public bool Has(string path) => All.Any(p => PathRules.SamePath(p, path) || PathRules.IsUnder(p, path));
}

/// <summary>
/// May this path ever be offered for removal? Every answer that is not a clear yes is a no: a folder left behind costs disk
/// space, a wrong one costs somebody's files. All methods return the reason for a no, in English, and null for a yes.
/// </summary>
public static class PathGuard
{
    public const string Unclear = "its location is not clear";
    public const string Windows = "it belongs to Windows";
    public const string SharedFolder = "other programs use that folder too";
    public const string Yours = "it is among your own files";
    public const string Drive = "it is on a removable or network drive, or on one that is not connected";
    public const string Link = "it is a link to another place, or in the cloud";
    public const string TooHigh = "the folder is directly on the drive, where anything could be in it";

    private static readonly HashSet<string> WindowsFolders = new(StringComparer.Ordinal)
    {
        "windowsapps", "modifiablewindowsapps", "windowspowershell", "internet explorer", "reference assemblies", "msbuild", "dotnet", "microsoft.net",
        "uninstall information", "installshield installation information", "microsoft update health tools", "common files",
    };

    private static readonly HashSet<string> NeverInside = new(StringComparer.Ordinal)
    {
        "windowsapps", "$recycle.bin", "system volume information", "package cache", "windows.old", "$windows.~bt", "$windows.~ws", "winsxs",
    };

    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// The path in its one plain spelling, or null when Windows could read it in more than one way: relative, on a server, with "..",
    /// with dots or spaces at the end of a name (Windows drops them, which leads to another folder), with a stream or a variable in it.
    /// </summary>
    public static string? Canonical(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var text = path.Replace('/', '\\');
        if (text.StartsWith(@"\\?\", StringComparison.Ordinal)) text = text[4..];
        if (text.Length < 3 || !char.IsAsciiLetter(text[0]) || text[1] != ':' || text[2] != '\\') return null;
        foreach (var c in text.AsSpan(2))
            if (c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') return null;
        if (text.IndexOf('%') is >= 0 and var first && text.IndexOf('%', first + 1) > first) return null;

        var parts = text[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
            if (part[^1] is '.' or ' ' || part[0] == ' ' || Devices.Contains(part.Split('.')[0].TrimEnd())) return null;
        return $"{char.ToUpperInvariant(text[0])}:\\{string.Join('\\', parts)}";
    }

    /// <summary>Whether this is part of Windows, so that the app itself is not one to uninstall.</summary>
    public static bool IsWindows(string path, ProtectedPlaces places)
    {
        if (PathRules.IsWindowsPath(path)) return true;
        foreach (var root in places.ProgramRoots)
            if (PathRules.IsUnder(path, root) && ChildOf(path, root) is var child && (child.StartsWith("windows ", StringComparison.Ordinal) || WindowsFolders.Contains(child))) return true;
        return PathRules.Normalize(path).Split('\\').Contains("windowsapps");
    }

    /// <summary>The limits for everything that is not a shortcut.</summary>
    public static string? Refuse(string? path, ProtectedPlaces places, IPcView pc)
    {
        if (RefuseText(path, places, places.Personal) is { } no) return no;
        return RefuseOnDisk(path!, pc);
    }

    /// <summary>The program file of an app that has no folder of its own. It is exactly what the user pointed at, so it may be in a personal folder. A folder there would be the user's work, so it is never one.</summary>
    public static string? RefuseProgramFile(string? path, ProtectedPlaces places, IPcView pc)
    {
        if (RefuseText(path, places, []) is { } no) return no;
        return RefuseOnDisk(path!, pc) ?? (pc.IsFile(path!) ? null : Unclear);
    }

    public static string? RefuseInstallFolder(string? path, ProtectedPlaces places, IPcView pc) => RefuseInstallFolderName(path, places) ?? RefuseOnDisk(path!, pc);

    /// <summary>The same limits for a folder that is gone already, as far as its name goes: what pointed into it may be offered.</summary>
    public static string? RefuseGoneFolder(string? path, ProtectedPlaces places, IPcView pc) => RefuseInstallFolderName(path, places) ?? (pc.IsOnFixedDrive(path!) ? null : Drive);

    private static string? RefuseInstallFolderName(string? path, ProtectedPlaces places) =>
        // "C:\Program Files\App" and "D:\Games\App", but not "D:\Games".
        RefuseText(path, places, places.Personal) ?? (path!.Split('\\').Length >= 3 ? null : TooHigh);

    /// <summary>Directly in a data root under one of the names, or one level deeper below a vendor.</summary>
    public static string? RefuseDataFolder(string? path, IReadOnlyCollection<string> names, IReadOnlyCollection<string> vendors, ProtectedPlaces places, IPcView pc)
    {
        if (Refuse(path, places, pc) is { } no) return no;
        var parent = PathRules.Folder(path!)!;
        if (!names.Contains(AppNames.Fold(PathRules.FileName(path!)))) return Unclear;
        if (places.DataRoots.Any(r => PathRules.SamePath(r, parent))) return null;
        return vendors.Contains(AppNames.Fold(PathRules.FileName(parent))) && PathRules.Folder(parent) is { } root && places.DataRoots.Any(r => PathRules.SamePath(r, root)) ? null : Unclear;
    }

    private static string? RefuseText(string? path, ProtectedPlaces places, IReadOnlyList<string> personal)
    {
        if (path is null || Canonical(path) != path) return Unclear;
        if (path.Length <= 3) return TooHigh;
        var parts = PathRules.Normalize(path).Split('\\');
        if (IsWindows(path, places) || parts[1] is "windows" or "recovery" or "perflogs" or "boot" || parts.Any(NeverInside.Contains)) return Windows;
        // The library itself. The games below "common" are fine.
        if (parts[^1] is "steamapps" || parts[^1] == "common" && parts[^2] == "steamapps") return SharedFolder;
        if (places.Has(path)) return SharedFolder;
        if (places.Sealed.Any(s => PathRules.IsUnder(path, s))) return Windows;
        if (personal.Any(s => PathRules.IsUnder(path, s))) return Yours;
        if (places.Users is { } users && PathRules.IsUnder(path, users))
        {
            // Somebody else's account, or loose in the user's own. Programs live in AppData.
            if (places.Profile is null || !PathRules.IsUnder(path, places.Profile)) return Yours;
            if (personal.Count > 0 && (places.AppData is null || !PathRules.IsUnder(path, places.AppData))) return Yours;
        }
        return null;
    }

    private static string? RefuseOnDisk(string path, IPcView pc)
    {
        if (!pc.IsOnFixedDrive(path)) return Drive;
        if (!PathRules.SamePath(pc.LongPath(path), path)) return Unclear;
        return pc.HasLink(path) || pc.RealPath(path) is not { } real || !PathRules.SamePath(real, path) ? Link : null;
    }

    private static string ChildOf(string path, string root) => PathRules.Normalize(path)[(PathRules.Normalize(root).Length + 1)..].Split('\\')[0];
}
