using Microsoft.Win32;
using Nexus.Core;

namespace Nexus.Windows.Integration;

public enum StartupState
{
    Off,
    On,
    /// <summary>NaRa is registered, but the user switched it off in Task Manager or Settings. Windows does not start it.</summary>
    BlockedInWindows,
}

/// <summary>"Start with Windows", for the current user, visible and switchable in Task Manager like any other startup app.</summary>
public static class StartupManager
{
    private const string DefaultRoot = @"Software\Microsoft\Windows\CurrentVersion";
    private const string ValueName = OwnName.Now; // the setup carries the entry of NEXUS over

    public static StartupState GetState() => GetState(DefaultRoot);

    /// <summary>Turning it on also lifts a block set in Task Manager, because the user has just asked for it here.</summary>
    public static bool SetEnabled(bool on, string exePath, string arguments) => SetEnabled(on, exePath, arguments, DefaultRoot);

    internal static StartupState GetState(string root)
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey(root));
            if (run?.GetValue(ValueName) is not string { Length: > 0 }) return StartupState.Off;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey(root));
            // First byte: 2 or 6 allowed, 3 or 7 switched off (followed by the time that happened). No value: allowed.
            return approved?.GetValue(ValueName) is byte[] { Length: > 0 } flags && (flags[0] & 1) != 0 ? StartupState.BlockedInWindows : StartupState.On;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Warn("Could not read the startup setting", ex);
            return StartupState.Off;
        }
    }

    internal static bool SetEnabled(bool on, string exePath, string arguments, string root)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey(root));
            if (on)
            {
                var command = $"\"{exePath}\"{(string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments.Trim())}";
                if (!command.Equals(run.GetValue(ValueName))) run.SetValue(ValueName, command, RegistryValueKind.String);
            }
            else run.DeleteValue(ValueName, throwOnMissingValue: false);

            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey(root), writable: true);
            approved?.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Error("Could not change the startup setting", ex);
            return false;
        }
    }

    private static string RunKey(string root) => root + @"\Run";
    private static string ApprovedKey(string root) => root + @"\Explorer\StartupApproved\Run";
}
