namespace Nexus.Windows.Icons;

/// <summary>32-bit picture, top row first, B-G-R-A bytes with straight (not premultiplied) alpha.</summary>
internal sealed class PixelImage(int width, int height, byte[] pixels)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Pixels { get; } = pixels;

    public PixelImage(int width, int height) : this(width, height, new byte[width * height * 4]) { }

    public byte AlphaAt(int x, int y) => Pixels[(y * Width + x) * 4 + 3];

    /// <summary>Smallest rectangle holding every pixel at least this opaque; empty when there is none.</summary>
    public PixelBox Bounds(byte minAlpha)
    {
        int left = Width, top = Height, right = -1, bottom = -1;
        for (var y = 0; y < Height; y++)
        {
            var row = y * Width * 4 + 3;
            for (var x = 0; x < Width; x++)
            {
                if (Pixels[row + x * 4] < minAlpha) continue;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                bottom = y;
            }
        }
        return right < 0 ? default : new PixelBox(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>Divides premultiplied colours by their alpha.</summary>
    public static void Unpremultiply(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            int a = pixels[i + 3];
            if (a is 0 or 255) continue;
            for (var c = i; c < i + 3; c++) pixels[c] = (byte)Math.Min(255, (pixels[c] * 255 + a / 2) / a);
        }
    }
}

internal readonly record struct PixelBox(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public int Side => Math.Max(Width, Height);
}
