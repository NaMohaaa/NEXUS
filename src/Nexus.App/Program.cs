using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Windows.Integration;

namespace Nexus.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var options = StartupOptions.Parse(args);
        var paths = new NexusPaths();
        // A copy running on test data must not be mistaken for the real one.
        var name = Environment.GetEnvironmentVariable("NEXUS_DATA") is { Length: > 0 } data
            ? "NEXUS-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..12]
            : "NEXUS";

        // No answer means that the other copy was just closing, so its place may be free now.
        using var instance = SingleInstance.TryAcquire(name) ?? (SingleInstance.Signal(name, args, 4000) ? null : SingleInstance.TryAcquire(name));
        if (instance is null) return 0;
        if (options.Quit) return 0; // nothing was running

        // Programs opened through a shortcut without a "Start in" folder inherit this one. In the folder of NEXUS they would
        // leave their files among ours and keep it locked.
        Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        paths.EnsureCreated();
        Log.Init(paths.Logs);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task", e.Exception); e.SetObserved(); };

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App(paths, instance, options);
        });
        return 0;
    }
}
