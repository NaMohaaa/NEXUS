using Nexus.Core;

namespace Nexus.Windows.Icons;

/// <summary>Copies GDI bitmaps and icons into <see cref="PixelImage"/>.</summary>
internal static unsafe class GdiPixels
{
    /// <summary>
    /// The bitmap of IShellItemImageFactory: 32 bits with premultiplied alpha. Some shell extensions deliver straight
    /// alpha or none at all; both are recognised from the pixels, because nothing announces them.
    /// </summary>
    public static PixelImage? FromShellBitmap(nint bitmap)
    {
        if (Read(bitmap) is not { } image) return null;
        var pixels = image.Pixels;
        bool anyAlpha = false, straight = false, anyColour = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            var brightest = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
            anyAlpha |= a != 0;
            anyColour |= brightest != 0;
            // A premultiplied colour can never exceed its alpha. One step of tolerance for rounding.
            straight |= a != 0 && brightest > a + 1;
        }
        if (!anyAlpha)
        {
            if (!anyColour) return null;
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        }
        else if (!straight) PixelImage.Unpremultiply(pixels);
        return image;
    }

    /// <summary>Icons carry straight alpha, or (older ones) a separate 1-bit mask.</summary>
    public static PixelImage? FromIcon(nint icon)
    {
        if (!IconInterop.GetIconInfo(icon, out var info)) return null;
        try
        {
            var mask = info.Mask != 0 ? Read(info.Mask) : null;
            if (info.Color == 0)
            {
                // Black-and-white icon: the mask bitmap is twice as high, transparency on top of the picture.
                if (mask is null) return null;
                var half = mask.Height / 2;
                var mono = new PixelImage(mask.Width, half);
                var offset = mask.Width * half * 4;
                for (var i = 0; i < mono.Pixels.Length; i += 4)
                {
                    mono.Pixels[i] = mono.Pixels[i + 1] = mono.Pixels[i + 2] = mask.Pixels[offset + i];
                    mono.Pixels[i + 3] = (byte)(mask.Pixels[i] == 0 ? 255 : 0);
                }
                return mono;
            }
            if (Read(info.Color) is not { } image) return null;
            var hasAlpha = false;
            for (var i = 3; i < image.Pixels.Length && !hasAlpha; i += 4) hasAlpha = image.Pixels[i] != 0;
            if (hasAlpha) return image;
            for (var i = 0; i < image.Pixels.Length; i += 4)
                image.Pixels[i + 3] = (byte)(mask is null || i >= mask.Pixels.Length || mask.Pixels[i] == 0 ? 255 : 0);
            return image;
        }
        finally
        {
            if (info.Mask != 0) IconInterop.DeleteObject(info.Mask);
            if (info.Color != 0) IconInterop.DeleteObject(info.Color);
        }
    }

    /// <summary>GetDIBits instead of reading the bitmap's memory: it knows whether the rows are stored upside down.</summary>
    private static PixelImage? Read(nint bitmap)
    {
        if (IconInterop.GetObjectW(bitmap, sizeof(IconInterop.BITMAP), out var shape) == 0) return null;
        int width = shape.Width, height = Math.Abs(shape.Height);
        if (width is <= 0 or > 4096 || height is <= 0 or > 4096) return null;
        var image = new PixelImage(width, height);
        var header = new IconInterop.BITMAPINFOHEADER
        {
            Size = sizeof(IconInterop.BITMAPINFOHEADER), Width = width, Height = -height, Planes = 1, BitCount = 32,
        };
        var dc = IconInterop.GetDC(0);
        try
        {
            fixed (byte* pointer = image.Pixels)
                if (IconInterop.GetDIBits(dc, bitmap, 0, (uint)height, pointer, ref header, 0) == height) return image;
            Log.Warn("GetDIBits failed for an icon bitmap");
            return null;
        }
        finally { _ = IconInterop.ReleaseDC(0, dc); }
    }
}
