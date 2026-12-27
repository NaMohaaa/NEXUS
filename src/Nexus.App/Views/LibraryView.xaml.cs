using System.Collections.ObjectModel;
using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Nexus.App.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;
using ClickMode = Nexus.Core.Model.ClickMode;
using Nexus.Windows.Integration;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;

namespace Nexus.App.Views;

/// <summary>The content side of the dashboard: home, grids, lists and search results.</summary>
public sealed partial class LibraryView : UserControl
{
    private static readonly (SortMode Mode, string Text)[] SortNames =
    [
        (SortMode.Name, "Name"), (SortMode.MostUsed, "Most used"), (SortMode.RecentlyUsed, "Recently used"),
        (SortMode.RecentlyInstalled, "Recently installed"), (SortMode.Custom, "My order"),
    ];

    private readonly AppHost _host;
    private readonly LibraryViewModel _vm;
    private bool _welcome;
    private bool _dragging;
    private bool _hearthInSight = true;
    /// <summary>The last real width: while another page covers this view, ActualWidth reads zero.</summary>
    private double _gridWidth;
    private IconScale _sizedFor;

    public LibraryView(AppHost host)
    {
        _host = host;
        _vm = host.Apps;
        InitializeComponent();
        FavoritesGrid.ItemsSource = _vm.Favorites;
        CollectionsRow.ItemsSource = _vm.CollectionTiles;
        _welcome = host.IsFirstRun;
        _sizedFor = host.Settings.Current.IconScale;

        foreach (var (mode, text) in SortNames)
        {
            var item = new RadioMenuFlyoutItem { Text = L.T(text), GroupName = "sort", Tag = mode };
            item.Click += (_, _) => _host.Settings.Update(s => s with { Sort = mode });
            SortMenu.Items.Add(item);
        }

        _vm.ViewChanged += OnViewChanged;
        _vm.Refreshed += () =>
        {
            if (_vm.IsSearching) Results.RefreshResults(_vm.Search(_vm.Query));
            Sync();
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibraryViewModel.IsEmpty) or nameof(LibraryViewModel.IsScanning)) SyncEmpty();
            else if (e.PropertyName is nameof(LibraryViewModel.Status)) SyncMood();
        };
        _host.HotkeyStateChanged += () => { if (_welcome) SyncWelcome(); };
        _host.AppearanceChanged += SyncMood;
        Flame.PcLevelChanged += SyncMood;
        // Scrolled out of sight it needs no fire.
        Hearth.EffectiveViewportChanged += (_, e) => { _hearthInSight = e.BringIntoViewDistanceY < Hearth.ActualHeight; LightHearth(); };
        OnViewChanged();
    }

    private bool Wants(string part) => _host.Settings.Current.Shows(part);
    private bool IsHome => _vm.View.Kind == ViewKind.Home;
    private bool ListMode => _host.Settings.Current.Layout == LibraryLayout.List && !IsHome;

    // ---- State → visuals ---------------------------------------------------------------------

    private void OnViewChanged()
    {
        LightHearth();
        // What was chosen on one page is out of sight on the next, and must not be meant there.
        if (AppGrid.SelectedItems.Count > 0) AppGrid.SelectedItems.Clear();
        if (AppList.SelectedItems.Count > 0) AppList.SelectedItems.Clear();
        if (!_vm.ShowsLibrary) return;
        Sync();
        ActiveList.ScrollIntoViewTop();
        if (!_host.Animate || !IsLoaded) return;
        // Content settles upward a few pixels: enough to signal a new page, short enough to never wait for.
        var (o, t) = (Body.OpacityTransition, Body.TranslationTransition);
        (Body.OpacityTransition, Body.TranslationTransition) = (null, null);
        Body.Opacity = 0;
        Body.Translation = new Vector3(0, 10, 0);
        DispatcherQueue.TryEnqueue(() =>
        {
            (Body.OpacityTransition, Body.TranslationTransition) = (o ?? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) }, t ?? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) });
            Body.Opacity = 1;
            Body.Translation = Vector3.Zero;
        });
    }

    public void Sync()
    {
        if (!_vm.ShowsLibrary) return;
        var s = _host.Settings.Current;
        var searching = _vm.IsSearching;

        TitleText.Text = searching ? L.T("Search") : _vm.Title;
        var hasGrid = !IsHome || Wants(ShownParts.HomeApps);
        // On Home the hearth says how many there are.
        SubtitleText.Text = searching || IsHome ? "" : _vm.Subtitle;

        var list = ListMode;
        AppGrid.Visibility = !searching && !list ? Visibility.Visible : Visibility.Collapsed;
        AppList.Visibility = !searching && list ? Visibility.Visible : Visibility.Collapsed;
        Results.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        if (!ReferenceEquals(ActiveList.ItemsSource, _vm.ViewItems)) ActiveList.ItemsSource = _vm.ViewItems;
        var idle = list ? (ListViewBase)AppGrid : AppList;
        if (idle.ItemsSource is not null) idle.ItemsSource = null;
        AppGrid.CanReorderItems = AppList.CanReorderItems = _vm.CanReorder;

        HomeHeader.Visibility = IsHome ? Visibility.Visible : Visibility.Collapsed;
        FavoritesSection.Visibility = Show(_vm.Favorites.Count > 0 && Wants(ShownParts.HomeFavorites));
        RecentSection.Visibility = Show(_vm.Recent.Count > 0 && Wants(ShownParts.HomeRecent));
        // Two rows with the same few apps say nothing; show "most used" once habits exist.
        FrequentSection.Visibility = Show(_vm.Frequent.Count >= 4 && Wants(ShownParts.HomeFrequent));
        CollectionsSection.Visibility = Show(_vm.CollectionTiles.Count > 0 && Wants(ShownParts.HomeCollections));
        AppsHeading.Visibility = Show(_vm.ViewItems.Count > 0);
        SyncCards();
        if (_welcome) SyncWelcome();
        SyncMood();
        LightHearth();

        SortButton.Visibility = Show(!_vm.HasOwnOrder && !searching && hasGrid);
        var order = L.T(SortNames.First(n => n.Mode == s.Sort).Text);
        SortButton.Content = order;
        AutomationProperties.SetName(SortButton, L.T("Sort by {0}", order));
        foreach (var item in SortMenu.Items.OfType<RadioMenuFlyoutItem>()) item.IsChecked = (SortMode)item.Tag == s.Sort;
        LayoutButton.Visibility = Show(!IsHome && !searching);
        LayoutIcon.Glyph = s.Layout == LibraryLayout.Grid ? "\uE8FD" : "\uF0E2";
        var layoutText = s.Layout == LibraryLayout.Grid ? L.T("Show as list") : L.T("Show as grid");
        ToolTipService.SetToolTip(LayoutButton, layoutText);
        AutomationProperties.SetName(LayoutButton, layoutText);

        if (_sizedFor != s.IconScale && AppGrid.Visibility == Visibility.Visible)
        {
            // The panel ignores a new tile size that arrives together with a new page, so it gets its own turn after the layout.
            // While the list or search results cover the grid there is no panel to tell, so that waits until the grid is back.
            _sizedFor = s.IconScale;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, SizeAllTiles);
        }
        SyncEmpty();
    }

    private void SyncEmpty()
    {
        var searching = _vm.IsSearching;
        var noResults = searching && Results.Items.Count == 0;
        var empty = !searching && _vm.IsEmpty && !(IsHome && (_vm.Favorites.Count > 0 || !Wants(ShownParts.HomeApps)));
        EmptyState.Visibility = Show(noResults || empty);
        EmptyIcon.Glyph = noResults ? "\uE721" : _vm.EmptyGlyph;
        EmptyTitle.Text = noResults ? L.T("Nothing matches “{0}”", _vm.Query.Trim()) : _vm.EmptyTitle;
        EmptyText.Text = noResults ? L.T("Try part of the name, the maker or a category. Apps that aren't installed the usual way can be added with the + button.") : _vm.EmptyText;
        EmptyProgress.Visibility = Show(empty && _vm.IsScanning);
        EmptyStore.Visibility = Show(noResults && _vm.Query.Trim().Length >= StoreViewModel.ShortestSearch);
        if (noResults) AutomationProperties.SetName(EmptyStore, EmptyStoreText.Text = L.T("Look for “{0}” in Get apps", _vm.Query.Trim()));
    }

    private void SyncCards()
    {
        var width = _gridWidth - 56;
        var fit = Math.Max(2, (int)((width + 10) / 200));
        SetRow(RecentRow, _vm.Recent.Take(fit).ToList());
        SetRow(FrequentRow, _vm.Frequent.Take(fit).ToList());

        static void SetRow(ItemsRepeater row, List<AppItem> items)
        {
            if (row.ItemsSource is List<AppItem> old && old.SequenceEqual(items)) return;
            row.ItemsSource = items;
        }
    }

    private void LightHearth()
    {
        var isLit = _vm.ShowsLibrary && IsHome && !_vm.IsSearching && _hearthInSight;
        foreach (var fire in Fires.Children.OfType<Flame>()) fire.IsLit = isLit;
    }

    /// <summary>In words what the fire shows. Without a fire that follows the PC there is only the list of apps to speak of.</summary>
    private void SyncMood()
    {
        var level = _host.Animate && _host.Settings.Current.FlameFollowsPc ? Flame.PcLevel : null;
        var mood = level switch { 0 => L.T("Your PC is at rest"), 1 => L.T("Your PC is busy"), 2 => L.T("Your PC is working hard"), _ => null };
        MoodText.Text = mood ?? _vm.Status;
        MoodStatus.Text = _vm.Status;
        MoodStatus.Visibility = Show(mood is not null);
    }

    private void SyncWelcome()
    {
        WelcomeCard.Visibility = Show(_vm.ViewItems.Count > 0);
        Greeting.Visibility = Show(_vm.ViewItems.Count == 0);
        var count = _vm.ViewItems.Count;
        var s = _host.Settings.Current;
        WelcomeTitle.Text = L.N(count, "NaRa found {0} app on this PC", "NaRa found {0} apps on this PC");
        WelcomeText.Text = (_host.HotkeyError is null && s.HotkeyEnabled ? L.T("Press {0} anywhere to search and open them.", s.Hotkey) : L.T("To come back here, click the NaRa icon next to the clock. Windows may keep it behind the small arrow there."))
                           + " " + L.T("New installs show up by themselves. With everything in one place, your desktop shortcuts can go.");
        WelcomeStartup.Visibility = Show(StartupManager.GetState() == StartupState.Off);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private ListViewBase ActiveList => ListMode ? AppList : AppGrid;

    // ---- Layout ------------------------------------------------------------------------------

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0) _gridWidth = e.NewSize.Width;
        // In a narrow window the words come first, and the fires get smaller.
        FiresColumn.Width = new GridLength(Math.Clamp((_gridWidth - 56) * 0.5, 140, 440));
        SizeAllTiles();
        SyncCards();
    }

    /// <summary>The panel of the favourites appears with the first of them, long after the last resize.</summary>
    private void OnFavoritesPanelLoaded(object sender, RoutedEventArgs e) => SizeAllTiles();

    private void SizeAllTiles()
    {
        SizeTiles(AppGrid, _gridWidth - 44);
        SizeTiles(FavoritesGrid, _gridWidth - 44);
    }

    private static readonly UISettings WindowsUi = new();

    /// <summary>Whole columns that share the full width, so the right edge always lines up.</summary>
    private void SizeTiles(GridView grid, double width)
    {
        var (minWidth, height) = _host.Settings.Current.IconScale switch
        {
            IconScale.Small => (92.0, 94.0),
            IconScale.Large => (148.0, 142.0),
            _ => (112.0, 110.0),
        };
        // Room for both lines of the name when Windows is set to larger text.
        height += 30 * (WindowsUi.TextScaleFactor - 1);
        if (width <= 0) return;
        if (grid.ItemsPanelRoot is ItemsWrapGrid panel)
        {
            var columns = Math.Max(1, Math.Floor(width / minWidth));
            panel.ItemWidth = Math.Floor(width / columns);
            panel.ItemHeight = height;
        }
        else if (grid.Items.Count > 0)
        {
            // The panel exists only after the first layout pass.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, () => { if (grid.ItemsPanelRoot is not null) SizeTiles(grid, width); });
        }
    }

    // ---- Search ------------------------------------------------------------------------------

    public void ShowResults(IReadOnlyList<SearchResult> results)
    {
        Results.ShowResults(results);
        Sync();
    }

    public void MoveResult(int delta)
    {
        if (Results.Items.Count == 0) return;
        Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + delta, 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
    }

    public AppItem? SelectedResult => (Results.SelectedItem as SearchResult)?.Item;

    public void FocusContent() => ActiveList.Focus(FocusState.Programmatic);

    // ---- Opening -----------------------------------------------------------------------------

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (_host.Settings.Current.GridClick == ClickMode.Single && !ModifierDown()) Launch(e.ClickedItem as AppItem);
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_host.Settings.Current.GridClick == ClickMode.Double) Launch(AppElements.FromSource(e.OriginalSource));
    }

    private void OnListItemClick(object sender, ItemClickEventArgs e)
    {
        if (!ModifierDown()) Launch(e.ClickedItem as AppItem);
    }

    private void OnStripItemClick(object sender, ItemClickEventArgs e) => Launch(e.ClickedItem as AppItem);
    private void OnResultClick(object sender, ItemClickEventArgs e) => Launch((e.ClickedItem as SearchResult)?.Item);

    private void OnItemsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var list = (ListViewBase)sender;
        var focused = AppElements.FromSource(e.OriginalSource);
        switch (e.Key)
        {
            case VirtualKey.Enter:
                if (focused is null) return;
                _ = _host.LaunchAsync(focused, asAdmin: IsDown(VirtualKey.Control));
                break;
            case VirtualKey.F2:
                if (focused is null) return;
                _ = EditAppDialog.ShowAsync(_host, focused, XamlRoot);
                break;
            case VirtualKey.Escape:
                if (list.SelectedItems.Count == 0) return;
                list.SelectedItems.Clear();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Launch(AppItem? item)
    {
        if (item is not null) _ = _host.LaunchAsync(item);
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private static bool ModifierDown() => IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift);

    // ---- Context menu ------------------------------------------------------------------------

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (AppElements.FromSource(e.OriginalSource) is not { } item) return;
        IReadOnlyList<AppItem> items = [item];
        if (sender is ListViewBase { SelectionMode: ListViewSelectionMode.Extended } list)
        {
            var selected = list.SelectedItems.OfType<AppItem>().ToList();
            if (selected.Contains(item)) items = selected;
            else list.SelectedItem = item;
        }
        var menu = AppMenu.Build(_host, items, XamlRoot);
        if (e.TryGetPosition(sender, out var point)) menu.ShowAt(sender, new FlyoutShowOptions { Position = point });
        else menu.ShowAt((FrameworkElement)e.OriginalSource);
        e.Handled = true;
    }

    // ---- Drag and drop -----------------------------------------------------------------------

    private void OnDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        _dragging = true;
        e.Data.SetData(AppItem.DragFormat, string.Join('|', e.Items.OfType<AppItem>().Select(i => i.Id)));
        e.Data.RequestedOperation = DataPackageOperation.Move | DataPackageOperation.Copy | DataPackageOperation.Link;
    }

    private void OnDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        _dragging = false;
        // Move means the list itself was reordered; Link/Copy means it was dropped on the sidebar.
        if (e.DropResult == DataPackageOperation.Move && _vm.CanReorder) _vm.CommitOrder();
    }

    private void OnFavoritesDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        _dragging = false;
        if (e.DropResult == DataPackageOperation.Move) _vm.CommitFavoriteOrder();
    }

    public bool IsDraggingApps => _dragging;

    // ---- Collections on the home page --------------------------------------------------------

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (Folder(sender) is { } tile) _vm.Navigate(new ViewKey(ViewKind.Collection, tile.Id));
    }

    private void OnFolderContext(UIElement sender, ContextRequestedEventArgs e)
    {
        if (Folder(sender) is not { } tile) return;
        CollectionDialog.BuildMenu(_host, tile.Id, XamlRoot).ShowAt((FrameworkElement)sender);
        e.Handled = true;
    }

    private void OnFolderDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(AppItem.DragFormat) || Folder(sender) is not { } tile) return;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = L.T("Add to {0}", tile.Name);
        e.Handled = true;
    }

    private async void OnFolderDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(AppItem.DragFormat) || Folder(sender) is not { } tile) return;
        e.Handled = true;
        var ids = (string)await e.DataView.GetDataAsync(AppItem.DragFormat);
        _host.Library.AddToCollection(tile.Id, ids.Split('|'));
    }

    private static CollectionTile? Folder(object sender) => (sender as FrameworkElement)?.Tag as CollectionTile;

    // ---- Header buttons ----------------------------------------------------------------------

    private void OnToggleLayout(object sender, RoutedEventArgs e) =>
        _host.Settings.Update(s => s with { Layout = s.Layout == LibraryLayout.Grid ? LibraryLayout.List : LibraryLayout.Grid });

    private void OnAdd(object sender, RoutedEventArgs e) => _ = AddAppDialog.ShowAsync(_host, XamlRoot);
    private void OnLookInStore(object sender, RoutedEventArgs e) => _host.ShowStore(_vm.Query.Trim());
    private void OnSeeRecent(object sender, RoutedEventArgs e) => _vm.Navigate(new ViewKey(ViewKind.Recent));
    private void OnSeeFrequent(object sender, RoutedEventArgs e) => _vm.Navigate(new ViewKey(ViewKind.Frequent));
    private void OnWelcomeTidy(object sender, RoutedEventArgs e) => _ = TidyDialog.ShowAsync(_host, XamlRoot);

    private void OnWelcomeStartup(object sender, RoutedEventArgs e)
    {
        StartupSetting.Apply(_host, true);
        SyncWelcome();
    }

    private void OnWelcomeDismiss(object sender, RoutedEventArgs e)
    {
        _welcome = false;
        WelcomeCard.Visibility = Visibility.Collapsed;
        Greeting.Visibility = Visibility.Visible;
    }
}

internal static class ListExtensions
{
    public static void ShowResults(this ListView list, IReadOnlyList<SearchResult> results)
    {
        list.ItemsSource = new ObservableCollection<SearchResult>(results);
        list.SelectedIndex = results.Count > 0 ? 0 : -1;
    }

    /// <summary>Apps were found, renamed, hidden or removed while results are on screen: patched in place, so selection, focus and scroll position stay.</summary>
    public static void RefreshResults(this ListView list, IReadOnlyList<SearchResult> results)
    {
        if (list.ItemsSource is not ObservableCollection<SearchResult> shown) return;
        var at = list.SelectedIndex;
        shown.SyncTo(results.Select(r => shown.FirstOrDefault(old => ReferenceEquals(old.Item, r.Item) && old.Matches.SequenceEqual(r.Matches)) ?? r).ToList());
        if (list.SelectedIndex < 0 && shown.Count > 0) list.SelectedIndex = Math.Clamp(at, 0, shown.Count - 1);
    }

    public static void ScrollIntoViewTop(this ListViewBase list)
    {
        if (FindScroller(list) is { } scroller) scroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer s) return s;
            if (FindScroller(child) is { } deeper) return deeper;
        }
        return null;
    }
}
