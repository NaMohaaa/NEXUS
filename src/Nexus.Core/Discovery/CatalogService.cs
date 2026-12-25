using System.Diagnostics;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Core.Discovery;

/// <summary>
/// Owns the catalog. One scan runs at a time; requests that arrive meanwhile share a single follow-up scan.
/// All work happens on background threads, and events are raised there.
/// </summary>
public sealed class CatalogService : ICatalogService
{
    private readonly NexusPaths _paths;
    private readonly ICategorizer _categorizer;
    private readonly SourceRunner[] _sources;
    private readonly Lock _gate = new();
    private ScanJob? _running;
    private ScanJob? _queued;
    private volatile Catalog _current = Catalog.Empty;

    public CatalogService(NexusPaths paths, IEnumerable<IAppSource> sources, ICategorizer categorizer)
    {
        _paths = paths;
        _categorizer = categorizer;
        _sources = [.. sources.Select(s => new SourceRunner(s))];
        if (_sources.DistinctBy(s => s.Kind).Count() != _sources.Length) throw new ArgumentException("Two sources of the same kind", nameof(sources));
    }

    /// <summary>A source that takes longer is treated as failed for this scan and keeps its previous findings.</summary>
    public TimeSpan SourceTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public Catalog Current => _current;

    public bool IsScanning
    {
        get { lock (_gate) return _running is not null; }
    }

    public event EventHandler<CatalogChange>? Scanned;
    public event EventHandler? ScanStateChanged;

    public bool LoadCache()
    {
        var cached = JsonFile.Load(_paths.Catalog, NexusJson.Default.Catalog);
        if (cached is not { Schema: Catalog.CurrentSchema, Entries.Count: > 0 }) return false;
        if (cached.Entries.DistinctBy(e => e.Id).Count() != cached.Entries.Count) return false;
        _current = cached;
        return true;
    }

    public Task<CatalogChange> RescanAsync(ScanOptions options, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<CatalogChange>(ct);
        ScanJob job;
        var start = false;
        lock (_gate)
        {
            if (_running is null)
            {
                job = _running = new ScanJob(options);
                start = true;
            }
            else if (_queued is null) job = _queued = new ScanJob(options);
            else
            {
                job = _queued;
                // Latest settings win, but nobody who asked for a full rescan gets less.
                job.Options = options with { Force = options.Force || job.Options.Force };
            }
            job.Join();
        }
        if (start) _ = Task.Run(() => RunJobsAsync(job));
        return WaitAsync(job, ct);
    }

    /// <summary>Each caller can walk away on its own; the scan itself stops only when nobody is waiting for it any more.</summary>
    private async Task<CatalogChange> WaitAsync(ScanJob job, CancellationToken ct)
    {
        try { return await job.Completion.Task.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (job.Leave() && ReferenceEquals(job, _queued)) _queued = null;
            }
            throw;
        }
    }

    private async Task RunJobsAsync(ScanJob? job)
    {
        Notify(ScanStateChanged);
        while (job is not null)
        {
            CatalogChange? change = null;
            Exception? error = null;
            try { change = await ScanAsync(job.Options, job.Cancellation.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                error = ex;
                Log.Error("Scan failed", ex);
            }

            var finished = job;
            lock (_gate)
            {
                job = _running = _queued;
                _queued = null;
            }

            // Listeners first: whoever awaited the scan may rely on their work being done.
            if (change is not null) Notify(Scanned, change);
            if (job is null) Notify(ScanStateChanged);

            if (change is not null) finished.Completion.TrySetResult(change);
            else if (error is not null) finished.Completion.TrySetException(error);
            else finished.Completion.TrySetCanceled();
        }
    }

    private async Task<CatalogChange> ScanAsync(ScanOptions options, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var cache = JsonFile.Load(_paths.ScanCache, NexusJson.Default.ScanCache);
        var snapshots = cache is { Schema: ScanCache.CurrentSchema }
            ? cache.Snapshots.DistinctBy(s => s.Source).ToDictionary(s => s.Source)
            : [];

        var enabled = _sources.Where(s => options.Enabled.HasFlag(s.Kind)).ToList();
        var results = await Task.WhenAll(enabled.Select(s => s.RunAsync(options, snapshots.GetValueOrDefault(s.Kind), SourceTimeout, ct))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var before = _current;
        var entries = CatalogMerger.Merge(results.SelectMany(r => r.Snapshot.Candidates), before, new MergeContext
        {
            Now = DateTimeOffset.Now,
            ExtraFolders = options.ExtraFolders,
            Paths = new PathProbe(),
            Categorizer = _categorizer,
        });
        KeepUnknown(entries, before, results.Where(r => r.IsBlind).Aggregate(AppSources.None, (all, r) => all | r.Report.Source));

        var difference = CatalogDiff.Compare(before.Entries, entries);
        ct.ThrowIfCancellationRequested();

        if (results.Any(r => r.SnapshotChanged))
        {
            foreach (var result in results) snapshots[result.Report.Source] = result.Snapshot;
            Save(() => JsonFile.Save(_paths.ScanCache, new ScanCache { Snapshots = [.. snapshots.Values.OrderBy(s => s.Source)] }, NexusJson.Default.ScanCache));
        }

        // The lists are kept when nothing changed, so the UI can compare by reference and nothing is written.
        var identical = CatalogDiff.Identical(before.Entries, entries);
        var catalog = new Catalog { LastScan = DateTimeOffset.Now, Entries = identical ? before.Entries : entries };
        _current = catalog;
        if (!identical) Save(() => JsonFile.Save(_paths.Catalog, catalog, NexusJson.Default.Catalog));

        return new CatalogChange(catalog, difference.Added, difference.Removed, difference.Updated, [.. results.Select(r => r.Report)], clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>A source failed without any cached result: apps only it knew must not look uninstalled.</summary>
    private static void KeepUnknown(List<AppEntry> entries, Catalog before, AppSources blind)
    {
        if (blind == AppSources.None) return;
        var ids = entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        entries.AddRange(before.Entries.Where(e => (e.Sources & blind) != 0 && !ids.Contains(e.Id)));
        CatalogMerger.Sort(entries);
    }

    /// <summary>A full disk must not lose the scan result; the catalog in memory is still right.</summary>
    private static void Save(Action write)
    {
        try { write(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Could not save the scan result", ex); }
    }

    private void Notify(EventHandler? handlers)
    {
        foreach (var handler in handlers?.GetInvocationList() ?? [])
            try { ((EventHandler)handler)(this, EventArgs.Empty); }
            catch (Exception ex) { Log.Warn("A ScanStateChanged handler failed", ex); }
    }

    private void Notify(EventHandler<CatalogChange>? handlers, CatalogChange change)
    {
        foreach (var handler in handlers?.GetInvocationList() ?? [])
            try { ((EventHandler<CatalogChange>)handler)(this, change); }
            catch (Exception ex) { Log.Warn("A Scanned handler failed", ex); }
    }

    private sealed class ScanJob(ScanOptions options)
    {
        private int _waiting;

        public ScanOptions Options { get; set; } = options;
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource<CatalogChange> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Join() => _waiting++;

        /// <summary>True when that was the last one waiting.</summary>
        public bool Leave()
        {
            if (--_waiting > 0) return false;
            _ = Cancellation.CancelAsync(); // not inline: the scan would unwind, and raise events, on the caller's thread
            return true;
        }
    }
}
