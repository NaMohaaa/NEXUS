using Microsoft.UI.Dispatching;

namespace Nexus.App.Services;

/// <summary>
/// Brings awaited work back to the UI thread. Work that finishes after NEXUS has closed has nowhere to go back to: the
/// context of WinUI throws then, on a thread where nobody can catch it, and the program ends with a crash.
/// </summary>
internal sealed class UiContext(DispatcherQueue queue) : SynchronizationContext
{
    private readonly DispatcherQueueSynchronizationContext _inner = new(queue);

    public override void Post(SendOrPostCallback d, object? state)
    {
        try { _inner.Post(d, state); }
        catch (InvalidOperationException) { } // the queue has shut down, everything worth keeping is saved by then
    }

    public override void Send(SendOrPostCallback d, object? state) => _inner.Send(d, state);

    public override SynchronizationContext CreateCopy() => new UiContext(queue);
}
