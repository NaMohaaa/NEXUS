using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Windows.UI.ViewManagement;

namespace Nexus.App.Views;

/// <summary>The page "Uninstall". What happens to the ticked apps is in <see cref="UninstallManyDialog"/>.</summary>
public sealed partial class UninstallView : UserControl, IPage
{
    private static readonly UISettings WindowsUi = new();

    private readonly AppHost _host;

    public UninstallView(AppHost host)
    {
        _host = host;
        Vm = new UninstallViewModel(host);
        InitializeComponent();
        Bar.SizeChanged += (_, _) => BarChanged?.Invoke();
        Vm.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(Vm.HasChosen) or "") BarChanged?.Invoke(); };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility == Visibility.Collapsed) Vm.Close(); });
    }

    public UninstallViewModel Vm { get; }
    public string? SearchHint => L.T("Look for an app to uninstall");
    public double BarHeight => Vm.HasChosen ? Bar.ActualHeight : 0;
    public event Action? BarChanged;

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
        ((UniformGridLayout)((ItemsRepeater)sender).Layout).MinItemHeight = 60 + 40 * (WindowsUi.TextScaleFactor - 1);

    /// <summary>The whole card ticks the app. The check box does it by itself.</summary>
    private void OnCard(object sender, TappedRoutedEventArgs e)
    {
        for (var at = e.OriginalSource as DependencyObject; at is not null && !ReferenceEquals(at, sender); at = VisualTreeHelper.GetParent(at))
            if (at is CheckBox) return;
        if (Row(sender) is { } row) row.IsTicked = row.IsTicked != true;
    }

    private void OnCardMenu(UIElement sender, ContextRequestedEventArgs e)
    {
        if (Row(sender) is not { } row) return;
        AppMenu.Build(_host, [row.App], XamlRoot).ShowAt(sender, e.TryGetPosition(sender, out var point) ? new FlyoutShowOptions { Position = point } : new FlyoutShowOptions());
        e.Handled = true;
    }

    private void OnUninstall(object sender, RoutedEventArgs e) => _ = UninstallManyDialog.ShowAsync(_host, Vm.Chosen, burn: false, XamlRoot);
    private void OnBurn(object sender, RoutedEventArgs e) => _ = UninstallManyDialog.ShowAsync(_host, Vm.Chosen, burn: true, XamlRoot);
    /// <summary>The bar goes with the last tick. Whoever was in it with the keyboard stays on the page, not at the top of the window.</summary>
    private void OnBarLosingFocus(UIElement sender, LosingFocusEventArgs e)
    {
        if (Bar.Visibility == Visibility.Collapsed && Visibility == Visibility.Visible && FocusManager.FindFirstFocusableElement(Body) is { } next) e.TrySetNewFocusedElement(next);
    }

    private void OnClear(object sender, RoutedEventArgs e) => Vm.Clear();

    private static UninstallRow? Row(object sender) => (sender as FrameworkElement)?.Tag as UninstallRow;
}
