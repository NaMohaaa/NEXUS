using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Diary;
using Nexus.Core.Discovery;
using Nexus.Windows.Discovery;

namespace Nexus.Windows.Integration;

/// <summary>What Windows starts at sign-in: the Run keys and Startup folders of the user and the machine. Only reads.</summary>
public static class StartupPrograms
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    /// <summary>Null when a part could not be read: what is missing then has not stopped starting.</summary>
    public static IReadOnlyList<StartupProgram>? Read()
    {
        try
        {
            var found = new List<StartupProgram>();
            ReadKey(found, RegistryHive.CurrentUser, Run, "Run");
            ReadKey(found, RegistryHive.LocalMachine, Run, "Run");
            ReadKey(found, RegistryHive.LocalMachine, Run32, "Run32");
            ReadFolder(found, RegistryHive.CurrentUser, KnownFolders.Startup);
            ReadFolder(found, RegistryHive.LocalMachine, KnownFolders.CommonStartup);
            return found;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Warn("Could not read what starts with Windows", ex);
            return null;
        }
    }

    /// <summary>What a program calls itself. Null for one on a server, which is not asked.</summary>
    public static string? Describe(string path) =>
        !PathProbe.IsRemote(path) && ExeInspector.Inspect(path) is { } facts ? facts.FileDescription ?? facts.ProductName : null;

    private static void ReadKey(List<StartupProgram> found, RegistryHive hive, string path, string approval)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var run = root.OpenSubKey(path);
        using var approved = root.OpenSubKey(Approved + approval);
        foreach (var name in run?.GetValueNames() ?? [])
            if (name.Length > 0 && run!.GetValue(name) is string { Length: > 0 } command)
                found.Add(FromCommand($@"{hive}\{approval}\{name}", name.Trim(), command, IsAllowed(approved, name)));
    }

    private static void ReadFolder(List<StartupProgram> found, RegistryHive hive, string? folder)
    {
        if (!Directory.Exists(folder)) return;
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = root.OpenSubKey(Approved + "StartupFolder");
        foreach (var file in Directory.EnumerateFiles(folder))
            if (Path.GetFileName(file) is var name && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                found.Add(new StartupProgram($@"{hive}\StartupFolder\{name}", AppNames.StripDecorations(name), null, null, IsAllowed(approved, name)));
    }

    internal static StartupProgram FromCommand(string key, string name, string command, bool allowed)
    {
        if (RegistrySource.ProgramOf(command) is not { } program) return new StartupProgram(key, name, null, null, allowed);
        var text = command.Trim();
        var end = text[0] == '"' ? text.IndexOf('"', 1) + 1 : text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4;
        return new StartupProgram(key, name, program, text[end..].Trim() is { Length: > 0 } arguments ? arguments : null, allowed);
    }

    /// <summary>First byte: 2 or 6 allowed, 3 or 7 switched off in Task Manager. No value: allowed.</summary>
    private static bool IsAllowed(RegistryKey? approved, string name) => approved?.GetValue(name) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
}
