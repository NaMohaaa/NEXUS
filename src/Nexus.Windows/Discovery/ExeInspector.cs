using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using Nexus.Core.Discovery;

namespace Nexus.Windows.Discovery;

/// <summary>Reads what a program file says about itself: subsystem and icon from the PE header, names from the version resource.</summary>
internal static class ExeInspector
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    // Several sources look at the same programs during one scan. Held weakly, so nothing stays in memory between scans.
    private static WeakReference<ConcurrentDictionary<string, ExeFacts?>> _recent = new(new());

    /// <summary>Null when the file is missing, not a program, or only present in the cloud.</summary>
    public static ExeFacts? Inspect(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            if (IsCloudOnly(file.Attributes)) return null;
            var key = $"{path.ToLowerInvariant()}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
            return Recent().GetOrAdd(key, _ => Read(path, file.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null; // expected for app execution aliases and protected files
        }
    }

    /// <summary>A OneDrive placeholder; reading it would download the file.</summary>
    public static bool IsCloudOnly(FileAttributes attributes) => (attributes & (FileAttributes.Offline | RecallOnDataAccess)) != 0;

    private static ConcurrentDictionary<string, ExeFacts?> Recent()
    {
        if (_recent.TryGetTarget(out var map)) return map;
        map = new ConcurrentDictionary<string, ExeFacts?>();
        _recent = new WeakReference<ConcurrentDictionary<string, ExeFacts?>>(map);
        return map;
    }

    private static ExeFacts? Read(string path, long size)
    {
        if (ReadHeader(path) is not var (isGui, hasIcon)) return null;
        var version = FileVersionInfo.GetVersionInfo(path);
        return new ExeFacts
        {
            Path = path,
            Size = size,
            IsGui = isGui,
            HasIcon = hasIcon,
            ProductName = Text(version.ProductName),
            FileDescription = Text(version.FileDescription),
            CompanyName = Publishers.Clean(version.CompanyName),
            Version = Text(version.ProductVersion) ?? Text(version.FileVersion),
        };
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Null when the file is not a PE program.</summary>
    internal static (bool IsGui, bool HasIcon)? ReadHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        Span<byte> dos = stackalloc byte[64];
        if (stream.ReadAtLeast(dos, 64, throwOnEndOfStream: false) < 64 || dos[0] != 'M' || dos[1] != 'Z') return null;

        // Signature, COFF header, optional header (at most 240 bytes) and up to 40 section headers.
        Span<byte> buffer = stackalloc byte[4 + 20 + 240 + 40 * 40];
        stream.Position = BinaryPrimitives.ReadInt32LittleEndian(dos[60..]);
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read < 4 + 20 + 96 || buffer[0] != 'P' || buffer[1] != 'E') return null;

        var coff = buffer[4..];
        var sections = BinaryPrimitives.ReadUInt16LittleEndian(coff[2..]);
        var optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff[16..]);
        var optional = coff[20..];
        var isPe32Plus = BinaryPrimitives.ReadUInt16LittleEndian(optional) == 0x20B;
        var isGui = BinaryPrimitives.ReadUInt16LittleEndian(optional[68..]) == 2;

        // Data directory 2 is the resource table.
        var directory = (isPe32Plus ? 112 : 96) + 2 * 8;
        if (optionalSize < directory + 8 || 24 + directory + 8 > read) return (isGui, false);
        var resourceRva = BinaryPrimitives.ReadUInt32LittleEndian(optional[directory..]);
        if (resourceRva == 0) return (isGui, false);

        for (var i = 0; i < sections; i++)
        {
            var at = optionalSize + i * 40;
            if (24 + at + 40 > read) break;
            var section = optional[at..];
            var rva = BinaryPrimitives.ReadUInt32LittleEndian(section[12..]);
            var length = Math.Max(BinaryPrimitives.ReadUInt32LittleEndian(section[8..]), BinaryPrimitives.ReadUInt32LittleEndian(section[16..]));
            if (resourceRva < rva || resourceRva >= rva + length) continue;
            return (isGui, HasIconGroup(stream, BinaryPrimitives.ReadUInt32LittleEndian(section[20..]) + (resourceRva - rva)));
        }
        return (isGui, false);
    }

    private static bool HasIconGroup(FileStream stream, long offset)
    {
        const uint groupIcon = 14;
        Span<byte> header = stackalloc byte[16];
        stream.Position = offset;
        if (stream.ReadAtLeast(header, 16, throwOnEndOfStream: false) < 16) return false;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
        Span<byte> entry = stackalloc byte[8];
        for (var i = 0; i < Math.Min(count, 64); i++)
        {
            if (stream.ReadAtLeast(entry, 8, throwOnEndOfStream: false) < 8) return false;
            if (BinaryPrimitives.ReadUInt32LittleEndian(entry) == groupIcon) return true;
        }
        return false;
    }
}
