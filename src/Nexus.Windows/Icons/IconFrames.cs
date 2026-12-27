using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Nexus.Windows.Icons;

/// <summary>
/// Reads the pictures inside .ico files and program resources directly. Asking Windows for "the icon at 256" hides how
/// large the artwork really is: it stretches a 32-pixel icon to 256 without a word.
/// </summary>
internal static unsafe class IconFrames
{
    private const int BestSide = 256;

    /// <summary>One picture of an icon as its directory describes it.</summary>
    internal readonly record struct Frame(int Width, int Height, int Bits, int Offset, int Length)
    {
        /// <summary>Bigger is better up to 256, but a 16-colour picture loses to a smaller true-colour one.</summary>
        public double Score
        {
            get
            {
                var side = Math.Max(Width, Height);
                var size = side <= BestSide ? side : BestSide - Math.Min(BestSide / 2, (side - BestSide) / 8);
                return size * Bits switch { >= 32 => 1.0, >= 16 => 0.9, >= 8 => 0.6, _ => 0.4 };
            }
        }
    }

    /// <summary>The best picture of an .ico file, or null when it holds none that can be read.</summary>
    public static PixelImage? FromIco(byte[] file)
    {
        const int headerSize = 6, entrySize = 16;
        if (file.Length < headerSize || BinaryPrimitives.ReadUInt16LittleEndian(file) != 0) return null;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(4));
        var frames = new List<Frame>(count);
        for (var i = 0; i < count; i++)
        {
            var at = headerSize + i * entrySize;
            if (at + entrySize > file.Length) break;
            var entry = file.AsSpan(at, entrySize);
            long length = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (length > 0 && offset + length <= file.Length) frames.Add(Describe(entry, file.AsSpan((int)offset, (int)length), (int)offset));
        }
        return BestOf(frames, f => file.AsSpan(f.Offset, f.Length).ToArray());
    }

    /// <summary>An icon of an .exe, .dll, .cpl, … by index, or by resource id when negative (the shell's convention).</summary>
    public static PixelImage? FromModule(string path, int index)
    {
        var module = IconInterop.LoadLibraryExW(path, 0, IconInterop.LOAD_LIBRARY_AS_DATAFILE | IconInterop.LOAD_LIBRARY_AS_IMAGE_RESOURCE);
        if (module == 0)
        {
            const int badExeFormat = 193;
            var error = Marshal.GetLastPInvokeError();
            // 16-bit icon libraries (.icl) are not images the loader knows; GDI still reads them.
            return error == badExeFormat ? FromGdi(path, index) : throw new Win32Exception(error, $"Could not open {path}");
        }
        try
        {
            var name = index < 0 ? -index : GroupAt(module, index);
            // 0 is "no such group": resource ids start at 1 and names are pointers.
            if (name == 0 || ReadResource(module, name, IconInterop.RT_GROUP_ICON) is not { Length: >= 6 } group) return null;

            const int entrySize = 14;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(4));
            var frames = new List<Frame>(count);
            for (var i = 0; i < count && 6 + (i + 1) * entrySize <= group.Length; i++)
            {
                var entry = group.AsSpan(6 + i * entrySize, entrySize);
                var id = BinaryPrimitives.ReadUInt16LittleEndian(entry[12..]);
                if (ReadResource(module, id, IconInterop.RT_ICON) is { Length: > 0 } data) frames.Add(Describe(entry, data, id));
            }
            return BestOf(frames, f => ReadResource(module, f.Offset, IconInterop.RT_ICON)!);
        }
        finally { IconInterop.FreeLibrary(module); }
    }

    private static PixelImage? FromGdi(string path, int index)
    {
        if (IconInterop.PrivateExtractIconsW(path, index, BestSide, BestSide, out var icon, out _, 1, 0) is 0 or uint.MaxValue || icon == 0) return null;
        try { return GdiPixels.FromIcon(icon); }
        finally { IconInterop.DestroyIcon(icon); }
    }

    private static Frame Describe(ReadOnlySpan<byte> entry, ReadOnlySpan<byte> data, int offset)
    {
        // Directories are often wrong about size and depth (0 means "256 or more"), the pictures themselves are not.
        if (IsPng(data) && data.Length > 24)
            return new Frame(BinaryPrimitives.ReadInt32BigEndian(data[16..]), BinaryPrimitives.ReadInt32BigEndian(data[20..]), 32, offset, data.Length);
        if (data.Length >= 40)
            return new Frame(BinaryPrimitives.ReadInt32LittleEndian(data[4..]), Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data[8..])) / 2,
                BinaryPrimitives.ReadUInt16LittleEndian(data[14..]), offset, data.Length);
        return new Frame(entry[0], entry[1], 0, offset, data.Length);
    }

    private static PixelImage? BestOf(List<Frame> frames, Func<Frame, byte[]> read)
    {
        // One damaged frame must not cost the whole icon, so the next best is tried.
        foreach (var frame in frames.OrderByDescending(f => f.Score))
        {
            var data = read(frame);
            try
            {
                var image = IsPng(data) ? ImageDecoder.Decode(data) : DecodeBitmap(data);
                if (image is not null && !image.Bounds(1).IsEmpty) return image;
            }
            catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
                Core.Log.Warn($"Skipped a damaged {frame.Width}x{frame.Height} icon frame", ex);
            }
        }
        return null;
    }

    public static bool IsIco(ReadOnlySpan<byte> data) => data.StartsWith<byte>([0, 0, 1, 0]) || data.StartsWith<byte>([0, 0, 2, 0]);

    private static bool IsPng(ReadOnlySpan<byte> data) => data.StartsWith<byte>([0x89, 0x50, 0x4E, 0x47]);

    /// <summary>An icon's bitmap: header, palette, colours, then a 1-bit transparency mask, rows bottom-up.</summary>
    internal static PixelImage? DecodeBitmap(ReadOnlySpan<byte> data)
    {
        if (data.Length < 40) return null;
        var headerSize = BinaryPrimitives.ReadInt32LittleEndian(data);
        var width = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var storedHeight = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
        var coloursUsed = BinaryPrimitives.ReadInt32LittleEndian(data[32..]);
        var height = Math.Abs(storedHeight) / 2;
        const uint uncompressed = 0, bitFields = 3;
        if (width is <= 0 or > 1024 || height is <= 0 or > 1024 || compression is not (uncompressed or bitFields)) return null;
        if (bits is not (1 or 4 or 8 or 16 or 24 or 32)) return null;

        var paletteSize = bits <= 8 ? (coloursUsed is > 0 and <= 256 ? coloursUsed : 1 << bits) : 0;
        var palette = data.Slice(headerSize, paletteSize * 4);
        var colours = data[(headerSize + paletteSize * 4 + (compression == bitFields && headerSize == 40 ? 12 : 0))..];
        var stride = (width * bits + 31) / 32 * 4;
        var maskStride = (width + 31) / 32 * 4;
        // The mask may be missing in 32-bit icons, which do not need it.
        var mask = colours.Length >= stride * height + maskStride * height ? colours.Slice(stride * height, maskStride * height) : default;

        var image = new PixelImage(width, height);
        var output = image.Pixels;
        var anyAlpha = false;
        for (var y = 0; y < height; y++)
        {
            var source = colours.Slice((storedHeight > 0 ? height - 1 - y : y) * stride, stride);
            var target = y * width * 4;
            for (var x = 0; x < width; x++, target += 4)
            {
                if (bits <= 8)
                {
                    var index = (source[x * bits / 8] >> (8 - bits - x * bits % 8)) & ((1 << bits) - 1);
                    if (index < paletteSize) palette.Slice(index * 4, 3).CopyTo(output.AsSpan(target));
                }
                else if (bits == 16)
                {
                    int value = BinaryPrimitives.ReadUInt16LittleEndian(source[(x * 2)..]);
                    output[target] = Expand5(value);
                    output[target + 1] = Expand5(value >> 5);
                    output[target + 2] = Expand5(value >> 10);
                }
                else
                {
                    source.Slice(x * bits / 8, 3).CopyTo(output.AsSpan(target));
                    if (bits == 32) anyAlpha |= (output[target + 3] = source[x * 4 + 3]) != 0;
                }
            }
        }
        if (anyAlpha) return image;
        for (var y = 0; y < height; y++)
        {
            var row = mask.IsEmpty ? default : mask.Slice((storedHeight > 0 ? height - 1 - y : y) * maskStride, maskStride);
            for (var x = 0; x < width; x++)
                output[(y * width + x) * 4 + 3] = (byte)(row.IsEmpty || (row[x / 8] >> (7 - x % 8) & 1) == 0 ? 255 : 0);
        }
        return image;
    }

    private static byte Expand5(int value) => (byte)((value & 31) * 255 / 31);

    private static nint GroupAt(nint module, int index)
    {
        var search = new GroupSearch { Remaining = index };
        // Returning FALSE from the callback ends the enumeration, which then reports failure; the result is in the struct.
        IconInterop.EnumResourceNamesW(module, IconInterop.RT_GROUP_ICON, &OnGroup, (nint)(&search));
        return search.Name;
    }

    private struct GroupSearch { public int Remaining; public nint Name; }

    [UnmanagedCallersOnly]
    private static int OnGroup(nint module, nint type, nint name, nint state)
    {
        var search = (GroupSearch*)state;
        if (search->Remaining-- > 0) return 1;
        if (name >> 16 == 0) search->Name = name;
        else
        {
            // Named resources: the string only lives as long as this callback, but its resource can be looked up again by
            // its position, so keep a copy that FindResource can use.
            search->Name = NameCache.Keep(Marshal.PtrToStringUni(name)!);
        }
        return 0;
    }

    private static byte[]? ReadResource(nint module, nint name, int type)
    {
        var resource = IconInterop.FindResourceW(module, name, type);
        if (resource == 0) return null;
        var size = (int)IconInterop.SizeofResource(module, resource);
        var data = IconInterop.LockResource(IconInterop.LoadResource(module, resource));
        if (data == null || size <= 0) return null;
        // Mapped from the file: if its stick is pulled out now, reading it directly would end NaRa. This way it only fails.
        var bytes = new byte[size];
        fixed (byte* target = bytes) return IconInterop.ReadProcessMemory(-1 /* this process */, data, target, size, out var read) && read == size ? bytes : null;
    }

    /// <summary>Resource names seen so far, kept alive as native strings. There are few distinct ones ("MAINICON", "IDI_ICON1").</summary>
    private static class NameCache
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, nint> Names = new();
        public static nint Keep(string name) => Names.GetOrAdd(name, static n => Marshal.StringToHGlobalUni(n));
    }
}
