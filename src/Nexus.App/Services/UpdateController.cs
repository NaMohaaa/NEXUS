using System.Reflection;
using Microsoft.UI.Xaml;
using Nexus.App.Views;
using Nexus.Core.Model;
using Nexus.Core.Updates;
using Nexus.Windows.Integration;

namespace Nexus.App.Services;

/// <summary>Connects the update check with the tray, the window and the setup.</summary>
public sealed class UpdateController : IDisposable
{
    private readonly AppHost _host;
    private Timer? _timer;
    private bool _cleaned;

    public UpdateController(AppHost host)
    {
        _host = host;
        Service = new UpdateService(host.Paths, Assembly.GetExecutingAssembly().GetName().Version!);
        Monitor = new UpdateMonitor(Service, host.Settings);
        Monitor.Changed += () => _host.OnUi(() => Changed?.Invoke());
    }

    public IUpdateService Service { get; }
    public UpdateMonitor Monitor { get; }
    public string Version => Service.Current.ToString(3);
    /// <summary>Otherwise the user gets the new version from its page.</summary>
    public bool CanInstall { get; } = SetupRunner.IsInstalled(AppContext.BaseDirectory);

    /// <summary>The setup runs. "Hide" closes its window, but a second setup must not start beside it.</summary>
    public bool IsInstalling { get; set; }

    /// <summary>On the UI thread.</summary>
    public event Action? Changed;

    public void Start()
    {
        _ = Task.Run(Monitor.Restore);
        _timer = new Timer(_ => _ = LookAsync(), null, UpdateMonitor.FirstLook, UpdateMonitor.LookEvery);
    }

    public void Dispose() => _timer?.Dispose();

    private async Task LookAsync()
    {
        // Not at the start: the setup that brought this version may still be running then.
        if (!_cleaned) Service.RemoveOldFiles();
        _cleaned = true;
        if (await Monitor.CheckIfDueAsync().ConfigureAwait(false)) _host.OnUi(Announce);
    }

    /// <summary>Whoever has NEXUS open sees the button in the sidebar; the tray is for everybody else.</summary>
    private void Announce()
    {
        if (_host.MainWindow is { IsShowing: true } || Monitor.TakeAnnouncement() is not { } update) return;
        _host.Notify($"NEXUS {update.Name} is ready", "Click here to see what's new and update.", Show);
    }

    /// <summary>Opens NEXUS with the update window.</summary>
    public void Show()
    {
        _host.ShowMain();
        if (IsInstalling) { _host.Post(new Notice(NoticeKind.Info, "The update is being installed. NEXUS closes in a moment and opens again by itself.")); return; }
        var root = (FrameworkElement)_host.MainWindow!.Content;
        // A window that was only just created cannot show a dialog yet.
        if (root.IsLoaded) Open();
        else root.Loaded += OnLoaded;

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            root.Loaded -= OnLoaded;
            Open();
        }

        void Open()
        {
            if (Monitor.Found is { } update) _ = new UpdateDialog(_host, root.XamlRoot, update).ShowAsync();
        }
    }

    /// <summary>After the setup started NEXUS again. A setup that is still newer than this version was not installed.</summary>
    public void ReportResult() => _host.Post(Service.HasNewerSetup()
        ? new Notice(NoticeKind.Error, $"The update didn't finish. This is still version {Version}, with everything as it was.")
        : new Notice(NoticeKind.Success, $"NEXUS was updated to version {Version}."));

    public async Task OpenDownloadPageAsync()
    {
        var result = await _host.Launcher.LaunchAsync(new LaunchSpec(LaunchKind.Uri, ReleaseFeed.DownloadPage));
        if (result is { Ok: false, Cancelled: false }) _host.Post(new Notice(NoticeKind.Error, $"Your browser didn't open. The address is {ReleaseFeed.DownloadPage}"));
    }
}
