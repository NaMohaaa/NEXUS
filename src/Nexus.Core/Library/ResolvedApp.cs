using Nexus.Core.Model;

namespace Nexus.Core.Library;

/// <summary>A discovered entry with the user's choices applied on top.</summary>
public sealed record ResolvedApp(AppEntry Entry, AppUserData User)
{
    public string Id => Entry.Id;
    public string Name => string.IsNullOrWhiteSpace(User.Name) ? Entry.Name : User.Name;
    public string CategoryId => string.IsNullOrEmpty(User.CategoryId) ? Entry.AutoCategory : User.CategoryId;
    public bool IsManual => Entry.Sources.HasFlag(AppSources.Manual);

    /// <summary>What to start, honouring custom target/arguments from the edit dialog.</summary>
    public LaunchSpec EffectiveLaunch
    {
        get
        {
            var hasTarget = !string.IsNullOrWhiteSpace(User.Target);
            var hasArgs = !string.IsNullOrWhiteSpace(User.Arguments);
            var hasDir = !string.IsNullOrWhiteSpace(User.WorkingDirectory);
            if (!hasTarget && !hasArgs && !hasDir) return Entry.Launch;

            if (hasTarget)
            {
                var kind = LooksLikeUri(User.Target!) ? LaunchKind.Uri : LaunchKind.ShellItem;
                return new LaunchSpec(kind, User.Target!, Blank(User.Arguments), Blank(User.WorkingDirectory));
            }

            // Custom arguments cannot be handed to a shortcut reliably, so start what it points at instead.
            var direct = Entry.Launch.Kind != LaunchKind.Uri && !Entry.IsPackaged
                         && Entry.TargetPath is { } exe && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? new LaunchSpec(LaunchKind.ShellItem, exe, Entry.Arguments, Entry.WorkingDirectory)
                : Entry.Launch;
            return direct with
            {
                Arguments = hasArgs ? User.Arguments : direct.Arguments,
                WorkingDirectory = hasDir ? User.WorkingDirectory : direct.WorkingDirectory,
            };
        }
    }

    /// <summary>A protocol, not a drive letter: "steam://…" or "ms-settings:display", but not "C:\…".</summary>
    public static bool LooksLikeUri(string text)
    {
        var colon = text.IndexOf(':');
        if (colon < 2) return false;
        foreach (var c in text.AsSpan(0, colon))
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.')) return false;
        return true;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

public static class UsageRank
{
    private const double HalfLifeDays = 10;

    /// <summary>Recent launches count more: each one halves in weight every ten days.</summary>
    public static double Score(AppUserData user, DateTimeOffset now)
    {
        double score = 0;
        foreach (var t in user.RecentLaunches)
            score += Math.Pow(0.5, Math.Max(0, (now - t).TotalDays) / HalfLifeDays);
        return score;
    }
}

public static class LibraryQuery
{
    /// <summary>NEXUS finds itself like any other installed app. It has no use for its own tile, and must never tidy its own shortcut away.</summary>
    public static bool IsNexus(AppEntry e) =>
        e.TargetPath is { } path
        && (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
            || (string.Equals(Path.GetFileName(path), "NEXUS.exe", StringComparison.OrdinalIgnoreCase) && e.Publisher == "NEXUS"));

    /// <summary>Entries joined with user data, minus what the settings and the user filter out.</summary>
    public static List<ResolvedApp> Resolve(Catalog catalog, ILibraryService library, NexusSettings settings, bool includeHidden = false)
    {
        var list = new List<ResolvedApp>(catalog.Entries.Count);
        foreach (var e in catalog.Entries)
        {
            if (IsNexus(e)) continue;
            var user = library.Get(e.Id);
            if (user.Removed) continue;
            if (user.Hidden && !includeHidden) continue;
            // Favourites always show, whatever the filters say.
            if (!user.Favorite)
            {
                if (e.IsHelper && !settings.ShowHelpers) continue;
                if (e.Kind == EntryKind.SystemTool && !settings.ShowSystemTools) continue;
            }
            list.Add(new ResolvedApp(e, user));
        }
        return list;
    }

    public static IEnumerable<ResolvedApp> Sort(IEnumerable<ResolvedApp> apps, SortMode mode, IReadOnlyList<string> customOrder, DateTimeOffset now) => mode switch
    {
        SortMode.MostUsed => ByName(apps).OrderByDescending(a => UsageRank.Score(a.User, now)),
        SortMode.RecentlyUsed => ByName(apps).OrderByDescending(a => a.User.LastLaunched ?? DateTimeOffset.MinValue),
        SortMode.RecentlyInstalled => ByName(apps).OrderByDescending(a => a.Entry.InstalledAt ?? a.Entry.FirstSeen),
        SortMode.Custom => InOrder(ByName(apps), customOrder),
        _ => ByName(apps),
    };

    /// <summary>Listed ids first, in list order; everything else keeps its incoming order after them.</summary>
    public static IEnumerable<ResolvedApp> InOrder(IEnumerable<ResolvedApp> apps, IReadOnlyList<string> order)
    {
        var rank = new Dictionary<string, int>(order.Count);
        for (var i = 0; i < order.Count; i++) rank.TryAdd(order[i], i);
        return apps.OrderBy(a => rank.GetValueOrDefault(a.Id, int.MaxValue));
    }

    private static IOrderedEnumerable<ResolvedApp> ByName(IEnumerable<ResolvedApp> apps) =>
        apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
}
