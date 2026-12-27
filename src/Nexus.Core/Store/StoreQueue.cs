namespace Nexus.Core.Store;

public enum StoreJobState { Waiting, Running, Done, Failed, Cancelled }

/// <summary>One app on its way to this PC.</summary>
public sealed class StoreJob(string id, string name, IReadOnlyList<StoreTerms> accepted)
{
    internal readonly CancellationTokenSource Cancellation = new();

    public string Id => id;
    public string Name => name;
    internal IReadOnlyList<StoreTerms> Accepted => accepted;
    public StoreJobState State { get; internal set; }
    public StoreProgress Progress { get; internal set; } = new(StorePhase.Waiting);
    public StoreResult? Result { get; internal set; }
    public bool IsActive => State is StoreJobState.Waiting or StoreJobState.Running;
    /// <summary>Still to be installed, and nobody has said otherwise.</summary>
    internal bool IsWanted => IsActive && !Cancellation.IsCancellationRequested;

    /// <summary>For a while a finished job knows better than WinGet whether the app is here. After that, somebody may have removed it.</summary>
    private static readonly TimeSpan Trust = TimeSpan.FromMinutes(10);
    internal long Ended;
    public bool HasJustInstalled(long now) => State == StoreJobState.Done && now - Ended < Trust.TotalMilliseconds;
}

/// <summary>
/// Installs what the user chose, one after the other: two setups at once get in each other's way. All members may be called from
/// any thread; Changed is raised on the thread of whoever changed something.
/// </summary>
public sealed class StoreQueue(IAppStore store)
{
    private readonly Lock _gate = new();
    private readonly List<StoreJob> _jobs = [];
    /// <summary>Those since the queue was last empty, also the ones that were cancelled before their turn.</summary>
    private readonly List<StoreJob> _round = [];
    private bool _running;

    /// <summary>A job was added, moved on or ended.</summary>
    public event Action<StoreJob>? Changed;
    /// <summary>Nothing is left to do. With every job since the queue was last empty.</summary>
    public event Action<IReadOnlyList<StoreJob>>? Finished;

    public bool IsBusy { get { lock (_gate) return _running; } }

    /// <summary>The latest job for this app, if there was one since NaRa started.</summary>
    public StoreJob? Find(string id) { lock (_gate) return _jobs.FindLast(j => j.Id.Equals(id, StringComparison.OrdinalIgnoreCase)); }

    /// <summary>Asking twice for the same app changes nothing, unless the first time was cancelled: then it is installed after that has ended.</summary>
    public StoreJob Add(string id, string name, IReadOnlyList<StoreTerms> accepted)
    {
        StoreJob job;
        bool start;
        lock (_gate)
        {
            if (_jobs.FindLast(j => j.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { IsWanted: true } same) return same;
            _jobs.Add(job = new StoreJob(id, name, accepted));
            _round.Add(job);
            start = !_running;
            _running = true;
        }
        Changed?.Invoke(job);
        if (start) _ = Task.Run(RunAsync);
        return job;
    }

    /// <summary>A setup that is already writing files is left to finish: half an app is worse than one too many.</summary>
    public void Cancel(StoreJob job)
    {
        lock (_gate)
        {
            if (!job.IsWanted || job.Progress.Phase is StorePhase.Installing or StorePhase.Finishing) return;
            if (job.State == StoreJobState.Waiting) (job.State, job.Result) = (StoreJobState.Cancelled, new StoreResult { Cancelled = true });
        }
        job.Cancellation.Cancel();
        Changed?.Invoke(job);
    }

    private async Task RunAsync()
    {
        IReadOnlyList<StoreJob> done = [];
        while (true)
        {
            StoreJob? job;
            lock (_gate)
            {
                job = _jobs.Find(j => j.State == StoreJobState.Waiting);
                if (job is null)
                {
                    _running = false;
                    done = [.. _round];
                    _round.Clear();
                }
                else job.State = StoreJobState.Running;
            }
            if (job is null) break;
            Changed?.Invoke(job);
            StoreResult result;
            try { result = await store.InstallAsync(job.Id, job.Accepted, new Reporter(this, job), job.Cancellation.Token).ConfigureAwait(false); }
            catch (Exception ex)
            {
                Log.Error($"Installing {job.Id}", ex);
                result = new StoreResult(L.T("That didn't work."));
            }
            lock (_gate)
            {
                (job.Result, job.Ended) = (result, Environment.TickCount64);
                job.State = result.Ok ? StoreJobState.Done : result.Cancelled ? StoreJobState.Cancelled : StoreJobState.Failed;
            }
            Changed?.Invoke(job);
        }
        Finished?.Invoke(done);
    }

    private sealed class Reporter(StoreQueue queue, StoreJob job) : IProgress<StoreProgress>
    {
        public void Report(StoreProgress value)
        {
            if (job.State != StoreJobState.Running || value == job.Progress) return;
            job.Progress = value;
            queue.Changed?.Invoke(job);
        }
    }
}
