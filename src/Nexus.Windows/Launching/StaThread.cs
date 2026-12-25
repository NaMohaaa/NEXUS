using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Nexus.Tests")]

namespace Nexus.Windows.Launching;

/// <summary>Runs one shell operation on its own STA thread.</summary>
/// <remarks>
/// A thread per operation rather than one shared worker: ShellExecuteEx does not return while a UAC or SmartScreen
/// prompt is open, and that must not hold up the next launch.
/// </remarks>
internal static class StaThread
{
    public static Task<T> Run<T>(string name, Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
