using System.Collections.Concurrent;
using System.Threading.Channels;
using Nexus.Core.Store;

namespace Nexus.Tests.CoreServices;

public sealed class StoreQueueTests
{
    private readonly FakeStore _store = new();
    private readonly StoreQueue _queue;
    private readonly Channel<IReadOnlyList<StoreJob>> _finished = Channel.CreateUnbounded<IReadOnlyList<StoreJob>>();

    public StoreQueueTests()
    {
        _queue = new StoreQueue(_store);
        _queue.Finished += jobs => _finished.Writer.TryWrite(jobs);
    }

    [Fact]
    public async Task Apps_are_installed_one_at_a_time_in_the_order_they_were_added()
    {
        StoreJob[] jobs = [Add("a"), Add("b"), Add("c")];
        foreach (var id in (string[])["a", "b", "c"])
        {
            var install = await _store.Next();
            Assert.Equal(id, install.Id);
            Assert.True(_queue.IsBusy);
            Assert.Equal([id], jobs.Where(j => j.State == StoreJobState.Running).Select(j => j.Id));
            install.End();
        }
        Assert.Equal(jobs, await Finished());
        Assert.All(jobs, j => Assert.Equal(StoreJobState.Done, j.State));
        Assert.All(jobs, j => Assert.True(j.Result!.Ok));
        Assert.Equal(1, _store.MostAtOnce);
        Assert.False(_queue.IsBusy);
        AssertNothingMore();
    }

    [Fact]
    public async Task The_same_app_twice_is_one_job()
    {
        var first = Add("Discord.Discord");
        var install = await _store.Next();
        Assert.Same(first, Add("discord.DISCORD"));
        var waiting = Add("b");
        Assert.Same(waiting, Add("B"));
        install.End();
        (await _store.Next()).End();
        Assert.Equal([first, waiting], await Finished());
        AssertNothingMore();
    }

    [Fact]
    public async Task The_terms_that_were_shown_reach_the_store()
    {
        StoreTerms[] shown = [new("Terms", "Be nice.", null)];
        _queue.Add("a", "A", shown);
        Add("b");
        foreach (var accepted in (StoreTerms[][])[shown, []])
        {
            var install = await _store.Next();
            Assert.Equal(accepted, install.Accepted);
            install.End();
        }
        await Finished();
    }

    [Fact]
    public async Task An_app_that_waits_can_be_cancelled_and_is_never_started()
    {
        StoreJob a = Add("a"), b = Add("b"), c = Add("c");
        var install = await _store.Next();
        _queue.Cancel(b);
        Assert.Equal(StoreJobState.Cancelled, b.State);
        Assert.True(b.Result!.Cancelled);
        install.End();
        install = await _store.Next();
        Assert.Equal("c", install.Id);
        install.End();
        Assert.Equal([a, b, c], await Finished());
        AssertNothingMore();
    }

    [Fact]
    public async Task An_app_can_be_added_again_right_after_it_was_cancelled()
    {
        var first = Add("a");
        var install = await _store.Next();
        _queue.Cancel(first);
        _queue.Cancel(first); // twice does no harm
        var second = Add("a");
        Assert.NotSame(first, second);
        install.End();
        (await _store.Next()).End();
        Assert.Equal([first, second], await Finished());
        Assert.Equal(StoreJobState.Done, second.State);
    }

    [Fact]
    public async Task Cancelling_a_download_goes_on_with_the_next()
    {
        StoreJob a = Add("a"), b = Add("b");
        var install = await _store.Next();
        install.Progress.Report(new StoreProgress(StorePhase.Downloading, 0.5));
        Assert.Equal(0.5, a.Progress.Share);
        _queue.Cancel(a);
        // The store ends it by itself, as WinGet does.
        install = await _store.Next();
        Assert.Equal(StoreJobState.Cancelled, a.State);
        Assert.Equal("b", install.Id);
        install.End();
        Assert.Equal([a, b], await Finished());
        Assert.Equal(StoreJobState.Done, b.State);
    }

    [Theory]
    [InlineData(StorePhase.Installing)]
    [InlineData(StorePhase.Finishing)]
    public async Task A_setup_that_writes_files_is_left_to_finish(StorePhase phase)
    {
        var a = Add("a");
        var install = await _store.Next();
        install.Progress.Report(new StoreProgress(phase));
        _queue.Cancel(a);
        Assert.False(install.Ct.IsCancellationRequested);
        Assert.Equal(StoreJobState.Running, a.State);
        install.End();
        await Finished();
        Assert.Equal(StoreJobState.Done, a.State);
        // Too late now.
        _queue.Cancel(a);
        Assert.Equal(StoreJobState.Done, a.State);
    }

    [Fact]
    public async Task A_failure_or_an_exception_does_not_stop_the_rest()
    {
        StoreJob a = Add("a"), b = Add("b"), c = Add("c");
        (await _store.Next()).End(new StoreResult("No internet connection."));
        (await _store.Next()).Throw(new InvalidOperationException("broken"));
        (await _store.Next()).End();
        Assert.Equal([a, b, c], await Finished());
        Assert.Equal([StoreJobState.Failed, StoreJobState.Failed, StoreJobState.Done], new[] { a, b, c }.Select(j => j.State));
        Assert.Equal("No internet connection.", a.Result!.Error);
        // Words for people, not those of the exception.
        Assert.Equal("That didn't work.", b.Result!.Error);
        AssertNothingMore();
    }

    [Fact]
    public async Task What_is_added_meanwhile_belongs_to_the_same_round()
    {
        var a = Add("a");
        var install = await _store.Next();
        var b = Add("b");
        Assert.Equal(StoreJobState.Waiting, b.State);
        install.End();
        (await _store.Next()).End();
        Assert.Equal([a, b], await Finished());
        AssertNothingMore();

        // A new round starts from nothing.
        var c = Add("c");
        (await _store.Next()).End();
        Assert.Equal([c], await Finished());
        AssertNothingMore();
    }

    [Fact]
    public async Task After_a_failure_the_app_can_be_added_again()
    {
        var failed = Add("a");
        Assert.Same(failed, _queue.Find("A"));
        (await _store.Next()).End(new StoreResult("Failed."));
        await Finished();
        var again = Add("a");
        Assert.NotSame(failed, again);
        Assert.Same(again, _queue.Find("a"));
        (await _store.Next()).End();
        Assert.Equal([again], await Finished());
        Assert.Equal((StoreJobState.Failed, StoreJobState.Done), (failed.State, again.State));
        Assert.Null(_queue.Find("b"));
    }

    [Fact]
    public async Task Every_step_is_announced_and_nothing_after_the_end()
    {
        var steps = new ConcurrentQueue<(StoreJobState, StorePhase)>();
        _queue.Changed += job => steps.Enqueue((job.State, job.Progress.Phase));
        Add("first");
        var first = await _store.Next();
        Add("a");
        steps.Clear();
        first.End();
        var install = await _store.Next();
        install.Progress.Report(new StoreProgress(StorePhase.Downloading, 0.1));
        install.Progress.Report(new StoreProgress(StorePhase.Downloading, 0.1));
        install.Progress.Report(new StoreProgress(StorePhase.Installing));
        install.End();
        await Finished();
        install.Progress.Report(new StoreProgress(StorePhase.Downloading, 0.2));
        Assert.Equal(
        [
            (StoreJobState.Done, StorePhase.Waiting), (StoreJobState.Running, StorePhase.Waiting), (StoreJobState.Running, StorePhase.Downloading),
            (StoreJobState.Running, StorePhase.Installing), (StoreJobState.Done, StorePhase.Installing),
        ], steps);
    }

    private StoreJob Add(string id) => _queue.Add(id, id.ToUpperInvariant(), []);
    private Task<IReadOnlyList<StoreJob>> Finished() => _finished.Reader.ReadAsync().AsTask().WaitAsync(FakeStore.Patience);

    private void AssertNothingMore()
    {
        Assert.False(_finished.Reader.TryRead(out _));
        Assert.False(_store.HasNext);
    }

    [Fact]
    public async Task A_finished_job_is_believed_for_a_few_minutes_only()
    {
        var job = Add("a");
        Assert.False(job.HasJustInstalled(Environment.TickCount64));
        (await _store.Next()).End();
        await Finished();
        Assert.True(job.HasJustInstalled(Environment.TickCount64));
        Assert.False(job.HasJustInstalled(Environment.TickCount64 + 11 * 60_000));
    }

    /// <summary>Every install waits until the test ends it.</summary>
    private sealed class FakeStore : IAppStore
    {
        public static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
        private readonly Channel<Install> _installs = Channel.CreateUnbounded<Install>();
        private int _now;

        public int MostAtOnce { get; private set; }
        public bool HasNext => _installs.Reader.TryPeek(out _);
        public Task<Install> Next() => _installs.Reader.ReadAsync().AsTask().WaitAsync(Patience);

        public async Task<StoreResult> InstallAsync(string id, IReadOnlyList<StoreTerms> accepted, IProgress<StoreProgress> progress, CancellationToken ct = default)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _now));
            try
            {
                var install = new Install(id, accepted, progress, ct);
                await using var _ = ct.Register(() => install.End(new StoreResult { Cancelled = true }));
                _installs.Writer.TryWrite(install);
                return await install.Result;
            }
            finally { Interlocked.Decrement(ref _now); }
        }

        public Task<StoreState> OpenAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoreApp>> FindAsync(IReadOnlyList<string> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoreApp>> SearchAsync(string text, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoreApp>> InstalledAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StoreDetails?> GetDetailsAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TrySetUpAsync() => throw new NotSupportedException();
    }

    private sealed record Install(string Id, IReadOnlyList<StoreTerms> Accepted, IProgress<StoreProgress> Progress, CancellationToken Ct)
    {
        private readonly TaskCompletionSource<StoreResult> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<StoreResult> Result => _end.Task;
        public void End(StoreResult? result = null) => _end.TrySetResult(result ?? new StoreResult());
        public void Throw(Exception error) => _end.TrySetException(error);
    }
}
