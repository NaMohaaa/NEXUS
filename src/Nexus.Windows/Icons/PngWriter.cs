using System.Buffers.Binary;
using System.IO.Compression;

namespace Nexus.Windows.Icons;

/// <summary>Writes 32-bit PNG files.</summary>
internal static class PngWriter
{
    private static readonly uint[] CrcTable = MakeCrcTable();

    public static byte[] Encode(PixelImage image)
    {
        using var output = new MemoryStream(image.Pixels.Length / 3);
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], image.Height);
        header[8] = 8; // bits per channel
        header[9] = 6; // red, green, blue, alpha
        WriteChunk(output, "IHDR"u8, header);

        using var data = new MemoryStream(image.Pixels.Length / 3);
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true)) WriteRows(zlib, image);
        WriteChunk(output, "IDAT"u8, data.GetBuffer().AsSpan(0, (int)data.Length));
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    /// <summary>Each row is stored as differences to its neighbours, with whichever of the five PNG filters leaves the smallest numbers.</summary>
    private static void WriteRows(Stream output, PixelImage image)
    {
        var stride = image.Width * 4;
        var previous = new byte[stride];
        var current = new byte[stride];
        var filtered = new byte[stride + 1];
        var best = new byte[stride + 1];
        for (var y = 0; y < image.Height; y++)
        {
            for (int x = 0, i = y * stride; x < stride; x += 4, i += 4)
            {
                current[x] = image.Pixels[i + 2];
                current[x + 1] = image.Pixels[i + 1];
                current[x + 2] = image.Pixels[i];
                current[x + 3] = image.Pixels[i + 3];
            }
            var smallest = long.MaxValue;
            for (byte filter = 0; filter < 5; filter++)
            {
                filtered[0] = filter;
                long sum = 0;
                for (var x = 0; x < stride; x++)
                {
                    int left = x >= 4 ? current[x - 4] : 0, up = previous[x], upLeft = x >= 4 ? previous[x - 4] : 0;
                    var prediction = filter switch { 0 => 0, 1 => left, 2 => up, 3 => (left + up) / 2, _ => Paeth(left, up, upLeft) };
                    var value = (byte)(current[x] - prediction);
                    filtered[x + 1] = value;
                    sum += Math.Abs((sbyte)value == sbyte.MinValue ? 128 : (sbyte)value);
                }
                if (sum >= smallest) continue;
                smallest = sum;
                (best, filtered) = (filtered, best);
            }
            output.Write(best);
            (previous, current) = (current, previous);
        }
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var estimate = left + up - upLeft;
        int toLeft = Math.Abs(estimate - left), toUp = Math.Abs(estimate - up), toUpLeft = Math.Abs(estimate - upLeft);
        return toLeft <= toUp && toLeft <= toUpLeft ? left : toUp <= toUpLeft ? up : upLeft;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        output.Write(type);
        output.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, type), data));
        output.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
