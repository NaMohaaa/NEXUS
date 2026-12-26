using System.Runtime.InteropServices;

namespace Nexus.Windows.Integration;

/// <summary>
/// Tells disks apart that get the same letter one after the other, by the serial number each has from its formatting. Remembers
/// the answers, so it is made anew for every scan.
/// </summary>
public sealed unsafe partial class DiskNames
{
    private static readonly char SystemDrive = char.ToUpperInvariant(Environment.SystemDirectory[0]);
    private readonly Dictionary<char, string?> _known = [];

    /// <summary>Null for the disk with Windows, which stays, and for network drives, which are not asked.</summary>
    public string? Of(string path)
    {
        if (path.Length < 3 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return null;
        var letter = char.ToUpperInvariant(path[0]);
        if (letter == SystemDrive) return null;
        if (!_known.TryGetValue(letter, out var name)) _known[letter] = name = Ask(letter + @":\");
        return name;
    }

    private static string? Ask(string root)
    {
        if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return null;
        uint serial;
        return GetVolumeInformationW(root, null, 0, &serial, null, null, null, 0) != 0 ? serial.ToString("X8") : null;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetVolumeInformationW(string root, char* name, uint nameLength, uint* serial, uint* longest, uint* flags, char* system, uint systemLength);
}
