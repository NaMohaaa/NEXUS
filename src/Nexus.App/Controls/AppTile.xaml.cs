using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Windows.Integration;

namespace Nexus.App.Controls;

public sealed partial class AppTile : UserControl, IAppElement
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(AppItem), typeof(AppTile), new PropertyMetadata(null));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(int), typeof(AppTile), new PropertyMetadata(0, (d, e) => ((AppTile)d).ApplySize((int)e.NewValue)));

    private Image? _light;
    private string? _lightOf;

    public AppTile()
    {
        InitializeComponent();
        PointerEntered += (_, _) =>
        {
            // Only now: a tooltip per app would be a hundred objects that nobody looks at.
            ToolTipService.SetToolTip(Root, Item?.Tooltip);
            ScaleIcon(1.08f);
            Shine(true);
        };
        PointerExited += (_, _) => { ScaleIcon(1); Shine(false); };
        PointerPressed += (_, _) => ScaleIcon(0.94f);
        PointerReleased += (_, _) => ScaleIcon(1.08f);
        PointerCanceled += (_, _) => { ScaleIcon(1); Shine(false); };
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

    /// <summary>The icon itself, of a few points only and stretched over the whole tile: what is left of it is its light.</summary>
    private void Shine(bool on)
    {
        if (!on)
        {
            if (_light is not null) _light.Opacity = 0;
            return;
        }
        if (Item?.IconFile is not { } file || SystemAppearance.IsHighContrast()) return;
        if (_light is null)
        {
            _light = new Image { Stretch = Stretch.Fill, Opacity = 0, IsHitTestVisible = false };
            AutomationProperties.SetAccessibilityView(_light, AccessibilityView.Raw);
            Root.Children.Insert(0, new Border { CornerRadius = new CornerRadius(12), Child = _light });
        }
        if (_lightOf != file) (_lightOf, _light.Source) = (file, new BitmapImage(new Uri(file)) { DecodePixelWidth = 3 });
        _light.OpacityTransition = AppHost.Current.Animate ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(160) } : null;
        _light.Opacity = 0.34;
    }

    private void ScaleIcon(float scale)
    {
        if (!AppHost.Current.Animate) return;
        IconHost.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(130) };
        IconHost.Scale = new Vector3(scale, scale, 1);
    }
}
