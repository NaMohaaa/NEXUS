using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Nexus.Windows.Icons;

namespace Nexus.Tests.WindowsModule;

/// <summary>Builds pictures and icon files from scratch, so the tests depend on nothing that is installed.</summary>
internal static class Paint
{
    public static PixelImage Image(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> colour)
    {
        var image = new PixelImage(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var (r, g, b, a) = colour(x, y);
                new[] { b, g, r, a }.CopyTo(image.Pixels, (y * width + x) * 4);
            }
        return image;
    }

    public static PixelImage Circle(int canvas, double radius, byte r, byte g, byte b) => Image(canvas, canvas, (x, y) =>
    {
        var distance = Math.Sqrt(Math.Pow(x + 0.5 - canvas / 2.0, 2) + Math.Pow(y + 0.5 - canvas / 2.0, 2));
        // Colour is black where nothing is drawn, as in most files: exactly what causes dark fringes when done wrong.
        var alpha = (byte)(Math.Clamp(radius - distance + 0.5, 0, 1) * 255);
        return alpha == 0 ? ((byte)0, (byte)0, (byte)0, (byte)0) : (r, g, b, alpha);
    });

    /// <summary>An icon file with one uncompressed frame per picture. With 32 bits and useAlpha false, transparency is only in the mask.</summary>
    public static byte[] Ico(int bits, bool useAlpha, params PixelImage[] frames)
    {
        var blocks = frames.Select(f => Dib(f, bits, useAlpha)).ToArray();
        return Container(frames.Select((f, i) => (f.Width, f.Height, bits, blocks[i])).ToArray());
    }

    public static byte[] Container(params (int Width, int Height, int Bits, byte[] Data)[] frames)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)frames.Length);
        var offset = 6 + frames.Length * 16;
        foreach (var f in frames)
        {
            writer.Write((byte)f.Width); writer.Write((byte)f.Height); writer.Write((ushort)0);
            writer.Write((ushort)1); writer.Write((ushort)f.Bits); writer.Write(f.Data.Length); writer.Write(offset);
            offset += f.Data.Length;
        }
        foreach (var f in frames) writer.Write(f.Data);
        return file.ToArray();
    }

    public static byte[] Dib(PixelImage image, int bits, bool useAlpha)
    {
        var palette = new List<int>();
        int Index(int x, int y)
        {
            var at = (y * image.Width + x) * 4;
            var colour = BinaryPrimitives.ReadInt32LittleEndian(image.Pixels.AsSpan(at)) & 0xFFFFFF;
            var index = palette.IndexOf(colour);
            if (index < 0) { index = palette.Count; palette.Add(colour); }
            return index;
        }
        var stride = (image.Width * bits + 31) / 32 * 4;
        var colours = new byte[stride * image.Height];
        var maskStride = (image.Width + 31) / 32 * 4;
        var mask = new byte[maskStride * image.Height];
        for (var y = 0; y < image.Height; y++)
        {
            var row = image.Height - 1 - y;
            for (var x = 0; x < image.Width; x++)
            {
                var at = (y * image.Width + x) * 4;
                if (image.Pixels[at + 3] == 0) mask[row * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
                if (bits <= 8) colours[row * stride + x * bits / 8] |= (byte)(Index(x, y) << (8 - bits - x * bits % 8));
                else
                {
                    image.Pixels.AsSpan(at, 3).CopyTo(colours.AsSpan(row * stride + x * bits / 8));
                    if (bits == 32 && useAlpha) colours[row * stride + x * 4 + 3] = image.Pixels[at + 3];
                }
            }
        }
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(40); writer.Write(image.Width); writer.Write(image.Height * 2); writer.Write((ushort)1); writer.Write((ushort)bits);
        writer.Write(0); writer.Write(colours.Length + mask.Length); writer.Write(0L); writer.Write(0); writer.Write(0);
        if (bits <= 8)
            for (var i = 0; i < 1 << bits; i++) writer.Write(i < palette.Count ? palette[i] : 0);
        writer.Write(colours);
        writer.Write(mask);
        return data.ToArray();
    }

    public static void AssertSame(PixelImage expected, PixelImage actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (var i = 0; i < expected.Pixels.Length; i += 4)
        {
            // The colour of a fully transparent pixel means nothing.
            if (expected.Pixels[i + 3] == 0 && actual.Pixels[i + 3] == 0) continue;
            if (!expected.Pixels.AsSpan(i, 4).SequenceEqual(actual.Pixels.AsSpan(i, 4)))
                Assert.Fail($"Pixel {i / 4 % expected.Width},{i / 4 / expected.Width}: expected {Convert.ToHexString(expected.Pixels, i, 4)}, got {Convert.ToHexString(actual.Pixels, i, 4)}");
        }
    }

    /// <summary>A GDI bitmap holding these exact bytes, stored bottom-up or top-down.</summary>
    public static unsafe nint GdiBitmap(PixelImage image, bool bottomUp)
    {
        var header = new IconInterop.BITMAPINFOHEADER { Size = 40, Width = image.Width, Height = bottomUp ? image.Height : -image.Height, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(0, ref header, 0, out var bits, 0, 0);
        var target = new Span<byte>((void*)bits, image.Pixels.Length);
        var stride = image.Width * 4;
        for (var y = 0; y < image.Height; y++) image.Pixels.AsSpan(y * stride, stride).CopyTo(target[((bottomUp ? image.Height - 1 - y : y) * stride)..]);
        return bitmap;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref IconInterop.BITMAPINFOHEADER info, uint usage, out nint bits, nint section, uint offset);
}

public class IconPixelTests
{
    // Asymmetric in both directions, so any flip shows.
    private static readonly PixelImage Sample = Paint.Image(20, 20, (x, y) => (x, y) switch
    {
        ( < 4, _) => (0, 0, 0, 0),
        (_, < 6) => (200, 30, 40, 255),
        ( > 14, _) => (10, 220, 60, 255),
        _ => (20, 40, 230, 255),
    });

    [Fact]
    public void Png_files_read_back_exactly()
    {
        var random = new Random(7);
        var image = Paint.Image(33, 17, (x, y) => ((byte)(x * 7), (byte)random.Next(256), (byte)(y * 9), (byte)(x < 5 ? 0 : random.Next(1, 256))));
        Paint.AssertSame(image, ImageDecoder.Decode(PngWriter.Encode(image)));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(24, false)]
    [InlineData(32, true)]
    [InlineData(32, false)]
    public void Reads_icon_frames_of_every_depth(int bits, bool useAlpha) =>
        Paint.AssertSame(Sample, IconFrames.FromIco(Paint.Ico(bits, useAlpha, Sample))!);

    [Fact]
    public void Reads_black_and_white_icons()
    {
        var mono = Paint.Image(16, 16, (x, y) => x < 3 ? ((byte)0, (byte)0, (byte)0, (byte)0) : y < 5 ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)255));
        Paint.AssertSame(mono, IconFrames.FromIco(Paint.Ico(1, false, mono))!);
    }

    [Fact]
    public void Takes_the_largest_frame_but_not_a_poorly_coloured_one()
    {
        var small = Paint.Circle(16, 8, 200, 0, 0);
        var medium = Paint.Circle(48, 24, 0, 200, 0);
        Assert.Equal(48, IconFrames.FromIco(Paint.Ico(32, true, small, medium))!.Width);

        var large = Paint.Image(64, 64, (_, _) => (0, 0, 255, 255));
        var mixed = Paint.Container((64, 64, 4, Paint.Dib(large, 4, false)), (48, 48, 32, Paint.Dib(medium, 32, true)));
        Assert.Equal(48, IconFrames.FromIco(mixed)!.Width);
    }

    [Fact]
    public void Reads_png_frames_and_survives_damaged_ones()
    {
        var picture = Paint.Circle(256, 120, 90, 60, 200);
        var png = PngWriter.Encode(picture);
        var broken = png[..60];
        var fallback = Paint.Circle(32, 16, 1, 2, 3);
        Assert.Equal(256, IconFrames.FromIco(Paint.Container((0, 0, 32, png)))!.Width);
        Assert.Equal(32, IconFrames.FromIco(Paint.Container((0, 0, 32, broken), (32, 32, 32, Paint.Dib(fallback, 32, true))))!.Width);
        Assert.Null(IconFrames.FromIco([0, 0, 1, 0, 9, 0, 1, 2, 3]));
        Assert.Null(IconFrames.FromIco("not an icon"u8.ToArray()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shell_bitmaps_come_out_upright_with_straight_alpha(bool bottomUp)
    {
        var half = Paint.Image(20, 20, (x, y) => y < 5 ? ((byte)200, (byte)100, (byte)50, (byte)255) : x < 10 ? ((byte)0, (byte)0, (byte)0, (byte)0) : ((byte)100, (byte)50, (byte)25, (byte)128));
        var bitmap = Paint.GdiBitmap(half, bottomUp);
        try
        {
            var image = GdiPixels.FromShellBitmap(bitmap)!;
            Assert.Equal([50, 100, 200, 255], image.Pixels.AsSpan(0, 4).ToArray());
            // 50% of the same colour, stored premultiplied.
            Assert.Equal([50, 100, 199, 128], image.Pixels.AsSpan((19 * 20 + 19) * 4, 4).ToArray());
        }
        finally { IconInterop.DeleteObject(bitmap); }
    }

    [Fact]
    public void Shell_bitmaps_without_alpha_are_opaque_and_straight_ones_are_left_alone()
    {
        var opaque = Paint.GdiBitmap(Paint.Image(8, 8, (_, _) => (10, 20, 30, 0)), true);
        var straight = Paint.GdiBitmap(Paint.Image(8, 8, (_, _) => (250, 20, 30, 100)), true);
        var empty = Paint.GdiBitmap(new PixelImage(8, 8), true);
        try
        {
            Assert.Equal([30, 20, 10, 255], GdiPixels.FromShellBitmap(opaque)!.Pixels.AsSpan(0, 4).ToArray());
            Assert.Equal([30, 20, 250, 100], GdiPixels.FromShellBitmap(straight)!.Pixels.AsSpan(0, 4).ToArray());
            Assert.Null(GdiPixels.FromShellBitmap(empty));
        }
        finally { foreach (var b in new[] { opaque, straight, empty }) IconInterop.DeleteObject(b); }
    }

    [Fact]
    public void Light_shapes_get_no_dark_edge()
    {
        var icon = IconComposer.Compose(Paint.Circle(256, 100, 250, 240, 90), 128)!;
        for (var i = 0; i < icon.Pixels.Length; i += 4)
            if (icon.Pixels[i + 3] > 0)
                Assert.True(icon.Pixels[i + 2] >= 248 && icon.Pixels[i + 1] >= 237, $"Darkened pixel {Convert.ToHexString(icon.Pixels, i, 4)}");
    }

    [Fact]
    public void Margins_go_and_every_shape_ends_up_about_equally_large()
    {
        // A small circle off-centre, a tile that fills its file, and a wide banner.
        var circle = Paint.Image(256, 256, (x, y) => Math.Pow(x - 60, 2) + Math.Pow(y - 180, 2) < 50 * 50 ? ((byte)200, (byte)0, (byte)90, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));
        var tile = Paint.Image(48, 48, (_, _) => (0, 90, 200, 255));
        var banner = Paint.Image(200, 200, (_, y) => y is >= 80 and < 130 ? ((byte)0, (byte)90, (byte)200, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0));

        PixelBox Drawn(PixelImage source) => IconComposer.Compose(source, 128)!.Bounds(8);
        var (c, t, b) = (Drawn(circle), Drawn(tile), Drawn(banner));
        Assert.InRange(c.Side, 122, 126);
        Assert.InRange(t.Side, 113, 117);
        Assert.InRange(b.Width, 122, 128);
        Assert.InRange((double)b.Width / b.Height, 3.8, 4.2);
        foreach (var box in new[] { c, t, b })
        {
            Assert.InRange(box.X + box.Width / 2.0, 63, 65);
            Assert.InRange(box.Y + box.Height / 2.0, 63, 65);
        }
    }

    [Fact]
    public void Soft_shadows_are_never_cut_off()
    {
        var shadowed = Paint.Image(128, 128, (x, y) =>
        {
            var d = Math.Sqrt(Math.Pow(x - 64, 2) + Math.Pow(y - 64, 2));
            return d < 40 ? ((byte)220, (byte)40, (byte)40, (byte)255) : d < 60 ? ((byte)0, (byte)0, (byte)0, (byte)Math.Max(1, (60 - d) * 2)) : ((byte)0, (byte)0, (byte)0, (byte)0);
        });
        var box = IconComposer.Compose(shadowed, 128)!.Bounds(4);
        Assert.InRange(box.Side, 120, 128);
    }

    [Fact]
    public void Glyphs_drawn_for_one_theme_get_a_plate()
    {
        byte[] Corner(PixelImage icon) => icon.Pixels.AsSpan((20 * 128 + 64) * 4, 4).ToArray();
        var white = IconComposer.Compose(Paint.Circle(64, 20, 255, 255, 255), 128)!;
        var black = IconComposer.Compose(Paint.Circle(64, 20, 5, 5, 5), 128)!;
        Assert.True(Corner(white) is [ < 80, < 80, < 80, 255]);
        Assert.True(Corner(black) is [ > 200, > 200, > 200, 255]);
        Assert.Null(Plate.For(Paint.Circle(64, 20, 255, 200, 40)));
        // White paper with black writing is visible everywhere.
        Assert.Null(Plate.For(Paint.Image(32, 32, (_, y) => y % 4 == 0 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255))));
    }

    [Fact]
    public void The_frame_Explorer_draws_around_small_icons_is_removed()
    {
        PixelImage Framed(byte strength) => Paint.Image(256, 256, (x, y) =>
        {
            var edge = Math.Min(Math.Min(x, y), Math.Min(255 - x, 255 - y));
            if (edge < 5) return (255, 255, 255, strength);
            return x is >= 104 and < 152 && y is >= 104 and < 152 ? ((byte)200, (byte)20, (byte)20, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)0);
        });
        Assert.Equal(new PixelBox(104, 104, 48, 48), ShellFrame.Remove(Framed(60)).Bounds(1));
        // A strong border is part of the artwork.
        Assert.Equal(256, ShellFrame.Remove(Framed(255)).Bounds(1).Side);
    }

    [Fact]
    public void Recognises_the_same_picture_at_another_size()
    {
        var small = Paint.Image(32, 32, (x, y) => ((byte)(x * 8), (byte)(y * 8), 90, 255));
        var large = Paint.Image(256, 256, (x, y) => ((byte)x, (byte)y, 90, 255));
        var other = Paint.Circle(256, 120, 20, 200, 60);
        Assert.True(IconComparison.LooksTheSame(small, large));
        Assert.False(IconComparison.LooksTheSame(small, other));
    }
}
