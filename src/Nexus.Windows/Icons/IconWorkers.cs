namespace Nexus.Windows.Icons;

/// <summary>A few low-priority STA threads that appear when there is work and leave when there has been none for a while.</summary>
internal sealed class IconWorkers(int count)
{
    private const int IdleMs = 15_000;
    private readonly Queue<Action> _queue = new();
    private int _alive, _idle;

    /// <summary>The action must not throw.</summary>
    public void Post(Action work)
    {
        lock (_queue)
        {
            _queue.Enqueue(work);
            if (_queue.Count <= _idle) { Monitor.Pulse(_queue); return; }
            if (_alive >= count) return;
            _alive++;
        }
        var thread = new Thread(Loop) { IsBackground = true, Name = "NEXUS icons", Priority = ThreadPriority.BelowNormal };
        // Shell extensions that draw icons are written for single-threaded apartments.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private void Loop()
    {
        while (true)
        {
            Action work;
            lock (_queue)
            {
                while (_queue.Count == 0)
                {
                    _idle++;
                    var signalled = Monitor.Wait(_queue, IdleMs);
                    _idle--;
                    if (signalled || _queue.Count > 0) continue;
                    _alive--;
                    return;
                }
                work = _queue.Dequeue();
            }
            work();
        }
    }
}
