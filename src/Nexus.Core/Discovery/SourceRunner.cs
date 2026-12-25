using System.Diagnostics;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Core.Discovery;

/// <summary>What one source contributed to one scan.</summary>
internal sealed record SourceResult(SourceSnapshot Snapshot, SourceReport Report, bool SnapshotChanged)
{
    /// <summary>The source failed and there was no earlier result to fall back to: its apps are unknown, not gone.</summary>
    public bool IsBlind { get; init; }
}

/// <summary>Runs a source on its own low-priority STA thread and shields the scan from its failures and hangs.</summary>
internal sealed class SourceRunner(IAppSource source)
{
    private Task _previous = Task.CompletedTask;

    public AppSources Kind => source.Kind;

    public async Task<SourceResult> RunAsync(ScanOptions options, SourceSnapshot? cached, TimeSpan timeout, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        // A cancelled or hung run may still be winding down; two at once would only make a hang worse.
        if (!_previous.IsCompleted) await Task.WhenAny(_previous, Task.Delay(timeout, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!_previous.IsCompleted) return Failed("still busy with an earlier scan");

        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var done = new TaskCompletionSource<SourceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.TrySetResult(Run(options, cached, clock, limit.Token)); }
            catch (Exception ex) { done.TrySetException(ex); }
            finally
            {
                limit.Dispose(); // here, not in the caller, who may have given up while this thread still uses it
                ended.TrySetResult();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "NEXUS scan " + source.Kind,
        };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA); // shell COM objects need it
        _previous = ended.Task;
        thread.Start();

        try
        {
            // A source stuck in a shell extension does not see the token, so waiting has its own limit.
            return await done.Task.WaitAsync(timeout + TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            Log.Warn($"Source {source.Kind} did not finish in {timeout.TotalSeconds:0} s");
            return Failed($"timed out after {timeout.TotalSeconds:0} s");
        }
        catch (Exception ex)
        {
            Log.Warn($"Source {source.Kind} failed", ex);
            return Failed(ex.Message);
        }

        SourceResult Failed(string error)
        {
            // Without a fingerprint the next scan tries again instead of trusting the old result.
            var snapshot = (cached ?? new SourceSnapshot(source.Kind, null, [])) with { Fingerprint = null };
            var report = new SourceReport(source.Kind, snapshot.Candidates.Count, clock.Elapsed.TotalMilliseconds, FromCache: cached is not null, error);
            return new SourceResult(snapshot, report, SnapshotChanged: cached?.Fingerprint is not null) { IsBlind = cached is null };
        }
    }

    private SourceResult Run(ScanOptions options, SourceSnapshot? cached, Stopwatch clock, CancellationToken ct)
    {
        var probe = new PathProbe();
        // Listing a folder on a server that is off would use up the whole time limit, and nothing else would be found.
        string[] away = source.Kind == AppSources.ProgramFolders ? [.. options.ExtraFolders.Where(f => !probe.IsConnected(f))] : [];
        var here = away.Length > 0 ? options with { ExtraFolders = [.. options.ExtraFolders.Except(away)] } : options;
        var fingerprint = source.GetFingerprint(here, ct) is { } state ? string.Join('|', [BuildStamp + state, .. away]) : null;
        ct.ThrowIfCancellationRequested();
        if (!options.Force && fingerprint is not null && cached is not null && cached.Fingerprint == fingerprint)
            return new SourceResult(cached, Report(cached.Candidates.Count, fromCache: true), SnapshotChanged: false);

        var found = source.Scan(here, ct);
        ct.ThrowIfCancellationRequested();
        if (found.Any(c => c.IsUnread))
        {
            found = [.. found.Select(c => c.IsUnread ? cached?.Candidates.FirstOrDefault(old => old.OriginPath == c.OriginPath) ?? c : c)];
            fingerprint = null; // the file will look the same when it can be read, so only trying again helps
        }
        var candidates = cached is null ? found : KeepDisconnected(found, cached.Candidates, options, probe);
        return new SourceResult(new SourceSnapshot(source.Kind, fingerprint, candidates), Report(candidates.Count, fromCache: false), SnapshotChanged: true);

        SourceReport Report(int count, bool fromCache) => new(source.Kind, count, clock.Elapsed.TotalMilliseconds, fromCache);
    }

    /// <summary>
    /// A game library or folder on an unplugged drive or an unreachable server cannot be listed, which is not the same as
    /// being empty. Whatever was found there last time stays until it is back.
    /// </summary>
    private IReadOnlyList<AppCandidate> KeepDisconnected(IReadOnlyList<AppCandidate> found, IReadOnlyList<AppCandidate> before, ScanOptions options, PathProbe probe)
    {
        // The other sources take their list from the system drive; only what a shortcut points at may be away.
        Func<string, bool>? wanted = source.Kind switch
        {
            AppSources.Games => _ => true,
            AppSources.ProgramFolders => path => options.ExtraFolders.Any(f => PathRules.IsUnder(path, f)),
            AppSources.Desktop => path => options.ShortcutArchive is { } archive && PathRules.IsUnder(path, archive),
            _ => null,
        };
        if (wanted is null) return found;
        List<AppCandidate>? all = null;
        foreach (var old in before)
        {
            if (old.OriginPath is not { } origin || !wanted(origin) || probe.IsConnected(origin)) continue;
            if (found.Any(f => string.Equals(f.OriginPath, origin, StringComparison.OrdinalIgnoreCase))) continue;
            (all ??= [.. found]).Add(old);
        }
        return all ?? found;
    }

    // A new build of NEXUS may read the same files differently, so its first scan must not reuse old results.
    private string BuildStamp { get; } =
        $"{typeof(SourceRunner).Module.ModuleVersionId:N}{source.GetType().Module.ModuleVersionId:N}:";
}
