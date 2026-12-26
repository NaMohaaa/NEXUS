using System.Text.RegularExpressions;
using Nexus.Core.Discovery;

namespace Nexus.Core.Uninstalling;

/// <summary>Which folder names can only mean one app. Names are compared whole, reduced to letters and digits.</summary>
public static partial class OwnNames
{
    private const int ShortestName = 4;

    // Names that many programs give to their files and folders, and names of companies with more than one product.
    private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "application", "applications", "programs", "program", "launcher", "setup", "install", "installer", "uninstall", "uninstaller", "update", "updater", "client", "player", "studio",
        "games", "game", "common", "data", "appdata", "cache", "temp", "logs", "config", "settings", "backup", "backups", "user", "users", "public", "system", "tools", "tool", "utility",
        "utilities", "test", "desktop", "service", "services", "server", "manager", "helper", "main", "start", "home", "code", "editor", "browser", "viewer", "agent", "assistant", "music",
        "video", "photos", "pictures", "documents", "downloads", "projects", "files", "file", "help", "info", "monitor", "control", "remote", "driver", "drivers", "runtime", "engine",
        "portable", "portableapps", "software", "freeware", "misc", "stuff", "utils", "shared", "suite", "chocolatey",
        "python", "pythonw", "java", "javaw", "node", "nodejs", "electron", "perl", "ruby", "unity", "unrealengine", "packages", "programdata", "desktopapp", "default", "local", "roaming",
        "microsoft", "windows", "google", "apple", "adobe", "nvidia", "nvidiacorporation", "intel", "autodesk", "corsair", "logitech", "logi", "razer", "asus", "gigabyte", "realtek",
        "mozilla", "oracle", "jetbrains", "github", "valve", "electronicarts", "ubisoft", "epic", "epicgames", "riotgames", "rockstargames", "blizzard", "blizzardentertainment", "samsung", "sony",
        "lenovo", "dell", "amazon", "meta", "facebook", "tencent", "netease", "bytedance", "openai", "anthropic", "programfiles", "onedrive", "startmenu", "fonts", "history", "identities", "connecteddevicesplatform",
    };

    /// <summary>The names worth looking for, out of an app's name, its folder and its program file.</summary>
    public static IReadOnlyList<string> For(params IEnumerable<string?> names) =>
        [.. names.OfType<string>().SelectMany(n => new[] { AppNames.Fold(n), AppNames.Key(n).Base }).Where(IsTelling).Distinct(StringComparer.Ordinal)];

    public static bool IsTelling(string folded) =>
        folded.Length >= ShortestName && !Generic.Contains(folded) && !folded.All(char.IsDigit) && !PathRules.IsStructuralFolder(folded);

    /// <summary>"Discord Inc." and "Discord": a company with and without its legal form.</summary>
    public static IReadOnlyList<string> VendorNames(params IEnumerable<string?> vendors) =>
        [.. vendors.OfType<string>().SelectMany(v => new[] { AppNames.Fold(v), AppNames.Fold(LegalForm().Replace(v, "")) }).Where(v => v.Length > 1).Distinct(StringComparer.Ordinal)];

    [GeneratedRegex(@"[\s,]+(?:inc|llc|ltd|limited|gmbh|ag|corp|corporation|company|co|s\.?r\.?o|s\.?a|b\.?v|pty|foundation|software|technologies|technology|the)\b\.?(?=[\s,.]|$)|\(.*\)|\.$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegalForm();
}
