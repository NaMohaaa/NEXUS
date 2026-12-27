using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Uninstalling;

namespace Nexus.Windows.Uninstalling;

/// <summary>Names services and scheduled tasks that still start something from a removed folder. They are only named, never touched.</summary>
internal static class Mentions
{
    public static List<string> Of(string folder)
    {
        var found = new List<string>();
        try
        {
            using var services = RegistryPath.Open(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services");
            foreach (var name in services?.GetSubKeyNames() ?? [])
            {
                using var service = Discovery.UninstallKeys.Entry(services!, name);
                if (service?.GetValue("ImagePath") is not string command) continue;
                command = Environment.ExpandEnvironmentVariables(command);
                if (command.StartsWith(@"\??\", StringComparison.Ordinal)) command = command[4..];
                if (UninstallCommand.ProgramOf(command) is { } program && PathRules.IsUnder(program, folder)) found.Add(L.T("the service {0}", name));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Warn("Could not look through the services", ex); }

        try
        {
            if (Type.GetTypeFromProgID("Schedule.Service") is { } type && Activator.CreateInstance(type) is { } instance)
            {
                dynamic scheduler = instance;
                scheduler.Connect();
                Tasks(scheduler.GetFolder("\\"), folder, found);
            }
        }
        catch (Exception ex) { Log.Warn("Could not look through the scheduled tasks", ex); } // a COM object from outside: whatever it throws, it is only a hint that is missing
        return found;
    }

    private static void Tasks(dynamic parent, string folder, List<string> found)
    {
        foreach (var task in parent.GetTasks(1))
            if (((string)task.Xml).Contains(folder + "\\", StringComparison.OrdinalIgnoreCase)) found.Add(L.T("the scheduled task {0}", (string)task.Name));
        foreach (var child in parent.GetFolders(0)) Tasks(child, folder, found);
    }
}
