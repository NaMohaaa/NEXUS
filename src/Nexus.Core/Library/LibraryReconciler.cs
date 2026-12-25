using Nexus.Core.Model;

namespace Nexus.Core.Library;

/// <summary>Keeps user data attached to the right apps when the catalog changes underneath it.</summary>
internal static class LibraryReconciler
{
    /// <summary>Returns the same instance when nothing changed.</summary>
    public static LibraryData Reconcile(LibraryData data, IReadOnlyList<AppEntry> entries)
    {
        data = Move(data, FindMoves(data, entries));
        return Refresh(data, entries);
    }

    /// <summary>Old id to new id, for data whose app now appears under another id.</summary>
    private static Dictionary<string, string> FindMoves(LibraryData data, IReadOnlyList<AppEntry> entries)
    {
        var moves = new Dictionary<string, string>();
        var present = entries.Select(e => e.Id).ToHashSet();

        // Two leftovers can claim the same key; the one holding real choices, then the one used last, goes first.
        var leftoverByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, user) in data.Apps.Where(a => !present.Contains(a.Key))
                     .OrderBy(a => LibraryRules.IsPristine(a.Value)).ThenByDescending(a => a.Value.LastLaunched ?? DateTimeOffset.MinValue))
            foreach (var key in user.Keys)
                leftoverByKey.TryAdd(key, id);
        if (leftoverByKey.Count == 0) return moves;

        foreach (var entry in entries)
        {
            if (data.Apps.TryGetValue(entry.Id, out var user) && !LibraryRules.IsPristine(user)) continue;
            foreach (var key in entry.Keys ?? [])
            {
                if (leftoverByKey.TryGetValue(key, out var old) && moves.TryAdd(old, entry.Id)) break;
            }
        }
        return moves;
    }

    private static LibraryData Move(LibraryData data, Dictionary<string, string> moves)
    {
        if (moves.Count == 0) return data;
        var apps = new Dictionary<string, AppUserData>(data.Apps);
        foreach (var (from, to) in moves)
        {
            if (!apps.Remove(from, out var user)) continue;
            apps[to] = user;
            Log.Info($"User data of {from} now belongs to {to}");
        }
        return data with
        {
            Apps = apps,
            FavoriteOrder = Rename(data.FavoriteOrder),
            CustomOrder = Rename(data.CustomOrder),
            Collections = data.Collections.Select(c => c.AppIds.Any(moves.ContainsKey) ? c with { AppIds = Rename(c.AppIds) } : c).ToArray(),
        };

        string[] Rename(IReadOnlyList<string> ids) => ids.Select(id => moves.GetValueOrDefault(id, id)).Distinct().ToArray();
    }

    /// <summary>Records names and keys of installed apps the user touched. Data of absent apps stays as it is.</summary>
    private static LibraryData Refresh(LibraryData data, IReadOnlyList<AppEntry> entries)
    {
        var referenced = LibraryRules.ReferencedIds(data);
        Dictionary<string, AppUserData>? apps = null;

        foreach (var entry in entries)
        {
            var known = data.Apps.TryGetValue(entry.Id, out var user);
            if (!known && !referenced.Contains(entry.Id)) continue;
            user ??= AppUserData.Default;
            var keys = LibraryRules.Unique(entry.Keys);
            if (known && user.LastKnownName == entry.Name && user.Keys.SequenceEqual(keys)) continue;
            apps ??= new Dictionary<string, AppUserData>(data.Apps);
            apps[entry.Id] = user with { Keys = keys, LastKnownName = entry.Name };
        }

        foreach (var (id, user) in data.Apps)
        {
            if (referenced.Contains(id) || !LibraryRules.IsPristine(user)) continue;
            apps ??= new Dictionary<string, AppUserData>(data.Apps);
            apps.Remove(id);
        }
        return apps is null ? data : data with { Apps = apps };
    }
}
