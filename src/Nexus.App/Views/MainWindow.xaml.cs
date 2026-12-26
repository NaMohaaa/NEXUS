using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Controls;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Core.Packs;
using Nexus.Windows.Integration;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Nexus.App.Views;

public sealed partial class MainWindow : Window
{
    private const double CompactBelow = 820;

    private readonly AppHost _host;
    private readonly LibraryViewModel _vm;
    private readonly LibraryView _library;
    private readonly nint _hwnd;
    private SettingsView? _settingsView;
    private readonly Dictionary<ViewKind, IPage> _pages = [];
    private StoreViewModel? _store;
    private readonly DispatcherQueueTimer _dropTimer;
    private BottomMostWindow? _bottomMost;
    private DispatcherQueueTimer? _noticeTimer;
    private Action? _noticeAction;
    private bool _placed;
    private bool _compact;

    public MainWindow(AppHost host)
    {
        _host = host;
        _vm = host.Apps;
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Direction.Apply(Root, _hwnd);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarArea);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "nara.ico"));

        MainNavList.ItemsSource = _vm.MainNav;
        CollectionNavList.ItemsSource = _vm.CollectionNav;
        CategoryNavList.ItemsSource = _vm.CategoryNav;
        _dropTimer = DispatcherQueue.CreateTimer();
        _dropTimer.Interval = TimeSpan.FromMinutes(1);
        _dropTimer.IsRepeating = false;
        _dropTimer.Tick += (_, _) => DropUnseen();
        _library = new LibraryView(host);
        ContentHost.Children.Add(_library);

        ApplyAppearance(host.Settings.Current);
        SyncStatus();

        _vm.ViewChanged += OnViewChanged;
        _vm.Refreshed += SyncHeaders;
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(LibraryViewModel.Status) or nameof(LibraryViewModel.IsScanning)) SyncStatus(); };
        _host.Noticed += ShowNotice;
        AppWindow.Closing += OnClosing;
        AppWindow.Changed += OnAppWindowChanged;
        Activated += (_, e) => IsForeground = e.WindowActivationState != WindowActivationState.Deactivated;
        Root.SizeChanged += (_, _) => { SyncCompact(); UpdateDragRegions(); };
        SearchHost.SizeChanged += (_, _) => UpdateDragRegions();
        Root.PointerPressed += OnPointerPressed;
        OnViewChanged();
    }

    public bool IsShowing { get; private set; }
    public bool IsForeground { get; private set; }
    public nint Handle => _hwnd;

    // ---- Showing and hiding ------------------------------------------------------------------

    public void ShowAndActivate()
    {
        if (!_placed)
        {
            _placed = true;
            WindowPlacementHelper.Apply(_hwnd, _host.Settings.Current.Placement, 1240, 800);
            ApplyDesktopMode(_host.Settings.Current.DesktopMode);
        }
        else if (!IsShowing && !WindowPlacementHelper.IsOnScreen(_hwnd)) WindowPlacementHelper.Apply(_hwnd, _host.Settings.Current.Placement, 1240, 800);
        IsShowing = true;
        SyncMinimumSize();
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        Activate();
        ForegroundHelper.Activate(_hwnd);
        _vm.UpdateStatus();
    }

    public void HideToTray()
    {
        if (!IsShowing) return;
        SavePlacement();
        IsShowing = false;
        IsForeground = false;
        AppWindow.Hide();
        ClearSearch();
        _host.OnWindowHidden();
    }

    public void SavePlacement()
    {
        if (!_placed || !IsShowing) return;
        if (WindowPlacementHelper.Capture(_hwnd) is { } placement) _host.Settings.Update(s => s with { Placement = placement });
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_host.IsQuitting) return;
        args.Cancel = true;
        if (_host.Settings.Current.DesktopMode == DesktopMode.Replace) return; // it is the desktop: there is nothing to close to
        if (_host.Settings.Current.CloseToTray) HideToTray();
        else _ = _host.AskToQuitAsync();
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } && IsShowing && _host.Settings.Current is { MinimizeToTray: true, DesktopMode: DesktopMode.Supplement })
        {
            SavePlacement();
            // Leave the minimized state behind, so the next show brings the window back as it was.
            IsShowing = false;
            IsForeground = false;
            AppWindow.Hide();
            _host.OnWindowHidden();
        }
        if (args.DidSizeChange || args.DidPresenterChange) UpdateDragRegions();
        if (IsShowing) SyncMinimumSize();
    }

    /// <summary>
    /// The presenter counts in pixels of the monitor, so the numbers change with its scaling. Not before the window has its place:
    /// the minimum for the monitor it was created on would enlarge a small window that belongs to another one.
    /// </summary>
    private void SyncMinimumSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter p || WindowPlacementHelper.MinimumSize(_hwnd, 620, 460) is not var (width, height)) return;
        if (p.PreferredMinimumWidth != width) p.PreferredMinimumWidth = width;
        if (p.PreferredMinimumHeight != height) p.PreferredMinimumHeight = height;
    }

    // ---- Appearance --------------------------------------------------------------------------

    public void ApplyAppearance(NexusSettings s)
    {
        SystemBackdrop = Theme.CreateBackdrop(s.Backdrop);
        Theme.ApplyToWindow(this, s);
        Root.Background = SystemBackdrop is null ? Theme.Brush("NxBaseBrush") : null;
        if (_placed) ApplyDesktopMode(s.DesktopMode);
    }

    private void ApplyDesktopMode(DesktopMode mode)
    {
        if (AppWindow.Presenter is not OverlappedPresenter p) return;
        if (mode == DesktopMode.Replace)
        {
            if (_bottomMost is not null) return;
            p.IsMinimizable = false;
            p.Maximize();
            _bottomMost = new BottomMostWindow(_hwnd);
        }
        else if (_bottomMost is not null)
        {
            _bottomMost.Dispose();
            _bottomMost = null;
            p.IsMinimizable = true;
            p.Restore();
        }
    }

    private void SyncCompact()
    {
        var compact = Root.ActualWidth < CompactBelow;
        if (compact == _compact && SideColumn.Width.Value is 56 or 236 && _compactApplied) return;
        _compact = compact;
        _compactApplied = true;
        SideColumn.Width = new GridLength(compact ? 56 : 236);
        var text = compact ? Visibility.Collapsed : Visibility.Visible;
        StatusRow.Visibility = WordMark.Visibility = text;
        SyncHeaders();
        SideScroller.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        SearchHost.Margin = compact ? new Thickness(12, 0, 156, 0) : new Thickness(24, 0, 170, 0);
    }

    private bool _compactApplied;

    private void SyncHeaders()
    {
        CollectionsHeader.Visibility = Show(ShownParts.Collections);
        CategoriesHeader.Visibility = Show(ShownParts.Categories);

        Visibility Show(string part) => !_compact && _host.Settings.Current.Shows(part) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The search box sits inside the caption strip, so its rectangle has to be cut out of the drag area.</summary>
    private void UpdateDragRegions()
    {
        if (Content?.XamlRoot is not { } root || SearchHost.ActualWidth <= 0) return;
        var scale = root.RasterizationScale;
        var bounds = SearchHost.TransformToVisual(null).TransformBounds(new global::Windows.Foundation.Rect(0, 0, SearchHost.ActualWidth, SearchHost.ActualHeight));
        // In Arabic the page is mirrored, but these rectangles count from the other side.
        var left = L.IsArabic ? root.Size.Width - bounds.Right : bounds.X;
        var rect = new RectInt32((int)(left * scale), (int)(bounds.Y * scale), (int)(bounds.Width * scale), (int)(bounds.Height * scale));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [rect]);
    }

    private void SyncStatus()
    {
        StatusText.Text = _vm.Status;
        ScanRing.IsActive = _vm.IsScanning;
        ScanRing.Visibility = _vm.IsScanning ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Navigation --------------------------------------------------------------------------

    private void OnViewChanged()
    {
        var kind = _vm.View.Kind;
        var settings = kind == ViewKind.Settings;
        if (settings && _settingsView is null) ContentHost.Children.Add(_settingsView = new SettingsView(_host));
        if (_settingsView is not null) _settingsView.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        if (settings) _settingsView!.OnShown();
        if (!_pages.ContainsKey(kind) && NewPage(kind) is { } page)
        {
            _pages[kind] = page;
            page.BarChanged += PlaceNotice;
            ContentHost.Children.Add((UIElement)page);
        }
        foreach (var (at, one) in _pages) ((UIElement)one).Visibility = at == kind ? Visibility.Visible : Visibility.Collapsed;
        // What was looked for last time: the box is empty now, and nothing else would say why so little is shown.
        Page?.Search("");
        Page?.OnShown();
        _library.Visibility = _vm.ShowsLibrary ? Visibility.Visible : Visibility.Collapsed;
        SettingsButton.IsActive = settings;
        SearchBox.PlaceholderText = Page?.SearchHint ?? L.T("Search apps, makers or categories");
        if (SearchBox.Text.Length > 0) ClearSearch();
        _host.SettleSoon();
        _dropTimer.Stop();
        _dropTimer.Start();
    }

    /// <summary>
    /// The two largest pages take almost 40 MB together, and most people open them once in a while. Whoever left them a minute ago does
    /// not notice that they are built again.
    /// </summary>
    private void DropUnseen()
    {
        if (Dialogs.IsOpen) { _dropTimer.Start(); return; }
        var dropped = false;
        if (_settingsView is { Visibility: Visibility.Collapsed, IsRecording: false } settings)
        {
            settings.Release();
            ContentHost.Children.Remove(settings);
            _settingsView = null;
            dropped = true;
        }
        if (_pages.GetValueOrDefault(ViewKind.Store) is StoreView { Visibility: Visibility.Collapsed } store)
        {
            store.Release();
            store.BarChanged -= PlaceNotice;
            ContentHost.Children.Remove(store);
            _pages.Remove(ViewKind.Store);
            dropped = true;
        }
        if (dropped) Task.Run(MemoryTrimmer.Release);
    }

    /// <summary>The page that fills the window at the moment, if it is not the library or the settings.</summary>
    private IPage? Page => _pages.GetValueOrDefault(_vm.View.Kind);

    private void PlaceNotice() => NoticeBar.Margin = new Thickness(24, 24, 24, 24 + (Page?.BarHeight ?? 0));

    private IPage? NewPage(ViewKind kind) => kind switch
    {
        ViewKind.Store => new StoreView(_host, _store ??= new StoreViewModel(_host)),
        ViewKind.Packs => new PacksView(_host),
        ViewKind.Diary => new DiaryView(_host),
        ViewKind.Uninstall => new UninstallView(_host),
        _ => null,
    };

    public void ShowStore(string query)
    {
        if (_vm.View.Kind == ViewKind.Store) Page!.OnShown();
        else _vm.Navigate(new ViewKey(ViewKind.Store));
        // Navigating clears the box, so the text comes afterwards.
        SearchBox.Text = query;
        SearchBox.SelectionStart = query.Length;
        Search();
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (Nav(sender) is not { } nav) return;
        ClearSearch();
        _vm.Navigate(nav.Key);
    }

    private void OnSettings(object sender, RoutedEventArgs e) => _vm.Navigate(new ViewKey(ViewKind.Settings));

    private void OnNavContext(UIElement sender, ContextRequestedEventArgs e)
    {
        if (Nav(sender) is not { } nav) return;
        var menu = nav.Key.Kind switch
        {
            ViewKind.Collection => CollectionDialog.BuildMenu(_host, nav.Key.Id!, Root.XamlRoot),
            ViewKind.Category => CollectionDialog.BuildCategoryMenu(_host, nav.Key.Id!, Root.XamlRoot),
            _ => null,
        } ?? new MenuFlyout();
        if (nav.Key.Kind is not (ViewKind.Home or ViewKind.All or ViewKind.Hidden))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            var hide = new MenuFlyoutItem { Text = L.T("Hide from the sidebar"), Icon = new FontIcon { Glyph = "\uED1A" } };
            hide.Click += (_, _) =>
            {
                var part = LibraryViewModel.PartOf(nav.Key);
                _host.Show(part, false);
                ShowNotice(new Notice(NoticeKind.Info, L.T("{0} is no longer in the sidebar.", nav.Name), L.T("Undo"), () => _host.Show(part, true)));
            };
            menu.Items.Add(hide);
        }
        var choose = new MenuFlyoutItem { Text = L.T("Choose what to show…"), Icon = new FontIcon { Glyph = "\uE71D" } };
        choose.Click += (_, _) => _ = SidebarDialog.ShowAsync(_host, Root.XamlRoot);
        menu.Items.Add(choose);
        menu.ShowAt((FrameworkElement)sender);
        e.Handled = true;
    }

    private void OnNewCollection(object sender, RoutedEventArgs e) => _ = CollectionDialog.CreateAsync(_host, Root.XamlRoot, []);

    private async void OnNewCategory(object sender, RoutedEventArgs e)
    {
        if (await NameDialog.AskAsync(Root.XamlRoot, L.T("New category"), L.T("Name"), "", L.T("Create")) is not { } name) return;
        var category = _host.Library.CreateCategory(name);
        _vm.Refresh();
        _vm.Navigate(new ViewKey(ViewKind.Category, category.Id));
    }

    // Tag, not DataContext: ItemsRepeater leaves DataContext empty for templates that use x:Bind.
    private static NavItem? Nav(object sender) => (sender as FrameworkElement)?.Tag as NavItem;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Mouse "back" button.
        if (e.GetCurrentPoint(Root).Properties.IsXButton1Pressed) e.Handled = _vm.GoBack();
    }

    // ---- Drops on the sidebar ----------------------------------------------------------------

    private static bool Accepts(NavItem nav) => nav.Key.Kind is ViewKind.Collection or ViewKind.Category or ViewKind.Favorites or ViewKind.Hidden;

    private void OnNavDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(AppItem.DragFormat) || Nav(sender) is not { } nav || !Accepts(nav)) return;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = nav.Key.Kind switch
        {
            ViewKind.Category => L.T("Move to {0}", nav.Name),
            ViewKind.Hidden => L.T("Hide"),
            _ => L.T("Add to {0}", nav.Name),
        };
        e.Handled = true;
        ((NavButton)sender).IsDropTarget = true;
    }

    private void OnNavDragLeave(object sender, DragEventArgs e) => ((NavButton)sender).IsDropTarget = false;

    private async void OnNavDrop(object sender, DragEventArgs e)
    {
        ((NavButton)sender).IsDropTarget = false;
        if (!e.DataView.Contains(AppItem.DragFormat) || Nav(sender) is not { } nav || !Accepts(nav)) return;
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.Link;
        var ids = ((string)await e.DataView.GetDataAsync(AppItem.DragFormat)).Split('|');
        switch (nav.Key.Kind)
        {
            case ViewKind.Favorites: foreach (var id in ids) _host.Library.SetFavorite(id, true); break;
            case ViewKind.Category: _host.Library.SetCategory(ids, nav.Key.Id); break;
            case ViewKind.Collection: _host.Library.AddToCollection(nav.Key.Id!, ids); break;
            case ViewKind.Hidden: _host.SetHidden(ids.Select(_vm.Find).OfType<AppItem>().ToList(), true); break;
        }
        if (nav.Key.Kind != ViewKind.Hidden)
            ShowNotice(new Notice(NoticeKind.Success, ids.Length == 1 ? L.T("{0} is now in {1}.", _vm.Find(ids[0])?.Name, nav.Name) : L.N(ids.Length, "{0} app is now in {1}.", "{0} apps are now in {1}.", nav.Name)));
    }

    // ---- Programs dropped from Explorer --------------------------------------------------------

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (e.Handled || _library.IsDraggingApps || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Link;
        e.DragUIOverride.Caption = L.T("Add to NaRa");
        e.Handled = true;
    }

    private async void OnFileDrop(object sender, DragEventArgs e)
    {
        if (e.Handled || _library.IsDraggingApps || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var files = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Where(f => f.Path.Length > 0).ToList();
        if (files.Find(f => PackFile.IsPack(f.Path)) is { } pack) { _host.OpenPack(pack.Path); return; }
        foreach (var file in files) _host.AddManual(Path.GetFileNameWithoutExtension(file.Path), file.Path, null, null);
        if (files.Count == 0) ShowNotice(new Notice(NoticeKind.Info, L.T("Drop programs, shortcuts or files here. A folder with portable apps can be added in Settings, under Finding apps.")));
    }

    // ---- Search and keyboard -----------------------------------------------------------------

    public void FocusSearch()
    {
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.SelectAll();
    }

    public void ClearSearch()
    {
        if (SearchBox.Text.Length > 0) SearchBox.Text = "";
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => Search();

    private void Search()
    {
        var query = SearchBox.Text;
        SearchHint.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (query.Length > 0 && (_vm.View.Kind == ViewKind.Settings || Page is { SearchHint: null }))
        {
            // Navigating clears the box, so put the text back afterwards.
            _vm.Navigate(new ViewKey(ViewKind.Home));
            SearchBox.Text = query;
            SearchBox.SelectionStart = query.Length;
        }
        _vm.Query = query;
        if (Page is { } page) page.Search(query);
        else _library.ShowResults(_vm.IsSearching ? _vm.Search(query) : []);
    }

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            // Nothing is selected or started from here on the other pages.
            case VirtualKey.Up or VirtualKey.PageDown or VirtualKey.PageUp or VirtualKey.Enter when Page is not null: break;
            case VirtualKey.Down when Page is not null: FocusContent(); break;
            case VirtualKey.Down: if (_vm.IsSearching) _library.MoveResult(1); else _library.FocusContent(); break;
            case VirtualKey.Up: _library.MoveResult(-1); break;
            case VirtualKey.PageDown: _library.MoveResult(6); break;
            case VirtualKey.PageUp: _library.MoveResult(-6); break;
            case VirtualKey.Enter:
                // The box reports its text a moment late; a macro key is faster than that.
                if (_vm.Query != SearchBox.Text) Search();
                if (_library.SelectedResult is not { } item) return;
                _ = _host.LaunchAsync(item, asAdmin: IsDown(VirtualKey.Control));
                break;
            case VirtualKey.Escape:
                if (SearchBox.Text.Length > 0) ClearSearch();
                else FocusContent();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void FocusContent()
    {
        if (Page is { } page) page.FocusContent();
        else _library.FocusContent();
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Dialogs.IsOpen || _settingsView is { IsRecording: true } || !IsInside(e.OriginalSource)) return;
        var ctrl = IsDown(VirtualKey.Control);
        var alt = IsDown(VirtualKey.Menu);
        switch (e.Key)
        {
            case VirtualKey.F or VirtualKey.K or VirtualKey.L when ctrl && !alt: FocusSearch(); break;
            case (VirtualKey)0xBC when ctrl && !alt: _vm.Navigate(new ViewKey(ViewKind.Settings)); break; // Ctrl+, but AltGr+, types a letter
            case VirtualKey.F5: _ = _host.RescanAsync(force: true); break;
            case VirtualKey.Left when alt: _vm.GoBack(); break;
            case VirtualKey.Escape when !_vm.ShowsLibrary && !_vm.IsSearching && FocusManager.GetFocusedElement(Root.XamlRoot) is not TextBox:
                if (!_vm.GoBack()) _vm.Navigate(new ViewKey(ViewKind.Home));
                break;
            case VirtualKey.Escape when _vm.IsSearching && SearchBox.FocusState == FocusState.Unfocused:
                ClearSearch();
                FocusSearch();
                break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Keys pressed in a menu, an open list or a picker pass through this window as well, but belong to that popup.</summary>
    private bool IsInside(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d == Root) return true;
        return false;
    }

    /// <summary>Typing anywhere starts a search, without aiming for the box first.</summary>
    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (e.Handled || Dialogs.IsOpen || char.IsControl(e.Character) || e.Character == ' ') return;
        if (_vm.View.Kind == ViewKind.Settings || FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or PasswordBox or AutoSuggestBox) return;
        if (IsDown(VirtualKey.Control) || IsDown(VirtualKey.Menu)) return;
        SearchBox.Focus(FocusState.Keyboard);
        SearchBox.Text += e.Character;
        SearchBox.SelectionStart = SearchBox.Text.Length;
        e.Handled = true;
    }

    private static bool IsDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    // ---- Notices -----------------------------------------------------------------------------

    private void ShowNotice(Notice notice)
    {
        if (!IsShowing) return;
        NoticeText.Text = notice.Text;
        NoticeIcon.Glyph = notice.Kind switch { NoticeKind.Success => "\uE73E", NoticeKind.Error => "\uE783", _ => "\uE946" };
        NoticeIcon.Foreground = Theme.Brush(notice.Kind == NoticeKind.Error ? "NxDangerBrush" : "NxAccentTextBrush");
        NoticeAction.Content = notice.ActionText;
        NoticeAction.Visibility = notice.ActionText is null ? Visibility.Collapsed : Visibility.Visible;
        _noticeAction = notice.Action;
        PlaceNotice();
        NoticeBar.Opacity = 1;
        NoticeBar.Translation = new Vector3(0, 0, 32);
        NoticeBar.IsHitTestVisible = NoticeAction.IsTabStop = NoticeClose.IsTabStop = true;

        _noticeTimer ??= CreateNoticeTimer();
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(notice.Kind == NoticeKind.Error ? 9 : notice.Action is not null ? 7 : 4);
        _noticeTimer.Start();

        DispatcherQueueTimer CreateNoticeTimer()
        {
            var t = DispatcherQueue.CreateTimer();
            t.IsRepeating = false;
            t.Tick += (_, _) => HideNotice();
            return t;
        }
    }

    private void HideNotice()
    {
        NoticeBar.Opacity = 0;
        NoticeBar.Translation = new Vector3(0, 24, 32);
        NoticeBar.IsHitTestVisible = NoticeAction.IsTabStop = NoticeClose.IsTabStop = false;
        _noticeAction = null;
    }

    private void OnNoticeAction(object sender, RoutedEventArgs e)
    {
        var action = _noticeAction;
        HideNotice();
        action?.Invoke();
    }

    private void OnNoticeClose(object sender, RoutedEventArgs e) => HideNotice();
}
