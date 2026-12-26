using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Diary;

namespace Nexus.App.Views;

/// <summary>The page "PC diary": what changed on this PC, day by day. What goes into it is decided in <see cref="DiaryRules"/>.</summary>
public sealed partial class DiaryView : UserControl, IPage
{
    private readonly AppHost _host;

    public DiaryView(AppHost host)
    {
        _host = host;
        Vm = new DiaryViewModel(host);
        InitializeComponent();
        host.Diary.Changed += () => host.OnUi(Vm.Refresh);
        // Thousands of lines are not kept for a page that nobody looks at.
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility == Visibility.Collapsed) Vm.Close(); });
    }

    public DiaryViewModel Vm { get; }
    public string? SearchHint => L.T("Look for an app in the diary");

    public void OnShown()
    {
        ScrollToTop();
        Vm.Open();
    }

    public void Search(string text)
    {
        Vm.Search(text);
        ScrollToTop();
    }

    public void FocusContent() => (FocusManager.FindFirstFocusableElement(Body) as Control)?.Focus(FocusState.Keyboard);

    private void ScrollToTop() => Scroller.ChangeView(null, 0, null, disableAnimation: true);

    private void OnTopic(object sender, RoutedEventArgs e) => Vm.Choose(Enum.Parse<DiaryTopic>((string)((FrameworkElement)sender).Tag));
    private void OnSpan(object sender, RoutedEventArgs e) => Vm.Choose(Enum.Parse<DiarySpan>((string)((FrameworkElement)sender).Tag));

    private void OnApp(object sender, RoutedEventArgs e) => ShowMenu((FrameworkElement)sender, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });

    private void OnAppMenu(UIElement sender, ContextRequestedEventArgs e)
    {
        ShowMenu((FrameworkElement)sender, e.TryGetPosition(sender, out var point) ? new FlyoutShowOptions { Position = point } : new FlyoutShowOptions());
        e.Handled = true;
    }

    private void ShowMenu(FrameworkElement row, FlyoutShowOptions where)
    {
        // Looked up again: it may have been removed while the page was open.
        if (row.Tag is DiaryRow { App: { } app } && _host.Apps.Find(app.Id) is { } item) AppMenu.Build(_host, [item], XamlRoot).ShowAt(row, where);
    }

    private void OnGetAgain(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is DiaryRow row) _host.ShowStore(row.Query);
    }

    private async void OnClear(object sender, RoutedEventArgs e)
    {
        var text = Dialogs.Text(L.T("The list starts empty again. Your apps stay as they are."));
        if (await Dialogs.ShowAsync(Dialogs.Create(XamlRoot, L.T("Clear the diary?"), text, L.T("Clear"))) == ContentDialogResult.Primary) _host.Diary.Clear();
    }
}

/// <summary>A day, an app that is still there, or something of which only the name is left.</summary>
public sealed partial class DiaryLineSelector : DataTemplateSelector
{
    public DataTemplate? Day { get; set; }
    public DataTemplate? App { get; set; }
    public DataTemplate? Plain { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is DiaryDay ? Day : item is DiaryRow { App: not null } ? App : Plain;
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
