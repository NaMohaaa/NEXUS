using Nexus.Core.Localization;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Core.Library;

/// <summary>
/// library.json in memory. Data is immutable and swapped as a whole, so readers never lock.
/// Changed is raised once per mutation, in mutation order, before the mutating call returns; only when two threads
/// mutate at the same moment may one of them raise the event for both.
/// </summary>
public sealed class LibraryService : ILibraryService, IDisposable
{
    internal const string CategoryGlyph = "\uE8EC";

    private readonly DocumentStore<LibraryData> _store;
    private readonly Lock _gate = new();
    private readonly Queue<LibraryData> _unannounced = new();
    private bool _announcing;
    private volatile LibraryData _data;
    private volatile IReadOnlyList<CategoryInfo> _categories;

    // Where favourites sat before they were hidden, so that undoing puts them back in place. Not worth persisting:
    // after a restart they return at the end.
    private List<string> _favoriteSlots = [];

    public LibraryService(NexusPaths paths)
    {
        _store = new DocumentStore<LibraryData>(paths.Library, NexusJson.Default.LibraryData, new LibraryData(), LibraryData.CurrentSchema);
        _data = _store.Load() is { } loaded ? LibraryRules.Sanitize(loaded) : new LibraryData();
        _categories = AllCategories(_data);
    }

    public LibraryData Data => _data;

    public event EventHandler<LibraryData>? Changed;

    public IReadOnlyList<CategoryInfo> Categories => _categories;

    public AppUserData Get(string appId) => _data.Apps.TryGetValue(appId, out var user) ? user : AppUserData.Default;

    public void Reconcile(IReadOnlyList<AppEntry> entries) => Mutate(d => LibraryReconciler.Reconcile(d, entries));

    // ---- Apps ----

    public void SetFavorite(string appId, bool favorite) => EditApps([appId], u => u with { Favorite = favorite });

    public void SetFavoriteOrder(IReadOnlyList<string> appIds) => Mutate(d =>
    {
        var members = new HashSet<string>(d.FavoriteOrder);
        var order = LibraryRules.Reorder(d.FavoriteOrder, LibraryRules.Unique(appIds).Where(members.Contains).ToList());
        return order.SequenceEqual(d.FavoriteOrder) ? d : d with { FavoriteOrder = order };
    });

    public void SetHidden(string appId, bool hidden) => EditApps([appId], u => u with { Hidden = hidden });

    public void SetRemoved(string appId, bool removed) => EditApps([appId], u => u with { Removed = removed });

    public void SetEdits(string appId, AppEdits edits) => Mutate(d => Edit(d, [appId], u =>
    {
        var name = LibraryRules.Blank(edits.Name);
        return u with
        {
            // Saving the dialog without touching the discovered name must not freeze it.
            Name = name == u.LastKnownName ? null : name,
            CategoryId = LibraryRules.KnownCategory(edits.CategoryId, d.CustomCategories),
            IconPath = LibraryRules.Blank(edits.IconPath),
            Target = LibraryRules.Blank(edits.Target),
            Arguments = LibraryRules.Blank(edits.Arguments),
            WorkingDirectory = LibraryRules.Blank(edits.WorkingDirectory),
            AlwaysAdmin = edits.AlwaysAdmin,
        };
    }));

    public void SetNameColor(IReadOnlyList<string> appIds, string? color) => EditApps(appIds, u => u with { NameColor = LibraryRules.HexColor(color) });

    public void SetCategory(IReadOnlyList<string> appIds, string? categoryId) => Mutate(d =>
    {
        var category = LibraryRules.KnownCategory(categoryId, d.CustomCategories);
        if (category is null && !string.IsNullOrWhiteSpace(categoryId))
        {
            Log.Warn($"Ignored unknown category {categoryId}");
            return d;
        }
        return Edit(d, appIds, u => u with { CategoryId = category });
    });

    public void SetCustomOrder(IReadOnlyList<string> appIds) => Mutate(d =>
    {
        var wanted = LibraryRules.Unique(appIds);
        // Empty is "forget my order", not "a view that shows nothing".
        IReadOnlyList<string> order = wanted.Length == 0 ? [] : LibraryRules.Reorder(d.CustomOrder, wanted);
        return order.SequenceEqual(d.CustomOrder) ? d : d with { CustomOrder = order };
    });

    public void RecordLaunch(string appId, DateTimeOffset when) => EditApps([appId], u =>
    {
        var recent = u.RecentLaunches.Append(when).OrderDescending().Take(LibraryRules.MaxRecentLaunches).ToArray();
        return u with
        {
            LaunchCount = u.LaunchCount == int.MaxValue ? int.MaxValue : u.LaunchCount + 1,
            LastLaunched = u.LastLaunched > when ? u.LastLaunched : when,
            RecentLaunches = recent,
        };
    });

    public void ClearHistory() => Mutate(d => Edit(d, d.Apps.Keys.ToArray(), u => u with
    {
        LaunchCount = 0,
        LastLaunched = null,
        RecentLaunches = u.RecentLaunches.Count == 0 ? u.RecentLaunches : [],
    }));

    // ---- Collections ----

    public AppCollection CreateCollection(string name, string? glyph = null, string? color = null)
    {
        var created = LibraryRules.Collection(new AppCollection
        {
            Id = NewId("col_"),
            Name = LibraryRules.Blank(name) ?? L.T("New collection"),
            Glyph = glyph!,
            Color = color!,
        });
        Mutate(d => d with { Collections = [.. d.Collections, created] });
        return created;
    }

    public void UpdateCollection(string id, string name, string glyph, string color) => EditCollection(id, c => c with
    {
        Name = LibraryRules.Blank(name) ?? c.Name,
        Glyph = LibraryRules.Blank(glyph) ?? c.Glyph,
        Color = LibraryRules.HexColor(color) ?? c.Color,
    });

    public void DeleteCollection(string id) => Mutate(d =>
        d.Collections.Any(c => c.Id == id) ? d with { Collections = d.Collections.Where(c => c.Id != id).ToArray() } : d);

    public void MoveCollection(string id, int newIndex) => Mutate(d =>
    {
        var list = d.Collections.ToList();
        var from = list.FindIndex(c => c.Id == id);
        var to = Math.Clamp(newIndex, 0, Math.Max(0, list.Count - 1));
        if (from < 0 || from == to) return d;
        var moved = list[from];
        list.RemoveAt(from);
        list.Insert(to, moved);
        return d with { Collections = list };
    });

    public void AddToCollection(string id, IReadOnlyList<string> appIds) => EditCollection(id, c =>
    {
        var added = LibraryRules.Unique(appIds).Except(c.AppIds).ToArray();
        return added.Length == 0 ? c : c with { AppIds = [.. c.AppIds, .. added] };
    });

    public void RemoveFromCollection(string id, IReadOnlyList<string> appIds) => EditCollection(id, c =>
    {
        var left = c.AppIds.Except(appIds).ToArray();
        return left.Length == c.AppIds.Count ? c : c with { AppIds = left };
    });

    public void SetCollectionOrder(string id, IReadOnlyList<string> appIds) => EditCollection(id, c =>
    {
        var members = new HashSet<string>(c.AppIds);
        var order = LibraryRules.Reorder(c.AppIds, LibraryRules.Unique(appIds).Where(members.Contains).ToList());
        return order.SequenceEqual(c.AppIds) ? c : c with { AppIds = order };
    });

    // ---- Categories ----

    public CategoryInfo CreateCategory(string name, string? glyph = null)
    {
        var wanted = LibraryRules.Blank(name) ?? L.T("New category");
        CategoryInfo? result = null;
        Mutate(d =>
        {
            result = FindCategory(d, wanted);
            if (result is not null) return d;
            result = new CategoryInfo(NewId("cat_"), wanted, LibraryRules.Blank(glyph) ?? CategoryGlyph, BuiltIn: false);
            return d with { CustomCategories = [.. d.CustomCategories, result] };
        });
        return result!;
    }

    public void RenameCategory(string id, string name, string glyph) => Mutate(d =>
    {
        var old = d.CustomCategories.FirstOrDefault(c => c.Id == id);
        if (old is null) return d;
        var wanted = LibraryRules.Blank(name) ?? old.Name;
        if (FindCategory(d, wanted) is { } other && other.Id != id)
        {
            Log.Warn($"There already is a category named {wanted}; the name stays {old.Name}");
            wanted = old.Name;
        }
        var renamed = old with { Name = wanted, Glyph = LibraryRules.Blank(glyph) ?? old.Glyph };
        return renamed == old ? d : d with { CustomCategories = d.CustomCategories.Select(c => c.Id == id ? renamed : c).ToArray() };
    });

    public void DeleteCategory(string id) => Mutate(d =>
    {
        if (d.CustomCategories.All(c => c.Id != id)) return d;
        var affected = d.Apps.Where(a => a.Value.CategoryId == id).Select(a => a.Key).ToArray();
        return Edit(d, affected, u => u with { CategoryId = null }) with
        {
            CustomCategories = d.CustomCategories.Where(c => c.Id != id).ToArray(),
        };
    });

    // ---- Manual apps and shortcuts ----

    public ManualApp AddManual(string name, string target, string? arguments = null, string? workingDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var app = LibraryRules.Manual(new ManualApp
        {
            Id = NewId("man_"),
            Name = name,
            Target = target,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            AddedAt = DateTimeOffset.Now,
        });
        Mutate(d => d with { ManualApps = [.. d.ManualApps, app] });
        return app;
    }

    public void UpdateManual(ManualApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(app.Target);
        Mutate(d =>
        {
            var old = d.ManualApps.FirstOrDefault(m => m.Id == app.Id);
            // Unknown means it was removed: this is how Undo brings it back.
            if (old is null) return d with { ManualApps = [.. d.ManualApps, LibraryRules.Manual(app)] };
            var updated = LibraryRules.Manual(app with { Name = LibraryRules.Blank(app.Name) ?? old.Name });
            return updated == old ? d : d with { ManualApps = d.ManualApps.Select(m => m.Id == app.Id ? updated : m).ToArray() };
        });
    }

    /// <summary>The id is never used again, so everything that hangs off it goes too.</summary>
    public void RemoveManual(string id) => Mutate(d =>
    {
        if (d.ManualApps.All(m => m.Id != id)) return d;
        var apps = new Dictionary<string, AppUserData>(d.Apps);
        apps.Remove(id);
        return d with
        {
            ManualApps = d.ManualApps.Where(m => m.Id != id).ToArray(),
            Apps = apps,
            FavoriteOrder = Without(d.FavoriteOrder),
            CustomOrder = Without(d.CustomOrder),
            Collections = d.Collections.Select(c => c.AppIds.Contains(id) ? c with { AppIds = Without(c.AppIds) } : c).ToArray(),
        };

        IReadOnlyList<string> Without(IReadOnlyList<string> ids) => ids.Contains(id) ? ids.Where(i => i != id).ToArray() : ids;
    });

    public void SetArchivedShortcuts(IReadOnlyList<ArchivedShortcut> shortcuts) => Mutate(d =>
    {
        var list = LibraryRules.Archived(shortcuts);
        return list.SequenceEqual(d.ArchivedShortcuts) ? d : d with { ArchivedShortcuts = list };
    });

    // ---- Whole file ----

    public void Replace(LibraryData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Mutate(_ => LibraryRules.Sanitize(data));
    }

    public void Flush() => _store.Flush();

    public void Dispose() => _store.Dispose();

    // ---- Plumbing ----

    /// <summary>Returning the same instance from <paramref name="change"/> means "nothing to do".</summary>
    private void Mutate(Func<LibraryData, LibraryData> change)
    {
        lock (_gate)
        {
            var before = _data;
            var after = change(before);
            if (ReferenceEquals(before, after)) return;
            if (!ReferenceEquals(before.CustomCategories, after.CustomCategories)) _categories = AllCategories(after);
            _data = after;
            _store.Save(after);
            _unannounced.Enqueue(after);
        }
        Announce();
    }

    /// <summary>
    /// Listeners run outside the lock, so they may call back in or wait for the UI thread. One thread at a time empties the
    /// queue, which keeps the order without making anyone wait for someone else's listeners.
    /// </summary>
    private void Announce()
    {
        while (true)
        {
            LibraryData data;
            lock (_gate)
            {
                if (_announcing || !_unannounced.TryDequeue(out data!)) return;
                _announcing = true;
            }
            foreach (var handler in Delegate.EnumerateInvocationList(Changed))
            {
                try { handler(this, data); }
                catch (Exception ex) { Log.Error("A library listener failed", ex); }
            }
            lock (_gate) _announcing = false;
        }
    }

    private void EditApps(IReadOnlyList<string> ids, Func<AppUserData, AppUserData> change) => Mutate(d => Edit(d, ids, change));

    /// <summary>Changes user data and keeps FavoriteOrder equal to "favourite and visible".</summary>
    private LibraryData Edit(LibraryData d, IReadOnlyList<string> ids, Func<AppUserData, AppUserData> change)
    {
        Dictionary<string, AppUserData>? apps = null;
        List<string>? favorites = null;
        HashSet<string>? referenced = null;
        foreach (var id in LibraryRules.Unique(ids))
        {
            var before = d.Apps.TryGetValue(id, out var known) ? known : AppUserData.Default;
            var after = change(before);
            if (after == before) continue;

            apps ??= new Dictionary<string, AppUserData>(d.Apps);
            // The keys of an app that sits in a collection are still needed to find it again.
            if (LibraryRules.IsPristine(after) && (after.Keys.Count == 0 || !(referenced ??= LibraryRules.ReferencedIds(d)).Contains(id)))
                apps.Remove(id);
            else
                apps[id] = after;

            var wasShown = LibraryRules.IsShownFavorite(before);
            var isShown = LibraryRules.IsShownFavorite(after);
            if (wasShown == isShown) continue;
            favorites ??= [.. d.FavoriteOrder];
            if (!isShown)
            {
                RememberSlot(favorites, id, stillFavorite: after.Favorite);
                favorites.Remove(id);
            }
            else if (!favorites.Contains(id))
            {
                favorites.Insert(before.Favorite ? RememberedSlot(favorites, id) : favorites.Count, id);
            }
        }
        if (apps is null) return d;
        return d with { Apps = apps, FavoriteOrder = favorites ?? d.FavoriteOrder };
    }

    private void RememberSlot(List<string> favorites, string id, bool stillFavorite)
    {
        // Hiding several apps in a row must remember one order that contains all of them; a reordering in between starts over.
        var at = 0;
        foreach (var known in _favoriteSlots)
            if (at < favorites.Count && favorites[at] == known) at++;
        if (at < favorites.Count) _favoriteSlots = [.. favorites];
        if (!stillFavorite) _favoriteSlots.Remove(id);
    }

    private int RememberedSlot(List<string> favorites, string id)
    {
        var slot = _favoriteSlots.IndexOf(id);
        if (slot < 0) return favorites.Count;
        foreach (var follower in _favoriteSlots.Skip(slot + 1))
            if (favorites.IndexOf(follower) is >= 0 and var at) return at;
        return favorites.Count;
    }

    private void EditCollection(string id, Func<AppCollection, AppCollection> change) => Mutate(d =>
    {
        var old = d.Collections.FirstOrDefault(c => c.Id == id);
        if (old is null) return d;
        var updated = change(old);
        return updated == old ? d : d with { Collections = d.Collections.Select(c => c.Id == id ? updated : c).ToArray() };
    });

    /// <summary>A built-in one goes by its name in every language, or there would be two of them after the language is changed.</summary>
    private static CategoryInfo? FindCategory(LibraryData d, string name)
    {
        return AllCategories(d).FirstOrDefault(c => IsNamed(c) || BuiltInCategories.All.Any(b => b.Id == c.Id && (IsNamed(b) || string.Equals(Arabic.Text(b.Name), name, StringComparison.OrdinalIgnoreCase))));

        bool IsNamed(CategoryInfo c) => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<CategoryInfo> AllCategories(LibraryData d) =>
        [.. BuiltInCategories.All.Select(c => c with { Name = L.T(c.Name) }), .. d.CustomCategories];

    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..12];
}
