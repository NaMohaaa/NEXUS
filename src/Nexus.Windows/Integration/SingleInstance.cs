using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Nexus.Core;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>
/// Makes sure one NEXUS runs per user and session, and passes the command line of later starts to it.
/// </summary>
/// <example>
/// <code>
/// var instance = SingleInstance.TryAcquire("NEXUS");
/// if (instance is null) { if (SingleInstance.Signal("NEXUS", args, 3000)) return; instance = SingleInstance.TryAcquire("NEXUS"); }
/// </code>
/// </example>
public sealed partial class SingleInstance : IDisposable
{
    private const int Magic = 0x5355584E; // "NXUS"
    private const int MostArguments = 64, LongestArgument = 8192;
    private const int ClientTimeoutMs = 3000;
    private const byte Received = 0x2A;

    private readonly Mutex _mutex;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly List<string[]> _waiting = [];
    private Action<string[]>? _handlers;

    private SingleInstance(Mutex mutex, string pipe)
    {
        (_mutex, _pipe) = (mutex, pipe);
        _ = ListenAsync(_stop.Token);
    }

    /// <summary>
    /// Command line of a later start. Raised on a background thread. What arrives before the first handler is added is
    /// kept and delivered to it.
    /// </summary>
    public event Action<string[]>? ArgumentsReceived
    {
        add
        {
            string[][] missed;
            lock (_gate)
            {
                _handlers += value;
                missed = [.. _waiting];
                _waiting.Clear();
            }
            foreach (var arguments in missed) value?.Invoke(arguments);
        }
        remove { lock (_gate) _handlers -= value; }
    }

    /// <summary>Null when another instance runs. Keep the result alive until the process ends.</summary>
    public static SingleInstance? TryAcquire(string name)
    {
        var id = Identity(name);
        try
        {
            // Existence is what counts, not ownership: Windows removes the object with the last process that has it open,
            // so a crash leaves nothing behind, and no thread has to stay alive to hold it.
            var mutex = new Mutex(false, @"Local\" + id, out var isNew);
            if (isNew) return new SingleInstance(mutex, id);
            mutex.Dispose();
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            // It exists, created by an instance running as administrator.
            return null;
        }
    }

    /// <summary>
    /// Hands the arguments to the running instance and lets it come to the front. False when nobody answered in time, for
    /// example because that instance is just closing: then try <see cref="TryAcquire"/> again.
    /// </summary>
    public static bool Signal(string name, string[] args, int timeoutMs)
    {
        try
        {
            using var limit = new CancellationTokenSource(timeoutMs);
            return Task.Run(() => SignalAsync(Identity(name), args, timeoutMs, limit.Token)).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            Log.Warn("The running instance did not answer", ex);
            return false;
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _mutex.Dispose();
    }

    private static async Task<bool> SignalAsync(string pipe, string[] args, int timeoutMs, CancellationToken ct)
    {
        await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
        // The user started this process, so it may take the foreground, and only it can pass that right on.
        if (GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out var server)) AllowSetForegroundWindow(server);
        await client.WriteAsync(Pack(args), ct).ConfigureAwait(false);
        var answer = new byte[1];
        return await client.ReadAsync(answer, ct).ConfigureAwait(false) == 1 && answer[0] == Received;
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = CreateServer();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                // A client that connects and says nothing must not block the next one for long.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(ClientTimeoutMs);
                if (await ReadAsync(server, limit.Token).ConfigureAwait(false) is not { } arguments) continue;
                await server.WriteAsync(new[] { Received }, limit.Token).ConfigureAwait(false);
                Deliver(arguments);
                // Disposing right away could discard the answer before the client has read it.
                await server.ReadAsync(new byte[1], limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* stopping, or a silent client */ }
            catch (Exception ex)
            {
                Log.Warn("Listening for other instances was interrupted", ex);
                try { await Task.Delay(500, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
        }
    }

    private void Deliver(string[] arguments)
    {
        Action<string[]>? handlers;
        lock (_gate)
        {
            handlers = _handlers;
            if (handlers is null) _waiting.Add(arguments);
        }
        try { handlers?.Invoke(arguments); }
        catch (Exception ex) { Log.Error("Handling the arguments of another instance failed", ex); }
    }

    /// <summary>Only this user may connect. An explicit list instead of PipeOptions.CurrentUserOnly, which also refuses the same user with administrator rights.</summary>
    private NamedPipeServerStream CreateServer()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(_pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private static string Identity(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        // Pipes are shared by all sessions, unlike "Local\" objects, so the session is part of the name.
        return $"{name}.{identity.User!.Value}.{process.SessionId}";
    }

    internal static byte[] Pack(string[] args)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, Encoding.UTF8);
        writer.Write(Magic);
        writer.Write(Math.Min(args.Length, MostArguments));
        foreach (var argument in args.Take(MostArguments))
        {
            var bytes = Encoding.UTF8.GetBytes(argument.Length > LongestArgument ? argument[..LongestArgument] : argument);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        return data.ToArray();
    }

    /// <summary>Null when the other side does not speak this protocol.</summary>
    private static async Task<string[]?> ReadAsync(Stream stream, CancellationToken ct)
    {
        async Task<int> Number()
        {
            var bytes = new byte[4];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            return BitConverter.ToInt32(bytes);
        }
        if (await Number().ConfigureAwait(false) != Magic) return null;
        var count = await Number().ConfigureAwait(false);
        if (count is < 0 or > MostArguments) return null;
        var result = new string[count];
        for (var i = 0; i < count; i++)
        {
            var length = await Number().ConfigureAwait(false);
            if (length is < 0 or > LongestArgument * 4) return null;
            var bytes = new byte[length];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            result[i] = Encoding.UTF8.GetString(bytes);
        }
        return result;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(nint pipe, out uint process);
}
