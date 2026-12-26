using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Theming;
using Nexus.Core;

namespace Nexus.App.Views;

/// <summary>Chooses the color and the icon of a collection or a pack.</summary>
public sealed class LookPicker
{
    private static readonly (string Glyph, string Name)[] Offered =
    [
        ("\uE8B7", "Folder"), ("\uE734", "Star"), ("\uE7FC", "Game"), ("\uE943", "Code"), ("\uE790", "Color"), ("\uE8D6", "Music"),
        ("\uE714", "Video"), ("\uE8BD", "Message"), ("\uE774", "Globe"), ("\uE8A5", "Document"), ("\uE821", "Work"), ("\uE7BE", "Education"),
        ("\uE90F", "Repair"), ("\uE945", "Lightning"), ("\uE80F", "Home"), ("\uEB51", "Heart"), ("\uE753", "Cloud"), ("\uE719", "Shop"),
    ];

    private readonly string _glyph, _color;

    public LookPicker(string glyph, string color)
    {
        (_glyph, _color) = (glyph, color);
        Colors = Choices(L.T("Color"));
        // A color of its own, from a file or an earlier version, stays available as the glyph does.
        foreach (var (name, hex) in Theme.Presets.Any(p => p.Hex == color) ? Theme.Presets : [("Current color", color), .. Theme.Presets])
        {
            var swatch = new Border { Width = 28, Height = 28, Margin = new Thickness(4), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Theme.ParseHex(hex, default)), Tag = hex };
            AutomationProperties.SetName(swatch, L.T(name));
            ToolTipService.SetToolTip(swatch, L.T(name));
            Colors.Items.Add(swatch);
        }
        Colors.SelectedItem = Colors.Items.OfType<Border>().First(b => (string)b.Tag == color);

        Glyphs = Choices(L.T("Icon"));
        foreach (var (g, name) in Offered.Any(x => x.Glyph == glyph) ? Offered : [(glyph, "Current icon"), .. Offered])
        {
            var icon = new FontIcon { Glyph = g, FontSize = 17, Width = 36, Height = 36 };
            AutomationProperties.SetName(icon, L.T(name));
            Glyphs.Items.Add(icon);
        }
        Glyphs.SelectedItem = Glyphs.Items.OfType<FontIcon>().First(i => i.Glyph == glyph);
    }

    public static string FirstGlyph => Offered[0].Glyph;

    public GridView Colors { get; }
    public GridView Glyphs { get; }

    // Ctrl+click takes a selection away again.
    public string Color => (Colors.SelectedItem as Border)?.Tag as string ?? _color;
    public string Glyph => (Glyphs.SelectedItem as FontIcon)?.Glyph ?? _glyph;

    private static GridView Choices(string label) => new()
    {
        SelectionMode = ListViewSelectionMode.Single,
        Margin = new Thickness(-4, 0, -4, 0),
        Header = new TextBlock { Text = label, Margin = new Thickness(4, 0, 0, 4) },
    };
}
