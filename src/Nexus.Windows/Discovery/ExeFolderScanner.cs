using System.IO.Enumeration;
using Nexus.Core.Discovery;

namespace Nexus.Windows.Discovery;

/// <summary>A program file with the names of the folders it was found in, outermost first.</summary>
internal readonly record struct FoundExe(string Path, long Size, DateTime Written, IReadOnlyList<string> Folders);

/// <summary>
/// A deliberately shallow look into an install folder: the folder, its sub-folders, and one level more where the
/// structure asks for it ("Vendor\Product\app.exe", "obs-studio\bin\64bit\obs64.exe").
/// </summary>
internal static class ExeFolderScanner
{
    private const int MaxDepth = 3;
    /// <summary>Sub-folders looked into per install folder.</summary>
    public const int Thorough = 80;
    /// <summary>Enough for a program in AppData, which rarely has many folders, unlike the data beside it.</summary>
    public const int Brief = 30;
    private const int MaxPrograms = 200;

    private static readonly EnumerationOptions Flat = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    // Never hold the main program but often plenty of others.
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "__installer", "_commonredist", "_redist", "backup", "backups", "cache", "commonredist", "crashpad", "crashreporter", "doc", "docs", "documentation",
        "drivers", "examples", "installer", "installers", "integrations", "jdk", "jre", "lang", "languages", "licenses", "locales", "localization", "logs",
        "node_modules", "pending", "plugins", "prerequisites", "python", "redist", "redistributables", "redists", "resources", "samples", "scripts", "sdk",
        "support", "swiftshader", "temp", "templates", "tests", "third_party", "thirdparty", "tmp", "translations", "uninstall", "update", "updater", "updates",
    };

    // Left behind by Chromium in every profile it keeps: what is below is somebody's data, not a program.
    private static readonly HashSet<string> ProfileMarks = new(StringComparer.OrdinalIgnoreCase) { "GPUCache", "Local Storage", "Code Cache" };

    public static List<FoundExe> List(string folder, CancellationToken ct, int budget = Thorough)
    {
        var found = new List<FoundExe>();
        Visit(folder, [System.IO.Path.GetFileName(folder.TrimEnd('\\'))], depth: 1, found, ref budget, ct);
        return found;
    }

    private static void Visit(string folder, IReadOnlyList<string> names, int depth, List<FoundExe> found, ref int budget, CancellationToken ct)
    {
        if (budget-- <= 0 || found.Count >= MaxPrograms) return;
        ct.ThrowIfCancellationRequested();

        var before = found.Count;
        var children = new List<string>();
        foreach (var entry in Entries(folder))
        {
            if (!entry.IsFolder) found.Add(new FoundExe(System.IO.Path.Combine(folder, entry.Name), entry.Size, entry.Written, names));
            else if (!Ignored.Contains(entry.Name) && entry.Name[0] != '.') children.Add(entry.Name);
        }

        if (children.Exists(ProfileMarks.Contains)) return;
        children.Sort(StringComparer.OrdinalIgnoreCase);
        var onlyChild = children.Count == 1 && found.Count == before;
        foreach (var child in children)
        {
            var deeper = depth switch
            {
                1 => true,
                < MaxDepth => onlyChild || PathRules.IsStructuralFolder(names[^1]) && PathRules.IsStructuralFolder(child),
                _ => false,
            };
            if (deeper) Visit(System.IO.Path.Combine(folder, child), [.. names, child], depth + 1, found, ref budget, ct);
        }
    }

    private readonly record struct Entry(string Name, bool IsFolder, long Size, DateTime Written);

    private static List<Entry> Entries(string folder)
    {
        try
        {
            return [.. new FileSystemEnumerable<Entry>(folder, static (ref e) => new Entry(e.FileName.ToString(), e.IsDirectory, e.Length, e.LastWriteTimeUtc.UtcDateTime), Flat)
            {
                // Junctions lead out of the folder or in circles.
                ShouldIncludePredicate = static (ref e) => e.IsDirectory
                    ? (e.Attributes & FileAttributes.ReparsePoint) == 0
                    : e.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
            }];
        }
        catch (DirectoryNotFoundException)
        {
            return []; // deleted since its parent was listed, or a name that ends in a dot, which normal paths cannot reach
        }
    }

    /// <summary>First-level folders, without junctions. Unreadable or missing roots have none.</summary>
    public static List<string> SubFolders(string root)
    {
        if (!Directory.Exists(root)) return [];
        var folders = new List<string>(new FileSystemEnumerable<string>(root, static (ref e) => e.ToFullPath(), Flat)
        {
            ShouldIncludePredicate = static (ref e) => e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) == 0,
        });
        folders.Sort(StringComparer.OrdinalIgnoreCase);
        return folders;
    }

    public static ExeFacts? PickBest(IEnumerable<FoundExe> programs, double threshold, bool needNameMatch) =>
        ExeRules.PickBest(programs.Select(p => new ProgramFile(p.Path, p.Size, p.Folders)), ExeInspector.Inspect, threshold, needNameMatch);
}
