using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Nexus.Tests.WindowsModule;

/// <summary>An STA thread with a message loop, standing in for the UI thread of the app.</summary>
internal sealed partial class UiThread : IDisposable
{
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Thread _thread;
    private volatile bool _stop;

    public UiThread()
    {
        _thread = new Thread(Loop) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public T Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        _work.Enqueue(() => { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } });
        return done.Task.GetAwaiter().GetResult();
    }

    public void Run(Action work) => Run(() => { work(); return 0; });

    public void Dispose()
    {
        _stop = true;
        _thread.Join(5000);
    }

    private void Loop()
    {
        while (!_stop)
        {
            while (PeekMessageW(out var message, 0, 0, 0, 1)) DispatchMessageW(message);
            while (_work.TryDequeue(out var work)) work();
            Thread.Sleep(2);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint Window; public uint Message; public nint WParam, LParam; public uint Time; public int X, Y, Private; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(out MSG message, nint window, uint first, uint last, uint remove);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in MSG message);

    [LibraryImport("user32.dll")]
    public static partial nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
}
