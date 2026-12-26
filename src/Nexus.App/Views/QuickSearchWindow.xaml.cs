using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Integration;
using Windows.System;
using Windows.UI.Core;

namespace Nexus.App.Views;

/// <summary>The palette behind the global shortcut: type, Enter, gone. Kept alive while hidden so it appears at once.</summary>
public sealed partial class QuickSearchWindow : Window
{
    private readonly AppHost _host;
    private readonly nint _hwnd;
    private string _query = "";

    public QuickSearchWindow(AppHost host)
    {
        _host = host;
        InitializeComponent();
        Title = L.T("NaRa quick search");
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Direction.Apply(Root, _hwnd);

        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        ApplyAppearance(host.Settings.Current);
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) Dismiss();
            else Box.Focus(FocusState.Programmatic);
        };
        // The first time, the window is active before its content can take the focus.
        Box.Loaded += (_, _) => Box.Focus(FocusState.Programmatic);
        AppWindow.Closing += (_, e) => { if (!_host.IsQuitting) { e.Cancel = true; Dismiss(); } };
        // A scan that finishes now must not put another app under the Enter key.
        _host.Apps.Refreshed += () => { if (IsShowing) { List.RefreshResults(Results()); SyncCaption(); } };
    }

    public bool IsShowing { get; private set; }

    public void ApplyAppearance(NexusSettings s)
    {
        SystemBackdrop = Theme.CreateBackdrop(s.Backdrop == BackdropMode.Solid ? BackdropMode.Solid : BackdropMode.Acrylic);
        Theme.ApplyToWindow(this, s);
        Root.Background = SystemBackdrop is not null ? null : SystemAppearance.IsHighContrast() ? Theme.Brush("NxBaseBrush") : new SolidColorBrush(Root.ActualTheme == ElementTheme.Light
            ? global::Windows.UI.Color.FromArgb(255, 0xFA, 0xFB, 0xFD)
            : global::Windows.UI.Color.FromArgb(255, 0x17, 0x1A, 0x20));
    }

    /// <summary>Opens on the monitor the mouse is on, a little above the middle.</summary>
    public void Summon()
    {
        Box.Text = "";
        Update();
        WindowPlacementHelper.CenterOnCursorMonitor(_hwnd, 660, 486, 0.36);
        IsShowing = true;
        AppWindow.Show();
        Activate();
        ForegroundHelper.Activate(_hwnd);
        Box.Focus(FocusState.Programmatic);
    }

    public void Dismiss()
    {
        if (!IsShowing) return;
        IsShowing = false;
        AppWindow.Hide();
        _host.OnWindowHidden();
    }

    private bool HasQuery => !string.IsNullOrWhiteSpace(_query);
    private IReadOnlyList<SearchResult> Results() => HasQuery ? _host.Apps.Search(_query, 30) : _host.Apps.Suggestions();

    private void Update()
    {
        _query = Box.Text;
        List.ShowResults(Results());
        SyncCaption();
    }

    private void SyncCaption()
    {
        var count = List.Items.Count;
        Nothing.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Nothing.Text = HasQuery ? L.T("Nothing matches “{0}”", _query.Trim()) : L.T("Finding your apps…");
        Caption.Text = !HasQuery ? L.T("Suggestions") : L.N(count, "{0} result", "{0} results");
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => Update();

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // After Tab the list has the focus and moves its selection by itself.
        if (Box.FocusState == FocusState.Unfocused && e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
        switch (e.Key)
        {
            case VirtualKey.Down: Move(1); break;
            case VirtualKey.Up: Move(-1); break;
            case VirtualKey.PageDown: Move(6); break;
            case VirtualKey.PageUp: Move(-6); break;
            case VirtualKey.Escape: Dismiss(); break;
            case VirtualKey.Enter:
                // The box reports its text a moment late; a macro key is faster than that.
                if (_query != Box.Text) Update();
                Open((List.SelectedItem as SearchResult)?.Item, InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down));
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int delta)
    {
        if (List.Items.Count == 0) return;
        // Single steps wrap around, page jumps stop at the ends.
        var next = List.SelectedIndex + delta;
        if (Math.Abs(delta) == 1) next = (next + List.Items.Count) % List.Items.Count;
        List.SelectedIndex = Math.Clamp(next, 0, List.Items.Count - 1);
        List.ScrollIntoView(List.SelectedItem);
    }

    private void OnItemClick(object sender, ItemClickEventArgs e) => Open((e.ClickedItem as SearchResult)?.Item, false);

    private void Open(AppItem? item, bool asAdmin)
    {
        if (item is null) return;
        Dismiss();
        _ = _host.LaunchAsync(item, asAdmin);
    }
}
