using System.Text.RegularExpressions;

namespace Nexus.Core.Discovery;

/// <summary>What a program file says about itself.</summary>
public sealed record ExeFacts
{
    public required string Path { get; init; }
    public long Size { get; init; }
    /// <summary>Windows subsystem in the PE header; false for console programs and drivers.</summary>
    public bool IsGui { get; init; }
    public bool HasIcon { get; init; }
    public string? ProductName { get; init; }
    public string? FileDescription { get; init; }
    public string? CompanyName { get; init; }
    public string? Version { get; init; }
}

/// <summary>A program file with the names of the folders it was found in, outermost first.</summary>
public readonly record struct ProgramFile(string Path, long Size, IReadOnlyList<string> Folders);

/// <summary>Picks the program a person would start out of a folder full of executables. Pure; reads no files.</summary>
public static partial class ExeRules
{
    /// <summary>Program Files: something an installer put there on purpose.</summary>
    public const double ProgramFilesThreshold = 6;
    /// <summary>AppData is full of caches and updaters, so the bar is higher and the program must carry the folder's name.</summary>
    public const double AppDataThreshold = 8;
    /// <summary>A folder the user asked NEXUS to look into: any windowed program with an icon will do.</summary>
    public const double ExtraFolderThreshold = 0;

    public static bool IsInstaller(string fileName) => InstallerFile().IsMatch(fileName);

    /// <summary>File names of helpers, updaters, services, runtimes and command line tools.</summary>
    public static bool IsAuxiliary(string fileName) => AuxiliaryFile().IsMatch(fileName) || Interpreter().IsMatch(fileName);

    public static bool IsNeverAnApp(string fileName) =>
        EntryClassifier.IsUninstallerFile(fileName) || IsInstaller(fileName) || IsAuxiliary(fileName);

    /// <summary>"lghub_agent.exe" is a helper, but "Agent.exe" in a folder called Agent is the app itself.</summary>
    private static bool LooksLikeHelper(string fileName, IReadOnlyList<string> folderNames) =>
        DoubtfulFile().IsMatch(fileName) && !folderNames.Any(f => AppNames.Fold(f) == AppNames.Fold(PathRules.FileStem(fileName)));

    /// <summary>
    /// How convincing the program is as the main app of the given folders (outermost first). Null means "not an app at all".
    /// </summary>
    public static double? Score(ExeFacts exe, IReadOnlyList<string> folderNames)
    {
        var file = PathRules.FileName(exe.Path);
        if (!exe.IsGui || IsNeverAnApp(file) || LooksLikeHelper(file, folderNames)) return null;
        if (AuxiliaryText().IsMatch(exe.FileDescription ?? "") || AuxiliaryText().IsMatch(exe.ProductName ?? "")) return null;

        // Keep BestPossibleScore in step with these numbers.
        var score = exe.HasIcon ? 2.0 : -3.0;
        if (!string.IsNullOrWhiteSpace(exe.ProductName)) score += 1;
        if (!string.IsNullOrWhiteSpace(exe.FileDescription)) score += 1;
        if (!string.IsNullOrWhiteSpace(exe.CompanyName)) score += 0.5;
        return score + NameScore(exe, folderNames);
    }

    private const double BestWithoutName = 2 + 1 + 1 + 0.5 + 2 + 1.5;

    /// <summary>The most a file could score going by its name alone, assuming the best about its contents.</summary>
    private static double BestPossibleScore(ProgramFile program) =>
        BestWithoutName + 5 * program.Folders.Select(f => Similarity(PathRules.FileStem(program.Path), f)).DefaultIfEmpty().Max();

    /// <summary>0 when nothing about the program resembles the folder it is in.</summary>
    public static double NameScore(ExeFacts exe, IReadOnlyList<string> folderNames)
    {
        var stem = PathRules.FileStem(exe.Path);
        double file = 0, text = 0;
        foreach (var folder in folderNames)
        {
            file = Math.Max(file, 5 * Similarity(stem, folder));
            text = Math.Max(text, 2 * Similarity(exe.ProductName, folder) + 1.5 * Similarity(exe.FileDescription, folder));
        }
        return file + text;
    }

    /// <summary>1 for the same name, 0.8 for an acronym, less for partial overlap, 0 for unrelated.</summary>
    public static double Similarity(string? name, string? other)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(other)) return 0;
        var a = AppNames.Key(name).Base;
        var b = AppNames.Key(other).Base;
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        if (AppNames.IsAcronym(name, other) || AppNames.IsAcronym(other, name)) return 0.8;
        var (inner, outer) = a.Length < b.Length ? (a, b) : (b, a);
        if (inner.Length >= 3 && outer.StartsWith(inner, StringComparison.Ordinal)) return Math.Max(0.3, 0.8 * inner.Length / outer.Length);
        if (inner.Length >= 4 && outer.Contains(inner, StringComparison.Ordinal)) return 0.6 * inner.Length / outer.Length;
        return 0;
    }

    /// <summary>
    /// The best program at or above the threshold, or null. Deterministic whatever the input order. Files are read best name
    /// first, and those that cannot win any more are never opened: opening is what takes the time on a first scan.
    /// </summary>
    public static ExeFacts? PickBest(IEnumerable<ProgramFile> programs, Func<string, ExeFacts?> read, double threshold, bool needNameMatch = false)
    {
        ExeFacts? best = null;
        var bestScore = double.MinValue;
        var ranked = programs.Where(p => !IsNeverAnApp(PathRules.FileName(p.Path))).Select(p => (Program: p, Limit: BestPossibleScore(p)))
            // Among equals the larger file comes first, so it goes to the real program rather than its launcher stub.
            .OrderByDescending(p => p.Limit).ThenByDescending(p => p.Program.Size).ThenBy(p => PathRules.Normalize(p.Program.Path), StringComparer.Ordinal);
        foreach (var (program, limit) in ranked)
        {
            if (limit < threshold || limit <= bestScore || needNameMatch && limit <= BestWithoutName) break;
            if (read(program.Path) is not { } exe || Score(exe, program.Folders) is not { } score || score < threshold || score <= bestScore) continue;
            if (needNameMatch && NameScore(exe, program.Folders) < 4) continue;
            (best, bestScore) = (exe, score);
        }
        return best;
    }

    /// <summary>The nicest name available for a program that no shortcut describes.</summary>
    public static string DisplayName(ExeFacts exe, string? folderName)
    {
        var stem = PathRules.FileStem(exe.Path);
        var stemKey = AppNames.Fold(stem);
        var description = Presentable(exe.FileDescription);
        var product = Presentable(exe.ProductName);

        if (description is not null && AppNames.Fold(description) == stemKey) return description;
        if (product is not null && AppNames.Fold(product) == stemKey) return product;
        // Members of a suite: product "Microsoft Office", description "Microsoft Excel", file excel.exe.
        if (description is not null && stemKey.Length >= 4 && AppNames.Fold(description).Contains(stemKey) && product is not null && !AppNames.Fold(product).Contains(stemKey)) return description;
        if (folderName is not null && !PathRules.IsStructuralFolder(folderName)
            && (AppNames.IsAcronym(stem, folderName) || AppNames.Key(folderName).Base == AppNames.Key(stem).Base)) return folderName;
        // "app.exe" without version info says nothing; the folder at least was named by somebody.
        return product ?? description ?? (folderName is not null && PlaceholderText().IsMatch(stem) ? folderName : stem);
    }

    private static string? Presentable(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var clean = AppNames.Clean(text, allVersions: true);
        return clean.Length is > 1 and <= 60 && !PlaceholderText().IsMatch(clean) ? clean : null;
    }

    [GeneratedRegex(@"^(?:setup|install|installer|.*[ _\-.]setup(?:[ _\-.].*)?|setup[ _\-.].*|.*installer.*|.*install|install[ _\-].*|\w+setup(?:[ _\-]?x?(?:64|86|32))?|autorun|(?:.*[ _\-])?bootstrap(?:per)?)\.(?:exe|msi)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerFile();

    [GeneratedRegex(
        """
        update(?:r|s|32|64)?(?:[ _\-.\d]|\.exe$)|updater|^up(?:grade|date)|patcher|crash|bugreport|bug_report|errorreport|sendrpt|senddmp|dumper
        |helper|service|svc\d*\.exe$|daemon|broker|watchdog|monitorhost|handler|elevat|adminproxy
        |redist|dxsetup|dxwebsetup|directx|dotnet|oalinst|physx|ndp\d
        |telemetry|feedback|diagnos|unregister|licens|sysinfo|prereq|compat(?:ibility)?[ _\-]?(?:tool|check)
        |notif(?:y|ier|ication)|tray(?:icon|menu)?\.exe$|splash|injector|native[ _\-]?messag|webview|subprocess|renderer
        |anti-?cheat|battleye|beservice|vanguard|denuvo
        |^7z[ar]?\.exe$|^git(?:k|-gui|-cmd)\.exe$|^(?:ffmpeg|ffprobe|ffplay|curl|wget|aria2c?|yt-dlp|openssl|adb|fastboot|protoc|sqlite3|devcon|dpinst.*|certutil|makensis|nssm|srvany|gswin.*|qt.*designer|assistant|linguist|qml.*)\.exe$
        |(?:^|[ _\-.])(?:cli|cmd|console|tests?|debug|unittest|server|host|worker|engine)\.exe$
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex AuxiliaryFile();

    [GeneratedRegex(@"agent|proxy|container|repair|cleanup|register|activat|migrat|overlay|hook|(?<!down|up)loader|stub|shim|wrapper", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DoubtfulFile();

    [GeneratedRegex(@"^(?:python|pythonw|py|pyw|pip|node|npm|java|javaw|javaws|ruby|rubyw|perl|wperl|php|php-win|lua|luajit|bash|sh|git|dotnet|chrome_proxy|chrome_pwa_launcher|chromedriver|msedgedriver|geckodriver)[\d.\-]*\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Interpreter();

    [GeneratedRegex(@"\b(?:uninstall(?:er)?|setup|installer|installation|install manager|updater|update service|redistributable|crash ?(?:pad|report\w*|handler)|helper|service|redist|anti-?cheat|self-extract\w*|command[ -]line|splash ?screen)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuxiliaryText();

    [GeneratedRegex(@"^(?:application|app|program|product ?name|todo.*|<.*>|electron|setup|launcher|main|default|unknown|microsoft® windows® operating system|.*[\\/].*|.*\.(?:dll|tmp))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderText();
}
