using System.ComponentModel;
using System.Diagnostics;
using Nexus.Core;
using Nexus.Core.Updates;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Integration;

/// <summary>Runs the setup of a newer NaRa over this one. The setup asks NaRa to quit and starts the new version at the end.</summary>
public static class SetupRunner
{
    /// <summary>Only a copy that the setup put there can be updated by it. One that was copied or built stays as it is.</summary>
    public static bool IsInstalled(string folder) => File.Exists(Path.Combine(folder, "unins000.exe"));

    private static string NotStarted => L.T("Windows didn't let the update start. A virus scanner or a rule on this PC may block it.");

    /// <summary>
    /// Returns the exit code, or never when all goes well: NaRa has quit by then. Throws <see cref="UpdateException"/> when Windows
    /// refuses to start it.
    /// </summary>
    /// <param name="setup">The checked file. Keeping it open is what guarantees that this very file is started, by the path that it really has.</param>
    public static async Task<int> RunAsync(FileStream setup, string folder)
    {
        if (Disk.RealPath(setup.SafeFileHandle) is not { } file) throw new UpdateException(NotStarted);
        var start = StartInfo(file, folder);
        try
        {
            // Off the UI thread: a virus scanner may hold the start up for seconds.
            using var process = await Task.Run(() => Process.Start(start)).ConfigureAwait(false);
            Log.Info($"Started {Path.GetFileName(setup.Name)}");
            await process!.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Win32Exception ex)
        {
            Log.Warn($"The setup didn't start (error {ex.NativeErrorCode})");
            throw new UpdateException(NotStarted, ex);
        }
    }

    internal static ProcessStartInfo StartInfo(string setup, string folder)
    {
        var start = new ProcessStartInfo(setup) { UseShellExecute = false };
        // Without the last backslash: in front of a closing quote it would mean something else.
        foreach (var argument in (string[])["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1", $"/DIR={Path.TrimEndingDirectorySeparator(folder)}"])
            start.ArgumentList.Add(argument);
        // The new NaRa inherits these. NEXUS_DATA stays: it says which running copy the setup has to ask to quit.
        foreach (var (name, value) in ChildEnvironment.Overrides().Where(v => !ChildEnvironment.IsOwn(v.Key)))
        {
            if (value is null) start.Environment.Remove(name);
            else start.Environment[name] = value;
        }
        return start;
    }
}
