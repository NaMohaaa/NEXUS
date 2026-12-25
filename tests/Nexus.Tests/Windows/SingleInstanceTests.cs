using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using Nexus.Windows.Integration;

namespace Nexus.Tests.WindowsModule;

public class SingleInstanceTests
{
    private readonly string _name = $"NEXUS-Tests-{Guid.NewGuid():N}";

    [Fact]
    public async Task Only_one_runs_and_it_gets_the_arguments_of_the_others()
    {
        using var first = SingleInstance.TryAcquire(_name);
        Assert.NotNull(first);
        Assert.Null(SingleInstance.TryAcquire(_name));

        // Sent before anyone listens: must not be lost.
        Assert.True(SingleInstance.Signal(_name, ["--early", "ملف 📁.lnk", ""], 5000));
        var received = new List<string[]>();
        first.ArgumentsReceived += a => { lock (received) received.Add(a); };
        for (var i = 0; i < 5; i++) Assert.True(SingleInstance.Signal(_name, [$"{i}"], 5000));
        Assert.True(await Wait.For(() => { lock (received) return received.Count == 6; }));
        Assert.Equal(["--early", "ملف 📁.lnk", ""], received[0]);
        Assert.Equal(["0", "1", "2", "3", "4"], received.Skip(1).Select(r => r[0]));
    }

    [Fact]
    public void Signalling_nobody_gives_up_in_time_and_the_place_is_free_again()
    {
        var clock = Stopwatch.StartNew();
        Assert.False(SingleInstance.Signal(_name, ["x"], 300));
        Assert.InRange(clock.ElapsedMilliseconds, 200, 3000);

        SingleInstance.TryAcquire(_name)!.Dispose();
        using var next = SingleInstance.TryAcquire(_name);
        Assert.NotNull(next);
        Assert.True(SingleInstance.Signal(_name, [], 5000));
    }

    [Fact]
    public void Garbage_and_silent_clients_do_not_stop_it()
    {
        using var instance = SingleInstance.TryAcquire(_name)!;
        using var process = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        var pipe = $"{_name}.{identity.User!.Value}.{process.SessionId}";
        using (var garbage = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
        {
            garbage.Connect(5000);
            try { garbage.Write("GET / HTTP/1.1"u8); } catch (IOException) { /* it hangs up after the first wrong bytes */ }
        }
        using (var gone = new NamedPipeClientStream(".", pipe, PipeDirection.InOut)) gone.Connect(5000);
        Assert.True(SingleInstance.Signal(_name, ["still here"], 8000));
    }

    [Fact]
    public async Task Simultaneous_starts_all_get_through()
    {
        // Really eight processes. As eight blocking calls in one they would starve its thread pool on a PC with few cores.
        ThreadPool.GetMinThreads(out var workers, out var ports);
        ThreadPool.SetMinThreads(Math.Max(workers, 40), ports);
        using var instance = SingleInstance.TryAcquire(_name)!;
        var count = 0;
        instance.ArgumentsReceived += _ => Interlocked.Increment(ref count);
        var results = Enumerable.Range(0, 8).Select(i => Task.Run(() => SingleInstance.Signal(_name, [$"{i}"], 10_000))).ToArray();
        Assert.All(await Task.WhenAll(results), Assert.True);
        Assert.Equal(8, count);
    }
}
