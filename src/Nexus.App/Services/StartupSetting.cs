using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Integration;

namespace Nexus.App.Services;

/// <summary>"Start with Windows": the registry is the truth, the setting only mirrors it.</summary>
public static class StartupSetting
{
    public static bool Apply(AppHost host, bool on)
    {
        var exe = Environment.ProcessPath;
        if (exe is null || !StartupManager.SetEnabled(on, exe, "--autostart"))
        {
            Log.Warn("Could not change the startup entry");
            host.Post(new Notice(NoticeKind.Error, L.T("Windows didn't allow the startup change.")));
            return false;
        }
        host.Settings.Update(s => s with { StartWithWindows = on });
        return true;
    }
}
