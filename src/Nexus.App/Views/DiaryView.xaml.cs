using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;

namespace Nexus.App.Views;

public sealed partial class DiaryView : UserControl, IPage
{
    private readonly AppHost _host;

    public DiaryView(AppHost host)
    {
        _host = host;
        InitializeComponent();
    }

    public string? SearchHint => L.T("Look for an app in the diary");
    public void OnShown() { }
    public void Search(string text) { }
    public void FocusContent() { }
}
