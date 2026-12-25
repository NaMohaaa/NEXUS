using Nexus.Core.Model;
using Nexus.Core.Search;

namespace Nexus.Core.Categorization;

/// <summary>
/// Picks a built-in category from what identifies an app most reliably down to what merely hints at it.
/// Names are compared by whole words, so "Codename" is not "Code".
/// </summary>
public sealed class RuleBasedCategorizer : ICategorizer
{
    private static readonly Lazy<RuleTable> SharedTable = new(() => new RuleTable(CategoryRules.All));

    /// <summary>Programs that only run something else, given as arguments; they say nothing about what the shortcut is.</summary>
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "conhost", "powershell", "pwsh", "wt", "wscript", "cscript", "mshta", "rundll32", "explorer", "msiexec", "control", "mmc", "notepad",
        "python", "pythonw", "py", "java", "javaw", "node", "update", "appvlp", "wsl", "bash",
    };

    /// <summary>With "--app" on the command line these show one web site as if it were an app.</summary>
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "chrome_proxy", "brave", "brave_proxy", "msedge", "msedge_proxy", "vivaldi", "vivaldi_proxy", "comet", "comet_proxy", "opera",
    };

    public string Categorize(AppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Kind == EntryKind.Game) return BuiltInCategories.Games;
        if (entry.Kind == EntryKind.SystemTool) return BuiltInCategories.System;

        var table = SharedTable.Value;
        var name = FoldedText.Of(entry.Name).ToWords();
        var program = ProgramPath(entry);
        var isOwnProgram = !IsHosted(program, entry.Arguments);

        return table.ById(entry.PackageFamilyName, entry.Aumid, entry.Launch?.Target)
            ?? (isOwnProgram ? table.ByProgram(program) : null)
            ?? table.ByWholeName(name)
            ?? table.ByNamePhrase(name)
            ?? (isOwnProgram ? table.ByFolder(program) : null)
            ?? table.ByFolder(entry.InstallLocation)
            ?? (isOwnProgram ? table.ByPublisher(FoldedText.Of(entry.Publisher).ToWords()) : null)
            ?? table.ByHint(name)
            ?? table.ByHint(FoldedText.Of(entry.Description).ToWords())
            ?? BuiltInCategories.Other;
    }

    /// <summary>Entries of shell:AppsFolder often have no resolved target, but an AppUserModelID that is a path.</summary>
    private static string? ProgramPath(AppEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.TargetPath)) return entry.TargetPath;
        if (entry.Launch is { Kind: LaunchKind.ShellItem, Target: { } target } && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return target;
        return entry.Aumid?.Contains('\\') == true ? entry.Aumid : null;
    }

    private static bool IsHosted(string? program, string? arguments)
    {
        if (program is null || string.IsNullOrWhiteSpace(arguments)) return false;
        var file = RuleTable.FileName(program).ToString();
        return Hosts.Contains(file) || (Browsers.Contains(file) && arguments.Contains("--app", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>The rules, indexed for lookup. Immutable after construction.</summary>
internal sealed class RuleTable
{
    private const int LongestPhrase = 6;

    /// <summary>Words that follow a name without being part of it.</summary>
    private static readonly HashSet<string> Suffixes =
        ["x64", "x86", "64", "32", "bit", "64bit", "32bit", "version", "new", "classic", "user", "system", "preview", "beta", "app", "desktop", "for", "windows", "free", "portable", "shortcut"];

    private readonly Prefixes _ids = new();
    private readonly Prefixes _folders = new();
    private readonly Prefixes _programs = new();
    private readonly Dictionary<string, string> _wholeNames = [];
    private readonly Dictionary<string, string> _phrases = [];
    private readonly Dictionary<string, string> _publishers = [];
    private readonly Dictionary<string, string> _hints = [];

    public RuleTable(IEnumerable<(string Category, string Rules)> source)
    {
        foreach (var (category, rules) in source)
        {
            foreach (var line in rules.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = line.IndexOf(':');
                var kind = line[..colon];
                foreach (var value in line[(colon + 1)..].Split(", ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    Add(kind, value, category);
            }
        }
    }

    /// <summary>Rules that contradict or repeat another one, for the tests.</summary>
    public List<string> Conflicts { get; } = [];

    private void Add(string kind, string value, string category)
    {
        var added = kind switch
        {
            "id" => _ids.TryAdd(value + "*", category),
            "exe" => _programs.TryAdd(value, category),
            "in" => _folders.TryAdd(value, category),
            "is" => _wholeNames.TryAdd(Words(value), category),
            "has" => _phrases.TryAdd(Words(value), category),
            "by" => _publishers.TryAdd(Words(value), category),
            "about" => _hints.TryAdd(Words(value), category),
            _ => throw new FormatException($"Unknown rule kind {kind}"),
        };
        if (!added) Conflicts.Add($"{category} {kind}: {value}");

        static string Words(string text)
        {
            var words = FoldedText.Of(text).ToWords();
            if (words.Length == 0 || words.Count(c => c == ' ') >= LongestPhrase) throw new FormatException($"Unusable rule \"{text}\"");
            return words;
        }
    }

    public string? ById(params ReadOnlySpan<string?> ids)
    {
        string? best = null;
        var length = 0;
        foreach (var id in ids)
            if (id is not null && _ids.Find(id) is { } hit && hit.Length > length) (best, length) = (hit.Category, hit.Length);
        return best;
    }

    public string? ByProgram(string? path)
    {
        if (path is null) return null;
        var file = FileName(path);
        return file.IsEmpty ? null : _programs.Find(file.ToString())?.Category;
    }

    public string? ByWholeName(string name)
    {
        var rest = name;
        while (rest.Length > 0)
        {
            if (_wholeNames.TryGetValue(rest, out var category)) return category;
            if (rest.StartsWith("microsoft ", StringComparison.Ordinal) && _wholeNames.TryGetValue(rest["microsoft ".Length..], out category)) return category;
            var space = rest.LastIndexOf(' ');
            if (space < 0) break;
            var last = rest[(space + 1)..];
            if (!Suffixes.Contains(last) && !IsVersion(last)) break;
            rest = rest[..space];
        }
        return null;
    }

    public string? ByNamePhrase(string name) => FindPhrase(_phrases, name);

    public string? ByPublisher(string publisher) => FindPhrase(_publishers, publisher);

    public string? ByHint(string text) => FindPhrase(_hints, text);

    /// <summary>The innermost folder with a rule decides.</summary>
    public string? ByFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var folders = path.Trim('"', ' ').Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var last = folders.Length - 1;
        if (last >= 0 && Path.HasExtension(folders[last]) && !path.EndsWith('\\') && !path.EndsWith('/'))
        {
            // The program itself. Files directly in C:\Windows belong to it, but not everything below it does.
            last--;
            if (last == 1 && folders[1].Equals("Windows", StringComparison.OrdinalIgnoreCase)) return BuiltInCategories.System;
        }
        for (var i = last; i >= 0; i--)
        {
            // Nobody becomes a developer by having an account called "git".
            if (i > 0 && folders[i - 1].Equals("Users", StringComparison.OrdinalIgnoreCase)) continue;
            if (_folders.Find(folders[i]) is { } hit) return hit.Category;
        }
        return null;
    }

    /// <summary>File name without folder and ".exe"; other extensions stay, as they are not programs.</summary>
    public static ReadOnlySpan<char> FileName(string path)
    {
        var file = path.AsSpan(path.AsSpan().LastIndexOfAny('\\', '/') + 1).Trim("\" ");
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    private static bool IsVersion(string word)
    {
        var digits = word.StartsWith('v') ? word.AsSpan(1) : word.AsSpan();
        return digits.Length > 0 && !digits.ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>Most words first, then most letters: "claude code" beats "claude".</summary>
    private static string? FindPhrase(Dictionary<string, string> rules, string words)
    {
        if (words.Length == 0) return null;
        var lookup = rules.GetAlternateLookup<ReadOnlySpan<char>>();
        string? best = null;
        var (bestCount, bestLength) = (0, 0);
        for (var start = 0; start < words.Length;)
        {
            var end = start;
            for (var count = 1; count <= LongestPhrase && end <= words.Length; count++)
            {
                var space = words.IndexOf(' ', end);
                if (space < 0) space = words.Length;
                var length = space - start;
                if ((count > bestCount || (count == bestCount && length > bestLength)) && lookup.TryGetValue(words.AsSpan(start, length), out var category))
                    (best, bestCount, bestLength) = (category, count, length);
                end = space + 1;
            }
            var next = words.IndexOf(' ', start);
            if (next < 0) break;
            start = next + 1;
        }
        return best;
    }

    /// <summary>Exact texts plus texts ending in *, longest match first. Ignores case.</summary>
    private sealed class Prefixes
    {
        private readonly Dictionary<string, string> _exact = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _open = new(StringComparer.OrdinalIgnoreCase);
        private int _longest;

        public bool TryAdd(string value, string category)
        {
            if (!value.EndsWith('*')) return _exact.TryAdd(value, category);
            _longest = Math.Max(_longest, value.Length - 1);
            return _open.TryAdd(value[..^1], category);
        }

        public (string Category, int Length)? Find(string text)
        {
            if (_exact.TryGetValue(text, out var category)) return (category, text.Length);
            var lookup = _open.GetAlternateLookup<ReadOnlySpan<char>>();
            for (var length = Math.Min(_longest, text.Length); length > 0; length--)
                if (lookup.TryGetValue(text.AsSpan(0, length), out category)) return (category, length);
            return null;
        }
    }
}
