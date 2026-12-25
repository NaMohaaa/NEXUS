using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;

namespace Nexus.App.Controls;

public sealed partial class AppCard : UserControl, IAppElement
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(AppItem), typeof(AppCard), new PropertyMetadata(null));

    public AppCard() => InitializeComponent();

    public AppItem? Item { get => (AppItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public AppItem? AppItem => Item;

    private void OnClick(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) _ = AppHost.Current.LaunchAsync(item);
    }
}
