using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nexus.App.ViewModels;

namespace Nexus.App.Controls;

/// <summary>The icon of an app in a dialog, or its first letter while there is none.</summary>
public sealed partial class AppIcon : Grid
{
    public AppIcon(AppItem app, double side)
    {
        (Width, Height) = (side, side);
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        var letter = new TextBlock
        {
            Text = app.Monogram, FontSize = side * 0.46, FontFamily = (FontFamily)Application.Current.Resources["NxDisplayFont"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var plate = new Border { CornerRadius = new CornerRadius(side / 4), Background = app.MonogramBrush, Child = letter, Visibility = app.HasMonogram ? Visibility.Visible : Visibility.Collapsed };
        var image = new Image { Source = app.SmallIcon, Stretch = Stretch.Uniform };
        Children.Add(plate);
        Children.Add(image);
        // Not a binding: the app outlives the dialog.
        System.ComponentModel.PropertyChangedEventHandler changed = (_, e) =>
        {
            if (e.PropertyName != nameof(AppItem.SmallIcon)) return;
            image.Source = app.SmallIcon;
            plate.Visibility = app.HasMonogram ? Visibility.Visible : Visibility.Collapsed;
        };
        Loaded += (_, _) => { app.PropertyChanged -= changed; app.PropertyChanged += changed; };
        Unloaded += (_, _) => { if (!IsLoaded) app.PropertyChanged -= changed; };
    }
}
