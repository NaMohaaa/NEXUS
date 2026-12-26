using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;

namespace Nexus.App.Views;

public sealed partial class PacksView : UserControl, IPage
{
    private readonly AppHost _host;

    public PacksView(AppHost host)
    {
        _host = host;
        InitializeComponent();
    }

    public string? SearchHint => L.T("Look for a pack or an app in it");
    public void OnShown() { }
    public void Search(string text) { }
    public void FocusContent() { }
}
