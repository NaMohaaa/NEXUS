namespace Nexus.Core.Fire;

/// <summary>Paints the fire in one size, as pixels with premultiplied alpha (0xAARRGGBB). Allocates nothing per picture. Not for several threads at once.</summary>
public sealed class FirePainter
{
    /// <summary>The strength at which the fire looks as in the icon. 0 is calm, 1 is wild.</summary>
    public const double Normal = 0.5;

    private const int One = 256;
    private const double Corner = 0.23, Ground = 0.12, CalmHeight = 0.66, CalmWidth = 0.86;

    private readonly FireFilm _film;
    private readonly uint[] _colors = new uint[256];
    private readonly Place[] _columns, _rows;
    private readonly int[] _line;
    private readonly bool _plate;
    private double _calm = -1, _lastStrength;
    private int _lastFrame = -1;

    /// <param name="plate">On a black plate with round corners, as the icon. Otherwise only the fire, and what is behind shines through it.</param>
    public FirePainter(FireFilm film, int side, bool plate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(side);
        _film = film.Side >= side * 2 ? film.Halved() : film;
        (Side, _plate) = (side, plate);
        (_columns, _rows, _line) = (new Place[side], new Place[side], new int[_film.Side]);
        for (var i = 0; i < _colors.Length; i++)
        {
            uint red = film.Ramp[i * 3], green = film.Ramp[i * 3 + 1], blue = film.Ramp[i * 3 + 2];
            // Fire has no black. As opaque as it is bright, it looks on black exactly as it does on the plate.
            var alpha = plate ? 255 : Math.Max(red, Math.Max(green, blue));
            _colors[i] = alpha << 24 | red << 16 | green << 8 | blue;
        }
    }

    public int Side { get; }

    /// <summary>False if this would be the picture that was painted last. A calm fire is so slow that this is often the case.</summary>
    /// <param name="moment">Once through the loop from 0 to 1, and on from there.</param>
    public bool Paint(Span<uint> pixels, double moment, double strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        var frame = (int)((moment - Math.Floor(moment)) * _film.Frames) % _film.Frames;
        if (frame == _lastFrame && Math.Abs(strength - _lastStrength) < 0.01) return false;
        (_lastFrame, _lastStrength) = (frame, strength);

        // Below normal the same flames are squeezed together. Above, they are mixed with those of a wild fire.
        Squeeze(Math.Max(0, 1 - strength / Normal));
        var mix = (int)Math.Round(Math.Max(0, strength - Normal) / (1 - Normal) * One);
        ReadOnlySpan<byte> normal = _film.Frame(0, frame), wild = _film.Frame(_film.Strengths - 1, frame);

        var width = _film.Side;
        var heat = _line;
        for (var y = 0; y < Side; y++)
        {
            var (from, part) = _rows[y];
            var line = pixels.Slice(y * Side, Side);
            if (from < 0) { line.Fill(_colors[0]); continue; }
            int above = from * width, below = above + width;
            for (var x = 0; x < width; x++)
                heat[x] = (normal[above + x] * (One - mix) + wild[above + x] * mix) * (One - part) + (normal[below + x] * (One - mix) + wild[below + x] * mix) * part >> 8;
            for (var x = 0; x < line.Length; x++)
            {
                (from, part) = _columns[x];
                line[x] = from < 0 ? _colors[0] : _colors[heat[from] * (One - part) + heat[from + 1] * part >> 16];
            }
        }
        if (_plate) CutCorners(pixels);
        return true;
    }

    /// <summary>Notes for each row and column of the picture where in the film it is.</summary>
    private void Squeeze(double calm)
    {
        if (calm == _calm) return;
        _calm = calm;
        double height = 1 - calm * (1 - CalmHeight), width = 1 - calm * (1 - CalmWidth);
        for (var i = 0; i < Side; i++)
        {
            var at = (i + 0.5) / Side;
            _columns[i] = Find(0.5 + (at - 0.5) / width);
            _rows[i] = Find(1 - Ground + (at - 1 + Ground) / height);
        }

        Place Find(double at)
        {
            if (at is < 0 or > 1) return new(-1, 0);
            at = Math.Clamp(at * _film.Side - 0.5, 0, _film.Side - 1);
            var from = Math.Min((int)at, _film.Side - 2);
            return new(from, (int)Math.Round((at - from) * One));
        }
    }

    private void CutCorners(Span<uint> pixels)
    {
        var radius = Side * Corner;
        for (var y = 0; y < radius - 0.5; y++)
            for (var x = 0; x < radius - 0.5; x++)
            {
                double dx = radius - x - 0.5, dy = radius - y - 0.5, cover = Math.Clamp(radius - Math.Sqrt(dx * dx + dy * dy) + 0.5, 0, 1);
                if (cover >= 1) break;
                int right = Side - 1 - x, bottom = Side - 1 - y;
                foreach (var at in (ReadOnlySpan<int>)[y * Side + x, y * Side + right, bottom * Side + x, bottom * Side + right])
                {
                    var color = pixels[at];
                    uint Part(int shift) => (uint)((color >> shift & 255) * cover) << shift;
                    pixels[at] = Part(24) | Part(16) | Part(8) | Part(0);
                }
            }
    }

    /// <param name="From">The point of the film left of it, or above. Negative outside of the film.</param>
    /// <param name="Part">How far towards the next one, of 256.</param>
    private readonly record struct Place(int From, int Part);
}
