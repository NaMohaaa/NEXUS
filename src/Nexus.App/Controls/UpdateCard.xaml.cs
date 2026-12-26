using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;

namespace Nexus.App.Controls;

/// <summary>The "Updates" part of the settings page.</summary>
public sealed partial class UpdateCard : UserControl
{
    private readonly AppHost _host = AppHost.Current;
    private bool _loading;

    public UpdateCard()
    {
        InitializeComponent();
        _host.Updates.Changed += LoadState;
        Load();
    }

    public void Release() => _host.Updates.Changed -= LoadState;

    public void Load()
    {
        _loading = true;
        CheckSwitch.IsOn = _host.Settings.Current.UpdateCheck;
        _loading = false;
        LoadState();
    }

    private void LoadState()
    {
        var monitor = _host.Updates.Monitor;
        StateRow.Description = monitor.Status();
        ActionButton.Content = monitor.Found is null ? L.T("Check now") : L.T("Update");
        ActionButton.IsEnabled = !monitor.IsChecking;
        AutomationProperties.SetName(ActionButton, monitor.Found is null ? L.T("Check for updates now") : L.T("Update to {0}", monitor.Found.Name));
    }

    private void OnToggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) _host.Settings.Update(s => s with { UpdateCheck = CheckSwitch.IsOn });
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (_host.Updates.Monitor.Found is null) _ = _host.Updates.Monitor.CheckNowAsync();
        else _host.Updates.Show();
    }
}
