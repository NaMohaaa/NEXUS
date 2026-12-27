using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Packs;
using Nexus.Core.Store;
using Windows.UI.ViewManagement;

namespace Nexus.App.Views;

/// <summary>The page "Packs". What it shows and when is decided in <see cref="PacksViewModel"/>.</summary>
public sealed partial class PacksView : UserControl, IPage
{
    private static readonly UISettings WindowsUi = new();

    private readonly AppHost _host;

    public PacksView(AppHost host)
    {
        _host = host;
        Vm = new PacksViewModel(host);
        InitializeComponent();
    }

    public PacksViewModel Vm { get; }
    public string? SearchHint => L.T("Look for a pack or an app in it");

    public void OnShown()
    {
        ScrollToTop();
        Vm.Open();
    }

    public void Search(string text)
    {
        Vm.Search(text);
        ScrollToTop();
    }

    public void FocusContent() => (FocusManager.FindFirstFocusableElement(Body) as Control)?.Focus(FocusState.Keyboard);

    private void ScrollToTop() => Scroller.ChangeView(null, 0, null, disableAnimation: true);

    /// <summary>Every card has the same height, with room for its lines when Windows is set to larger text.</summary>
    private void OnCardsLoaded(object sender, RoutedEventArgs e) =>
        ((UniformGridLayout)((ItemsRepeater)sender).Layout).MinItemHeight = 190 + 100 * (WindowsUi.TextScaleFactor - 1);

    // ---- Packs -------------------------------------------------------------------------------

    private void OnNew(object sender, RoutedEventArgs e) =>
        _ = EditAsync(new Pack("", "", "", PackRules.DefaultGlyph, Theme.Presets[_host.Packs.Packs.Count % Theme.Presets.Count].Hex, []));

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is { } item) _ = EditAsync(item.Pack);
    }

    private void OnMakeMine(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is { } item) _ = EditAsync(item.Pack with { Id = "" });
    }

    private async Task EditAsync(Pack pack)
    {
        if (await PackEditDialog.ShowAsync(_host, XamlRoot, pack, pack.Apps.Count == 0 && pack.Id.Length == 0 ? L.T("New pack") : L.T("Edit pack")) is not { } saved) return;
        // What was typed in the search box must not hide the pack that was just made.
        if (!Vm.Mine.Any(i => i.Pack.Id == saved.Id)) _host.MainWindow?.ClearSearch();
        // The card was replaced by a new one, and the focus went with the old one.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            var index = Vm.Mine.ToList().FindIndex(i => i.Pack.Id == saved.Id);
            if (index < 0 || _host.Apps.View.Kind != ViewKind.Packs || Dialogs.IsOpen) return;
            var card = MineCards.GetOrCreateElement(index);
            card.UpdateLayout();
            card.StartBringIntoView();
            (FocusManager.FindLastFocusableElement(card) as Control)?.Focus(FocusState.Programmatic);
        });
    }

    private async void OnOpenFile(object sender, RoutedEventArgs e)
    {
        if (await Pickers.OpenFileAsync(XamlRoot, PackFile.Extension) is not { } path) return;
        _host.MainWindow?.ClearSearch();
        await PackOpenDialog.ShowAsync(_host, XamlRoot, path);
    }

    private void OnMore(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        var pack = item.Pack;
        var menu = new MenuFlyout();
        Add(L.T("Share as a file…"), "\uE72D", () => _ = ShareAsync(pack));
        if (Vm.HasAppsHere(pack)) Add(L.T("Make a collection of it"), "\uE8B7", () => MakeCollection(pack));
        if (item.IsMine)
        {
            Add(L.T("Duplicate"), "\uE8C8", () => _host.Packs.Save(pack with { Id = "", Name = L.T("{0} (copy)", pack.Name) }));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add(L.T("Delete pack…"), "\uE74D", () => _ = DeleteAsync(pack));
        }
        menu.ShowAt((FrameworkElement)sender);

        void Add(string text, string glyph, Action action)
        {
            var row = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            row.Click += (_, _) => action();
            menu.Items.Add(row);
        }
    }

    private async Task DeleteAsync(Pack pack)
    {
        var text = Dialogs.Text(L.T("Its apps stay installed. Only the pack goes away."));
        if (await Dialogs.ShowAsync(Dialogs.Create(XamlRoot, L.T("Delete “{0}”?", pack.Name), text, L.T("Delete"))) == ContentDialogResult.Primary) _host.Packs.Delete(pack.Id);
    }

    private async Task ShareAsync(Pack pack)
    {
        var name = string.Join(' ', pack.Name.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).TrimEnd('.');
        if (await Pickers.SaveFileAsync(XamlRoot, name.Length > 0 ? name : "NaRa", L.T("NaRa pack"), PackFile.Extension) is not { } path) return;
        try
        {
            PackFile.Write(path, pack);
            _host.Post(new Notice(NoticeKind.Success, L.T("Exported to {0}.", Path.GetFileName(path))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Sharing a pack", ex);
            _host.Post(new Notice(NoticeKind.Error, L.T("That file couldn't be written. Try another folder.")));
        }
    }

    private void MakeCollection(Pack pack)
    {
        if (Vm.MakeCollection(pack) is not { } id) return;
        var count = _host.Library.Data.Collections.FirstOrDefault(c => c.Id == id)?.AppIds.Count ?? 0;
        _host.Post(new Notice(NoticeKind.Success, L.N(count, "{0} app is now in {1}.", "{0} apps are now in {1}.", pack.Name), L.T("Show"), () => _host.Apps.Navigate(new ViewKey(ViewKind.Collection, id))));
    }

    // ---- Installing --------------------------------------------------------------------------

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        if (!await Vm.AskAsync())
        {
            // That page knows what is wrong, and can set up WinGet where it is missing.
            _host.Post(new Notice(NoticeKind.Error, StoreErrors.Unreachable, L.T("Get apps"), () => _host.ShowStore()));
            return;
        }
        var missing = Vm.Missing(item.Pack);
        var direct = missing.Where(i => i.StorePage is null).ToList();
        var extra = new StackPanel { Spacing = 10 };
        foreach (var other in missing.Except(direct)) extra.Children.Add(StoreLine(other));
        if (direct.Count == 0)
        {
            if (extra.Children.Count > 0) await Dialogs.ShowAsync(Dialogs.Create(XamlRoot, item.Name, new Border { Width = 440, Child = extra }, null, L.T("Done")));
            return;
        }
        var collect = new CheckBox { Content = L.T("Also make a collection of it"), IsChecked = true };
        extra.Children.Add(collect);
        if (await StoreInstallDialog.ShowAsync(_host, XamlRoot, direct, extra) && collect.IsChecked == true) Vm.CollectAfterwards(item.Pack, [.. direct.Select(i => i.Id)]);
    }

    /// <summary>For an app that NaRa cannot install itself.</summary>
    private Grid StoreLine(StoreItem item)
    {
        var button = new Button { Content = L.T("Open the Store"), CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, L.T("{0}, {1}", L.T("Open the Store"), item.Name));
        button.Click += (_, _) => _ = _host.OpenLinkAsync(item.StorePage!);
        Grid.SetColumn(button, 1);
        var text = Dialogs.Text(L.T("{0} is only in the Microsoft Store. Install it there.", item.Name));
        text.VerticalAlignment = VerticalAlignment.Center;
        return new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { text, button },
        };
    }

    private static PackItem? Item(object sender) => (sender as FrameworkElement)?.Tag as PackItem;
}
