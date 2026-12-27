using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Nexus.Core;
using Nexus.Core.Library;
using PackagedApps = Nexus.Windows.Launching.PackagedApps;

namespace Nexus.Windows.Discovery;

/// <summary>
/// Reads .lnk files through the Unicode shell interfaces, so paths in any script work. It never calls
/// IShellLink.Resolve, which may search the disk, contact servers or show a dialog. Call it on an STA thread.
/// </summary>
public static unsafe class ShellLinkReader
{
    private const int BufferSize = 4096;
    private const uint RawPath = 4;
    private const uint HasDarwinId = 0x1000;
    private const string AppsFolderPrefix = "::{4234D49B-0245-4DF3-B780-3893943456E1}\\";

    /// <summary>Null when the file cannot be read as a shortcut.</summary>
    public static ShellLinkInfo? Read(string path)
    {
        object? link = null;
        try
        {
            link = new ShellInterop.ShellLinkObject();
            ((IPersistFile)link).Load(path, 0 /* STGM_READ */);
            return Read(path, link);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        {
            Log.Warn($"Unreadable shortcut {path}", ex);
            return null;
        }
        finally { ShellInterop.Release(link); }
    }

    private static ShellLinkInfo Read(string path, object link)
    {
        var shell = (ShellInterop.IShellLinkW)link;
        var buffer = stackalloc char[BufferSize];

        string? target = null, uri = null, shellTarget = null;
        if (((ShellInterop.IShellLinkDataList)link).GetFlags(out var flags) == ShellInterop.SOk && (flags & HasDarwinId) != 0)
        {
            // GetPath of an advertised shortcut names an icon stub in C:\Windows\Installer, not the program.
            target = AdvertisedTarget(path);
        }
        var advertised = target is not null;

        target ??= Expand(Text(shell.GetPath(buffer, BufferSize, 0, RawPath), buffer));

        var store = (ShellInterop.IPropertyStore)link;
        var aumid = ShellInterop.GetString(store, ShellInterop.Keys.AppUserModelId);
        target ??= AsPath(ShellInterop.GetString(store, ShellInterop.Keys.LinkTargetParsingPath));

        if (target is null && TargetFromIdList(shell) is { } name)
        {
            if (name.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase)) aumid ??= name[AppsFolderPrefix.Length..];
            // Shortcuts made from the id itself give back the bare id.
            else if (PackagedApps.IsPackagedAumid(name)) aumid ??= name;
            else if (AsPath(name) is { } file) target = file;
            else if (ResolvedApp.LooksLikeUri(name)) uri = name;
            else shellTarget = name;
        }

        var iconText = Expand(Text(shell.GetIconLocation(buffer, BufferSize, out var iconIndex), buffer));
        var iconPath = AsPath(iconText) ?? iconText; // some installers write forward slashes
        var description = Text(shell.GetDescription(buffer, BufferSize), buffer);
        if (description?[0] == '@') description = ShellInterop.LoadIndirect(description);

        var workingDirectory = Expand(Text(shell.GetWorkingDirectory(buffer, BufferSize), buffer));
        return new ShellLinkInfo
        {
            Path = path,
            Target = target,
            Uri = uri,
            ShellTarget = shellTarget,
            Arguments = Text(shell.GetArguments(buffer, BufferSize), buffer),
            WorkingDirectory = AsPath(workingDirectory) ?? workingDirectory,
            Description = description,
            IconPath = iconPath,
            IconIndex = iconPath is null ? 0 : iconIndex,
            Aumid = aumid,
            Advertised = advertised,
        };
    }

    private static string? Text(int result, char* buffer) =>
        result == ShellInterop.SOk ? ShellInterop.FromBuffer(new ReadOnlySpan<char>(buffer, BufferSize)) : null;

    private static string? TargetFromIdList(ShellInterop.IShellLinkW shell)
    {
        if (shell.GetIDList(out var pidl) != ShellInterop.SOk || pidl == 0) return null;
        try
        {
            return ShellInterop.SHGetNameFromIDList(pidl, ShellInterop.Sigdn.DesktopAbsoluteParsing, out var name) == ShellInterop.SOk
                ? ShellInterop.TakeString(name)
                : null;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    /// <summary>Asks Windows Installer which file an advertised shortcut starts. Reads its database only; never triggers a repair.</summary>
    private static string? AdvertisedTarget(string shortcut)
    {
        char[] product = new char[39], feature = new char[39], component = new char[39];
        if (ShellInterop.MsiGetShortcutTargetW(shortcut, product, feature, component) != 0) return null;
        var path = new char[1024];
        var size = path.Length;
        const int installedLocally = 3;
        var state = ShellInterop.MsiGetComponentPathW(ShellInterop.FromBuffer(product) ?? "", ShellInterop.FromBuffer(component) ?? "", path, ref size);
        return state == installedLocally ? AsPath(ShellInterop.FromBuffer(path)) : null;
    }

    internal static string? Expand(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim().Trim('"');
        if (text.Contains('%')) text = Environment.ExpandEnvironmentVariables(text);
        return text.Length == 0 ? null : text;
    }

    /// <summary>The text when it is a drive or UNC path (after expanding a known-folder prefix), else null.</summary>
    internal static string? AsPath(string? text)
    {
        text = Expand(text);
        if (text is null) return null;
        if (text[0] == '{') text = KnownFolders.ExpandGuidPrefix(text) ?? text;
        var isDrive = text.Length > 2 && char.IsAsciiLetter(text[0]) && text[1] == ':' && text[2] is '\\' or '/';
        var isShare = text.StartsWith(@"\\", StringComparison.Ordinal) && !text.StartsWith(@"\\?\", StringComparison.Ordinal);
        return isDrive || isShare ? text.Replace('/', '\\') : null;
    }
}
