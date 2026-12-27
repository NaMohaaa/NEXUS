using Nexus.Core.Model;

namespace Nexus.Core.Library;

/// <summary>What valid library data looks like. Pure functions, shared by loading, importing and editing.</summary>
internal static class LibraryRules
{
    public const int MaxRecentLaunches = 60;

    private static readonly AppCollection DefaultLook = new() { Id = "", Name = "" };

    public static string? Blank(string? text)
    {
        if (text is null) return null;
        // Zero-width characters would give an app or a collection an invisible name.
        // All in one go: what is still in front after one round would go with the next start, and a path would become another one.
        int start = 0, end = text.Length;
        while (start < end && IsNothing(text[start])) start++;
        while (end > start && IsNothing(text[end - 1])) end--;
        return start == end ? null : text[start..end];

        static bool IsNothing(char c) => char.IsWhiteSpace(c) || c is (>= '\u200B' and <= '\u200F') or '\uFEFF';
    }

    /// <summary>"#RRGGBB" in upper case, or null.</summary>
    public static string? HexColor(string? text)
    {
        text = text?.Trim();
        if (text is not ['#', ..] || text.Length != 7) return null;
        foreach (var c in text.AsSpan(1))
            if (!char.IsAsciiHexDigit(c)) return null;
        return text.ToUpperInvariant();
    }

    public static string? KnownCategory(string? id, IReadOnlyList<CategoryInfo> custom)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return BuiltInCategories.All.Any(c => c.Id == id) || custom.Any(c => c.Id == id) ? id : null;
    }

    public static bool IsShownFavorite(AppUserData u) => u.Favorite && !u.Hidden && !u.Removed;

    /// <summary>True when the user decided nothing about the app: only bookkeeping (keys, last name) may be present.</summary>
    public static bool IsPristine(AppUserData u) =>
        u.RecentLaunches.Count == 0
        && u with { RecentLaunches = AppUserData.Default.RecentLaunches, Keys = AppUserData.Default.Keys, LastKnownName = null } == AppUserData.Default;

    /// <summary>Collections and the manual order point at apps too, so the keys of those apps are worth keeping.</summary>
    public static HashSet<string> ReferencedIds(LibraryData d)
    {
        var ids = new HashSet<string>(d.CustomOrder);
        foreach (var c in d.Collections) ids.UnionWith(c.AppIds);
        return ids;
    }

    public static string[] Unique(IEnumerable<string>? ids) =>
        ids is null ? [] : ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();

    /// <summary>
    /// Applies a new order that may cover only part of the list, e.g. what a filtered view shows. Ids that are not
    /// mentioned (filtered out, hidden, not installed right now) keep their place; the others share the remaining places.
    /// </summary>
    public static List<string> Reorder(IReadOnlyList<string> current, IReadOnlyList<string> wanted)
    {
        var mentioned = new HashSet<string>(wanted);
        var result = new List<string>(current.Count + wanted.Count);
        var next = 0;
        foreach (var id in current)
            result.Add(mentioned.Contains(id) ? wanted[next++] : id);
        for (; next < wanted.Count; next++) result.Add(wanted[next]);
        return result;
    }

    public static string ManualName(string? name, string target)
    {
        if (Blank(name) is { } given) return given;
        if (ResolvedApp.LooksLikeUri(target)) return target;
        return Blank(Path.GetFileNameWithoutExtension(target.TrimEnd('\\', '/'))) ?? target;
    }

    /// <summary>Makes anything a file may contain safe to use, without dropping what is merely unusual.</summary>
    public static LibraryData Sanitize(LibraryData d)
    {
        var categories = Categories(d.CustomCategories);
        var collections = Collections(d.Collections);
        var customOrder = Unique(d.CustomOrder);

        var apps = new Dictionary<string, AppUserData>();
        foreach (var (id, user) in d.Apps ?? new Dictionary<string, AppUserData>())
        {
            if (user is null || string.IsNullOrWhiteSpace(id)) continue;
            var clean = App(user, categories);
            if (!IsPristine(clean) || clean.Keys.Count > 0) apps[id] = clean;
        }

        var favorites = Unique(d.FavoriteOrder).Where(id => apps.TryGetValue(id, out var u) && IsShownFavorite(u)).ToList();
        favorites.AddRange(apps.Where(a => IsShownFavorite(a.Value)).Select(a => a.Key).Except(favorites).ToList());

        return new LibraryData
        {
            Apps = apps,
            FavoriteOrder = favorites,
            CustomOrder = customOrder,
            Collections = collections,
            CustomCategories = categories,
            ManualApps = Manual(d.ManualApps),
            ArchivedShortcuts = Archived(d.ArchivedShortcuts),
        };
    }

    public static ArchivedShortcut[] Archived(IReadOnlyList<ArchivedShortcut>? list) =>
        (list ?? []).Where(s => s is not null && !string.IsNullOrWhiteSpace(s.OriginalPath) && !string.IsNullOrWhiteSpace(s.ArchivedPath)).ToArray();

    public static AppCollection Collection(AppCollection c) => c with
    {
        Name = Blank(c.Name) ?? "Collection",
        Glyph = Blank(c.Glyph) ?? DefaultLook.Glyph,
        Color = HexColor(c.Color) ?? DefaultLook.Color,
        AppIds = Unique(c.AppIds),
    };

    private static AppUserData App(AppUserData u, IReadOnlyList<CategoryInfo> custom) => u with
    {
        Name = Blank(u.Name),
        CategoryId = KnownCategory(u.CategoryId, custom),
        IconPath = Blank(u.IconPath),
        NameColor = HexColor(u.NameColor),
        Target = Blank(u.Target),
        Arguments = Blank(u.Arguments),
        WorkingDirectory = Blank(u.WorkingDirectory),
        LaunchCount = Math.Max(0, u.LaunchCount),
        RecentLaunches = u.RecentLaunches is null ? [] : u.RecentLaunches.OrderDescending().Take(MaxRecentLaunches).ToArray(),
        Keys = Unique(u.Keys),
    };

    private static AppCollection[] Collections(IReadOnlyList<AppCollection>? list) =>
        (list ?? []).Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id)).DistinctBy(c => c.Id).Select(Collection).ToArray();

    private static CategoryInfo[] Categories(IReadOnlyList<CategoryInfo>? list) =>
        (list ?? []).Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Id) && Blank(c.Name) is not null
                                && BuiltInCategories.All.All(b => b.Id != c.Id))
            .DistinctBy(c => c.Id)
            .Select(c => new CategoryInfo(c.Id, Blank(c.Name)!, Blank(c.Glyph) ?? LibraryService.CategoryGlyph, BuiltIn: false))
            .ToArray();

    private static ManualApp[] Manual(IReadOnlyList<ManualApp>? list) =>
        (list ?? []).Where(m => m is not null && !string.IsNullOrWhiteSpace(m.Id) && Blank(m.Target) is not null)
            .DistinctBy(m => m.Id)
            .Select(Manual)
            .ToArray();

    public static ManualApp Manual(ManualApp m)
    {
        var target = m.Target.Trim();
        return m with { Target = target, Name = ManualName(m.Name, target), Arguments = Blank(m.Arguments), WorkingDirectory = Blank(m.WorkingDirectory) };
    }
}
