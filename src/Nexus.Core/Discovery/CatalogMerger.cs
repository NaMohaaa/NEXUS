using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Core.Discovery;

public sealed record MergeContext
{
    public required DateTimeOffset Now { get; init; }
    /// <summary>Folders the user added: what is found there is wanted, even next to a better known app.</summary>
    public IReadOnlyList<string> ExtraFolders { get; init; } = [];
    /// <summary>Tells dead shortcuts from living ones. Null means every target is taken as present.</summary>
    public IPathProbe? Paths { get; init; }
    public ICategorizer? Categorizer { get; init; }
}

/// <summary>
/// Turns the raw findings of all sources into one entry per application. Pure apart from the path probe and the
/// categorizer it is given; the order of the input does not matter.
/// </summary>
/// <remarks>
/// Steps: drop dead targets, join candidates that share an identity key, join the rest only when name and install
/// location agree, attach uninstall-registry data, drop guesses that a better source already covers, then choose
/// name, launch route and a stable id for each group.
/// </remarks>
public static class CatalogMerger
{
    public static List<AppEntry> Merge(IEnumerable<AppCandidate> candidates, Catalog previous, MergeContext context)
    {
        var items = MarkUninstallers([.. candidates]).ConvertAll(c => new MergeItem(c, context.ExtraFolders));
        items.Sort(MergeItem.Compare);

        var registry = items.FindAll(i => i.Candidate.Source == AppSources.Registry);
        var living = items.FindAll(i => !i.Candidate.EnrichOnly && i.Candidate.Launch is not null && IsAlive(i, context.Paths));

        var groups = JoinByKey(living);
        AttachAliases(groups, registry);
        groups = JoinByProduct(groups);
        AttachRegistry(groups, registry);
        groups = DropCoveredGuesses(groups);

        var ids = AssignIds(groups, previous);
        var names = ChooseNames(groups);
        var entries = new List<AppEntry>(groups.Count);
        for (var i = 0; i < groups.Count; i++) entries.Add(Build(groups[i], ids[i].Id, ids[i].FirstSeen ?? context.Now, names[i], context.Categorizer));

        Sort(entries);
        return entries;
    }

    internal static void Sort(List<AppEntry> entries) => entries.Sort(static (a, b) =>
    {
        var order = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return order != 0 ? order : string.CompareOrdinal(a.Id, b.Id);
    });

    // ---- Which candidates count ------------------------------------------------------------------

    /// <summary>
    /// The command Windows runs to remove a program is not that program, whatever the shortcut to it is called and in which
    /// language. A shortcut or file with the very name of the product is believed, for the odd record that names the app itself.
    /// </summary>
    private static List<AppCandidate> MarkUninstallers(List<AppCandidate> candidates)
    {
        var products = candidates.Where(c => c.UninstallKey is not null).ToLookup(c => c.UninstallKey!, c => AppNames.Key(c.Name).Base, StringComparer.Ordinal);
        if (products.Count == 0) return candidates;
        return candidates.ConvertAll(c =>
            c.Kind == EntryKind.App && c.Source is not (AppSources.Manual or AppSources.Registry) && IdentityKeys.FilePath(c) is { } path
            && products[IdentityKeys.ExeKeys(path, c.Arguments).First()] is var names && names.Any()
            && !names.Contains(AppNames.Key(c.Name).Base) && !names.Contains(AppNames.Fold(PathRules.FileStem(path)))
                ? c with { Kind = EntryKind.Uninstaller, KindReason = "Uninstaller" }
                : c);
    }

    private static bool IsAlive(MergeItem item, IPathProbe? paths)
    {
        if (paths is null) return true;
        var c = item.Candidate;
        if (IdentityKeys.FilePath(c) is { } target && paths.Check(target) == PathState.Missing) return false;
        if (c.Launch is { Kind: LaunchKind.ShellItem } launch && paths.Check(launch.Target) == PathState.Missing) return false;
        return c.Source != AppSources.Games || c.InstallLocation is null || paths.Check(c.InstallLocation) != PathState.Missing;
    }

    // ---- Joining ---------------------------------------------------------------------------------

    private static List<MergeGroup> JoinByKey(List<MergeItem> items)
    {
        var parent = Enumerable.Range(0, items.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }

        var byKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
            foreach (var key in items[i].Keys)
            {
                if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = [];
                list.Add(i);
            }

        foreach (var (key, members) in byKey)
            for (var x = 0; x < members.Count; x++)
                for (var y = x + 1; y < members.Count; y++)
                {
                    var (a, b) = (items[members[x]], items[members[y]]);
                    if (!CanShare(key, a, b)) continue;
                    var (p, q) = (Find(members[x]), Find(members[y]));
                    // Lower index wins, which keeps the result independent of dictionary order.
                    if (p != q) parent[Math.Max(p, q)] = Math.Min(p, q);
                }

        return [.. Enumerable.Range(0, items.Count).GroupBy(Find).OrderBy(g => g.Key).Select(g => new MergeGroup(g.Select(i => items[i])))];
    }

    private static bool CanShare(string key, MergeItem a, MergeItem b)
    {
        // An app and its uninstaller are never one entry, even if a vendor reuses the program for both.
        if ((a.Candidate.Kind == EntryKind.Uninstaller) != (b.Candidate.Kind == EntryKind.Uninstaller)) return false;
        if (!key.StartsWith("aumid:", StringComparison.Ordinal)) return true;

        // Only package ids are guaranteed unique. Sloppy desktop programs ship ids copied from samples, so ask for a second sign.
        if (a.Candidate.PackageFamilyName is not null || b.Candidate.PackageFamilyName is not null) return true;
        if (a.File is null || b.File is null) return true;
        return a.File == b.File || a.Root is not null && a.Root == b.Root || a.Name.Base == b.Name.Base;
    }

    private static void AttachAliases(List<MergeGroup> groups, List<MergeItem> registry)
    {
        var byFile = registry.Where(r => r.File is not null && !r.File.StartsWith(@"c:\windows\", StringComparison.Ordinal)).ToLookup(r => r.File!, StringComparer.Ordinal);
        foreach (var group in groups)
            foreach (var item in group.Items)
                if (item is { File: not null, Arguments: "" })
                    foreach (var record in byFile[item.File]) group.Aliases.Add(record.Name.Base);
    }

    /// <summary>Same name plus evidence of being the same product. Repeats until nothing changes because each join adds evidence.</summary>
    private static List<MergeGroup> JoinByProduct(List<MergeGroup> groups)
    {
        var result = new List<MergeGroup>(groups);
        while (true)
        {
            (MergeGroup Into, MergeGroup From)? best = null;
            var bestScore = 0;
            var position = new Dictionary<MergeGroup, int>(result.Count);
            for (var i = 0; i < result.Count; i++) position[result[i]] = i;

            var byName = new Dictionary<string, List<MergeGroup>>(StringComparer.Ordinal);
            foreach (var group in result)
            {
                if (group.IsHelper) continue;
                foreach (var name in group.NameBases)
                {
                    if (!byName.TryGetValue(name, out var list)) byName[name] = list = [];
                    list.Add(group);
                }
            }

            foreach (var name in byName.Keys.Order(StringComparer.Ordinal))
            {
                var same = byName[name];
                for (var x = 0; x < same.Count; x++)
                    for (var y = x + 1; y < same.Count; y++)
                    {
                        if (ReferenceEquals(same[x], same[y])) continue;
                        var score = SameProductScore(same[x], same[y]);
                        if (score <= bestScore) continue;
                        best = (same[x], same[y]);
                        bestScore = score;
                    }
            }

            if (best is not { } pair) return result;
            var (into, from) = position[pair.Into] < position[pair.From] ? pair : (pair.From, pair.Into);
            into.Absorb(from);
            result.Remove(from);
        }
    }

    /// <summary>0 when the groups must stay apart; higher for better evidence.</summary>
    private static int SameProductScore(MergeGroup a, MergeGroup b)
    {
        // Web apps, Store apps and library games have exact ids. If those differed, a similar name means nothing.
        if (a.Items.Exists(i => i.IsHosted) || b.Items.Exists(i => i.IsHosted)) return 0;
        if (a.IsPackaged || b.IsPackaged) return 0;
        if (HasExactId(a) && HasExactId(b)) return 0;
        if (AppNames.VersionsConflict(a.NameItem.Name.Version, b.NameItem.Name.Version)) return 0;

        var (left, right) = (a.NameItem.Name.Architecture, b.NameItem.Name.Architecture);
        // "Cheat Engine" and "Cheat Engine (64-bit)" side by side in the Start menu are the vendor's two programs.
        if (a.IsVendorListed && b.IsVendorListed ? left != right : left is not null && right is not null && left != right) return 0;

        var score = 0;
        foreach (var x in a.Items)
            foreach (var y in b.Items)
            {
                if (x.File is not null && x.File == y.File)
                {
                    if (x.Arguments != y.Arguments) return 0;
                    score = Math.Max(score, 4);
                }
                else if (x.Product is not null && x.Product == y.Product) score = Math.Max(score, 3);
                else if (x.Location is not null && y.File is not null && PathRules.IsUnder(y.File, x.Location)) score = Math.Max(score, 3);
                else if (y.Location is not null && x.File is not null && PathRules.IsUnder(x.File, y.Location)) score = Math.Max(score, 3);
                else if (x.Root is not null && x.Root == y.Root) score = Math.Max(score, 2);
                // Firefox puts a small "Firefox.exe" on the desktop that only starts the installed one.
                else if ((x.IsLooseDesktopProgram || y.IsLooseDesktopProgram) && Publishers.Same(x.Candidate.Publisher, y.Candidate.Publisher)) score = Math.Max(score, 1);
            }
        return score;
    }

    private static bool HasExactId(MergeGroup group) =>
        group.Items.Exists(i => i.Keys.Any(k => k.StartsWith("steam:", StringComparison.Ordinal) || k.StartsWith("manual:", StringComparison.Ordinal)));

    // ---- Registry data ---------------------------------------------------------------------------

    private static void AttachRegistry(List<MergeGroup> groups, List<MergeItem> registry)
    {
        var records = registry.ConvertAll(r => (Item: r, WebApp: IdentityKeys.WebAppId(r.Candidate.Arguments), Folder: UsableFolder(r.Candidate.InstallLocation)));
        var groupNames = Count(groups.Where(g => g.Kind <= EntryKind.Game).SelectMany(g => g.NameBases));
        var recordNames = Count(registry.Select(r => r.Name.Base));

        foreach (var group in groups)
        {
            if (group.IsPackaged || group.Kind == EntryKind.SystemTool) continue;
            var webApp = group.Items.Select(i => IdentityKeys.WebAppId(i.Candidate.Arguments)).FirstOrDefault(id => id is not null);
            var hosted = group.Items.Exists(i => i.IsHosted);
            var bestScore = 0;
            foreach (var record in records)
            {
                var score = Score(group, record.Item, record.WebApp, record.Folder, webApp, hosted);
                // Some installers leave the entry of the version they replaced behind.
                if (score > bestScore || score == bestScore && score > 0 && record.Item.Candidate.InstalledAt > group.Registry!.Candidate.InstalledAt)
                    (group.Registry, bestScore) = (record.Item, score);
            }
            group.SettleName();
        }

        int Score(MergeGroup group, MergeItem record, string? recordWebApp, string? folder, string? webApp, bool hosted)
        {
            if (recordWebApp is not null || webApp is not null || hosted) return recordWebApp is not null && recordWebApp == webApp ? 1000 : 0;
            var sameName = group.NameBases.Contains(record.Name.Base);
            var bonus = (sameName ? 50 : 0) + (record.Candidate.Publisher is null ? 0 : 5);
            foreach (var item in group.Items)
            {
                if (item.File is null || PathRules.IsWindowsPath(item.File)) continue;
                if (item.File == record.File) return 500 + bonus;
                if (folder is not null && PathRules.IsUnder(item.File, folder)) return 100 + Math.Min(folder.Length, 200) + bonus;
            }
            return sameName && group.Kind <= EntryKind.Game && groupNames[record.Name.Base] == 1 && recordNames[record.Name.Base] == 1 ? 10 : 0;
        }

        static Dictionary<string, int> Count(IEnumerable<string> names)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var name in names) counts[name] = counts.GetValueOrDefault(name) + 1;
            return counts;
        }

        // Some installers register "C:\Program Files" or a drive root; that would claim everything.
        static string? UsableFolder(string? folder) => folder is not null && PathRules.InstallRootOfFolder(folder) is not null ? PathRules.Normalize(folder) : null;
    }

    // ---- Guesses ---------------------------------------------------------------------------------

    /// <summary>
    /// Programs that were only found by looking into folders or the registry go when a shortcut, Store entry or game
    /// library already leads to that product.
    /// </summary>
    private static List<MergeGroup> DropCoveredGuesses(List<MergeGroup> groups)
    {
        var known = groups.FindAll(g => !g.IsWeak && !g.IsHelper);
        var kept = new List<MergeGroup>(groups.Count);
        kept.AddRange(groups.Where(g => !g.IsWeak));

        // Registry before App Paths before folders, so the best guess for a product is the one that stays.
        foreach (var guess in groups.Where(g => g.IsWeak).OrderBy(g => g.Launch.LaunchRank).ThenBy(g => g.Launch, Comparer<MergeItem>.Create(MergeItem.Compare)))
        {
            if (known.Exists(k => Covers(k, guess) || SameListing(k, guess))) continue;
            known.Add(guess);
            kept.Add(guess);
        }
        return kept;
    }

    private static bool Covers(MergeGroup known, MergeGroup guess)
    {
        foreach (var g in guess.Items)
            foreach (var k in known.Items)
            {
                if (g.File is null) continue;
                if (k.Location is not null && PathRules.IsUnder(g.File, k.Location)) return true;
                if (k.File is null) continue;
                if (g.Product is not null && PathRules.IsUnder(k.File, g.Product)) return true;
                if (k.Product is not null && PathRules.IsUnder(g.File, k.Product)) return true;
                // A folder scan offers one program per vendor folder, so any known program in there answers it.
                if (g.Candidate.Source == AppSources.ProgramFolders && g.Root is not null && g.Root == k.Root) return true;
            }
        return false;
    }

    /// <summary>The Store's "Copilot" and a copilotapp.exe by the same company would look like a duplicate to anyone.</summary>
    private static bool SameListing(MergeGroup known, MergeGroup guess)
    {
        if (!known.NameBases.Intersect(guess.NameBases).Any()) return false;
        if (AppNames.VersionsConflict(known.NameItem.Name.Version, guess.NameItem.Name.Version)) return false;
        var a = PublisherOf(known);
        var b = PublisherOf(guess);
        return a is null || b is null || Publishers.Same(a, b);
    }

    // ---- Ids -------------------------------------------------------------------------------------

    private static List<(string Id, DateTimeOffset? FirstSeen)> AssignIds(List<MergeGroup> groups, Catalog previous)
    {
        var owners = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < previous.Entries.Count; i++)
            foreach (var key in previous.Entries[i].Keys)
            {
                if (!owners.TryGetValue(key, out var list)) owners[key] = list = [];
                list.Add(i);
            }

        var keys = groups.ConvertAll(AllKeys);
        var matches = new Dictionary<(int Group, int Old), int>();
        for (var g = 0; g < groups.Count; g++)
            foreach (var key in keys[g])
                if (owners.TryGetValue(key, out var old))
                    foreach (var o in old)
                        matches[(g, o)] = matches.GetValueOrDefault((g, o)) + 1000 * IdentityKeys.Strength(key) / 100 + 1;

        var result = new (string? Id, DateTimeOffset? FirstSeen)[groups.Count];
        var used = new HashSet<string>(StringComparer.Ordinal);
        var taken = new HashSet<int>();
        foreach (var ((g, o), _) in matches.OrderByDescending(m => m.Value)
                     .ThenBy(m => previous.Entries[m.Key.Old].FirstSeen)
                     .ThenBy(m => previous.Entries[m.Key.Old].Id, StringComparer.Ordinal)
                     .ThenBy(m => keys[m.Key.Group][0], StringComparer.Ordinal))
        {
            if (result[g].Id is not null || !taken.Add(o)) continue;
            var entry = previous.Entries[o];
            if (used.Add(entry.Id)) result[g] = (entry.Id, entry.FirstSeen);
        }

        // Fresh ids come from the best key. Handing them out in key order makes even the rare clash deterministic.
        foreach (var g in Enumerable.Range(0, groups.Count).Where(i => result[i].Id is null).OrderBy(i => string.Join('\n', keys[i]), StringComparer.Ordinal))
        {
            var id = keys[g].Select(Digest.ShortId).FirstOrDefault(used.Add);
            for (var n = 2; id is null; n++)
                if (Digest.ShortId(keys[g][0] + "#" + n) is var next && used.Add(next)) id = next;
            result[g] = (id, null);
        }
        return [.. result.Select(r => (r.Id!, r.FirstSeen))];
    }

    /// <summary>Best key first.</summary>
    private static List<string> AllKeys(MergeGroup group) =>
        [.. group.Items.SelectMany(i => i.Keys).Distinct(StringComparer.Ordinal).OrderByDescending(IdentityKeys.Strength).ThenBy(k => k, StringComparer.Ordinal)];

    // ---- Names -----------------------------------------------------------------------------------

    private static List<string> ChooseNames(List<MergeGroup> groups)
    {
        var full = groups.ConvertAll(FullName);
        var clean = new List<string>(groups.Count);
        for (var i = 0; i < groups.Count; i++)
        {
            // Games keep every number, and a manual name is the user's own.
            var keep = groups[i].IsHelper || groups[i].Kind is EntryKind.SystemTool or EntryKind.Game || groups[i].NameItem.Candidate.Source == AppSources.Manual;
            clean.Add(keep ? full[i] : AppNames.Clean(full[i]));
        }

        // "Cheat Engine (32-bit)" and "Cheat Engine (64-bit)" may only be shortened if that leaves them different.
        var shared = clean.Select((name, i) => (name, i)).Where(x => !groups[x.i].IsHelper)
            .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(x => full[x.i]).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .SelectMany(g => g.Select(x => x.i));
        foreach (var i in shared) clean[i] = full[i];
        return clean;
    }

    private static string FullName(MergeGroup group)
    {
        var item = group.NameItem;
        if (item.Candidate.Source == AppSources.Manual) return item.Candidate.Name.Trim();

        var name = AppNames.StripDecorations(item.Candidate.Name);
        // Without a shortcut the uninstall entry knows the product's name better than the file does.
        if (item.NameRank >= 5) name = AppNames.Clean(group.Registry is { } r && !group.Items[0].FromExtraFolder ? r.Candidate.Name : name, allVersions: true);

        // A file called "steam - Shortcut" should still read "Steam" if anything else knows the proper spelling.
        if (name.Any(char.IsLetter) && !name.Any(char.IsUpper))
        {
            var folded = AppNames.Fold(name);
            var better = group.Items.Select(i => i.Candidate.Name).Append(group.Registry?.Candidate.Name ?? "")
                .Select(n => AppNames.Clean(n, allVersions: true))
                .FirstOrDefault(n => n.Any(char.IsUpper) && AppNames.Fold(n) == folded);
            name = better ?? name;
        }
        return name;
    }

    // ---- Building --------------------------------------------------------------------------------

    private static AppEntry Build(MergeGroup group, string id, DateTimeOffset firstSeen, string name, ICategorizer? categorizer)
    {
        var launch = group.Launch.Candidate;
        var registry = group.Registry?.Candidate;
        var packaged = group.Items.Find(i => i.Candidate.PackageFamilyName is not null)?.Candidate;
        var library = group.Items.Find(i => i.Candidate.Source == AppSources.Games)?.Candidate;
        // A shortcut to a Store app may name a browser as its file, one to a game steam.exe; that is not where the app lives.
        var target = packaged ?? library ?? group.Items.Find(i => i.File is not null)?.Candidate;
        var ordered = group.Items.ConvertAll(i => i.Candidate);
        var nameItem = group.NameItem.Candidate;
        var kindItem = library ?? nameItem;

        var icon = launch.IconPath is not null ? launch : target?.IconPath is not null ? target : ordered.Find(c => c.IconPath is not null && IdentityKeys.FilePath(c) is null);

        var entry = new AppEntry
        {
            Id = id,
            Name = name,
            Launch = launch.Launch!,
            Kind = kindItem.Kind,
            KindReason = kindItem.KindReason,
            TargetPath = target is null ? null : IdentityKeys.FilePath(target),
            Arguments = target?.Arguments,
            WorkingDirectory = target?.WorkingDirectory,
            Aumid = packaged?.Aumid ?? First(c => c.Aumid),
            PackageFamilyName = packaged?.PackageFamilyName,
            Publisher = PublisherOf(group),
            Version = packaged?.Version ?? registry?.Version ?? First(c => c.Version),
            Description = First(c => string.Equals(c.Description, name, StringComparison.OrdinalIgnoreCase) ? null : c.Description),
            InstallLocation = First(c => c.InstallLocation) ?? registry?.InstallLocation,
            IconPath = icon?.IconPath,
            IconIndex = icon?.IconIndex ?? 0,
            Keys = AllKeys(group),
            OriginPaths = [.. ordered.Select(c => c.OriginPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            Sources = ordered.Aggregate(registry is null ? AppSources.None : AppSources.Registry, (all, c) => all | c.Source),
            FirstSeen = firstSeen,
            InstalledAt = packaged?.InstalledAt ?? registry?.InstalledAt ?? First(c => c.InstalledAt),
        };
        return entry with { AutoCategory = Categorize(categorizer, entry) };

        T? First<T>(Func<AppCandidate, T?> pick)
        {
            foreach (var c in ordered)
                if (pick(c) is { } value) return value;
            return default;
        }
    }

    private static string? PublisherOf(MergeGroup group)
    {
        if (group.Items.Find(i => i.Candidate.PackageFamilyName is not null) is { } packaged) return Publishers.Clean(packaged.Candidate.Publisher);
        if (Publishers.Clean(group.Registry?.Candidate.Publisher) is { } registered) return registered;
        foreach (var item in group.Items)
            if (Publishers.Clean(item.Candidate.Publisher) is { } own) return own;
        return null;
    }

    private static string Categorize(ICategorizer? categorizer, AppEntry entry)
    {
        if (categorizer is null) return BuiltInCategories.Other;
        try { return categorizer.Categorize(entry); }
        catch (Exception ex)
        {
            Log.Warn($"Categorizing {entry.Name} failed", ex);
            return BuiltInCategories.Other;
        }
    }
}
