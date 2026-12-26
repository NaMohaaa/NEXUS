using System.Runtime.InteropServices;
using Nexus.Core;

namespace Nexus.Windows.Integration;

/// <summary>How much of the processor and of the busiest graphics chip is in use, from 0 to 1. Graphics is null where Windows does not say.</summary>
public sealed record PcUsage(double Cpu, double? Graphics)
{
    public double Highest => Math.Max(Cpu, Graphics ?? 0);
}

/// <summary>Measures how hard the PC works, only while somebody follows it. A look every two seconds takes less than a millisecond.</summary>
public static partial class PcLoad
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    private static readonly Lock Gate = new();
    private static int _followers;
    private static Meter? _meter;
    private static volatile PcUsage? _current;

    /// <summary>Null until the first two looks can be compared, and while nobody follows.</summary>
    public static PcUsage? Current => _current;

    /// <summary>Dispose the result to stop following. May be called on any thread.</summary>
    public static IDisposable Follow()
    {
        lock (Gate)
        {
            if (++_followers == 1) _meter = new Meter();
            return new Follower();
        }
    }

    /// <summary>The part of the time in which the processor was busy. For Windows, being idle is a part of the time in the kernel.</summary>
    internal static double Busy(long idle, long kernel, long user) => kernel + user <= 0 ? 0 : Math.Clamp(1 - (double)idle / (kernel + user), 0, 1);

    private sealed class Follower : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (Gate)
            {
                if (--_followers > 0) return;
                _meter?.Dispose();
                (_meter, _current) = (null, null);
            }
        }
    }

    private sealed class Meter : IDisposable
    {
        private readonly Lock _busy = new();
        private readonly Timer _timer;
        private GraphicsCounter? _graphics;
        private (long Idle, long Kernel, long User) _last;
        private bool _started, _disposed;

        public Meter()
        {
            _timer = new Timer(_ => Look());
            _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }

        public void Dispose()
        {
            _timer.Dispose();
            // Opening the counter for graphics can take half a second, and nobody should wait for that.
            Task.Run(() => { lock (_busy) { _disposed = true; _graphics?.Dispose(); } });
        }

        private void Look()
        {
            lock (_busy)
            {
                if (_disposed) return;
                try
                {
                    if (!_started) _graphics = GraphicsCounter.Open();
                    var graphics = _graphics?.Read();
                    if (GetSystemTimes(out var idle, out var kernel, out var user))
                    {
                        if (_started) Publish(new PcUsage(Busy(idle - _last.Idle, kernel - _last.Kernel, user - _last.User), graphics));
                        _last = (idle, kernel, user);
                    }
                    _started = true;
                }
                catch (Exception ex) { Log.Error("Measuring the load failed", ex); }
                try { _timer.Change(Every, Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
            }
        }

        private void Publish(PcUsage usage)
        {
            lock (Gate) { if (_meter == this) _current = usage; }
        }
    }

    /// <summary>
    /// What Task Manager calls "3D". Windows has one number per program and chip, so those of a chip are added up. The numbers belong to the
    /// performance counters, which are broken on some PCs: then there simply is no value.
    /// </summary>
    private sealed unsafe partial class GraphicsCounter : IDisposable
    {
        private const string Path = @"\GPU Engine(*engtype_3D)\Utilization Percentage";
        private const uint PDH_FMT_DOUBLE = 0x200;
        private const int PDH_MORE_DATA = unchecked((int)0x800007D2), LargestAnswer = 4 << 20;

        private readonly Dictionary<int, double> _chips = [];
        private readonly nint _query, _counter;
        private byte[] _answer = [];

        private GraphicsCounter(nint query, nint counter) => (_query, _counter) = (query, counter);

        public static GraphicsCounter? Open()
        {
            if (PdhOpenQueryW(null, 0, out var query) != 0) return null;
            var error = PdhAddEnglishCounterW(query, Path, 0, out var counter);
            if (error == 0) return new GraphicsCounter(query, counter);
            Log.Info($"The load of the graphics chip is not known (0x{error:X})");
            _ = PdhCloseQuery(query);
            return null;
        }

        public double? Read()
        {
            if (PdhCollectQueryData(_query) != 0) return null;
            uint count;
            while (true)
            {
                var size = (uint)_answer.Length;
                int result;
                fixed (byte* answer = _answer) result = PdhGetFormattedCounterArrayW(_counter, PDH_FMT_DOUBLE, ref size, out count, answer);
                if (result == 0) break;
                // Also the first time, when there is nothing to compare with yet.
                if (result != PDH_MORE_DATA || size <= _answer.Length || size > LargestAnswer) return null;
                _answer = new byte[size + size / 4];
            }

            _chips.Clear();
            fixed (byte* answer = _answer)
            {
                var items = (Item*)answer;
                for (var i = 0; i < count; i++)
                {
                    if (items[i].Status > 1 || !double.IsFinite(items[i].Value)) continue;
                    // "pid_1234_luid_0x00000000_0x0000ABCD_phys_0_eng_0_engtype_3D"
                    var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].Name);
                    var chip = string.GetHashCode(name[Math.Max(0, name.IndexOf("luid"))..]);
                    _chips[chip] = _chips.GetValueOrDefault(chip) + items[i].Value;
                }
            }
            return _chips.Count == 0 ? null : Math.Clamp(_chips.Values.Max() / 100, 0, 1);
        }

        public void Dispose() => _ = PdhCloseQuery(_query);

        /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W on 64-bit Windows.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct Item
        {
            [FieldOffset(0)] public char* Name;
            [FieldOffset(8)] public uint Status;
            [FieldOffset(16)] public double Value;
        }

        [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int PdhOpenQueryW(string? source, nint state, out nint query);

        // The names of counters are translated in every Windows; this takes the English ones.
        [LibraryImport("pdh.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int PdhAddEnglishCounterW(nint query, string path, nint state, out nint counter);

        [LibraryImport("pdh.dll")]
        private static partial int PdhCollectQueryData(nint query);

        [LibraryImport("pdh.dll")]
        private static partial int PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, void* items);

        [LibraryImport("pdh.dll")]
        private static partial int PdhCloseQuery(nint query);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(out long idle, out long kernel, out long user);
}
