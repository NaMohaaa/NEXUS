using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Nexus.Windows.Discovery;

internal static partial class RegistryStamp
{
    /// <summary>When a value or direct sub-key of this key last changed (UTC).</summary>
    public static DateTime LastWrite(RegistryKey key) =>
        RegQueryInfoKeyW(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out var time) == 0 ? DateTime.FromFileTimeUtc(time) : DateTime.MinValue;

    [LibraryImport("advapi32.dll")]
    private static partial int RegQueryInfoKeyW(SafeRegistryHandle key, nint className, nint classLength, nint reserved, nint subKeys, nint maxSubKey,
        nint maxClass, nint values, nint maxValueName, nint maxValue, nint security, out long lastWrite);
}
