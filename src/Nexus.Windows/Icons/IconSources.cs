using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Icons;

internal enum IconSourceKind
{
    /// <summary>An item of shell:AppsFolder; Location is its id.</summary>
    AppItem,
    /// <summary>A .lnk, .url or .appref-ms file.</summary>
    Shortcut,
    /// <summary>A picture, or a file with icons inside it.</summary>
    Artwork,
    /// <summary>Whatever Explorer shows for a file.</summary>
    ShellFile,
}

/// <summary>One place an app's icon can come from.</summary>
/// <param name="Stamp">Changes when the file or package behind it is updated.</param>
internal readonly record struct IconSource(IconSourceKind Kind, string Location, int Index, string Stamp);

/// <summary>Where to look for one icon, best place first, and the cache key that follows from it.</summary>
internal sealed class IconRequest
{
    /// <summary>Raise when the pictures would come out differently, so caches of older versions are not reused.</summary>
    private const string PipelineVersion = "1";

    private IconRequest(IReadOnlyList<IconSource> sources, int generation)
    {
        Sources = sources;
        var text = new StringBuilder(PipelineVersion).Append('|').Append(generation);
        foreach (var s in sources) text.Append('\n').Append((int)s.Kind).Append('|').Append(s.Location.ToUpperInvariant()).Append('|').Append(s.Index).Append('|').Append(s.Stamp);
        Key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())).AsSpan(0, 16));
    }

    public string Key { get; }

    /// <summary>The user picked this very picture, so it is worth a download.</summary>
    public bool IsCustom { get; private init; }

    public IReadOnlyList<IconSource> Sources { get; }

    /// <summary>A picture the user picked: a path, or "path,index" for programs and icon libraries.</summary>
    public static IconRequest? ForCustom(string customIcon)
    {
        var (path, index) = SplitLocation(customIcon);
        return path.Length == 0 ? null : new IconRequest([new(IconSourceKind.Artwork, path, index, Stamp(path))], 0) { IsCustom = true };
    }

    public static IconRequest ForEntry(AppEntry entry, int generation = 0)
    {
        var sources = new List<IconSource>(4);
        var launch = entry.Launch;
        var target = launch.Kind == LaunchKind.ShellItem ? AppLauncher.CleanPath(launch.Target) : "";
        void Add(IconSourceKind kind, string location, int index = 0, string? stamp = null)
        {
            if (!sources.Any(s => s.Index == index && string.Equals(s.Location, location, StringComparison.OrdinalIgnoreCase)))
                sources.Add(new(kind, location, index, stamp ?? Stamp(location)));
        }
        void AddFile(string? path, int index, bool named = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            (path, var embedded) = SplitLocation(path);
            if (!Path.IsPathFullyQualified(path)) return;
            // Whoever made a shortcut chose the server it names; showing a tile is no reason to sign in there.
            if (named && PathProbe.IsOnServer(path) && !string.Equals(path, target, StringComparison.OrdinalIgnoreCase)) return;
            var shortcut = IsShortcut(path);
            Add(shortcut ? IconSourceKind.Shortcut : HoldsArtwork(path) ? IconSourceKind.Artwork : IconSourceKind.ShellFile, path, shortcut ? 0 : index != 0 ? index : embedded);
        }

        if (launch.Kind == LaunchKind.AppsFolder || launch.Target.StartsWith(AppLauncher.AppsFolder, StringComparison.OrdinalIgnoreCase))
        {
            // The install folder of a package contains its version, for scans that did not report one.
            Add(IconSourceKind.AppItem, AppLauncher.AppId(launch.Target), 0, entry.IsPackaged ? $"{entry.Version}|{entry.InstallLocation}" : "");
        }
        else if (IsShortcut(target)) AddFile(target, 0);

        AddFile(entry.IconPath, entry.IconIndex, named: true);
        AddFile(target, 0);
        AddFile(entry.TargetPath, 0, named: true);
        foreach (var origin in entry.OriginPaths)
            if (IsShortcut(origin)) AddFile(origin, 0);
        return new IconRequest(sources, generation);
    }

    private static bool IsShortcut(string path) => Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".appref-ms";

    private static bool HoldsArtwork(string path) => Path.GetExtension(path).ToLowerInvariant()
        is ".exe" or ".dll" or ".ico" or ".icl" or ".cpl" or ".scr" or ".mun" or ".ocx" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    /// <summary>Splits "C:\x.dll,-12"; the registry and the edit dialog both use that form.</summary>
    internal static (string Path, int Index) SplitLocation(string location)
    {
        var text = AppLauncher.CleanPath(location);
        var comma = text.LastIndexOf(',');
        return comma > 0 && int.TryParse(text.AsSpan(comma + 1), CultureInfo.InvariantCulture, out var index) ? (text[..comma].TrimEnd().Trim('"'), index) : (text, 0);
    }

    private static string Stamp(string path)
    {
        // This runs on the UI thread; asking an unreachable server for a file date can take half a minute.
        try
        {
            if (PathProbe.IsRemote(path)) return "remote";
            var file = new FileInfo(path);
            return file.Exists ? $"{file.LastWriteTimeUtc.Ticks:x}-{file.Length:x}" : "missing";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return "unreadable"; }
    }
}
