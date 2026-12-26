using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Nexus.App.Services;
using Nexus.Core;

namespace Nexus.App.Controls;

/// <summary>Sidebar button that is only there while an update waits. Laid out like a NavButton, so a narrow sidebar shows just its icon.</summary>
public sealed partial class UpdateHint : Button
{
    private readonly UpdateController _updates = AppHost.Current.Updates;
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public UpdateHint()
    {
        Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        Height = 36;
        Margin = new Thickness(8, 1, 8, 1);
        Padding = BorderThickness = new Thickness(0);
        CornerRadius = new CornerRadius(8);
        FontSize = 13.5;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ToolTipService.SetPlacement(this, PlacementMode.Right);

        Grid.SetColumn(_text, 1);
        Content = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(40) }, new ColumnDefinition() },
            Children = { new FontIcon { Glyph = "\uE896", FontSize = 15 }, _text },
        };
        Click += (_, _) => _updates.Show();
        _updates.Changed += Sync;
        Sync();
    }

    private void Sync()
    {
        Visibility = _updates.Monitor.Found is null ? Visibility.Collapsed : Visibility.Visible;
        if (_updates.Monitor.Found is not { } update) return;
        _text.Text = L.T("Update to {0}", update.Name);
        AutomationProperties.SetName(this, _text.Text);
        ToolTipService.SetToolTip(this, _text.Text);
    }
}
