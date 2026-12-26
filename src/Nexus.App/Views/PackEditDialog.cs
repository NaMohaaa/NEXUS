using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Packs;
using Nexus.Core.Store;
using Windows.System;

namespace Nexus.App.Views;

/// <summary>Changes a pack: name, look and apps. Nothing is kept before "Save".</summary>
public sealed class PackEditDialog
{
    private const int MostResults = 8;
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(350);

    private readonly AppHost _host;
    private readonly Pack _pack;
    private readonly TextBox _name, _description, _search;
    private readonly LookPicker _look;
    private readonly ProgressRing _ring = new() { Width = 16, Height = 16, MinWidth = 16, MinHeight = 16, IsActive = false };
    private readonly TextBlock _hint = Dialogs.Text("", "NxCaption"), _count = Dialogs.Text("", "NxSection");
    private readonly HyperlinkButton _addAll = new() { Padding = new Thickness(0, 3, 0, 3), Visibility = Visibility.Collapsed };
    private readonly StackPanel _offers = new() { Padding = new Thickness(12, 6, 6, 6), Spacing = 2 }, _chosen = new() { Spacing = 2 };
    private readonly Border _offerCard;
    private readonly ContentDialog _dialog;
    private CancellationTokenSource _asking = new();
    private string _query = "";
    private bool _canAddAll;

    private PackEditDialog(AppHost host, XamlRoot root, Pack pack, string title)
    {
        (_host, _pack) = (host, pack);
        _name = new TextBox { Header = L.T("Name"), Text = pack.Name, MaxLength = PackRules.LongestName, PlaceholderText = L.T("Work, Streaming, School…") };
        _description = new TextBox { Header = L.T("Short description (optional)"), Text = pack.Description, MaxLength = PackRules.LongestDescription };
        _look = new LookPicker(pack.Glyph, pack.Color);
        _search = new TextBox { Header = L.T("Add apps"), PlaceholderText = L.T("Search for an app by its name"), IsSpellCheckEnabled = false };
        _offerCard = new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = new ScrollViewer { Content = _offers, MaxHeight = 200 }, Visibility = Visibility.Collapsed };
        _hint.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_hint, AutomationLiveSetting.Polite);
        AutomationProperties.SetHeadingLevel(_count, AutomationHeadingLevel.Level2);
        AutomationProperties.SetName(_ring, L.T("One moment"));

        var fromPc = new Button { Content = L.T("Add apps from this PC"), CornerRadius = new CornerRadius(8) };
        fromPc.Click += (_, _) => _ = OfferInstalledAsync();
        _addAll.Click += (_, _) => AddAll();
        _search.TextChanged += (_, _) => { if (_search.Text.Trim() != _query) _ = OfferFoundAsync(); };
        // Enter would press "Save" instead.
        _search.PreviewKeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; (_offers.Children.FirstOrDefault() as PackRow)?.FocusButton(); } };
        _name.TextChanged += (_, _) => Sync();
        _name.Loaded += (_, _) => { _name.Focus(FocusState.Programmatic); _name.SelectAll(); };

        foreach (var app in pack.Apps) _chosen.Children.Add(Chosen(app));
        var panel = new StackPanel
        {
            Spacing = 16,
            Padding = new Thickness(2, 0, 16, 0),
            Children =
            {
                _name, _description,
                new StackPanel
                {
                    Spacing = 8,
                    Children = { _search, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { fromPc, _ring, _addAll } }, _hint, _offerCard },
                },
                new StackPanel { Spacing = 6, Children = { _count, _chosen } },
                _look.Colors, _look.Glyphs,
            },
        };
        _dialog = Dialogs.Create(root, title, new ScrollViewer { Content = panel, MaxHeight = 460, Width = 452 }, L.T("Save"));
        Sync();
    }

    /// <returns>The pack as it is kept, or null if it was cancelled.</returns>
    public static async Task<Pack?> ShowAsync(AppHost host, XamlRoot root, Pack pack, string title)
    {
        if (Dialogs.IsOpen) return null;
        var editor = new PackEditDialog(host, root, pack, title);
        var answer = await Dialogs.ShowAsync(editor._dialog);
        editor._asking.Cancel();
        if (answer != ContentDialogResult.Primary) return null;
        // What was looked for may not be in the new pack, which would then be nowhere to be seen.
        if (pack.Id.Length == 0) host.MainWindow?.ClearSearch();
        return host.Packs.Save(pack with { Name = editor._name.Text, Description = editor._description.Text, Glyph = editor._look.Glyph, Color = editor._look.Color, Apps = editor.Apps });
    }

    private IReadOnlyList<PackApp> Apps => [.. _chosen.Children.OfType<PackRow>().Select(r => r.App)];
    private bool IsFull => _chosen.Children.Count >= PackRules.MostApps;

    private void Sync()
    {
        _count.Text = L.T("{0}: {1}", L.T("Apps in this pack"), _chosen.Children.Count);
        _dialog.IsPrimaryButtonEnabled = _name.Text.Trim().Length > 0 && _chosen.Children.Count > 0;
        var offers = _offers.Children.Count;
        _offerCard.Visibility = offers > 0 ? Visibility.Visible : Visibility.Collapsed;
        _addAll.Visibility = _canAddAll && offers > 1 ? Visibility.Visible : Visibility.Collapsed;
        _addAll.Content = L.N(offers, "Add {0} app", "Add all {0} apps");
    }

    // ---- The apps in it ----------------------------------------------------------------------

    private PackRow Chosen(PackApp app) => PackRow.WithButton(app, "\uE711", L.T("Remove {0}", app.Name), row => TakeOut(_chosen, row));

    private void Add(PackApp app)
    {
        if (IsFull) Say(L.T("A pack has room for {0} apps.", PackRules.MostApps));
        else if (!Apps.Any(a => IsSame(a, app.StoreId))) _chosen.Children.Add(Chosen(app));
    }

    private void AddAll()
    {
        foreach (var row in _offers.Children.OfType<PackRow>().ToList())
        {
            if (IsFull) break;
            _offers.Children.Remove(row);
            Add(row.App);
        }
        if (_offers.Children.Count > 0) Say(L.T("A pack has room for {0} apps.", PackRules.MostApps));
        _search.Focus(FocusState.Programmatic);
        Sync();
    }

    /// <summary>The focus goes to the neighbour: with its button gone, it would jump to the top of the dialog.</summary>
    private void TakeOut(StackPanel list, PackRow row)
    {
        var index = list.Children.IndexOf(row);
        list.Children.RemoveAt(index);
        if (list.Children.Count > 0) ((PackRow)list.Children[Math.Min(index, list.Children.Count - 1)]).FocusButton();
        else _search.Focus(FocusState.Programmatic);
        Sync();
    }

    // ---- Apps to add -------------------------------------------------------------------------

    private void Offer(IEnumerable<PackApp> apps, bool canAddAll)
    {
        var here = Apps.Select(a => a.StoreId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var focused = _offers.Children.OfType<PackRow>().FirstOrDefault(r => r.HasFocus)?.App;
        _offers.Children.Clear();
        foreach (var app in apps.Where(a => here.Add(a.StoreId)))
            _offers.Children.Add(PackRow.WithButton(app, "\uE710", L.T("Add {0}", app.Name), row =>
            {
                var isFull = IsFull;
                Add(row.App);
                if (!isFull) TakeOut(_offers, row);
            }));
        _canAddAll = canAddAll;
        Sync();
        // The answer of WinGet arrives while somebody already walks through the first ones.
        if (focused is not null) (_offers.Children.OfType<PackRow>().FirstOrDefault(r => r.App == focused) ?? _offers.Children.FirstOrDefault() as PackRow)?.FocusButton();
    }

    private void Say(string text)
    {
        _hint.Text = text;
        _hint.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The shelf answers at once and without a connection, WinGet a moment later.</summary>
    private async Task OfferFoundAsync()
    {
        var stop = Begin();
        var text = _query = _search.Text.Trim();
        if (text.Length < ViewModels.StoreViewModel.ShortestSearch) { Offer([], canAddAll: false); _ring.IsActive = false; return; }
        List<PackApp> found = [.. StoreSearch.OnShelf(text).Select(FromShelf)];
        Offer(found.Take(MostResults), canAddAll: false);
        await AskAsync(stop, async () =>
        {
            await Task.Delay(TypingPause, stop);
            var more = await Task.Run(() => _host.Store.SearchAsync(StoreSearch.ForWinget(text), stop), stop);
            found.AddRange(more.Select(ToPackApp).OfType<PackApp>());
            if (stop.IsCancellationRequested) return;
            Offer(found.DistinctBy(a => a.StoreId, StringComparer.OrdinalIgnoreCase).Take(MostResults), canAddAll: false);
            if (found.Count == 0) Say(L.T("Nothing found for “{0}”", text));
        });
    }

    /// <summary>What NaRa found of the shelf comes first: it needs no connection, and has those that only the Microsoft Store offers.</summary>
    private async Task OfferInstalledAsync()
    {
        _search.Text = _query = "";
        var stop = Begin();
        List<PackApp> found = [.. StoreShelf.Sections.SelectMany(s => s.Offers).Where(o => _host.Apps.FindByName(o.Name) is not null).Select(o => FromShelf(o.Id))];
        Show();
        await AskAsync(stop, async () =>
        {
            var more = await Task.Run(() => _host.Store.InstalledAsync(stop), stop);
            if (stop.IsCancellationRequested) return;
            found.AddRange(more.Where(a => !PackRules.IsRuntime(a.Id)).Select(ToPackApp).OfType<PackApp>());
            Show();
            if (_offers.Children.Count == 0) Say(L.T("There is nothing more to add from this PC."));
        });

        void Show() => Offer(found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase), canAddAll: true);
    }

    private CancellationToken Begin()
    {
        _asking.Cancel();
        _asking = new CancellationTokenSource();
        Say("");
        return _asking.Token;
    }

    private async Task AskAsync(CancellationToken stop, Func<Task> ask)
    {
        _ring.IsActive = true;
        try { await ask(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn("Apps for a pack", ex);
            if (!stop.IsCancellationRequested) Say(StoreErrors.Unreachable);
        }
        // Otherwise a newer question is waiting for its answer.
        if (!stop.IsCancellationRequested) _ring.IsActive = false;
    }

    private static PackApp FromShelf(string id) => PackRules.App(new(id, ""))!;
    private static PackApp? ToPackApp(StoreApp app) => PackRules.App(new(app.Id, app.Name));
    private static bool IsSame(PackApp app, string id) => app.StoreId.Equals(id, StringComparison.OrdinalIgnoreCase);
}
