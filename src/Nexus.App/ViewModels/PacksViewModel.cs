using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Packs;
using Nexus.Core.Search;
using Nexus.Core.Store;

namespace Nexus.App.ViewModels;

/// <summary>A card on the page "Packs". A pack that was edited gets a new one.</summary>
public sealed partial class PackItem(Pack pack, bool isMine) : Observable
{
    private const int MostLetters = 5;

    private int? _installed;
    private bool _busy;
    private Brush? _tint, _ink;
    private IReadOnlyList<StoreItem>? _letters;

    public Pack Pack => pack;
    /// <summary>Otherwise it is one of the ready-made ones, which stay as they are.</summary>
    public bool IsMine => isMine;
    public bool IsReadyMade => !isMine;
    public string Name => pack.Name;
    public string Description => pack.Description;
    public bool HasDescription => pack.Description.Length > 0;
    public string Glyph => pack.Glyph;
    public Brush Tint => _tint ??= new SolidColorBrush(Theme.ParseHex(pack.Color, default));
    public Brush Ink => _ink ??= new SolidColorBrush(Theme.OnAccent(Theme.ParseHex(pack.Color, default)));

    public IReadOnlyList<StoreItem> Letters => _letters ??= [.. pack.Apps.Take(MostLetters).Select(PacksViewModel.ToStore)];
    public string More => pack.Apps.Count > MostLetters ? $"+{pack.Apps.Count - MostLetters}" : "";
    public string AppNames => string.Join(L.T(", "), pack.Apps.Select(a => a.Name));

    /// <summary>How many are on this PC. Null as long as nobody knows.</summary>
    public int? Installed => _installed;
    public bool IsComplete => _installed == pack.Apps.Count;
    public bool CanInstall => !_busy && pack.Apps.Count > 0;
    public bool HasInstall => !IsComplete;
    public string Caption
    {
        get
        {
            if (!_busy && !IsComplete && _installed is { } here) return L.T("{0} of {1} installed", here, pack.Apps.Count);
            var count = L.N(pack.Apps.Count, "{0} app", "{0} apps");
            return _busy ? L.T("{0} · {1}", count, L.T("Installing…")) : IsComplete ? L.T("{0} · {1}", count, L.T("All installed")) : count;
        }
    }

    public string CaptionName => L.T("{0}: {1}", Caption, AppNames);
    public string InstallName => L.T("Install {0}", Name);
    public string EditName => L.T("{0}, {1}", L.T("Edit"), Name);
    public string CopyName => L.T("{0}, {1}", L.T("Make it mine"), Name);
    public string MoreName => L.T("More for {0}", Name);

    public void Update(int? installed, bool busy)
    {
        if (installed == _installed && busy == _busy) return;
        (_installed, _busy) = (installed, busy);
        Raise("");
    }
}

/// <summary>
/// What the page "Packs" shows, and the collections that are made of packs. It asks WinGet what is installed when the page is opened, not before.
/// </summary>
public sealed partial class PacksViewModel : Observable
{
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(1);
    /// <summary>NaRa notices a new app within about a minute. What is not there by then will not come.</summary>
    private static readonly TimeSpan CollectFor = TimeSpan.FromMinutes(5);

    private readonly AppHost _host;
    private readonly List<PackItem> _ready = [.. PackTemplates.Create().Select(p => new PackItem(p, isMine: false))];
    private List<PackItem> _mine = [];
    private SearchEngine? _index;
    private string _query = "";

    private Dictionary<string, StoreApp> _found = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The ids that were in the last question WinGet answered.</summary>
    private HashSet<string> _known = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Those WinGet has recognized as installed. From then on it is believed as well when it says that one is gone.</summary>
    private readonly HashSet<string> _confirmed = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _asked;
    private Task<bool>? _asking;

    /// <summary>Packs on their way that are to become a collection, with the apps that were missing.</summary>
    private readonly List<(Pack Pack, IReadOnlyList<string> Missing)> _installing = [];
    private readonly List<(PackCollector Collector, DateTimeOffset Until)> _collecting = [];

    public PacksViewModel(AppHost host)
    {
        _host = host;
        Load();
        host.Packs.Changed += () => host.OnUi(() => { Load(); if (IsShown) _ = AskAsync(); });
        host.Downloads.Changed += job =>
        {
            // Every percent of a download arrives here. Only what begins and ends matters.
            if (job is { State: StoreJobState.Running, Progress.Phase: not StorePhase.Waiting }) return;
            host.OnUi(() =>
            {
                if (job.State == StoreJobState.Done) _confirmed.Remove(job.Id);
                SyncItems();
            });
        };
        host.Downloads.Finished += _ => host.OnUi(OnFinished);
        host.Apps.Refreshed += () => { Collect(); SyncItems(); };
    }

    // ---- Bound state -------------------------------------------------------------------------

    public ObservableCollection<PackItem> Mine { get; } = [];
    public ObservableCollection<PackItem> Ready { get; } = [];

    public bool IsWorking => _asking is { IsCompleted: false };
    public bool IsSearching => _query.Length > 0;
    public bool HasNoPacks => _mine.Count == 0 && !IsSearching;
    public bool ShowsMine => Mine.Count > 0 || !IsSearching;
    public bool ShowsReady => Ready.Count > 0;
    public bool FoundNothing => IsSearching && Mine.Count + Ready.Count == 0;
    public string FoundNothingTitle => L.T("Nothing found for “{0}”", _query);

    private bool IsShown => _host.Apps.View.Kind == ViewKind.Packs;

    /// <summary>The page is opened, or opened again.</summary>
    public void Open()
    {
        SyncItems();
        if (DateTimeOffset.Now - _asked > RefreshAfter) _ = AskAsync();
    }

    public void Search(string text)
    {
        _query = text.Trim();
        Show();
    }

    private void Load()
    {
        _mine = [.. _host.Packs.Packs.Select(p => _mine.Find(i => ReferenceEquals(i.Pack, p)) ?? new PackItem(p, isMine: true))];
        _index = null;
        SyncItems();
        Show();
    }

    private void Show()
    {
        var hits = IsSearching ? Index().Search(_query, _mine.Count + _ready.Count).Select(h => h.Id).ToHashSet() : null;
        Mine.SyncTo([.. _mine.Where(Fits)]);
        Ready.SyncTo([.. _ready.Where(Fits)]);
        Raise("");

        bool Fits(PackItem item) => hits is null || hits.Contains(item.Pack.Id);
    }

    private SearchEngine Index()
    {
        if (_index is not null) return _index;
        _index = new SearchEngine();
        _index.Rebuild(_mine.Concat(_ready).Select(i => new SearchDocument(i.Pack.Id, i.Name, null, "", [i.Description, .. i.Pack.Apps.Select(a => a.Name)], 0)));
        return _index;
    }

    // ---- What is installed -------------------------------------------------------------------

    /// <summary>False if there was no answer. Several calls at once share one question.</summary>
    public Task<bool> AskAsync()
    {
        if (_asking is { IsCompleted: false }) return _asking;
        _asking = RunAsync();
        Raise(nameof(IsWorking));
        return _asking;

        async Task<bool> RunAsync()
        {
            await Task.Yield(); // so that _asking is set before anything here changes
            try
            {
                HashSet<string> ids;
                do
                {
                    ids = Ids();
                    var found = await Task.Run(() => _host.Store.FindAsync([.. ids]));
                    (_found, _known, _asked) = (found.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase), ids, DateTimeOffset.Now);
                    _confirmed.UnionWith(found.Where(a => a.Installed is not null).Select(a => a.Id));
                } while (!Ids().IsSubsetOf(ids)); // a pack was added in the meantime
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Packs", ex);
                return false;
            }
            finally
            {
                SyncItems();
                _host.Ui.TryEnqueue(() => Raise(nameof(IsWorking)));
            }
        }

        HashSet<string> Ids() => new(_mine.Concat(_ready).SelectMany(i => i.Pack.Apps).Select(a => a.StoreId).Where(id => StoreShelf.Find(id)?.StorePage is null), StringComparer.OrdinalIgnoreCase);
    }

    private void SyncItems()
    {
        if (!IsShown) return; // Open does it then
        foreach (var item in _mine.Concat(_ready))
        {
            var apps = item.Pack.Apps;
            // Nobody can say what an app that only somebody else's pack knows looks like, until it is on this PC.
            foreach (var letter in item.Letters.Where(l => !l.IsKnown))
                if (_found.GetValueOrDefault(letter.Id) is { Installed: not null } app && _host.Apps.FindByNameAndVersion(app.Name) is { } here) letter.Update(StoreItemState.Installed, app: here);
            item.Update(apps.All(IsKnown) ? apps.Count(IsInstalled) : null, apps.Any(IsOnItsWay));
        }
    }

    private bool IsKnown(PackApp app) => _known.Contains(app.StoreId) || (_known.Count > 0 && StoreShelf.Find(app.StoreId)?.StorePage is not null);
    private bool IsOnItsWay(PackApp app) => _host.Downloads.Find(app.StoreId) is { IsActive: true };

    /// <summary>WinGet doesn't recognize everything that is installed, for example a Firefox in Arabic, so the library and finished jobs are asked as well.</summary>
    private bool IsInstalled(PackApp app) => _found.GetValueOrDefault(app.StoreId)?.Installed is not null || InLibrary(app) is not null
        || (!_confirmed.Contains(app.StoreId) && _host.Downloads.Find(app.StoreId)?.HasJustInstalled(Environment.TickCount64) == true);

    private AppItem? InLibrary(PackApp app)
    {
        // WinGet's name of it often has the version that the name in the pack lacks.
        var official = _found.GetValueOrDefault(app.StoreId)?.Name;
        var version = official is null ? null : AppNames.Key(official).Version;
        return Same(app.Name) ?? (official is null ? null : Same(official));

        AppItem? Same(string name) => _host.Apps.FindByNameAndVersion(name) is { } item && !AppNames.VersionsConflict(version, AppNames.Key(item.App.Entry.Name).Version) ? item : null;
    }

    /// <summary>What the pack would bring to this PC, for the dialog that asks before anything is installed.</summary>
    public IReadOnlyList<StoreItem> Missing(Pack pack) => [.. pack.Apps.Where(a => !IsInstalled(a) && !IsOnItsWay(a)).Select(ToStore)];

    public static StoreItem ToStore(PackApp app) => StoreShelf.Find(app.StoreId) is { } offer
        ? new StoreItem(offer.Id, offer.Name, L.T(offer.Text), offer.Color, offer.StorePage)
        : new StoreItem(app.StoreId, app.Name, "", null);

    // ---- Collections -------------------------------------------------------------------------

    /// <summary>The apps that are here already go into it at once.</summary>
    public string? MakeCollection(Pack pack)
    {
        var collector = Collector(pack, pack.Apps.Where(a => InLibrary(a) is not null));
        collector.Collect();
        return collector.CollectionId;
    }

    public bool HasAppsHere(Pack pack) => pack.Apps.Any(a => InLibrary(a) is not null);

    /// <summary>As soon as the installation is through.</summary>
    public void CollectAfterwards(Pack pack, IReadOnlyList<string> missing) => _installing.Add((pack, missing));

    private void OnFinished()
    {
        foreach (var (pack, missing) in _installing.Where(i => !i.Pack.Apps.Any(IsOnItsWay)).ToList())
        {
            _installing.RemoveAll(i => ReferenceEquals(i.Pack, pack));
            var done = missing.Where(id => _host.Downloads.Find(id) is { State: StoreJobState.Done }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Everything failed or was cancelled: then nobody expects a collection either.
            if (done.Count > 0) _collecting.Add((Collector(pack, pack.Apps.Where(a => done.Contains(a.StoreId) || IsInstalled(a))), DateTimeOffset.Now + CollectFor));
        }
        Collect();
        if (IsShown) _ = AskAsync();
        else _asked = default;
    }

    private PackCollector Collector(Pack pack, IEnumerable<PackApp> apps) => new(_host.Library, pack, apps, a => InLibrary(a)?.Id);

    private void Collect() => _collecting.RemoveAll(c => c.Collector.Collect() || DateTimeOffset.Now > c.Until);
}
