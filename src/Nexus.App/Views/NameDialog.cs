using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nexus.App.Views;

/// <summary>Asks for one line of text. Returns null when cancelled.</summary>
public static class NameDialog
{
    public static async Task<string?> AskAsync(XamlRoot root, string title, string label, string value, string confirm)
    {
        var box = new TextBox { Header = label, Text = value, MaxLength = 60, MinWidth = 320 };
        var dialog = Dialogs.Create(root, title, box, confirm);
        dialog.IsPrimaryButtonEnabled = value.Trim().Length > 0;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }
}

public static class Dialogs
{
    private static ContentDialog? _open;

    /// <summary>Keys pressed in a dialog also pass through the window behind it, which must then keep its shortcuts to itself.</summary>
    public static bool IsOpen => _open is not null;

    public static ContentDialog Create(XamlRoot root, string title, object content, string? primary, string close = "Cancel") => new()
    {
        XamlRoot = root,
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        CloseButtonText = close,
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        CornerRadius = new CornerRadius(14),
        RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
    };

    /// <summary>WinUI throws when two dialogs open at once, so a second one is dropped.</summary>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        if (_open is not null) return ContentDialogResult.None;
        _open = dialog;
        try { return await dialog.ShowAsync(); }
        finally { _open = null; }
    }

    public static TextBlock Text(string text, string style = "NxBody") =>
        new() { Text = text, Style = (Style)Application.Current.Resources[style], TextWrapping = TextWrapping.Wrap };
}
