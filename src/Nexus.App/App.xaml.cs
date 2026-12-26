using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Windows.Integration;

namespace Nexus.App;

public partial class App : Application
{
    private readonly NexusPaths _paths;
    private readonly SingleInstance _instance;
    private readonly StartupOptions _options;
    private bool _started;

    public App(NexusPaths paths, SingleInstance instance, StartupOptions options)
    {
        (_paths, _instance, _options) = (paths, instance, options);
        InitializeComponent();
        // NaRa lives in the tray: closing the last window must not end the process.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
            // Once running, a launcher that vanishes is worse than one that misses a click.
            // During start-up the opposite holds: never linger as a process without a window.
            e.Handled = _started;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            new AppHost(_paths, _instance, DispatcherQueue.GetForCurrentThread()).Start(_options);
            _started = true;
        }
        catch (Exception ex)
        {
            Log.Error("Start-up failed", ex);
            NativeMessage.Error($"{L.T("NaRa couldn't start.")}\n\n{ex.Message}\n\n{L.T("Details are in {0}", _paths.Logs)}");
            Environment.Exit(1);
        }
    }
}

internal static partial class NativeMessage
{
    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    // Right to left, aligned to the right.
    public static void Error(string text) => _ = MessageBox(0, text, "NaRa", L.IsArabic ? 0x180010u : 0x10u);
}
