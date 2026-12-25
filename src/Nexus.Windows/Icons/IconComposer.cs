namespace Nexus.Windows.Icons;

/// <summary>
/// Redraws an icon on a square canvas so that icons from different sources look equally large: transparent margins go,
/// the artwork is centred, and solid tiles get a little less room than round or irregular shapes, which look smaller
/// at the same width.
/// </summary>
internal static class IconComposer
{
    private const double TileScale = 0.90, ShapeScale = 0.97;
    private const double TileCoverage = 0.93, ShapeCoverage = 0.78;

    // Soft shadows count as artwork that may not be cut off, but not as part of the shape that is measured.
    private const byte Visible = 4, Solid = 48;

    public static PixelImage? Compose(PixelImage source, int canvas)
    {
        var all = source.Bounds(Visible);
        if (all.IsEmpty) return null;
        if (Plate.For(source) is { } plate) return plate.Draw(source, all, canvas);
        var core = source.Bounds(Solid);
        if (core.IsEmpty) core = all;

        var scale = Math.Min(canvas * ScaleFor(source, core) / core.Side, (double)canvas / all.Side);
        // Whole, even pixel counts keep straight edges sharp and the centre exact.
        int Even(double size) => Math.Clamp((int)Math.Round(size / 2) * 2, 2, canvas);
        var width = Even(all.Width * scale);
        var height = Even(all.Height * scale);

        // Centre the shape rather than shape plus shadow, as far as the canvas allows.
        int Place(int size, int allStart, int allSize, int coreStart, int coreSize)
        {
            var centre = (coreStart - allStart + coreSize / 2.0) / allSize * size;
            return Math.Clamp((int)Math.Round(canvas / 2.0 - centre), 0, canvas - size);
        }
        var x = Place(width, all.X, all.Width, core.X, core.Width);
        var y = Place(height, all.Y, all.Height, core.Y, core.Height);
        return Resampler.Draw(source, all, canvas, new PixelBox(x, y, width, height));
    }

    /// <summary>How much of the canvas the longer side gets, from how much of its bounding square the artwork fills.</summary>
    internal static double ScaleFor(PixelImage source, PixelBox box)
    {
        long alpha = 0;
        for (var y = box.Y; y < box.Y + box.Height; y++)
            for (var x = box.X; x < box.X + box.Width; x++)
                alpha += source.AlphaAt(x, y);
        var coverage = alpha / 255.0 / ((double)box.Side * box.Side);
        var towardsTile = Math.Clamp((coverage - ShapeCoverage) / (TileCoverage - ShapeCoverage), 0, 1);
        return ShapeScale + (TileScale - ShapeScale) * towardsTile;
    }
}

/// <summary>Separable bicubic scaling on premultiplied colours, so transparent pixels never bleed into edges.</summary>
internal static class Resampler
{
    /// <summary>Draws a part of the source into a rectangle of an otherwise transparent square canvas.</summary>
    public static PixelImage Draw(PixelImage source, PixelBox from, int canvas, PixelBox to)
    {
        // Pixels outside "from" are transparent by definition of that box, which is what makes edges come out smooth.
        var columns = Weights(from.X, from.Width, to.Width, source.Width);
        var rows = Weights(from.Y, from.Height, to.Height, source.Height);

        // Horizontal pass, only for the source rows the vertical pass will read.
        int firstRow = rows.Min(r => r.Start), lastRow = rows.Max(r => r.Start + r.Values.Length);
        var middle = new float[(lastRow - firstRow) * to.Width * 4];
        for (var y = firstRow; y < lastRow; y++)
        {
            if (y < 0 || y >= source.Height) continue;
            for (var x = 0; x < to.Width; x++)
            {
                var (start, weights) = columns[x];
                float b = 0, g = 0, r = 0, a = 0;
                for (var i = 0; i < weights.Length; i++)
                {
                    var sx = start + i;
                    if (sx < 0 || sx >= source.Width) continue;
                    var at = (y * source.Width + sx) * 4;
                    var weighted = weights[i] * source.Pixels[at + 3] / 255f;
                    b += source.Pixels[at] * weighted;
                    g += source.Pixels[at + 1] * weighted;
                    r += source.Pixels[at + 2] * weighted;
                    a += weighted;
                }
                var target = ((y - firstRow) * to.Width + x) * 4;
                middle[target] = b;
                middle[target + 1] = g;
                middle[target + 2] = r;
                middle[target + 3] = a;
            }
        }

        var result = new PixelImage(canvas, canvas);
        for (var y = 0; y < to.Height; y++)
        {
            var (start, weights) = rows[y];
            for (var x = 0; x < to.Width; x++)
            {
                float b = 0, g = 0, r = 0, a = 0;
                for (var i = 0; i < weights.Length; i++)
                {
                    var at = ((start + i - firstRow) * to.Width + x) * 4;
                    b += middle[at] * weights[i];
                    g += middle[at + 1] * weights[i];
                    r += middle[at + 2] * weights[i];
                    a += middle[at + 3] * weights[i];
                }
                // Bicubic weights go slightly negative, so results can leave the valid range on hard edges.
                if (a <= 0.5f / 255) continue;
                a = Math.Min(a, 1);
                var target = ((to.Y + y) * canvas + to.X + x) * 4;
                result.Pixels[target] = Channel(b / a);
                result.Pixels[target + 1] = Channel(g / a);
                result.Pixels[target + 2] = Channel(r / a);
                result.Pixels[target + 3] = Channel(a * 255);
            }
        }
        return result;
    }

    private static byte Channel(float value) => (byte)Math.Clamp(value + 0.5f, 0, 255);

    private static (int Start, float[] Values)[] Weights(int from, int fromSize, int toSize, int limit)
    {
        var step = (double)fromSize / toSize;
        // Shrinking widens the filter so every source pixel counts; enlarging keeps it at its natural width.
        var stretch = Math.Max(1, step);
        var radius = 2 * stretch;
        var result = new (int, float[])[toSize];
        for (var i = 0; i < toSize; i++)
        {
            var centre = from + (i + 0.5) * step - 0.5;
            var start = (int)Math.Ceiling(centre - radius);
            var end = (int)Math.Floor(centre + radius);
            // An opaque picture that fills its file has nothing around it: repeat the filter inside instead of fading out.
            if (from == 0 && fromSize == limit) (start, end) = (Math.Max(start, 0), Math.Min(end, limit - 1));
            var values = new float[end - start + 1];
            double sum = 0;
            for (var j = 0; j < values.Length; j++) sum += values[j] = (float)CatmullRom((start + j - centre) / stretch);
            for (var j = 0; j < values.Length; j++) values[j] /= (float)sum;
            result[i] = (start, values);
        }
        return result;
    }

    private static double CatmullRom(double x)
    {
        x = Math.Abs(x);
        return x switch
        {
            < 1 => 1.5 * x * x * x - 2.5 * x * x + 1,
            < 2 => -0.5 * x * x * x + 2.5 * x * x - 4 * x + 2,
            _ => 0,
        };
    }
}
