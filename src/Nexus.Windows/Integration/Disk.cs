using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nexus.Windows.Integration;

/// <summary>What a path alone does not say.</summary>
internal static partial class Disk
{
    /// <summary>Not there, although its drive is. A program on a drive that was pulled out is not gone, and neither is one that may not be looked at.</summary>
    public static bool IsGoneForGood(string path)
    {
        if (path.Length == 0) return false;
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Path.GetPathRoot(path) is [_, ':', '\\'] drive && Directory.Exists(drive); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>
    /// Where an open file really is, whatever its path says by now: a folder above it could be a link that leads somewhere else a moment later.
    /// As long as it is open without the right to delete it, nobody can move it or a folder above it. Null when Windows does not say.
    /// </summary>
    public static string? RealPath(SafeFileHandle file)
    {
        const int longest = 32_768;
        var buffer = new char[longest];
        var length = GetFinalPathNameByHandleW(file, buffer, longest, 0);
        if (length <= 0 || length >= longest) return null;
        var path = new string(buffer, 0, length);
        // Without the marks that some programs do not understand.
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..] : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, int length, uint flags);
}
