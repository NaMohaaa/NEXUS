using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Nexus.Core;
using Nexus.Core.Model;

namespace Nexus.Windows.Launching;

/// <summary>Starts apps, opens their folder, and puts shortcuts on the desktop. Every call runs off the caller's thread.</summary>
/// <param name="shortcutFolder">Where new shortcuts go; the user's real desktop when null.</param>
public sealed partial class AppLauncher(string? shortcutFolder = null) : IAppLauncher
{
    /// <summary>
    /// How the window of a started program opens. Tests start theirs hidden: a visible console is handed to Windows Terminal,
    /// which now and then closes it at once (exit code 0xC000013A) when it was just shutting down after an earlier one.
    /// </summary>
    internal int WindowState { get; init; } = LaunchInterop.SW_SHOWNORMAL;

    internal const string AppsFolder = @"shell:AppsFolder\";

    private static readonly string[] Elevatable = [".exe", ".com", ".bat", ".cmd", ".msc"];

    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]+:[^\s\u0000-\u001F]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UriShape();

    // ---- Launch -----------------------------------------------------------------------------

    public Task<LaunchResult> LaunchAsync(LaunchSpec spec, bool asAdmin = false) => Guarded("launch", spec.Target, () => spec.Kind switch
    {
        LaunchKind.AppsFolder => LaunchAppsFolderItem(spec, asAdmin),
        LaunchKind.Uri => LaunchUri(spec),
        _ => LaunchFile(spec, asAdmin),
    });

    private LaunchResult LaunchFile(LaunchSpec spec, bool asAdmin)
    {
        var target = CleanPath(spec.Target);
        if (target.Length == 0) return LaunchResult.Fail(L.T("This entry has no program to start."));

        // A bare name such as "notepad.exe" is looked up by Windows (PATH, App Paths), so only full paths can be checked here.
        if (IsGone(target)) return LaunchResult.Fail(LaunchErrors.Missing(target));
        // Left to Windows, a dead shortcut searches the disk for seconds and then reports "cancelled".
        if (HasExtension(target, ".lnk") && ShellLinkFile.FindDeadTarget(target) is { } dead) return LaunchResult.Fail(LaunchErrors.Missing(dead));

        var error = ShellExecutor.Execute(target, 0, spec.Arguments, WorkingDirectoryFor(target, spec.WorkingDirectory), asAdmin, WindowState);
        return error == 0 ? LaunchResult.Success : LaunchErrors.From(error, target, asAdmin);
    }

    private LaunchResult LaunchAppsFolderItem(LaunchSpec spec, bool asAdmin)
    {
        var id = AppId(spec.Target);
        if (!asAdmin && PackagedApps.IsPackagedAumid(id))
        {
            var hr = ActivatePackaged(id, spec.Arguments);
            if (hr >= 0) return LaunchResult.Success;
            // Some packages (App Installer stubs, apps being updated) refuse direct activation but open through the shell.
            Log.Warn($"Direct activation of {id} failed with 0x{hr:X8}, trying the shell");
        }
        if (!LaunchInterop.TryParse(AppsFolder + id, out var pidl))
            return LaunchResult.Fail(L.T("This app is no longer installed, or Windows has not finished registering it."));
        try
        {
            // Same as for shortcuts: Windows would search for a while and then report "cancelled".
            if (ShellLinkFile.TargetOf(pidl) is { } program && IsGone(program)) return LaunchResult.Fail(LaunchErrors.Missing(program));
            var error = ShellExecutor.Execute(null, pidl, spec.Arguments, ExistingDirectory(spec.WorkingDirectory), asAdmin, WindowState);
            return error == 0 ? LaunchResult.Success : LaunchErrors.From(error, DisplayName(pidl) ?? id, asAdmin);
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private static int ActivatePackaged(string aumid, string? arguments)
    {
        LaunchInterop.AllowSetForegroundWindow(LaunchInterop.ASFW_ANY);
        var manager = new ApplicationActivationManager();
        try { return ((IApplicationActivationManager)manager).ActivateApplication(aumid, string.IsNullOrWhiteSpace(arguments) ? null : arguments, 0, out _); }
        finally { ShellLinkFile.Release(manager); }
    }

    private LaunchResult LaunchUri(LaunchSpec spec)
    {
        var uri = spec.Target.Trim();
        // People type these into the edit dialog, where they look like any other address.
        if (uri.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase)) return LaunchAppsFolderItem(spec with { Target = uri }, asAdmin: false);
        if (!IsLaunchableUri(uri)) return LaunchResult.Fail(L.T("\"{0}\" is not an address Windows can open.", uri));
        var scheme = uri[..uri.IndexOf(':')];
        // Without this check Windows answers an unknown protocol with a "find an app in the Store" dialog.
        if (!scheme.Equals("shell", StringComparison.OrdinalIgnoreCase) && !HasHandler(scheme)) return LaunchResult.Fail(L.T("No installed app handles {0}: links. The program this entry belongs to may have been removed.", scheme));
        var error = ShellExecutor.Execute(uri, 0, spec.Arguments, null, asAdmin: false, WindowState);
        return error == 0 ? LaunchResult.Success : LaunchErrors.From(error, uri);
    }

    /// <summary>A scheme of at least two characters (one would be a drive letter) followed by something, without spaces or control characters in between.</summary>
    internal static bool IsLaunchableUri(string text) => UriShape().IsMatch(text) && !text.Any(char.IsControl);

    internal static bool HasHandler(string scheme)
    {
        const uint isProtocol = 0x1000;
        const uint command = 1, progId = 20;
        foreach (var what in (ReadOnlySpan<uint>)[progId, command])
        {
            uint length = 0;
            // S_FALSE with the needed length: a handler is registered.
            if (LaunchInterop.AssocQueryStringW(isProtocol, what, scheme, null, null, ref length) >= 0 && length > 1) return true;
        }
        return false;
    }

    /// <summary>Programs expect to start in their own folder; shortcuts carry their own setting, which a value here would override.</summary>
    internal static string? WorkingDirectoryFor(string target, string? requested)
    {
        if (ExistingDirectory(requested) is { } wanted) return wanted;
        if (HasExtension(target, ".lnk") || HasExtension(target, ".url") || HasExtension(target, ".appref-ms")) return null;
        return Path.IsPathFullyQualified(target) ? Path.GetDirectoryName(target) : null;
    }

    private static string? ExistingDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        var path = CleanPath(directory);
        // A stale "Start in" folder makes Windows refuse the launch, although the program itself is fine.
        return Directory.Exists(path) ? path : null;
    }

    // ---- Capabilities -----------------------------------------------------------------------

    public bool CanRunAsAdmin(AppEntry entry)
    {
        try
        {
            switch (entry.Launch.Kind)
            {
                case LaunchKind.Uri:
                    return false;
                case LaunchKind.AppsFolder when PackagedApps.IsPackagedAumid(entry.Launch.Target):
                    return PackagedApps.IsFullTrust(entry.Launch.Target, entry.InstallLocation);
                case LaunchKind.AppsFolder:
                    // Desktop programs in the Apps folder: "{folder guid}\7-Zip\7zFM.exe", or an opaque id plus a known target.
                    return IsElevatable(entry.TargetPath ?? entry.Launch.Target);
                default:
                    var target = CleanPath(entry.Launch.Target);
                    if (!HasExtension(target, ".lnk")) return IsElevatable(target);
                    return IsElevatable(entry.TargetPath ?? ShellLinkFile.TryRead(target)?.Path);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not tell whether {entry.Name} can run as administrator", ex);
            return false;
        }
    }

    private static bool IsElevatable(string? path) => path is not null && Elevatable.Any(e => HasExtension(path, e));

    // ---- Open location ----------------------------------------------------------------------

    public bool CanOpenLocation(AppEntry entry) => entry.IsPackaged || FindLocation(entry) is not null;

    public Task<LaunchResult> OpenLocationAsync(AppEntry entry) => Guarded("open the folder of", entry.Name, () =>
    {
        LaunchInterop.AllowSetForegroundWindow(LaunchInterop.ASFW_ANY);
        var location = FindLocation(entry);
        if (location is not null && LaunchInterop.TryParse(location, out var pidl))
        {
            try
            {
                // With no children listed, Explorer opens the parent of the item and selects the item.
                // A folder is opened itself instead: selecting "Firefox" inside "Program Files" is not what was asked for.
                var hr = Directory.Exists(location) ? OpenFolder(pidl) : LaunchInterop.SHOpenFolderAndSelectItems(pidl, 0, 0, 0);
                if (hr == 0) return LaunchResult.Success;
                Log.Warn($"Explorer did not open {location} (0x{hr:X8})");
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        if (!entry.IsPackaged)
            return LaunchResult.Fail(entry.TargetPath is { } gone ? LaunchErrors.Missing(gone) : L.T("NaRa does not know where {0} is stored.", entry.Name));
        if (!LaunchInterop.TryParse("shell:AppsFolder", out var apps)) return LaunchResult.Fail(L.T("Windows could not open the Apps folder."));
        try { return OpenFolder(apps) is var error and not 0 ? LaunchErrors.From(error, L.T("Applications")) : LaunchResult.Success; }
        finally { Marshal.FreeCoTaskMem(apps); }
    });

    private static int OpenFolder(nint pidl) => ShellExecutor.Execute(null, pidl, null, null, asAdmin: false);

    /// <summary>The program file, else the shortcut, else the install folder; for Store apps their package folder.</summary>
    internal static string? FindLocation(AppEntry entry)
    {
        if (entry.IsPackaged)
            return IsFolder(entry.InstallLocation) ?? IsFolder(PackagedApps.FindFolder(entry.PackageFamilyName!));

        if (IsFile(entry.TargetPath) is { } program) return program;
        if (entry.Launch.Kind == LaunchKind.ShellItem && (IsFile(entry.Launch.Target) ?? IsFolder(entry.Launch.Target)) is { } launched) return launched;
        foreach (var origin in entry.OriginPaths)
            if ((HasExtension(origin, ".lnk") || HasExtension(origin, ".url") || HasExtension(origin, ".appref-ms")) && IsFile(origin) is { } shortcut) return shortcut;
        return IsFolder(entry.InstallLocation);
    }

    private static string? IsFile(string? path) => Full(path) is { } full && File.Exists(full) ? full : null;
    private static string? IsFolder(string? path) => Full(path) is { } full && Directory.Exists(full) ? full : null;

    private static string? Full(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var clean = CleanPath(path);
        return Path.IsPathFullyQualified(clean) ? clean : null;
    }

    // ---- Desktop shortcuts ------------------------------------------------------------------

    public Task<LaunchResult> CreateDesktopShortcutAsync(AppEntry entry, string name, LaunchSpec spec) => Guarded("create a shortcut to", entry.Name, () =>
    {
        // Redirected desktops (OneDrive, a moved folder, a localised name) are what the known folder answers.
        var folder = shortcutFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify);
        Directory.CreateDirectory(folder);
        var created = new ShortcutWriter(folder).Create(entry, name, spec);
        Log.Info($"Created {created}");
        return LaunchResult.Success;
    });

    // ---- Helpers ----------------------------------------------------------------------------

    private static async Task<LaunchResult> Guarded(string what, string subject, Func<LaunchResult> work)
    {
        try
        {
            var result = await StaThread.Run("NaRa shell", work).ConfigureAwait(false);
            if (result is { Ok: false, Cancelled: false }) Log.Warn($"Could not {what} {subject}: {result.Error}");
            return result;
        }
        catch (FileNotFoundException ex)
        {
            Log.Warn($"Could not {what} {subject}", ex);
            return LaunchResult.Fail(LaunchErrors.Missing(ex.FileName ?? subject));
        }
        catch (Exception ex)
        {
            Log.Error($"Could not {what} {subject}", ex);
            return LaunchErrors.From(ex is UnauthorizedAccessException ? LaunchErrors.AccessDenied : ex.HResult, subject);
        }
    }

    /// <summary>The bare id of an item in the Apps folder, whether or not the folder is written in front of it.</summary>
    internal static string AppId(string target) => target.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase) ? target[AppsFolder.Length..] : target;

    private static string? DisplayName(nint pidl)
    {
        if (LaunchInterop.SHGetNameFromIDList(pidl, 0, out var name) < 0) return null;
        try { return Marshal.PtrToStringUni(name); }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    /// <summary>Certain that nothing is there. False when it exists, when access is denied, or when it is not a full path.</summary>
    internal static bool IsGone(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>People paste paths with quotes and %variables%.</summary>
    internal static string CleanPath(string path) => Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim());

    internal static bool HasExtension(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
