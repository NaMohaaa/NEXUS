using System.Collections.ObjectModel;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Uninstalling;

namespace Nexus.App.ViewModels;

/// <summary>An app on the page "Uninstall". One instance per app, so it keeps its tick while somebody searches.</summary>
public sealed partial class UninstallRow(AppItem app) : Observable
{
    private bool? _ticked = false;

    public AppItem App => app;
    /// <summary>Nullable, because that is what a check box binds to.</summary>
    public bool? IsTicked { get => _ticked; set => Set(ref _ticked, value); }
    public string TickName => L.T("Choose {0}", app.Name);
    public void Renamed() => Raise(nameof(TickName));
}

/// <summary>The page "Uninstall": everything NaRa may offer to uninstall, and what of it is ticked.</summary>
public sealed partial class UninstallViewModel : Observable
{
    private readonly AppHost _host;
    private readonly Dictionary<string, UninstallRow> _rows = [];
    private string _text = "";
    private bool _isOpen;

    public UninstallViewModel(AppHost host)
    {
        _host = host;
        host.Apps.Refreshed += () => { if (_isOpen) Show(); };
    }

    public ObservableCollection<UninstallRow> Rows { get; } = [];
    public bool IsEmpty => _isOpen && Rows.Count == 0;
    public string EmptyTitle => _host.Catalog.IsScanning && !_host.Apps.Everything.Any() ? L.T("Finding your apps") : _text.Length > 0 ? L.T("Nothing found for “{0}”", _text) : L.T("No apps to uninstall");

    public IReadOnlyList<AppItem> Chosen => [.. _rows.Values.Where(r => r.IsTicked == true).Select(r => r.App).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    public bool HasChosen => _rows.Values.Any(r => r.IsTicked == true);
    public string UninstallText => L.N(Chosen.Count, "Uninstall {0} app", "Uninstall {0} apps");
    public string BurnText => L.N(Chosen.Count, "Burn {0} app", "Burn {0} apps");

    public void Open() { _isOpen = true; Show(); }
    /// <summary>What was ticked for a moment and forgotten must not be there the next time.</summary>
    public void Close() { _isOpen = false; Clear(); }
    public void Search(string text) { _text = text.Trim(); if (_isOpen) Show(); }
    public void Clear() { foreach (var row in _rows.Values) row.IsTicked = false; }

    private void Show()
    {
        var apps = _host.Apps.Everything.Where(a => UninstallPlanner.Offers(a.App.Entry)).ToList();
        var alive = apps.Select(a => a.Id).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !alive.Contains(id)).ToList()) _rows.Remove(gone);
        Rows.SyncTo([.. apps.Where(IsMeant).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(Row)]);
        foreach (var row in Rows) row.Renamed();
        Raise("");
    }

    private bool IsMeant(AppItem app) => _text.Length == 0 || app.Name.Contains(_text, StringComparison.CurrentCultureIgnoreCase)
        || app.App.Entry.Name.Contains(_text, StringComparison.CurrentCultureIgnoreCase) || app.Publisher.Contains(_text, StringComparison.CurrentCultureIgnoreCase);

    private UninstallRow Row(AppItem app)
    {
        // The library may have made a new object for the same app.
        if (_rows.TryGetValue(app.Id, out var known) && known.App == app) return known;
        var row = _rows[app.Id] = new UninstallRow(app);
        row.PropertyChanged += (_, _) => { Raise(nameof(HasChosen)); Raise(nameof(UninstallText)); Raise(nameof(BurnText)); };
        return row;
    }
}
