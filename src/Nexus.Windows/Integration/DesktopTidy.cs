using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Integration;

public sealed record DesktopShortcut(string Path, string Name, bool IsPublic);

/// <param name="Moved">For an archive run: where each shortcut was and is now. For a restore run: the given records that are back.</param>
/// <param name="Failed">Full paths of the files that stayed where they were.</param>
/// <param name="Cancelled">The user said no to the administrator prompt. Items that need none were moved all the same.</param>
public sealed record TidyResult(IReadOnlyList<ArchivedShortcut> Moved, IReadOnlyList<string> Failed, bool Cancelled);

/// <summary>Moves app shortcuts off the desktop and back. Nothing is ever deleted or overwritten.</summary>
public sealed class DesktopTidy
{
    private static readonly string[] Programs = [".exe", ".com", ".bat", ".cmd", ".msc", ".cpl", ".appref-ms"];
    private static readonly string[] DocumentSchemes = ["http", "https", "file", "ftp", "mailto"];

    private readonly string _userDesktop, _publicDesktop;

    /// <summary>Null means the real desktops as Windows knows them, wherever OneDrive or the user has moved them.</summary>
    public DesktopTidy(string? userDesktop = null, string? publicDesktop = null)
    {
        _userDesktop = userDesktop ?? KnownFolder(Environment.SpecialFolder.DesktopDirectory);
        _publicDesktop = publicDesktop ?? KnownFolder(Environment.SpecialFolder.CommonDesktopDirectory);
    }

    /// <summary>
    /// Shortcuts on the desktop that start an app. Never lists documents, folders, programs themselves, shortcuts to
    /// folders, documents or web pages, or a shortcut to NEXUS.
    /// </summary>
    /// <param name="isKnownApp">
    /// Gets the full path of a shortcut and says whether NEXUS shows the app behind it. What NEXUS does not show is not
    /// offered, because it would be out of reach once it is off the desktop. Called on the caller's thread.
    /// </param>
    public IReadOnlyList<DesktopShortcut> Find(Func<string, bool> isKnownApp)
    {
        var candidates = StaThread.Run("NEXUS desktop", () => ListAppShortcuts(_userDesktop, false).Concat(ListAppShortcuts(_publicDesktop, true)).ToList()).GetAwaiter().GetResult();
        return candidates.Where(c => isKnownApp(c.Path)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Moves the shortcuts into a folder. Everything from the Public Desktop goes in one step with at most one UAC prompt.</summary>
    /// <param name="owner">Window the UAC prompt belongs to.</param>
    public Task<TidyResult> ArchiveAsync(IReadOnlyList<DesktopShortcut> items, string archiveFolder, nint owner) => StaThread.Run("NEXUS desktop", () =>
    {
        Directory.CreateDirectory(archiveFolder);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = items.DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .Select(i => new FileMove(i.Path, archiveFolder, FreeName(archiveFolder, Path.GetFileName(i.Path), taken))).ToList();
        var (moved, cancelled) = Perform(plan, owner);
        var now = DateTimeOffset.Now;
        return Report(
            plan.Where(p => moved.ContainsKey(p.Source)).Select(p => new ArchivedShortcut(p.Source, moved[p.Source], now)),
            plan.Where(p => !moved.ContainsKey(p.Source)).Select(p => p.Source), cancelled, "archived");
    });

    /// <summary>
    /// Where an archived shortcut is now, or null when it is gone. Switching OneDrive backup on or off moves Documents, and
    /// the archive with it, so it is looked for in the present archive folder as well.
    /// </summary>
    public static string? FindArchived(ArchivedShortcut item, string archiveFolder)
    {
        if (File.Exists(item.ArchivedPath)) return item.ArchivedPath;
        var here = Path.Combine(archiveFolder, Path.GetFileName(item.ArchivedPath));
        return File.Exists(here) ? here : null;
    }

    /// <summary>Puts shortcuts back on the desktop they came from, under a new name if theirs is taken by now.</summary>
    public Task<TidyResult> RestoreAsync(IReadOnlyList<ArchivedShortcut> items, string archiveFolder, nint owner) => StaThread.Run("NEXUS desktop", () =>
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<(ArchivedShortcut Item, FileMove Move)>();
        var back = new List<ArchivedShortcut>();
        var failed = new List<string>();
        foreach (var item in items.DistinctBy(i => i.ArchivedPath, StringComparer.OrdinalIgnoreCase))
        {
            if (FindArchived(item, archiveFolder) is not { } archived || !sources.Add(archived))
            {
                // Explorer's undo brings files back as well.
                if (File.Exists(item.OriginalPath)) back.Add(item);
                else failed.Add(item.ArchivedPath);
                continue;
            }
            // The desktop moves with OneDrive backup too, and its old folder often stays behind, so only the present ones count.
            var folder = _publicDesktop.Equals(Path.GetDirectoryName(item.OriginalPath), StringComparison.OrdinalIgnoreCase) ? _publicDesktop : _userDesktop;
            plan.Add((item, new FileMove(archived, folder, FreeName(folder, Path.GetFileName(item.OriginalPath), taken))));
        }
        var (moved, cancelled) = Perform(plan.ConvertAll(p => p.Move), owner);
        back.AddRange(plan.Where(p => moved.ContainsKey(p.Move.Source)).Select(p => p.Item));
        failed.AddRange(plan.Where(p => !moved.ContainsKey(p.Move.Source)).Select(p => p.Move.Source));
        return Report(back, failed, cancelled, "restored");
    });

    /// <summary>First what the user may move alone, then the rest with administrator rights, so that refusing those costs only the rest.</summary>
    private static (Dictionary<string, string> Moved, bool Cancelled) Perform(List<FileMove> plan, nint owner)
    {
        var writable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool CanAddTo(string folder) => writable.TryGetValue(folder, out var known) ? known : writable[folder] = FileMover.CanAddTo(folder);
        var groups = plan.Where(p => File.Exists(p.Source)).ToLookup(p => FileMover.CanMoveAway(p.Source) && CanAddTo(p.TargetFolder));

        var (moved, cancelled) = FileMover.Move([.. groups[true]], elevate: false, owner);
        var (elevated, refused) = FileMover.Move([.. groups[false]], elevate: true, owner);
        foreach (var (source, target) in elevated) moved[source] = target;
        return (moved, cancelled || refused);
    }

    private static TidyResult Report(IEnumerable<ArchivedShortcut> moved, IEnumerable<string> failed, bool cancelled, string what)
    {
        var result = new TidyResult([.. moved], [.. failed], cancelled);
        Log.Info($"Desktop shortcuts {what}: {result.Moved.Count}, not moved: {result.Failed.Count}{(cancelled ? ", administrator rights refused" : "")}");
        return result;
    }

    private static string FreeName(string folder, string file, HashSet<string> taken)
    {
        string name = Path.GetFileNameWithoutExtension(file), extension = Path.GetExtension(file), candidate = file;
        for (var i = 2; taken.Contains(Path.Combine(folder, candidate)) || Path.Exists(Path.Combine(folder, candidate)); i++) candidate = $"{name} ({i}){extension}";
        taken.Add(Path.Combine(folder, candidate));
        return candidate;
    }

    // ---- What counts as an app shortcut -----------------------------------------------------

    private static IEnumerable<DesktopShortcut> ListAppShortcuts(string desktop, bool isPublic)
    {
        if (!Directory.Exists(desktop)) return [];
        try
        {
            return new DirectoryInfo(desktop).EnumerateFiles().Where(f => IsAppShortcut(f.FullName))
                .Select(f => new DesktopShortcut(f.FullName, Path.GetFileNameWithoutExtension(f.Name), isPublic)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not list {desktop}", ex);
            return [];
        }
    }

    internal static bool IsAppShortcut(string file)
    {
        try
        {
            return Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".appref-ms" => true,
                ".url" => PointsToApp(ReadUrl(file)),
                ".lnk" => ShellLinkFile.TryRead(file) is { } link && PointsToApp(link),
                _ => false,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read {file}", ex);
            return false;
        }
    }

    /// <summary>"steam://rungameid/…" starts something; a web address is a document.</summary>
    private static bool PointsToApp(string? url)
    {
        if (url is null || !AppLauncher.IsLaunchableUri(url)) return false;
        return !DocumentSchemes.Contains(url[..url.IndexOf(':')], StringComparer.OrdinalIgnoreCase);
    }

    private static bool PointsToApp(ShellLinkInfo link)
    {
        // Installed by Windows Installer; the real target is only known to it, and is always a program.
        if (link.IsAdvertised) return true;
        if (link.Path is { } target)
        {
            if (Directory.Exists(target) || !Programs.Any(p => AppLauncher.HasExtension(target, p))) return false;
            var program = Path.GetFileName(target);
            if (program.Equals("NEXUS.exe", StringComparison.OrdinalIgnoreCase) || target.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return false;
            // "explorer.exe D:\Photos" is a folder in disguise; "explorer.exe shell:AppsFolder\…" is an app.
            return !program.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(link.Arguments)
                || link.Arguments.Contains("shell:AppsFolder", StringComparison.OrdinalIgnoreCase);
        }
        // No file behind it. Apps are named by their id alone; places such as the Recycle Bin by "::{…}".
        if (link.TargetName is not { } id || id.StartsWith("::", StringComparison.Ordinal)) return false;
        if (PackagedApps.IsPackagedAumid(id)) return true;
        if (!LaunchInterop.TryParse(AppLauncher.AppsFolder + id, out var pidl)) return false;
        System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pidl);
        return true;
    }

    private static string? ReadUrl(string file)
    {
        foreach (var line in File.ReadLines(file))
            if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line[4..].Trim();
        return null;
    }

    private static string KnownFolder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
}
