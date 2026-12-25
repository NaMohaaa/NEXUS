using System.Runtime.InteropServices;
using System.Text;

namespace Nexus.Windows.Launching;

/// <summary>What a .lnk file points at, as stored: nothing is resolved, searched for, or repaired.</summary>
/// <param name="TargetName">Shell parsing name of the target. Set also when there is no file path: the app id for Store apps, "::{…}" for places.</param>
internal sealed record ShellLinkInfo(string? Path, string? TargetName, string? Arguments, string? WorkingDirectory, string? IconPath, int IconIndex, bool IsAdvertised);

/// <summary>Reading and writing .lnk files through the shell's own IShellLink. Call from an STA thread.</summary>
internal static class ShellLinkFile
{
    private const int Buffer = 2048;
    private const uint SLGP_RAWPATH = 4;
    private const uint SLDF_HAS_DARWINID = 0x1000;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    public static ShellLinkInfo? TryRead(string file)
    {
        object? instance = null;
        try
        {
            instance = new ShellLinkObject();
            var link = (IShellLinkW)instance;
            if (((IPersistFile)instance).Load(file, 0) < 0) return null;

            var text = new StringBuilder(Buffer);
            string? Text(int hr) => hr >= 0 && text.Length > 0 ? Environment.ExpandEnvironmentVariables(text.ToString()) : null;

            var path = Text(link.GetPath(text, Buffer, 0, SLGP_RAWPATH));
            text.Clear();
            var arguments = link.GetArguments(text, Buffer) >= 0 && text.Length > 0 ? text.ToString() : null;
            text.Clear();
            var directory = Text(link.GetWorkingDirectory(text, Buffer));
            text.Clear();
            var icon = Text(link.GetIconLocation(text, Buffer, out var index));

            string? name = null;
            if (link.GetIDList(out var pidl) >= 0 && pidl != 0)
            {
                try { name = NameOf(pidl); }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
            var advertised = instance is IShellLinkDataList data && data.GetFlags(out var flags) >= 0 && (flags & SLDF_HAS_DARWINID) != 0;
            return new ShellLinkInfo(path, name, arguments, directory, icon, index, advertised);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or IOException or UnauthorizedAccessException)
        {
            Core.Log.Warn($"Could not read shortcut {file}", ex);
            return null;
        }
        finally { Release(instance); }
    }

    /// <summary>
    /// The stored target of a shortcut whose program is gone, or null when the shortcut is fine. A program that was only moved
    /// counts as fine: the shell tracks it, and repairs the shortcut when it is opened.
    /// </summary>
    public static string? FindDeadTarget(string file)
    {
        const uint SLR_NO_UI = 1, SLR_NOUPDATE = 8, searchLimitMs = 1000;
        if (TryRead(file) is not { IsAdvertised: false, Path: { } target } || !AppLauncher.IsGone(target)) return null;
        object? instance = null;
        try
        {
            instance = new ShellLinkObject();
            if (((IPersistFile)instance).Load(file, 0) < 0) return target;
            var link = (IShellLinkW)instance;
            if (link.Resolve(0, SLR_NO_UI | SLR_NOUPDATE | (searchLimitMs << 16)) != 0) return target;
            var found = new StringBuilder(Buffer);
            return link.GetPath(found, Buffer, 0, 0) >= 0 && found.Length > 0 && !AppLauncher.IsGone(found.ToString()) ? null : target;
        }
        catch (COMException) { return target; }
        finally { Release(instance); }
    }

    /// <summary>The program an item of the Apps folder starts; null for Store apps and other items without a file.</summary>
    public static string? TargetOf(nint pidl)
    {
        if (LaunchInterop.SHCreateItemFromIDList(pidl, typeof(IShellItem2).GUID, out var item) < 0 || item is null) return null;
        try
        {
            var linkTarget = new PropertyKey { Set = new Guid("b9b4b3fc-2b51-4a42-b5d8-324146afcf25"), Id = 2 };
            if (((IShellItem2)item).GetString(linkTarget, out var text) < 0) return null;
            try { return Marshal.PtrToStringUni(text); }
            finally { Marshal.FreeCoTaskMem(text); }
        }
        finally { Release(item); }
    }

    public static string? NameOf(nint pidl)
    {
        if (LaunchInterop.SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out var name) < 0) return null;
        try { return Marshal.PtrToStringUni(name); }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    /// <summary>Creates a shortcut to a file.</summary>
    public static void WriteToPath(string file, string target, string? arguments, string? workingDirectory, string? iconPath, int iconIndex, string? description) =>
        Write(file, link => link.SetPath(target), arguments, workingDirectory, iconPath, iconIndex, description);

    /// <summary>Creates a shortcut to any shell item, e.g. a Store app. The shell supplies its icon.</summary>
    public static void WriteToItem(string file, nint pidl, string? arguments, string? description) =>
        Write(file, link => link.SetIDList(pidl), arguments, null, null, 0, description);

    private static void Write(string file, Action<IShellLinkW> setTarget, string? arguments, string? workingDirectory, string? iconPath, int iconIndex, string? description)
    {
        var instance = new ShellLinkObject();
        try
        {
            var link = (IShellLinkW)instance;
            setTarget(link);
            if (!string.IsNullOrWhiteSpace(arguments)) link.SetArguments(arguments);
            if (!string.IsNullOrWhiteSpace(workingDirectory)) link.SetWorkingDirectory(workingDirectory);
            if (!string.IsNullOrWhiteSpace(iconPath)) link.SetIconLocation(iconPath, iconIndex);
            // The shell refuses descriptions longer than INFOTIPSIZE.
            if (!string.IsNullOrWhiteSpace(description)) link.SetDescription(description.Length > 250 ? description[..250] : description);
            Marshal.ThrowExceptionForHR(((IPersistFile)instance).Save(file, true));
        }
        finally { Release(instance); }
    }

    internal static void Release(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
    }
}
