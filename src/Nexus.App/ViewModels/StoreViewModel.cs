using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.Core;
using Nexus.Core.Store;

namespace Nexus.App.ViewModels;

public enum StoreItemState { Available, Waiting, Downloading, Installing, Installed, Failed }

/// <summary>An app on the page "Get apps". One instance per id, so it says the same in its section and in search results.</summary>
public sealed partial class StoreItem(string id, string name, string text, string? color, string? storePage = null) : Observable
{
    private bool? _ticked = false;
    private bool _ready;
    private bool _showId;
    private int? _percent;
    private string? _error;
    private Brush? _plate;

    public string Id => id;
    public string Name => name;
    /// <summary>Set when the app is only in the Microsoft Store, which then does everything else.</summary>
    public string? StorePage => storePage;
    /// <summary>On the shelf, so somebody has looked at who makes it.</summary>
    public bool IsKnown => color is not null;
    public StoreItemState State { get; private set; }
    /// <summary>Its counterpart in the library, once it is installed and NaRa has found it.</summary>
    public AppItem? App { get; private set; }

    public bool IsInstalled { get; set; }
    /// <summary>The full name in WinGet, which may be the one the library has as well.</summary>
    public string? OfficialName { get; set; }

    /// <summary>The connection is there, so something can be installed.</summary>
    public bool IsReady { get => _ready; set { if (Set(ref _ready, value)) Raise(nameof(CanAct)); } }
    /// <summary>In search results: names repeat, and the id says who made it. Those from the shelf need no such hint.</summary>
    public bool ShowId { get => _showId; set { if (Set(ref _showId, value)) Raise(nameof(Caption)); } }
    /// <summary>Nullable, because that is what a check box binds to.</summary>
    public bool? IsTicked { get => _ticked; set => Set(ref _ticked, value); }

    public string Letter => AppItem.FirstLetter(name);
    /// <summary>Null for apps that are not on the shelf. Those get the neutral plate.</summary>
    public Brush? Plate => color is null ? null : _plate ??= new SolidColorBrush(Theme.ParseHex(color, default));
    /// <summary>Its icon: for apps on the shelf the one that comes with NaRa, for others the one on this PC once it is installed.</summary>
    public ImageSource? Logo => IsKnown ? StoreLogos.Find(id) : App?.SmallIcon;
    public bool HasPlate => IsKnown && Logo is null;
    public bool HasNoPlate => !IsKnown && Logo is null;

    public bool IsDone => State == StoreItemState.Installed;
    public bool IsFailed => State == StoreItemState.Failed;
    public bool IsNotFailed => !IsFailed;
    public bool CanTick => storePage is null && State is StoreItemState.Available or StoreItemState.Failed;
    public bool CanCancel => State is StoreItemState.Waiting or StoreItemState.Downloading;
    public bool HasBar => State is StoreItemState.Downloading or StoreItemState.Installing;
    public bool IsEndless => HasBar && _percent is null;
    public double Percent => _percent ?? 0;

    public string Caption => State switch
    {
        StoreItemState.Waiting => L.T("Waiting"),
        StoreItemState.Downloading => _percent is { } percent ? L.T("Downloading {0}%", percent) : L.T("Downloading…"),
        StoreItemState.Installing => L.T("Installing…"),
        StoreItemState.Failed => L.T("Didn't work. {0}", _error),
        _ => (_showId && !IsKnown) || text.Length == 0 ? id : text,
    };

    public bool HasAction => IsDone ? App is not null : CanTick || storePage is not null;
    public bool CanAct => IsDone || _ready || storePage is not null;
    public string ActionText => State switch { StoreItemState.Available when storePage is not null => L.T("Open the Store"), StoreItemState.Failed => L.T("Try again"), StoreItemState.Installed => L.T("Open"), _ => L.T("Install") };
    public string ActionName => State == StoreItemState.Available && storePage is null ? L.T("Install {0}", name) : L.T("{0}, {1}", ActionText, name);
    public string CancelName => L.T("{0}, {1}", L.T("Cancel"), name);
    public string TickName => L.T("Choose {0}", name);

    public void Update(StoreItemState state, int? percent = null, string? error = null, AppItem? app = null)
    {
        if (state == State && percent == _percent && error == _error && ReferenceEquals(app, App)) return;
        if (!IsKnown && !ReferenceEquals(app, App))
        {
            App?.PropertyChanged -= OnAppChanged;
            app?.PropertyChanged += OnAppChanged;
        }
        (State, _percent, _error, App) = (state, percent, error, app);
        if (!CanTick) IsTicked = false;
        Raise(""); // everything follows from the state
    }

    private void OnAppChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppItem.SmallIcon)) return;
        Raise(nameof(Logo)); Raise(nameof(HasNoPlate));
    }
}

public sealed class StoreItemSection(string name, IReadOnlyList<StoreItem> all)
{
    public string Name => name;
    public IReadOnlyList<StoreItem> All => all;
    public ObservableCollection<StoreItem> Items { get; } = [.. all];
}

/// <summary>
/// What the page "Get apps" shows: the shelf, search results, and how far each app is. Goes online when the page is opened, not before.
/// </summary>
public sealed partial class StoreViewModel : Observable
{
    public const int ShortestSearch = 2;
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan RefreshAfter = TimeSpan.FromMinutes(1);
    /// <summary>A PC that has used WinGet before answers within two or three seconds.</summary>
    private static readonly TimeSpan UsualWait = TimeSpan.FromSeconds(6);

    private readonly AppHost _host;
    private readonly Dictionary<string, StoreItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<StoreItemSection> _shelf;
    /// <summary>What was fetched since NaRa started and would otherwise be out of sight: found by searching, or failed.</summary>
    private readonly StoreItemSection _recent = new(L.T("Recent downloads"), []);
    private readonly HashSet<string> _onShelf;
    private readonly List<string> _asked = [];
    /// <summary>Those that WinGet has confirmed. From then on it is believed as well when it says that one is gone.</summary>
    private readonly HashSet<string> _confirmed = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _refresh;
    private DateTimeOffset _refreshed;
    private StoreState? _state;
    private bool _connecting;
    private bool _isSlow;
    private bool _finding;
    private string _query = "";

    public StoreViewModel(AppHost host)
    {
        _host = host;
        _shelf = [.. StoreShelf.Sections.Select(s => new StoreItemSection(L.T(s.Name), [.. s.Offers.Select(o => Item(o.Id, o.Name, L.T(o.Text), o.Color, o.StorePage))]))];
        _onShelf = new(_items.Keys, StringComparer.OrdinalIgnoreCase);
        SyncSections();
        host.Downloads.Changed += job => host.OnUi(() => OnJobChanged(job));
        host.Downloads.Finished += jobs => host.OnUi(() => _ = RefreshAsync());
        // The library finds a new app some seconds after it was installed, and forgets one that was removed.
        host.Apps.Refreshed += () => { foreach (var item in _items.Values) if (item.IsInstalled || item.StorePage is not null) Sync(item); };
        foreach (var item in _items.Values) if (item.StorePage is not null) Sync(item);
    }

    // ---- Bound state -------------------------------------------------------------------------

    public ObservableCollection<StoreItemSection> Sections { get; } = [];
    public ObservableCollection<StoreItem> Results { get; } = [];

    /// <summary>Null until the first answer.</summary>
    public StoreState? State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            foreach (var item in _items.Values) item.IsReady = IsReady;
            Raise("");
        }
    }

    public bool IsReady => _state == StoreState.Ready;
    public bool IsWorking => _connecting || _finding;
    public bool IsIdle => !_connecting;
    /// <summary>On a new PC, WinGet has to download its list first.</summary>
    public bool IsSlow { get => _isSlow; private set => Set(ref _isSlow, value); }
    public bool IsSearching => _query.Length > 0;
    public bool IsBrowsing => _query.Length == 0;
    public bool FoundNothing => IsSearching && !IsWorking && IsReady && Results.Count == 0;
    public string FoundNothingTitle => L.T("Nothing found for “{0}”", _query);

    /// <summary>Something keeps apps from being installed, and the card on top says what.</summary>
    public bool HasProblem => _state is not (null or StoreState.Ready);
    public bool CanSetUp => _state is StoreState.Missing or StoreState.Outdated;
    public string SetUpText => _state == StoreState.Outdated ? L.T("Open the Store") : L.T("Set it up");
    public bool CanRetry => CanSetUp || _state == StoreState.Offline;
    public string ProblemGlyph => _state switch { StoreState.Missing or StoreState.Outdated => "\uE896", StoreState.Blocked => "\uE72E", _ => "\uF384" };
    public string ProblemTitle => _state switch
    {
        StoreState.Missing => L.T("This PC needs one more part from Microsoft"),
        StoreState.Outdated => L.T("A part of Windows is too old"),
        StoreState.Blocked => L.T("Getting apps is switched off on this PC"),
        _ => L.T("No connection"),
    };
    public string ProblemText => _state switch
    {
        StoreState.Missing => L.T("It is called Windows Package Manager and downloads the apps. Windows normally sets it up by itself shortly after the first sign-in. You can wait for that, or set it up now."),
        StoreState.Outdated => L.T("The Windows Package Manager, which downloads the apps, needs an update. In the Microsoft Store it is called App Installer. Update it there, then try again."),
        StoreState.Blocked => L.T("An administrator has switched off the Windows Package Manager, which downloads the apps."),
        _ => L.T("The list of apps can't be reached. Check your internet connection, then try again."),
    };

    public IReadOnlyList<StoreItem> Chosen => [.. _items.Values.Where(i => i.IsTicked == true)];
    public bool HasChosen => Chosen.Count > 0;
    public string InstallChosenText => L.N(Chosen.Count, "Install {0} app", "Install {0} apps");

    // ---- Connection --------------------------------------------------------------------------

    /// <summary>The page is opened, or opened again.</summary>
    public async Task OpenAsync()
    {
        SyncRecent();
        if (!IsReady) await ConnectAsync();
        else if (DateTimeOffset.Now - _refreshed > RefreshAfter) await RefreshAsync();
    }

    public async Task ConnectAsync()
    {
        if (_connecting) return;
        SetConnecting(true);
        var state = StoreState.Offline;
        using var answered = new CancellationTokenSource();
        _ = SayIfSlowAsync(answered.Token);
        try
        {
            state = await Task.Run(() => _host.Store.OpenAsync());
            // Only ready once it is known what is installed already.
            if (state == StoreState.Ready && !await RefreshAsync()) state = StoreState.Offline;
        }
        catch (Exception ex) { Log.Error("Get apps", ex); }
        answered.Cancel();
        IsSlow = false;
        State = state;
        SetConnecting(false);
        if (IsReady && IsSearching) await FindAsync(TimeSpan.Zero);
    }

    private async Task SayIfSlowAsync(CancellationToken answered)
    {
        try { await Task.Delay(UsualWait, answered); }
        catch (OperationCanceledException) { return; }
        IsSlow = true;
    }

    public async Task SetUpAsync()
    {
        if (_connecting) return;
        if (State == StoreState.Missing)
        {
            SetConnecting(true);
            var done = false;
            try { done = await Task.Run(() => _host.Store.TrySetUpAsync()); }
            catch (Exception ex) { Log.Error("Setting up WinGet", ex); }
            SetConnecting(false);
            if (done) await ConnectAsync();
            // Windows also reports success when it set up an App Installer from before WinGet was part of it.
            if (done && State is not (StoreState.Missing or StoreState.Outdated)) return;
        }
        await _host.OpenLinkAsync("ms-windows-store://pdp/?ProductId=9NBLGGH4NNS1");
    }

    private void SetConnecting(bool value)
    {
        _connecting = value;
        Raise(nameof(IsWorking)); Raise(nameof(IsIdle)); Raise(nameof(FoundNothing));
    }

    /// <summary>Asks again what is installed. False if there was no answer.</summary>
    private async Task<bool> RefreshAsync()
    {
        _refresh?.Cancel();
        var stop = _refresh = new CancellationTokenSource();
        string[] ids = [.. _onShelf.Where(id => _items[id].StorePage is null).Union(_asked, StringComparer.OrdinalIgnoreCase).Union(Results.Where(r => r.StorePage is null).Select(r => r.Id), StringComparer.OrdinalIgnoreCase)];
        try
        {
            var found = await Task.Run(() => _host.Store.FindAsync(ids, stop.Token));
            if (stop.IsCancellationRequested) return true; // a newer question is on its way
            foreach (var app in found) SetInstalled(_items[app.Id], app);
            SyncSections(found.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
            _refreshed = DateTimeOffset.Now;
            return true;
        }
        catch (OperationCanceledException) { return true; }
        catch (Exception ex)
        {
            Log.Warn("Get apps", ex);
            return false;
        }
    }

    // ---- Items -------------------------------------------------------------------------------

    private StoreItem Item(string id, string name, string text = "", string? color = null, string? storePage = null)
    {
        if (_items.TryGetValue(id, out var known)) return known;
        var item = _items[id] = new StoreItem(id, name, text, color, storePage) { IsReady = IsReady };
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(StoreItem.IsTicked)) return;
            Raise(nameof(HasChosen)); Raise(nameof(InstallChosenText));
        };
        return item;
    }

    private void SetInstalled(StoreItem item, StoreApp app)
    {
        if (app.Installed is not null) _confirmed.Add(app.Id);
        // WinGet doesn't recognize every app it has installed, and then a finished job knows better.
        (item.IsInstalled, item.OfficialName) = (app.Installed is not null || (!_confirmed.Contains(app.Id) && _host.Downloads.Find(app.Id)?.HasJustInstalled(Environment.TickCount64) == true), app.Name);
        Sync(item);
    }

    private void Sync(StoreItem item)
    {
        if (item.StorePage is not null)
        {
            var app = _host.Apps.FindByName(item.Name);
            item.IsInstalled = app is not null;
            item.Update(app is null ? StoreItemState.Available : StoreItemState.Installed, app: app);
            return;
        }
        var job = _host.Downloads.Find(item.Id);
        if (job is { IsActive: true, Progress: var progress })
            item.Update(progress.Phase switch
            {
                StorePhase.Waiting => StoreItemState.Waiting,
                StorePhase.Downloading => StoreItemState.Downloading,
                _ => StoreItemState.Installing,
            }, progress is { Phase: StorePhase.Downloading, Share: { } share } ? (int)Math.Clamp(share * 100, 0, 100) : null);
        else if (item.IsInstalled) item.Update(StoreItemState.Installed, app: _host.Apps.FindByName(item.Name) ?? (item.OfficialName is { } name ? _host.Apps.FindByName(name) : null));
        else if (job is { State: StoreJobState.Failed }) item.Update(StoreItemState.Failed, error: job.Result?.Error);
        else item.Update(StoreItemState.Available);
    }

    private void OnJobChanged(StoreJob job)
    {
        if (!_items.TryGetValue(job.Id, out var item)) return;
        if (!_asked.Contains(item.Id)) _asked.Add(item.Id);
        if (job.State == StoreJobState.Done) { item.IsInstalled = true; _confirmed.Remove(item.Id); }
        Sync(item);
    }

    /// <summary>Not while somebody looks at the sections: a new one on top would push the button away from under the pointer.</summary>
    private void SyncRecent()
    {
        _recent.Items.SyncTo([.. _asked.Select(id => _items[id]).Where(i => !_onShelf.Contains(i.Id) ? i.State != StoreItemState.Available : i.IsFailed)]);
        SyncSections();
    }

    /// <summary>With the ids that exist, once they are known: an offer that is gone disappears, and comes back should it return.</summary>
    private void SyncSections(HashSet<string>? existing = null)
    {
        if (existing is not null)
            foreach (var section in _shelf) section.Items.SyncTo([.. section.All.Where(i => i.StorePage is not null || existing.Contains(i.Id))]);
        Sections.SyncTo([.. _shelf.Prepend(_recent).Where(s => s.Items.Count > 0)]);
    }

    public void ClearChosen()
    {
        foreach (var item in Chosen) item.IsTicked = false;
    }

    // ---- Search ------------------------------------------------------------------------------

    public void Search(string text)
    {
        text = text.Trim();
        if (text.Length < ShortestSearch) text = "";
        if (text == _query) return;
        _query = text;
        _ = FindAsync(TypingPause);
        Raise(nameof(IsSearching)); Raise(nameof(IsBrowsing)); Raise(nameof(FoundNothingTitle));
    }

    private async Task FindAsync(TimeSpan pause)
    {
        _search?.Cancel();
        var stop = _search = new CancellationTokenSource();
        if (!IsSearching) SyncRecent();
        // What NaRa knows itself is there at once. WinGet may take a while, above all during an installation.
        ShowResults([], keep: true);
        // Without a connection its part waits: it follows as soon as there is one.
        SetFinding(IsSearching && IsReady);
        if (IsSearching && _state == StoreState.Offline)
        {
            // It may be back by now. Then this comes here again.
            try { await Task.Delay(pause, stop.Token); }
            catch (OperationCanceledException) { return; }
            await ConnectAsync();
            return;
        }
        if (!_finding) return;
        IReadOnlyList<StoreApp> found = [];
        try
        {
            await Task.Delay(pause, stop.Token);
            var text = _query;
            found = await Task.Run(() => _host.Store.SearchAsync(StoreSearch.ForWinget(text), stop.Token), stop.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("Searching apps", ex);
            if (!stop.IsCancellationRequested) State = StoreState.Offline;
        }
        if (stop.IsCancellationRequested) return;
        ShowResults(found);
        SetFinding(false);
    }

    /// <param name="keep">Leave the results that still fit, until there are new ones.</param>
    private void ShowResults(IReadOnlyList<StoreApp> found, bool keep = false)
    {
        foreach (var item in Results) item.ShowId = false;
        foreach (var app in found) SetInstalled(Item(app.Id, app.Name), app);
        // Those from the shelf first: many apps carry the name of a famous one, and only one of them is it.
        var shelf = IsSearching ? StoreSearch.OnShelf(_query).Select(id => _items[id]) : [];
        var others = keep ? Results.Where(r => IsSearching && !r.IsKnown && r.Name.Contains(_query, StringComparison.CurrentCultureIgnoreCase)) : found.Select(a => _items[a.Id]).OrderBy(i => !i.IsKnown);
        Results.SyncTo([.. shelf.Concat(others).Distinct()]);
        foreach (var item in Results) item.ShowId = true;
    }

    private void SetFinding(bool value)
    {
        _finding = value;
        Raise(nameof(IsWorking)); Raise(nameof(FoundNothing));
    }
}
