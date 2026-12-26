using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Windows.UI.ViewManagement;

namespace Nexus.App.Views;

/// <summary>The page "Get apps". What it shows and when is decided in <see cref="StoreViewModel"/>.</summary>
public sealed partial class StoreView : UserControl, IPage
{
    private static readonly UISettings WindowsUi = new();

    private readonly AppHost _host;

    /// <param name="vm">Outlives the page: it holds what is ticked and what WinGet has said.</param>
    public StoreView(AppHost host, StoreViewModel vm)
    {
        _host = host;
        Vm = vm;
        InitializeComponent();
        // Here, because the markup compiler stumbles over an apostrophe inside a text.
        IntroText.Text = L.T("Downloaded from the makers' own servers with the Windows Package Manager.");
        Bar.SizeChanged += (_, _) => BarChanged?.Invoke();
        Vm.PropertyChanged += OnVmChanged;
    }

    /// <summary>The page is not needed any more. Without this, its view model would keep all of it in memory.</summary>
    public void Release()
    {
        Vm.PropertyChanged -= OnVmChanged;
        Bindings.StopTracking();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Vm.HasChosen)) BarChanged?.Invoke(); }

    public StoreViewModel Vm { get; }
    public string? SearchHint => L.T("Search for apps to install");

    /// <summary>How much of the page the bar at the bottom takes, which a notice must not cover.</summary>
    public double BarHeight => Vm.HasChosen ? Bar.ActualHeight : 0;
    public event Action? BarChanged;

    public void OnShown()
    {
        ScrollToTop();
        _ = Vm.OpenAsync();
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
        ((UniformGridLayout)((ItemsRepeater)sender).Layout).MinItemHeight = 84 + 56 * (WindowsUi.TextScaleFactor - 1);

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is not { } item) return;
        if (item.App is { } app) await _host.LaunchAsync(app);
        else if (item.StorePage is { } page) await _host.OpenLinkAsync(page);
        else await StoreInstallDialog.ShowAsync(_host, XamlRoot, [item]);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is { } item && _host.Downloads.Find(item.Id) is { } job) _host.Downloads.Cancel(job);
    }

    private async void OnInstallChosen(object sender, RoutedEventArgs e)
    {
        // What goes into the queue loses its tick by itself, and what had to be left out keeps it for another try.
        await StoreInstallDialog.ShowAsync(_host, XamlRoot, Vm.Chosen);
    }

    /// <summary>A button that did its job disappears, and the focus would jump to the top of the window. It stays with the card instead.</summary>
    private void OnLosingFocus(UIElement sender, LosingFocusEventArgs e)
    {
        if (e.OldFocusedElement is not Button { Visibility: Visibility.Collapsed, Tag: StoreItem } button) return;
        for (DependencyObject? at = button; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (at is not Border { Name: "Card" } card) continue;
            var next = FocusManager.FindFirstFocusableElement(card);
            if (next is null) { card.IsTabStop = true; next = card; }
            e.TrySetNewFocusedElement(next);
            return;
        }
    }

    private void OnClear(object sender, RoutedEventArgs e) => Vm.ClearChosen();
    private void OnSetUp(object sender, RoutedEventArgs e) => _ = Vm.SetUpAsync();
    private void OnRetry(object sender, RoutedEventArgs e) => _ = Vm.ConnectAsync();

    private static StoreItem? Item(object sender) => (sender as FrameworkElement)?.Tag as StoreItem;
}
