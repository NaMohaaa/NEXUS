using Microsoft.Win32;
using Nexus.Core;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>The switch behind "View > Show desktop icons" in the desktop's right-click menu.</summary>
public static class DesktopIcons
{
    private const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string HideIcons = "HideIcons";
    /// <summary>The command id of that menu item, unchanged since Windows Vista.</summary>
    private const nint ToggleIcons = 0x7402;

    public static bool AreVisible() => FromWindow() ?? FromRegistry();

    /// <summary>Returns whether the desktop now is as requested. Does nothing when it already was.</summary>
    public static bool SetVisible(bool visible)
    {
        if (AreVisible() == visible) return true;
        _ = FindHost(out var view);
        if (view == 0)
        {
            Log.Warn("The desktop was not found, so its icons were left alone");
            return false;
        }

        // The command toggles, so it is sent exactly once and the result is checked instead of repeated.
        const uint abortIfHung = 0x0002, timeoutMs = 3000;
        if (SendMessageTimeoutW(view, WM_COMMAND, ToggleIcons, 0, abortIfHung, timeoutMs, out _) == 0)
        {
            Log.Warn("Explorer did not answer when asked to switch the desktop icons");
            return false;
        }
        var done = WaitUntil(() => FromWindow() == visible);
        if (!done) Log.Warn($"The desktop icons are not {(visible ? "shown" : "hidden")} although Explorer accepted the command");
        // Explorer saves the choice itself; without it the icons would be back after the next sign-in.
        else if (!WaitUntil(() => FromRegistry() == visible)) SaveToRegistry(visible);
        return done;
    }

    /// <summary>The top-level window that is the desktop (Progman, or a WorkerW behind the icons), and the icon view in it.</summary>
    internal static nint FindHost(out nint view)
    {
        var host = FindWindowW("Progman", null);
        view = host != 0 ? FindWindowExW(host, 0, "SHELLDLL_DefView", null) : 0;
        if (view != 0) return host;
        for (var worker = FindWindowExW(0, 0, "WorkerW", null); worker != 0; worker = FindWindowExW(0, worker, "WorkerW", null))
        {
            view = FindWindowExW(worker, 0, "SHELLDLL_DefView", null);
            if (view != 0) return worker;
        }
        return host;
    }

    /// <summary>Null when Explorer is not running or its desktop is built differently.</summary>
    private static bool? FromWindow()
    {
        _ = FindHost(out var view);
        var list = view != 0 ? FindWindowExW(view, 0, "SysListView32", null) : 0;
        // The window's own flag: IsWindowVisible would also be false when only the desktop as a whole is hidden.
        return list == 0 ? null : (GetWindowLongW(list, GWL_STYLE) & WS_VISIBLE) != 0;
    }

    private static bool FromRegistry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(AdvancedKey);
        return key?.GetValue(HideIcons) is not int hidden || hidden == 0;
    }

    private static void SaveToRegistry(bool visible)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AdvancedKey);
            key.SetValue(HideIcons, visible ? 0 : 1, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Warn("Could not save the desktop icon setting", ex);
        }
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 25; i++)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }
}
