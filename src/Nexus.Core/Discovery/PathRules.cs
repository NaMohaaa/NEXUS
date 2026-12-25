using System.Text.RegularExpressions;

namespace Nexus.Core.Discovery;

/// <summary>String-only knowledge about where Windows software lives. Never touches the disk.</summary>
public static partial class PathRules
{
    private static readonly HashSet<string> DriveContainers = new(StringComparer.Ordinal)
    {
        "program files", "program files (x86)", "programdata", "xboxgames", "games", "apps", "tools", "portable", "portableapps", "epic games", "gog games",
    };

    private static readonly HashSet<string> UserContainers = new(StringComparer.Ordinal)
    {
        "desktop", "documents", "downloads", "onedrive", "apps", "tools", "games",
    };

    // Folders that hold the binaries of one product rather than separate products.
    private static readonly HashSet<string> StructuralFolders = new(StringComparer.Ordinal)
    {
        "app", "apps", "application", "applications", "bin", "bin32", "bin64", "binaries", "build", "cef", "client", "common", "core", "current", "data", "dist",
        "lib", "main", "portal", "production", "program", "release", "resources", "root", "runtime", "system_tray", "webdeploy", "win32", "win64", "x64", "x86",
        "32bit", "64bit", "amd64", "arm64", "_retail_", "production_",
    };

    /// <summary>Lower case, back slashes, no quotes, no doubled or trailing separators, so equal files compare equal.</summary>
    public static string Normalize(string path)
    {
        var text = path.Trim().Trim('"').Replace('/', '\\').ToLowerInvariant();
        var share = text.StartsWith(@"\\", StringComparison.Ordinal);
        while (text.IndexOf(@"\\", share ? 2 : 0, StringComparison.Ordinal) is >= 0 and var at) text = text.Remove(at, 1);
        if (text.Contains(@"\.", StringComparison.Ordinal) && text.Split('\\').Any(s => s is "." or ".."))
        {
            var kept = new List<string>();
            foreach (var part in text.Split('\\'))
            {
                if (part == ".") continue;
                if (part == ".." && kept.Count > 1) kept.RemoveAt(kept.Count - 1);
                else if (part != "..") kept.Add(part);
            }
            text = string.Join('\\', kept);
        }
        return text.Length > 3 ? text.TrimEnd('\\') : text;
    }

    public static bool IsUnder(string path, string folder)
    {
        var p = Normalize(path);
        var f = Normalize(folder);
        return p.Length > f.Length && p.StartsWith(f, StringComparison.Ordinal) && (f.EndsWith('\\') || p[f.Length] == '\\');
    }

    public static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    /// <summary>In the Windows directory of any drive.</summary>
    public static bool IsWindowsPath(string path)
    {
        var text = Normalize(path);
        return text.Length > 11 && text.AsSpan(1).StartsWith(@":\windows\", StringComparison.Ordinal);
    }

    public static string FileName(string path)
    {
        var cut = path.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? path : path[(cut + 1)..];
    }

    public static string FileStem(string path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? name : name[..dot];
    }

    public static string Extension(string path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? "" : name[dot..].ToLowerInvariant();
    }

    public static string? Folder(string path)
    {
        var cut = path.LastIndexOfAny(['\\', '/']);
        return cut <= 0 ? null : path[..cut];
    }

    /// <summary>
    /// The folder an installer would have created for this file: "C:\Program Files\Vendor" for anything below it,
    /// "C:\PCSX2" at a drive root, the game folder inside a Steam library. Null for loose files.
    /// </summary>
    public static string? InstallRoot(string filePath) => Root(filePath, isFolder: false);

    public static string? InstallRootOfFolder(string folder) => Root(folder, isFolder: true);

    private static string? Root(string path, bool isFolder)
    {
        var text = Normalize(path);
        var parts = text.Split('\\');
        var folders = isFolder ? parts.Length : parts.Length - 1;
        var container = ContainerLength(parts);
        return container < folders ? string.Join('\\', parts, 0, container + 1) : null;
    }

    /// <summary>
    /// The product's own folder: like <see cref="InstallRoot"/> but one level deeper when that is a vendor folder
    /// with one sub-folder per product ("C:\Program Files\Blackmagic Design\DaVinci Resolve").
    /// </summary>
    public static string? ProductFolder(string filePath)
    {
        var parts = Normalize(filePath).Split('\\');
        var folders = parts.Length - 1;
        var container = ContainerLength(parts);
        if (container >= folders) return null;
        var length = container + 1;
        if (length < folders && !StructuralFolders.Contains(parts[length]) && !IsVersionLike(parts[length])) length++;
        return string.Join('\\', parts, 0, length);
    }

    /// <summary>True when the path contains a segment that changes with every update of the app.</summary>
    public static bool IsVersioned(string path) => Normalize(path).Split('\\').Any(IsVersionLike);

    public static bool IsStructuralFolder(string name) => StructuralFolders.Contains(name.ToLowerInvariant()) || IsVersionLike(name.ToLowerInvariant());

    private static bool IsVersionLike(string segment) => VersionSegment().IsMatch(segment);

    /// <summary>Number of leading segments that are shared by unrelated programs.</summary>
    private static int ContainerLength(string[] p)
    {
        for (var i = 1; i + 1 < p.Length; i++)
            if (p[i] == "steamapps" && p[i + 1] == "common") return i + 2;

        if (p.Length < 2) return 1;
        if (p[0].Length == 0) return 4; // \\server\share splits into "", "", server, share
        if (p[1] == "windows") return 1;
        if (DriveContainers.Contains(p[1])) return p.Length > 2 && p[2] == "windowsapps" ? 3 : 2;
        if (p[1] != "users" || p.Length < 4) return 1;

        if (p[3] == "appdata" && p.Length > 5)
        {
            if (p[4] != "local") return 5;
            if (p[5] is "programs" or "temp") return 6;
            return p.Length > 6 && p[5] == "microsoft" && p[6] == "windowsapps" ? 7 : 5;
        }
        if (p[3] == "scoop" && p.Length > 4 && p[4] == "apps") return 5;
        return UserContainers.Contains(p[3]) || p[3].StartsWith("onedrive", StringComparison.Ordinal) ? 4 : 3;
    }

    // 159.0.4402.78, app-1.0.9275, v2.1, 6a0c9611291d45bb9226980209917c3d, {guid}
    [GeneratedRegex(@"^(?:(?:app-|v|version[ -]?)?\d+(?:\.\d+)+(?:[-+_].*)?|[0-9a-f]{16,}|\{[0-9a-f-]{36}\})$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionSegment();
}
