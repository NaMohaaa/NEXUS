using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nexus.App.Theming;

/// <summary>theming:NameColor.Hex="…" gives the name of one app its own colour. Null hands it back to its style, and so to the theme.</summary>
public static class NameColor
{
    public static readonly DependencyProperty HexProperty = DependencyProperty.RegisterAttached(
        "Hex", typeof(string), typeof(NameColor), new PropertyMetadata(null, OnHexChanged));

    public static string? GetHex(TextBlock text) => (string?)text.GetValue(HexProperty);
    public static void SetHex(TextBlock text, string? value) => text.SetValue(HexProperty, value);

    private static void OnHexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var text = (TextBlock)d;
        if (e.NewValue is string { Length: > 0 } hex) text.Foreground = Theme.LabelBrush(hex);
        else text.ClearValue(TextBlock.ForegroundProperty);
    }
}
