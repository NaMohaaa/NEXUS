using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Theming;

namespace Nexus.App.Views;

/// <summary>Any colour, where the ready-made ones are not enough.</summary>
public static class ColorDialog
{
    public static ColorPicker Picker() =>
        new() { IsAlphaEnabled = false, IsColorChannelTextInputVisible = false, ColorSpectrumShape = ColorSpectrumShape.Ring, IsMoreButtonVisible = false };

    public static async Task<string?> AskAsync(XamlRoot root, string title, global::Windows.UI.Color current)
    {
        var picker = Picker();
        picker.Color = current;
        var dialog = Dialogs.Create(root, title, picker, "Use this color");
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary ? Theme.ToHex(picker.Color) : null;
    }
}
