using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace Nexus.App.Views;

/// <summary>
/// A question in front of a dialog that has to stay open. WinUI shows only one dialog at a time, and closing the one that says how far
/// the uninstalling is would mean "Stop".
/// </summary>
public sealed partial class QuestionOnTop : UserControl
{
    private readonly TaskCompletionSource<bool> _answer = new();

    private QuestionOnTop(string title, string text, string confirm, string cancel)
    {
        InitializeComponent();
        AutomationProperties.SetName(this, title);
        Asked.Text = title;
        Said.Text = text;
        Yes.Content = confirm;
        No.Content = cancel;
        Yes.Click += (_, _) => _answer.TrySetResult(true);
        No.Click += (_, _) => _answer.TrySetResult(false);
        KeyDown += (_, e) =>
        {
            // None of its keys may reach the dialog below, where Escape means "Stop".
            if (e.Key == VirtualKey.Escape) _answer.TrySetResult(false);
            e.Handled = true;
        };
        Loaded += (_, _) => No.Focus(FocusState.Programmatic);
    }

    /// <summary>Not to do it is the first choice.</summary>
    public static async Task<bool> AskAsync(XamlRoot root, string title, string text, string confirm, string cancel)
    {
        var question = new QuestionOnTop(title, text, confirm, cancel)
        {
            FlowDirection = Theming.Direction.Flow,
            RequestedTheme = (root.Content as FrameworkElement)?.ActualTheme ?? ElementTheme.Default,
        };
        var popup = new Popup { XamlRoot = root, Child = question };
        void Fill() => (question.Width, question.Height) = (root.Size.Width, root.Size.Height);
        void OnChanged(XamlRoot sender, XamlRootChangedEventArgs e) => Fill();
        Fill();
        root.Changed += OnChanged;
        popup.IsOpen = true;
        try { return await question._answer.Task; }
        finally
        {
            root.Changed -= OnChanged;
            popup.IsOpen = false;
        }
    }
}
