using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Search;
using Windows.UI;

namespace Nexus.App.ViewModels;

/// <summary>
/// Everything the dashboard and quick search show, derived from catalog + library + settings.
/// Refresh recomputes it all (a few ms for hundreds of apps) and patches the bound collections in place.
/// </summary>
public sealed partial class LibraryViewModel : Observable
{
    private const int NewForDays = 7;

    private readonly AppHost _host;
    private readonly Dictionary<string, AppItem> _items = [];
    private readonly Stack<ViewKey> _history = new();
    private readonly List<NavItem> _rows = [];
    private List<AppItem> _visible = [];
    private List<AppItem> _hidden = [];
    private List<AppItem> _searchable = [];
    private ILookup<string, AppItem>? _byName;
    private ViewKey _view = new(ViewKind.Home);
    private ObservableCollection<AppItem> _viewItems = [];
    private DispatcherQueueTimer? _refreshTimer;
    private string _query = "";
    private string _title = L.T("Home"), _subtitle = "", _status = "";
    private string _emptyTitle = "", _emptyText = "", _emptyGlyph = "";

    public LibraryViewModel(AppHost host)
    {
        _host = host;
        foreach (var (kind, name, glyph) in new[]
                 {
                     (ViewKind.Home, L.T("Home"), "\uE80F"), (ViewKind.All, L.T("All apps"), "\uE71D"), (ViewKind.Favorites, L.T("Favorites"), "\uE734"),
                     (ViewKind.Recent, L.T("Recent"), "\uE81C"), (ViewKind.Frequent, L.T("Most used"), "\uE9D9"), (ViewKind.New, L.T("Newly added"), "\uE710"),
                     (ViewKind.Store, L.T("Get apps"), "\uE896"), (ViewKind.Packs, L.T("Packs"), "\uE7B8"), (ViewKind.Diary, L.T("PC diary"), "\uE787"),
                     (ViewKind.Uninstall, L.T("Uninstall"), "\uE74D"),
                 })
            _rows.Add(new NavItem(new ViewKey(kind)) { Name = name, Glyph = glyph });
        _rows[0].IsActive = true;
        ShowRows();
    }

    /// <summary>The rows at the top of the sidebar, including those the user has hidden.</summary>
    public IReadOnlyList<NavItem> AllRows => _rows;

    /// <summary>What a row is called in <see cref="NexusSettings.HiddenParts"/>.</summary>
    public static string PartOf(ViewKey key) => key.Kind switch
    {
        ViewKind.Collection => ShownParts.Collection(key.Id!),
        ViewKind.Category => ShownParts.Category(key.Id!),
        _ => ShownParts.Row(key.Kind.ToString()),
    };

    private bool Shows(ViewKey key) => _host.Settings.Current.Shows(PartOf(key));
    private void ShowRows() => MainNav.SyncTo([.. _rows.Where(r => Shows(r.Key))]);

    // ---- Bound state -------------------------------------------------------------------------

    public ObservableCollection<NavItem> MainNav { get; } = [];
    public ObservableCollection<NavItem> CollectionNav { get; } = [];
    public ObservableCollection<NavItem> CategoryNav { get; } = [];

    /// <summary>The main grid. A new instance per view, patched in place while the view stays the same.</summary>
    public ObservableCollection<AppItem> ViewItems { get => _viewItems; private set => Set(ref _viewItems, value); }
    public ObservableCollection<AppItem> Favorites { get; } = [];
    public ObservableCollection<AppItem> Recent { get; } = [];
    public ObservableCollection<AppItem> Frequent { get; } = [];
    public ObservableCollection<CollectionTile> CollectionTiles { get; } = [];

    public ViewKey View => _view;
    /// <summary>Settings and pages such as "Get apps" have nothing of the library on them.</summary>
    public bool ShowsLibrary => _view.Kind != ViewKind.Settings && !IsPage(_view.Kind);
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsScanning => _host.Catalog.IsScanning;

    public bool IsEmpty => _viewItems.Count == 0;
    public string EmptyTitle { get => _emptyTitle; private set => Set(ref _emptyTitle, value); }
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }
    public string EmptyGlyph { get => _emptyGlyph; private set => Set(ref _emptyGlyph, value); }

    /// <summary>These views have an order of their own, so the sort menu does not apply.</summary>
    public bool HasOwnOrder => _view.Kind is ViewKind.Favorites or ViewKind.Collection or ViewKind.Recent or ViewKind.Frequent or ViewKind.New;
    public bool CanReorder => _view.Kind is ViewKind.Home or ViewKind.All or ViewKind.Favorites or ViewKind.Collection;

    public event Action? ViewChanged;
    public event Action? Refreshed;

    // ---- Navigation --------------------------------------------------------------------------

    public void Navigate(ViewKey key, bool remember = true)
    {
        if (key == _view) return;
        if (remember) _history.Push(_view);
        // The same words mean something else in "Get apps", so they do not come along.
        if (IsPage(key.Kind) || IsPage(_view.Kind)) Query = "";
        _view = key;
        if (ShowsLibrary) RebuildView(reset: true);
        UpdateActive();
        ViewChanged?.Invoke();
    }

    /// <summary>These fill the window themselves, see IPage.</summary>
    private static bool IsPage(ViewKind kind) => kind is ViewKind.Store or ViewKind.Packs or ViewKind.Diary or ViewKind.Uninstall;

    public bool GoBack()
    {
        while (_history.TryPop(out var previous))
        {
            if (!Exists(previous)) continue;
            Navigate(previous, remember: false);
            return true;
        }
        return false;
    }

    private bool Exists(ViewKey key) => key.Kind switch
    {
        ViewKind.Collection => _host.Library.Data.Collections.Any(c => c.Id == key.Id),
        ViewKind.Category => _host.Library.Categories.Any(c => c.Id == key.Id),
        _ => true,
    };

    private void UpdateActive()
    {
        foreach (var n in _rows.Concat(CollectionNav).Concat(CategoryNav)) n.IsActive = n.Key == _view;
    }

    // ---- Refresh -----------------------------------------------------------------------------

    /// <summary>Coalesces bursts of changes. The short delay also keeps the layout still while the user double-clicks.</summary>
    public void ScheduleRefresh(int delayMs = 60)
    {
        _refreshTimer ??= CreateTimer();
        _refreshTimer.Stop();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _refreshTimer.Start();

        DispatcherQueueTimer CreateTimer()
        {
            var t = _host.Ui.CreateTimer();
            t.IsRepeating = false;
            t.Tick += (_, _) => Refresh();
            return t;
        }
    }

    /// <summary>Every app, also hidden ones and Windows tools.</summary>
    public IEnumerable<AppItem> Everything => _searchable.Concat(_hidden);

    public AppItem? Find(string id) => _items.GetValueOrDefault(id);

    /// <summary>The app that goes by this name, whatever its version. The names are only prepared when "Get apps" asks.</summary>
    public AppItem? FindByName(string name)
    {
        _byName ??= _searchable.Concat(_hidden).ToLookup(i => AppNames.Key(i.App.Entry.Name).Base);
        return _byName[AppNames.Key(name).Base].FirstOrDefault();
    }

    /// <summary>The same, but Python 3.10 is not Python 3.15. A name without a version stands for all of them.</summary>
    public AppItem? FindByNameAndVersion(string name)
    {
        FindByName(name);
        var key = AppNames.Key(name);
        return _byName![key.Base].FirstOrDefault(i => !AppNames.VersionsConflict(key.Version, AppNames.Key(i.App.Entry.Name).Version));
    }

    public void Refresh()
    {
        var settings = _host.Settings.Current;
        var library = _host.Library;
        var catalog = _host.Catalog.Current;
        var categories = library.Categories.ToDictionary(c => c.Id, c => c.Name);

        // Windows tools stay searchable even when the user keeps them out of the grids.
        var resolved = LibraryQuery.Resolve(catalog, library, settings with { ShowSystemTools = true }, includeHidden: true);
        var firstScan = catalog.Entries.Count > 0 ? catalog.Entries.Min(e => e.FirstSeen) : DateTimeOffset.MinValue;
        var now = DateTimeOffset.Now;

        var alive = new HashSet<string>(resolved.Count);
        List<AppItem> visible = new(resolved.Count), hidden = [], searchable = new(resolved.Count);
        foreach (var app in resolved)
        {
            alive.Add(app.Id);
            var category = categories.GetValueOrDefault(app.CategoryId) ?? categories[BuiltInCategories.Other];
            // Apps found by the very first scan are not "new", they were simply there.
            var isNew = app.User.LaunchCount == 0 && !app.Entry.IsHelper
                        && app.Entry.FirstSeen > firstScan.AddMinutes(5) && now - app.Entry.FirstSeen < TimeSpan.FromDays(NewForDays);
            if (_items.TryGetValue(app.Id, out var item)) item.Update(app, category, isNew);
            else _items[app.Id] = item = new AppItem(_host, app, category, isNew);

            if (app.User.Hidden) { hidden.Add(item); continue; }
            searchable.Add(item);
            if (app.Entry.Kind != EntryKind.SystemTool || settings.ShowSystemTools || app.User.Favorite) visible.Add(item);
        }
        foreach (var gone in _items.Keys.Where(id => !alive.Contains(id)).ToList()) _items.Remove(gone);

        _visible = visible;
        _hidden = hidden;
        _searchable = searchable;
        _byName = null;

        RebuildSearch(library, now);
        RebuildNav(library);
        if (ShowsLibrary)
        {
            if (!Exists(_view)) { _view = new ViewKey(ViewKind.Home); RebuildView(reset: true); UpdateActive(); ViewChanged?.Invoke(); }
            else RebuildView(reset: false);
        }
        RebuildHome(library, now);
        UpdateStatus();
        Refreshed?.Invoke();
    }

    public void ReloadIcons()
    {
        foreach (var item in _items.Values) item.ReloadIcon();
    }

    public void UpdateStatus()
    {
        Raise(nameof(IsScanning));
        var last = _host.Catalog.Current.LastScan;
        Status = IsScanning
            ? (_visible.Count == 0 ? L.T("Finding your apps…") : L.T("Checking for changes…"))
            : last == default ? L.T("Not scanned yet") : L.N(_visible.Count, "{0} apps · Checked {1}", "{0} apps · Checked {1}", AppItem.RelativeTime(last, DateTimeOffset.Now).ToLowerInvariant());
        foreach (var item in _items.Values) item.RefreshLastUsed();
        UpdateEmptyText();
    }

    private void RebuildSearch(ILibraryService library, DateTimeOffset now)
    {
        var collectionsOf = new Dictionary<string, List<string>>();
        foreach (var c in library.Data.Collections)
            foreach (var id in c.AppIds)
                (collectionsOf.TryGetValue(id, out var names) ? names : collectionsOf[id] = []).Add(c.Name);

        _host.Search.Rebuild(_searchable.Select(i =>
        {
            var e = i.App.Entry;
            var keywords = new List<string>(4);
            if (e.TargetPath is { } path) keywords.Add(Path.GetFileNameWithoutExtension(path));
            if (i.Name != e.Name) keywords.Add(e.Name);
            keywords.AddRange(SearchAliases.For(e));
            // "games" still finds games when the category reads "الألعاب".
            if (L.IsArabic && BuiltInCategories.All.FirstOrDefault(c => c.Id == i.App.CategoryId) is { } category) keywords.Add(category.Name);
            if (collectionsOf.TryGetValue(i.Id, out var names)) keywords.AddRange(names);
            var usage = Math.Min(1, UsageRank.Score(i.App.User, now) / 8);
            return new SearchDocument(i.Id, i.Name, e.Publisher, i.CategoryName, keywords, usage * 0.8 + (i.IsFavorite ? 0.2 : 0));
        }));
    }

    private void RebuildNav(ILibraryService library)
    {
        SetCount(ViewKind.All, _visible.Count);
        SetCount(ViewKind.Favorites, _visible.Count(i => i.IsFavorite));
        SetCount(ViewKind.New, _visible.Count(i => i.IsNew));

        var hiddenNav = _rows.FirstOrDefault(n => n.Key.Kind == ViewKind.Hidden);
        if (_hidden.Count > 0 && hiddenNav is null) _rows.Add(hiddenNav = new NavItem(new ViewKey(ViewKind.Hidden)) { Name = L.T("Hidden"), Glyph = "\uED1A" });
        else if (_hidden.Count == 0 && hiddenNav is not null && _view.Kind != ViewKind.Hidden) _rows.Remove(hiddenNav);
        if (hiddenNav is not null) hiddenNav.Count = _hidden.Count;
        ShowRows();

        SyncNav(CollectionNav, library.Data.Collections.Select(c => new ViewKey(ViewKind.Collection, c.Id)).Where(k => _host.Settings.Current.Shows(ShownParts.Collections) && Shows(k)).ToList(), (nav, key) =>
        {
            var c = library.Data.Collections.First(x => x.Id == key.Id);
            nav.Name = c.Name;
            nav.Glyph = c.Glyph;
            nav.Count = c.AppIds.Count(id => _items.TryGetValue(id, out var i) && !i.IsHidden);
            var color = Theme.ParseHex(c.Color, Color.FromArgb(255, 0x7C, 0x8C, 0xFF));
            if (nav.Tint is not SolidColorBrush b || b.Color != color) nav.Tint = new SolidColorBrush(color);
        });

        var perCategory = _visible.GroupBy(i => i.App.CategoryId).ToDictionary(g => g.Key, g => g.Count());
        SyncNav(CategoryNav, library.Categories.Where(c => !c.BuiltIn || perCategory.ContainsKey(c.Id)).Select(c => new ViewKey(ViewKind.Category, c.Id)).Where(k => _host.Settings.Current.Shows(ShownParts.Categories) && Shows(k)).ToList(), (nav, key) =>
        {
            var c = library.Categories.First(x => x.Id == key.Id);
            nav.Name = c.Name;
            nav.Glyph = c.Glyph;
            nav.Count = perCategory.GetValueOrDefault(c.Id);
        });
        UpdateActive();

        void SetCount(ViewKind kind, int count) => _rows.First(n => n.Key.Kind == kind).Count = count;
    }

    private static void SyncNav(ObservableCollection<NavItem> list, List<ViewKey> keys, Action<NavItem, ViewKey> fill)
    {
        var existing = list.ToDictionary(n => n.Key);
        var target = keys.Select(k => existing.GetValueOrDefault(k) ?? new NavItem(k)).ToList();
        foreach (var n in target) fill(n, n.Key);
        list.SyncTo(target);
    }

    private void RebuildHome(ILibraryService library, DateTimeOffset now)
    {
        Favorites.SyncTo(Ordered(_visible.Where(i => i.IsFavorite), library.Data.FavoriteOrder));
        Recent.SyncTo(RecentItems().Take(12).ToList());
        Frequent.SyncTo(FrequentItems(now).Take(12).ToList());

        var existing = CollectionTiles.ToDictionary(t => t.Id);
        var tiles = library.Data.Collections.Select(c => existing.GetValueOrDefault(c.Id) ?? new CollectionTile(c.Id)).ToList();
        foreach (var (tile, c) in tiles.Zip(library.Data.Collections))
        {
            var apps = CollectionItems(c);
            tile.Name = c.Name;
            tile.CountText = L.N(apps.Count, "{0} app", "{0} apps");
            tile.Apps = apps.Take(4).ToList();
            var color = Theme.ParseHex(c.Color, Color.FromArgb(255, 0x7C, 0x8C, 0xFF)) with { A = 0x26 };
            if (tile.Tint is not SolidColorBrush b || b.Color != color) tile.Tint = new SolidColorBrush(color);
        }
        CollectionTiles.SyncTo(tiles);
    }

    private void RebuildView(bool reset)
    {
        var library = _host.Library;
        var settings = _host.Settings.Current;
        var now = DateTimeOffset.Now;
        List<AppItem> Sorted(IEnumerable<AppItem> items) =>
            LibraryQuery.Sort(items.Select(i => i.App), settings.Sort, library.Data.CustomOrder, now).Select(a => _items[a.Id]).ToList();

        var list = _view.Kind switch
        {
            // Home is the curated face: Windows' own tools live under All apps and the Windows category.
            ViewKind.Home when !settings.Shows(ShownParts.HomeApps) => [],
            ViewKind.Home => Sorted(_visible.Where(i => i.App.Entry.Kind != EntryKind.SystemTool || i.IsFavorite)),
            ViewKind.All => Sorted(_visible),
            ViewKind.Favorites => Ordered(_visible.Where(i => i.IsFavorite), library.Data.FavoriteOrder),
            ViewKind.Recent => RecentItems().ToList(),
            ViewKind.Frequent => FrequentItems(now).ToList(),
            ViewKind.New => _visible.Where(i => i.IsNew).OrderByDescending(i => i.App.Entry.FirstSeen).ToList(),
            ViewKind.Hidden => Sorted(_hidden),
            ViewKind.Category => Sorted(_visible.Where(i => i.App.CategoryId == _view.Id)),
            ViewKind.Collection => library.Data.Collections.FirstOrDefault(c => c.Id == _view.Id) is { } c ? CollectionItems(c) : [],
            _ => [],
        };

        if (reset) ViewItems = new ObservableCollection<AppItem>(list);
        else ViewItems.SyncTo(list);

        Title = _view.Kind switch
        {
            ViewKind.Category => library.Categories.FirstOrDefault(c => c.Id == _view.Id)?.Name ?? "",
            ViewKind.Collection => library.Data.Collections.FirstOrDefault(c => c.Id == _view.Id)?.Name ?? "",
            ViewKind.Hidden => L.T("Hidden"),
            _ => _rows.FirstOrDefault(n => n.Key == _view)?.Name ?? "",
        };
        Subtitle = L.N(list.Count, "{0} app", "{0} apps");
        UpdateEmptyText();
        Raise(nameof(HasOwnOrder));
        Raise(nameof(CanReorder));
    }

    private void UpdateEmptyText()
    {
        var firstScan = IsScanning && _items.Count == 0;
        (EmptyGlyph, EmptyTitle, EmptyText) = firstScan
            ? ("\uE721", L.T("Finding your apps"), L.T("The first scan takes a few seconds. Apps appear here as soon as it is done."))
            : _view.Kind switch
            {
                ViewKind.Favorites => ("\uE734", L.T("No favorites yet"), L.T("Right-click any app and choose Add to favorites, or drag it onto Favorites in the sidebar.")),
                ViewKind.Recent => ("\uE81C", L.T("Nothing launched yet"), L.T("Apps you open from NaRa show up here, newest first.")),
                ViewKind.Frequent => ("\uE9D9", L.T("Nothing launched yet"), L.T("Your most used apps collect here as you open them from NaRa.")),
                ViewKind.New => ("\uE710", L.T("No new apps this week"), L.T("When you install something, NaRa finds it by itself and lists it here.")),
                ViewKind.Collection => ("\uE8B7", L.T("This collection is empty"), L.T("Drag apps onto it in the sidebar, or right-click an app and choose Add to collection.")),
                ViewKind.Category => ("\uE8EC", L.T("Nothing in this category"), L.T("Right-click an app and choose Category to move it here.")),
                ViewKind.Hidden => ("\uED1A", L.T("No hidden apps"), L.T("Apps you hide are kept here.")),
                _ => ("\uE71D", L.T("No apps found"), L.T("Try Rescan now in Settings, or add an app yourself.")),
            };
        Raise(nameof(IsEmpty));
    }

    private List<AppItem> Ordered(IEnumerable<AppItem> items, IReadOnlyList<string> order) =>
        LibraryQuery.InOrder(items.Select(i => i.App).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase), order).Select(a => _items[a.Id]).ToList();

    private List<AppItem> CollectionItems(AppCollection c) =>
        c.AppIds.Select(id => _items.GetValueOrDefault(id)).OfType<AppItem>().Where(i => !i.IsHidden).ToList();

    private IEnumerable<AppItem> RecentItems() =>
        _searchable.Where(i => i.App.User.LastLaunched is not null).OrderByDescending(i => i.App.User.LastLaunched);

    private IEnumerable<AppItem> FrequentItems(DateTimeOffset now) =>
        _searchable.Where(i => i.App.User.LaunchCount > 0).OrderByDescending(i => UsageRank.Score(i.App.User, now)).ThenByDescending(i => i.App.User.LaunchCount);

    // ---- Search ------------------------------------------------------------------------------

    public string Query { get => _query; set { if (Set(ref _query, value)) Raise(nameof(IsSearching)); } }
    public bool IsSearching => !string.IsNullOrWhiteSpace(_query);

    public IReadOnlyList<SearchResult> Search(string query, int limit = 40)
    {
        var results = new List<SearchResult>();
        foreach (var hit in _host.Search.Search(query, limit))
            if (_items.TryGetValue(hit.Id, out var item)) results.Add(new SearchResult(item, hit.NameMatches));
        return results;
    }

    /// <summary>What quick search offers before anything is typed: habits first, then favourites.</summary>
    public IReadOnlyList<SearchResult> Suggestions(int limit = 7) =>
        FrequentItems(DateTimeOffset.Now).Concat(Favorites).Concat(_visible.Where(i => i.IsNew)).Concat(_visible.Where(i => i.App.Entry.Kind != EntryKind.SystemTool))
            .Distinct().Take(limit).Select(i => new SearchResult(i, [])).ToList();

    // ---- Ordering ----------------------------------------------------------------------------

    /// <summary>Called after a drag reordered <see cref="ViewItems"/>.</summary>
    public void CommitOrder()
    {
        var ids = ViewItems.Select(i => i.Id).ToList();
        switch (_view.Kind)
        {
            case ViewKind.Favorites:
                _host.Library.SetFavoriteOrder(ids);
                break;
            case ViewKind.Collection when _view.Id is { } id:
                _host.Library.SetCollectionOrder(id, ids);
                break;
            case ViewKind.Home or ViewKind.All:
                // Only what is shown here: the library keeps the rest (Windows tools on Home, hidden and missing apps) in place.
                var before = _host.Library.Data.CustomOrder;
                _host.Library.SetCustomOrder(ids);
                if (_host.Settings.Current.Sort != SortMode.Custom)
                {
                    var previous = _host.Settings.Current.Sort;
                    _host.Settings.Update(s => s with { Sort = SortMode.Custom });
                    _host.Post(new Notice(NoticeKind.Info, L.T("Now using your own order."), L.T("Undo"), () =>
                    {
                        // The drag also wrote over the order arranged earlier. Cleared first, or the apps it did not have would stay in it.
                        _host.Library.SetCustomOrder([]);
                        _host.Library.SetCustomOrder(before);
                        _host.Settings.Update(s => s with { Sort = previous });
                    }));
                }
                break;
        }
    }

    public void CommitFavoriteOrder() => _host.Library.SetFavoriteOrder(Favorites.Select(f => f.Id).ToList());
}
