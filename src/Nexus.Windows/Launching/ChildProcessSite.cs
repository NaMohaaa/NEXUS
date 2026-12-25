using System.Collections;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Nexus.Core;

namespace Nexus.Windows.Launching;

/// <summary>
/// Handed to ShellExecuteEx so the shell asks us how to create the process, because ShellExecuteEx itself has no
/// parameter for the environment or for creation flags.
/// </summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class ChildProcessSite(IReadOnlyList<KeyValuePair<string, string?>> environment, uint createFlags)
    : IServiceProvider, ICreatingProcess, IDisposable
{
    private const int S_OK = 0;
    private const int E_NOINTERFACE = unchecked((int)0x80004002);
    private static readonly Guid CreatingProcessService = typeof(ICreatingProcess).GUID;

    private IDisposable? _withheld;

    public int QueryService(in Guid service, in Guid interfaceId, out nint result)
    {
        result = 0;
        if (service != CreatingProcessService) return E_NOINTERFACE;
        var unknown = Marshal.GetIUnknownForObject(this);
        try { return Marshal.QueryInterface(unknown, interfaceId, out result); }
        finally { Marshal.Release(unknown); }
    }

    /// <summary>Called right before CreateProcess. Not called for elevated launches and Store apps, which other processes create.</summary>
    public int OnCreating(ICreateProcessInputs inputs)
    {
        _withheld ??= WithheldVariables.Take([.. environment.Where(v => v.Value is null && !ChildEnvironment.IsOwn(v.Key)).Select(v => v.Key)]);
        foreach (var (name, value) in environment)
        {
            if (value is null && !ChildEnvironment.IsOwn(name)) continue;
            // The interface can replace but not remove (null crashes it). NEXUS reads an empty variable of its own as unset.
            var hr = inputs.SetEnvironmentVariable(name, value ?? "");
            if (hr < 0) Log.Warn($"Could not reset {name} for a child process (0x{hr:X8})");
        }
        if (createFlags != 0) inputs.AddCreateFlags(createFlags);
        // A failure here would cancel the launch; a stray variable is not worth that.
        return S_OK;
    }

    public void Dispose() => _withheld?.Dispose();
}

/// <summary>What must be different for a program started by NEXUS compared to NEXUS itself.</summary>
internal static class ChildEnvironment
{
    private const string Own = "NEXUS_";

    // The .NET host's switches, and the folder the self-contained Windows App SDK sets in-process: another app built on
    // that SDK would load its runtime from the NEXUS folder.
    private static readonly string[] Prefixes = [Own, "DOTNET_", "COMPLUS_", "MICROSOFT_WINDOWSAPPRUNTIME_"];

    public static bool IsOwn(string name) => name.StartsWith(Own, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Variables to override: null removes one. A value the user configured in Windows (e.g. DOTNET_ROOT) is what any
    /// other program would see, so it is put back instead of removed.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Overrides() =>
        Overrides(Environment.GetEnvironmentVariables(), Configured);

    internal static IReadOnlyList<KeyValuePair<string, string?>> Overrides(IDictionary current, Func<string, string?> configured)
    {
        var list = new List<KeyValuePair<string, string?>>();
        foreach (DictionaryEntry variable in current)
        {
            var name = (string)variable.Key;
            if (!Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))) continue;
            var expected = configured(name);
            if (expected != (string?)variable.Value) list.Add(new(name, expected));
        }
        return list;
    }

    private static string? Configured(string name) =>
        Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)
        ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);

    /// <summary>
    /// Takes over what was changed in the user's environment since NEXUS started, as Explorer does. NEXUS runs for weeks, and
    /// a terminal opened from it would otherwise not find a tool installed in the meantime, because PATH is inherited.
    /// </summary>
    public static unsafe void Refresh()
    {
        using var user = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        if (!LaunchInterop.CreateEnvironmentBlock(out var block, user.Token, false))
        {
            Log.Warn($"Could not read the current environment (error {Marshal.GetLastPInvokeError()})");
            return;
        }
        try
        {
            // "NAME=value", one after the other, up to an empty one.
            for (var next = block; *next != 0;)
            {
                var entry = new string(next);
                next += entry.Length + 1;
                var split = entry.IndexOf('=', 1);
                if (split < 0) continue;
                var (name, value) = (entry[..split], entry[(split + 1)..]);
                if (Prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) || Environment.GetEnvironmentVariable(name) == value) continue;
                Environment.SetEnvironmentVariable(name, value);
            }
        }
        finally { LaunchInterop.DestroyEnvironmentBlock(block); }
    }

    /// <summary>CREATE_BREAKAWAY_FROM_JOB when NEXUS is in a job that allows it, so children outlive whatever started NEXUS.</summary>
    public static uint CreateFlags()
    {
        if (!LaunchInterop.IsProcessInJob(LaunchInterop.GetCurrentProcess(), 0, out var inJob) || !inJob) return 0;
        const int jobObjectBasicLimitInformation = 2;
        if (!LaunchInterop.QueryInformationJobObject(0, jobObjectBasicLimitInformation, out var info, Marshal.SizeOf<LaunchInterop.JOBOBJECT_BASIC_LIMIT_INFORMATION>(), 0)) return 0;
        return (info.LimitFlags & LaunchInterop.JOB_OBJECT_LIMIT_BREAKAWAY_OK) != 0 ? LaunchInterop.CREATE_BREAKAWAY_FROM_JOB : 0;
    }
}

/// <summary>
/// Takes variables out of NEXUS's own environment for the few milliseconds in which Windows copies it for a child.
/// Launches that overlap share one gap; the last one out puts everything back.
/// </summary>
internal static class WithheldVariables
{
    // CreateProcess has long copied the environment by then; what can take longer is a UAC prompt that follows it.
    private const int LongestGapMs = 1000;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, string> Saved = new(StringComparer.OrdinalIgnoreCase);
    private static int _holders;

    public static IDisposable? Take(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return null;
        lock (Gate)
        {
            _holders++;
            foreach (var name in names)
            {
                if (Environment.GetEnvironmentVariable(name) is not { } value) continue;
                Saved.TryAdd(name, value);
                Environment.SetEnvironmentVariable(name, null);
            }
        }
        return new Holder();
    }

    private static void GiveBack()
    {
        lock (Gate)
        {
            if (--_holders > 0) return;
            foreach (var (name, value) in Saved) Environment.SetEnvironmentVariable(name, value);
            Saved.Clear();
        }
    }

    private sealed class Holder : IDisposable
    {
        private readonly Timer _timer;
        private int _released;

        public Holder() => _timer = new Timer(static holder => ((Holder)holder!).Dispose(), this, LongestGapMs, Timeout.Infinite);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            _timer?.Dispose();
            GiveBack();
        }
    }
}
