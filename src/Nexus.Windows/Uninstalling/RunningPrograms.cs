using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Core.Discovery;

namespace Nexus.Windows.Uninstalling;

public sealed record RunningProgram(int Id, string Name, string Path);

/// <summary>Finds and closes programs that run from a folder. Only the file a process was started from counts, never its name.</summary>
internal static partial class RunningPrograms
{
    private const uint QueryLimited = 0x1000, Terminate = 0x0001;

    /// <param name="where">A folder, or a single program file.</param>
    public static List<RunningProgram> In(string where)
    {
        var found = new List<RunningProgram>();
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                var handle = OpenProcess(QueryLimited, false, process.Id);
                if (handle == 0) continue;
                try
                {
                    if (PathOf(handle) is { } path && IsMeant(process.Id, path, where)) found.Add(new RunningProgram(process.Id, Path.GetFileNameWithoutExtension(path), path));
                }
                finally { CloseHandle(handle); }
            }
        return found;
    }

    /// <summary>Asks the windows to close, waits, and ends what is left. Returns what still runs.</summary>
    public static async Task<List<RunningProgram>> CloseAsync(string where, TimeSpan patience)
    {
        foreach (var program in In(where))
            try
            {
                using var process = Process.GetProcessById(program.Id);
                process.CloseMainWindow();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { } // gone, or not ours to ask

        for (var end = Environment.TickCount64 + (long)patience.TotalMilliseconds; Environment.TickCount64 < end && In(where).Count > 0;) await Task.Delay(250).ConfigureAwait(false);

        foreach (var program in In(where))
        {
            var handle = OpenProcess(QueryLimited | Terminate, false, program.Id);
            if (handle == 0) continue;
            try
            {
                // Asked again through the handle that is used to end it: the number may belong to another program by now.
                if (PathOf(handle) is { } path && IsMeant(program.Id, path, where) && TerminateProcess(handle, 1)) Log.Info($"Ended {path}");
            }
            finally { CloseHandle(handle); }
        }
        await Task.Delay(300).ConfigureAwait(false);
        return In(where);
    }

    private static bool IsMeant(int id, string path, string where) =>
        id != Environment.ProcessId && !path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(path).Equals("NEXUS.exe", StringComparison.OrdinalIgnoreCase)
        && !PathRules.IsWindowsPath(path) && (PathRules.IsUnder(path, where) || PathRules.SamePath(path, where));

    private static string? PathOf(nint process)
    {
        var buffer = new char[1024];
        var length = buffer.Length;
        return QueryFullProcessImageNameW(process, 0, buffer, ref length) ? new string(buffer, 0, length) : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] path, ref int length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint code);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
