using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core.Packs;
using Nexus.Core.Store;

namespace Nexus.App.Views;

/// <summary>One app of a pack as a line in a dialog.</summary>
public sealed partial class PackRow : Grid
{
    public PackRow(PackApp app, FrameworkElement? action = null)
    {
        App = app;
        ColumnSpacing = 10;
        MinHeight = 38;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var known = StoreShelf.Find(app.StoreId);
        var letter = Dialogs.Text(AppItem.FirstLetter(app.Name), "NxSection");
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        letter.VerticalAlignment = VerticalAlignment.Center;
        letter.Foreground = known is null ? Theme.Brush("NxTextMutedBrush") : new SolidColorBrush(Microsoft.UI.Colors.White);
        AutomationProperties.SetAccessibilityView(letter, AccessibilityView.Raw);
        if (known is not null && StoreLogos.Find(known.Id) is { } logo)
        {
            var image = new Image { Source = logo, Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);
            Children.Add(image);
        }
        else Children.Add(new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Child = letter, VerticalAlignment = VerticalAlignment.Center,
            Background = known is null ? Theme.Brush("NxHoverBrush") : new SolidColorBrush(Theme.ParseHex(known.Color, default)),
        });

        var name = Dialogs.Text(app.Name);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(name, app.Name);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name } };
        // Names repeat, and anybody can take a famous one. The id says who made it.
        if (known is null)
        {
            var id = Dialogs.PathText(app.StoreId);
            id.TextWrapping = TextWrapping.NoWrap;
            id.TextTrimming = TextTrimming.CharacterEllipsis;
            text.Children.Add(id);
        }
        SetColumn(text, 1);
        Children.Add(text);

        if (action is null) return;
        SetColumn(action, 2);
        action.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(action);
    }

    public PackApp App { get; }

    /// <summary>With a button that only shows a sign.</summary>
    public static PackRow WithButton(PackApp app, string glyph, string name, Action<PackRow> clicked)
    {
        var button = new Button { Style = (Style)Application.Current.Resources["NxGhostButton"], Padding = new Thickness(0), Content = new FontIcon { Glyph = glyph, FontSize = 12 } };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        var row = new PackRow(app, button);
        button.Click += (_, _) => clicked(row);
        return row;
    }

    public bool HasFocus => Children.OfType<Button>().Any(b => b.FocusState != FocusState.Unfocused);
    public void FocusButton() => Children.OfType<Button>().FirstOrDefault()?.Focus(FocusState.Programmatic);
}
