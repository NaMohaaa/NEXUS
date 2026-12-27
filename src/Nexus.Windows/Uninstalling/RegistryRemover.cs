using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Integration;

namespace Nexus.Windows.Uninstalling;

/// <summary>Saves registry entries as .reg files and removes them after that, never the other way round.</summary>
/// <param name="importElevated">Imports a .reg file with administrator rights. False when the user refused. Tests replace it.</param>
internal sealed class RegistryRemover(RegistryPlaces places, Func<string, bool>? importElevated = null)
{
    private static string RegExe => Path.Combine(Environment.SystemDirectory, "reg.exe");

    /// <summary>Tests replace it, because they have no keys of the PC to try it on.</summary>
    public Func<string, bool> NeedsAdmin { get; init; } = RegistryPath.IsMachine;

    private readonly Func<string, bool> _importElevated = importElevated ?? ImportElevated;

    /// <returns>For each item null when it is gone, else the reason why not.</returns>
    public Dictionary<Leftover, string?> Remove(IReadOnlyList<Leftover> items, string backupFolder)
    {
        var result = new Dictionary<Leftover, string?>();
        var saved = new List<Leftover>();
        foreach (var item in items)
        {
            if (!RegistryGuard.Allows(item, places)) result[item] = PathGuard.Unclear;
            else if (!Exists(item)) result[item] = null;
            else if (!Save(item, backupFolder, saved.Count + 1)) result[item] = "it could not be saved first";
            else saved.Add(item);
        }

        foreach (var item in saved.Where(i => !NeedsAdmin(i.Path))) result[item] = RemoveOwn(item);

        // Together, so that Windows asks once.
        var machine = saved.Where(i => NeedsAdmin(i.Path)).ToList();
        if (machine.Count == 0) return result;
        var allowed = RemoveMachine(machine, backupFolder);
        foreach (var item in machine) result[item] = !Exists(item) ? null : allowed ? "Windows did not allow it" : "administrator rights were not given";
        return result;
    }

    public static bool Exists(Leftover item)
    {
        try
        {
            using var key = RegistryPath.Open(item.Path);
            return key is not null && (item.ValueName is null || key.GetValue(item.ValueName) is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    private static bool Save(Leftover item, string folder, int number)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var name = item.ValueName ?? item.Path[(item.Path.LastIndexOf('\\') + 1)..];
            var file = Path.Combine(folder, $"{number:00} {FileName(name)}.reg");
            if (item.ValueName is not null)
            {
                using var key = RegistryPath.Open(item.Path);
                if (key?.GetValue(item.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string text) return false;
                File.WriteAllText(file, RegFile.Value(item.Path, item.ValueName, text, key.GetValueKind(item.ValueName) == RegistryValueKind.ExpandString), Encoding.Unicode);
            }
            else
            {
                var info = new ProcessStartInfo(RegExe) { CreateNoWindow = true, UseShellExecute = false };
                foreach (var argument in new[] { "export", item.Path, file, "/y", "/reg:64" }) info.ArgumentList.Add(argument);
                using var process = Process.Start(info)!;
                if (!process.WaitForExit(30_000)) { process.Kill(); return false; }
                if (process.ExitCode != 0) return false;
            }
            // An export that failed half way must not count as a backup.
            var written = File.Exists(file) ? File.ReadAllText(file) : "";
            return written.Contains($"[{item.Path}]", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException)
        {
            Log.Warn($"Could not save {item.Path}", ex);
            return false;
        }
    }

    private static string? RemoveOwn(Leftover item)
    {
        try
        {
            var cut = item.Path.LastIndexOf('\\');
            using var key = RegistryPath.Open(item.ValueName is null ? item.Path[..cut] : item.Path, writable: true);
            if (item.ValueName is null) key?.DeleteSubKeyTree(item.Path[(cut + 1)..], throwOnMissingSubKey: false);
            else key?.DeleteValue(item.ValueName, throwOnMissingValue: false);
            return Exists(item) ? "Windows did not allow it" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Log.Warn($"Could not remove {item.Path}", ex);
            return "Windows did not allow it";
        }
    }

    private bool RemoveMachine(List<Leftover> items, string folder)
    {
        var file = Path.Combine(folder, "removal.tmp.reg");
        try
        {
            File.WriteAllText(file, RegFile.Removal(items), Encoding.Unicode);
            try
            {
                // Held open until it is done: what runs with administrator rights must be what was written here. And it is called by the name that it
                // really has, because a folder above it could be a link that leads somewhere else a moment later.
                using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                using (var reader = new StreamReader(hold, Encoding.Unicode, true, -1, leaveOpen: true))
                    if (reader.ReadToEnd() != RegFile.Removal(items)) return false;
                return _importElevated(Disk.RealPath(hold.SafeFileHandle) ?? throw new IOException("Windows does not say where it is"));
            }
            finally { File.Delete(file); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Could not prepare the removal of registry entries", ex);
            return true;
        }
    }

    private static bool ImportElevated(string file)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(RegExe, $"import \"{file}\" /reg:64") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (process?.WaitForExit(60_000) == true && process.ExitCode != 0) Log.Warn($"reg.exe import ended with {process.ExitCode}");
            return true;
        }
        catch (Win32Exception ex)
        {
            const int cancelled = 1223;
            if (ex.NativeErrorCode != cancelled) Log.Warn("Could not start reg.exe", ex);
            return ex.NativeErrorCode != cancelled;
        }
    }

    internal static string FileName(string text)
    {
        var name = string.Concat(text.Select(c => c < ' ' || "\\/:*?\"<>|".Contains(c) ? '_' : c)).Trim(' ', '.');
        return name.Length == 0 ? "app" : name.Length > 60 ? name[..60].Trim(' ', '.') : name;
    }
}
