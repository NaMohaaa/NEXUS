using System.Runtime.InteropServices;

namespace Nexus.Windows.Launching;

/// <summary>ShellExecuteEx, the same door Explorer uses: UAC, SmartScreen, App Paths, file types and Store apps all work.</summary>
internal static class ShellExecutor
{
    /// <summary>Call on an STA thread. Returns 0 or a Win32 error code.</summary>
    /// <param name="file">What to open; ignored when <paramref name="pidl"/> is given.</param>
    /// <param name="pidl">ID list of a shell item, for things that have no path.</param>
    public static int Execute(string? file, nint pidl, string? arguments, string? directory, bool asAdmin, int windowState = LaunchInterop.SW_SHOWNORMAL)
    {
        // The new window may only come to the front if the process that currently owns the foreground allows it.
        LaunchInterop.AllowSetForegroundWindow(LaunchInterop.ASFW_ANY);

        ChildEnvironment.Refresh();
        using var site = new ChildProcessSite(ChildEnvironment.Overrides(), ChildEnvironment.CreateFlags());
        var sitePointer = Marshal.GetComInterfaceForObject(site, typeof(IServiceProvider));
        try
        {
            var info = new LaunchInterop.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<LaunchInterop.SHELLEXECUTEINFO>(),
                // NOASYNC: this thread ends right after the call, so nothing may be left running on it.
                fMask = LaunchInterop.SEE_MASK_NOASYNC | LaunchInterop.SEE_MASK_FLAG_NO_UI | LaunchInterop.SEE_MASK_UNICODE
                      | LaunchInterop.SEE_MASK_FLAG_LOG_USAGE | LaunchInterop.SEE_MASK_FLAG_HINST_IS_SITE
                      | (pidl != 0 ? LaunchInterop.SEE_MASK_INVOKEIDLIST : 0),
                hwnd = OwnForegroundWindow(),
                hInstApp = sitePointer,
                lpVerb = asAdmin ? "runas" : null,
                lpFile = pidl != 0 ? null : file,
                lpIDList = pidl,
                lpParameters = string.IsNullOrWhiteSpace(arguments) ? null : arguments,
                lpDirectory = directory,
                nShow = windowState,
            };
            if (LaunchInterop.ShellExecuteExW(ref info)) return 0;
            var error = Marshal.GetLastPInvokeError();
            return error != 0 ? error : LaunchErrors.FileNotFound;
        }
        finally { Marshal.Release(sitePointer); }
    }

    /// <summary>
    /// Owner for the UAC prompt. Without one Windows may open the prompt minimised in the taskbar, which looks like nothing happened.
    /// Only a window of ours qualifies: owning a prompt to someone else's window would freeze that program.
    /// </summary>
    private static nint OwnForegroundWindow()
    {
        var window = LaunchInterop.GetForegroundWindow();
        if (window == 0) return 0;
        _ = LaunchInterop.GetWindowThreadProcessId(window, out var process);
        return process == (uint)Environment.ProcessId ? window : 0;
    }
}
