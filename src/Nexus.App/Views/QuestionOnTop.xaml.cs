using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Nexus.App.Views;

/// <summary>
/// A question in front of a dialog that has to stay open. WinUI shows only one dialog at a time, and closing the one that says how far
/// the uninstalling is would mean "Stop".
/// </summary>
public sealed partial class QuestionOnTop : UserControl
{
    private static TaskCompletionSource? _open;
    private readonly TaskCompletionSource<bool> _answer = new();

    /// <summary>
    /// Done as soon as no question is open. The uninstalling goes on meanwhile, and its next dialog waits for this: what opens last lies
    /// in front, and an Enter meant for the question would answer that one.
    /// </summary>
    public static Task Answered => _open?.Task ?? Task.CompletedTask;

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
        LosingFocus += OnLosingFocus;
    }

    /// <summary>
    /// A dialog that closes gives the keyboard back to where it came from, even when that lies behind the question. It stays here until
    /// there is an answer. Another window may have it, of course: then there is no new element.
    /// </summary>
    private void OnLosingFocus(UIElement sender, LosingFocusEventArgs e)
    {
        if (_answer.Task.IsCompleted || e.NewFocusedElement is null || IsInside(e.NewFocusedElement)) return;
        if (!e.TryCancel()) e.TrySetNewFocusedElement(No);
    }

    private bool IsInside(DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element == this) return true;
        return false;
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
        var open = _open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        popup.IsOpen = true;
        var isYes = false;
        try { return isYes = await question._answer.Task; }
        finally
        {
            root.Changed -= OnChanged;
            popup.IsOpen = false;
            // After a yes NaRa quits, and nothing may open any more.
            if (!isYes) { _open = null; open.SetResult(); }
        }
    }
}
