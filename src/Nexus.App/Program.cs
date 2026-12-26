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
        args = StartupOptions.WithFullPaths(args);
        var options = StartupOptions.Parse(args);
        var paths = new NexusPaths();
        // A copy running on test data must not be mistaken for the real one. The real one keeps the name of old versions: they use the
        // same data, so the two must never run side by side.
        var name = Environment.GetEnvironmentVariable("NEXUS_DATA") is { Length: > 0 } data
            ? OwnName.Before + "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..12]
            : OwnName.Before;

        // No answer means that the other copy was just closing, so its place may be free now.
        using var instance = SingleInstance.TryAcquire(name) ?? (SingleInstance.Signal(name, args, 4000) ? null : SingleInstance.TryAcquire(name));
        if (instance is null) return 0;
        if (options.Quit) return 0; // nothing was running

        // Programs opened through a shortcut without a "Start in" folder inherit this one. In the folder of NaRa they would
        // leave their files among ours and keep it locked.
        Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        paths.EnsureCreated();
        Log.Init(paths.Logs);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Error("Unobserved task", e.Exception); e.SetObserved(); };

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new UiContext(DispatcherQueue.GetForCurrentThread()));
            new App(paths, instance, options);
        });
        return 0;
    }
}
