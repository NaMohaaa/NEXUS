using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;

namespace Nexus.App.Controls;

public sealed partial class AppTile : UserControl, IAppElement
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(AppItem), typeof(AppTile), new PropertyMetadata(null));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(int), typeof(AppTile), new PropertyMetadata(0, (d, e) => ((AppTile)d).ApplySize((int)e.NewValue)));

    public AppTile()
    {
        InitializeComponent();
        PointerEntered += (_, _) =>
        {
            // Only now: a tooltip per app would be a hundred objects that nobody looks at.
            ToolTipService.SetToolTip(Root, Item?.Tooltip);
            ScaleIcon(1.08f);
        };
        PointerExited += (_, _) => ScaleIcon(1);
        PointerPressed += (_, _) => ScaleIcon(0.94f);
        PointerReleased += (_, _) => ScaleIcon(1.08f);
        PointerCanceled += (_, _) => ScaleIcon(1);
        PointerCaptureLost += (_, _) => ScaleIcon(1);
    }

    public AppItem? Item
    {
        get => (AppItem?)GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    public int IconSize
    {
        get => (int)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public AppItem? AppItem => Item;

    private void ApplySize(int size)
    {
        if (size <= 0) return;
        IconHost.Width = IconHost.Height = size;
        IconHost.CenterPoint = new Vector3(size / 2f, size / 2f, 0);
        SizePlate();
        Label.FontSize = size >= 72 ? 13 : 12;
        Label.LineHeight = size >= 72 ? 17 : 15;
    }

    private void OnPlateLoaded(object sender, RoutedEventArgs e) => SizePlate();

    private void SizePlate()
    {
        if (Plate is null || IconSize <= 0) return;
        Plate.CornerRadius = new CornerRadius(IconSize * 0.24);
        Letter.FontSize = IconSize * 0.46;
    }

    private void ScaleIcon(float scale)
    {
        if (!AppHost.Current.Animate) return;
        IconHost.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(130) };
        IconHost.Scale = new Vector3(scale, scale, 1);
    }
}
