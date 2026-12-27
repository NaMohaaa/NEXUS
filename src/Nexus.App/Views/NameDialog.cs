using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nexus.Core;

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

    public static ContentDialog Create(XamlRoot root, string title, object content, string? primary, string? close = null) => new()
    {
        XamlRoot = root,
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        CloseButtonText = close ?? L.T("Cancel"),
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        CornerRadius = new CornerRadius(14),
        // A dialog lies beside the page, so it does not take this over from it.
        FlowDirection = Theming.Direction.Flow,
        RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
    };

    /// <summary>WinUI throws when two dialogs open at once, so a second one is dropped.</summary>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        if (_open is not null) return ContentDialogResult.None;
        _open = dialog;
        try
        {
            await QuestionOnTop.Answered;
            return await dialog.ShowAsync();
        }
        finally { _open = null; }
    }

    /// <summary>As if Cancel had been pressed, to make room for a question that can't wait.</summary>
    /// <returns>False if one stayed open, because it is in the middle of something.</returns>
    public static async Task<bool> CloseAsync()
    {
        _open?.Hide();
        for (var i = 0; i < 40 && _open is not null; i++) await Task.Delay(50);
        return _open is null;
    }

    public static TextBlock Text(string text, string style = "NxBody") =>
        new() { Text = text, Style = (Style)Application.Current.Resources[style], TextWrapping = TextWrapping.Wrap };

    /// <summary>A path: it reads from left to right in Arabic as well, from the side where the page begins.</summary>
    public static TextBlock PathText(string path, string style = "NxCaption")
    {
        var text = Text(path, style);
        text.FlowDirection = FlowDirection.LeftToRight;
        text.HorizontalAlignment = HorizontalAlignment.Left;
        return text;
    }
}
