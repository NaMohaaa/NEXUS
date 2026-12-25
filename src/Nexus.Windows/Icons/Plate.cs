namespace Nexus.Windows.Icons;

/// <summary>
/// A neutral tile behind icons that are only white or only black. Such glyphs are drawn for one Windows theme and
/// disappear on the other, while NEXUS can be switched between light and dark at any time.
/// </summary>
internal sealed class Plate
{
    private static readonly Plate Dark = new(0x33, 0x37, 0x42), Light = new(0xF1, 0xF2, 0xF5);

    private const double Side = 0.90, CornerRadius = 0.22, GlyphSide = 0.60;
    private const double NearlyAll = 0.985;

    private readonly byte _r, _g, _b;

    private Plate(byte r, byte g, byte b) => (_r, _g, _b) = (r, g, b);

    /// <summary>The plate an icon needs, or null for the vast majority that have colours or contrast of their own.</summary>
    public static Plate? For(PixelImage image)
    {
        double total = 0, white = 0, black = 0;
        for (var i = 0; i < image.Pixels.Length; i += 4)
        {
            int a = image.Pixels[i + 3];
            if (a == 0) continue;
            int b = image.Pixels[i], g = image.Pixels[i + 1], r = image.Pixels[i + 2];
            total += a;
            if (Math.Min(r, Math.Min(g, b)) >= 215) white += a;
            else if (Math.Max(r, Math.Max(g, b)) <= 48) black += a;
        }
        if (total == 0) return null;
        return white >= total * NearlyAll ? Dark : black >= total * NearlyAll ? Light : null;
    }

    public PixelImage Draw(PixelImage glyph, PixelBox box, int canvas)
    {
        // A glyph that already fills its square would leave a bare white tile; shrinking it onto the plate reads better.
        int Fit(int size) => Math.Max(2, (int)Math.Round(canvas * GlyphSide * size / box.Side / 2) * 2);
        var (width, height) = (Fit(box.Width), Fit(box.Height));
        var drawn = Resampler.Draw(glyph, box, canvas, new PixelBox((canvas - width) / 2, (canvas - height) / 2, width, height));

        var half = Math.Round(canvas * Side / 2);
        var radius = half * 2 * CornerRadius;
        for (var y = 0; y < canvas; y++)
        {
            for (var x = 0; x < canvas; x++)
            {
                // Distance to a rounded square around the centre; the last pixel of it fades out.
                var dx = Math.Max(Math.Abs(x + 0.5 - canvas / 2.0) - (half - radius), 0);
                var dy = Math.Max(Math.Abs(y + 0.5 - canvas / 2.0) - (half - radius), 0);
                var plate = Math.Clamp(radius - Math.Sqrt(dx * dx + dy * dy) + 0.5, 0, 1);
                var at = (y * canvas + x) * 4;
                var over = drawn.Pixels[at + 3] / 255.0;
                var alpha = over + plate * (1 - over);
                if (alpha <= 0) continue;
                byte Mix(byte top, byte below) => (byte)Math.Round((top * over + below * plate * (1 - over)) / alpha);
                drawn.Pixels[at] = Mix(drawn.Pixels[at], _b);
                drawn.Pixels[at + 1] = Mix(drawn.Pixels[at + 1], _g);
                drawn.Pixels[at + 2] = Mix(drawn.Pixels[at + 2], _r);
                drawn.Pixels[at + 3] = (byte)Math.Round(alpha * 255);
            }
        }
        return drawn;
    }
}
