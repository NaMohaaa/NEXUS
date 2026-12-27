using System.Runtime.InteropServices;
using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Discovery;

namespace Nexus.Windows.Uninstalling;

/// <summary>Answers from the real disk and registry. Whatever cannot be read counts as the answer that offers less.</summary>
internal sealed partial class PcView : IPcView
{
    public bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or ArgumentException) { return false; }
        // Something that may not be looked at, or cannot be right now, is there.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public bool IsFile(string path)
    {
        try { return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device)) == 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public bool IsOnFixedDrive(string path)
    {
        try { return new DriveInfo(path[..2]) is { DriveType: DriveType.Fixed, IsReady: true }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public string LongPath(string path)
    {
        var buffer = new char[1024];
        var length = GetLongPathNameW(path, buffer, buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, length) : path;
    }

    public string? RealPath(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x0200_0000;
        var handle = CreateFileW(path, 0, shareAll, 0, openExisting, backupSemantics, 0);
        if (handle == -1) return null;
        try
        {
            var buffer = new char[4096];
            var length = GetFinalPathNameByHandleW(handle, buffer, buffer.Length, 0);
            return length > 0 && length < buffer.Length ? PathGuard.Canonical(new string(buffer, 0, length)) : null;
        }
        finally { CloseHandle(handle); }
    }

    public bool HasLink(string path)
    {
        try
        {
            for (var part = path; part is { Length: > 3 }; part = Path.GetDirectoryName(part))
            {
                var attributes = File.GetAttributes(part);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || ExeInspector.IsCloudOnly(attributes)) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    public IReadOnlyList<string>? Folders(string path)
    {
        try
        {
            return [.. new DirectoryInfo(path).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Select(d => d.FullName)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public IReadOnlyList<string> SubKeys(string key)
    {
        try
        {
            using var opened = RegistryPath.Open(key);
            return opened is null ? [] : [.. opened.GetSubKeyNames().Select(n => $"{key}\\{n}")];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetLongPathNameW(string path, [Out] char[] result, int length);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string file, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetFinalPathNameByHandleW(nint file, [Out] char[] path, int length, uint flags);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}

/// <summary>Opens keys by the full names that registry files use. Always the 64-bit view, where "WOW6432Node" is written out.</summary>
internal static class RegistryPath
{
    public static RegistryKey? Open(string path, bool writable = false)
    {
        var cut = path.IndexOf('\\');
        if (cut < 0) return null;
        RegistryHive? hive = path[..cut].ToUpperInvariant() switch { "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine, "HKEY_CURRENT_USER" => RegistryHive.CurrentUser, _ => null };
        if (hive is not { } known) return null;
        using var root = RegistryKey.OpenBaseKey(known, RegistryView.Registry64);
        return root.OpenSubKey(path[(cut + 1)..], writable);
    }

    public static bool IsMachine(string path) => path.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase);
}
