namespace Nexus.Windows.Icons;

/// <summary>
/// Burns the picture of an app to ash, one frame after the other: lit from below it smoulders until <see cref="Finish"/>, then it is
/// eaten up along a ragged line and leaves a small heap. Every frame follows from its time alone, so skipping some does no harm.
/// </summary>
public sealed class IconFire
{
    /// <summary>The frames need room for flames, sparks and ash. In sides of the icon, which lies in the middle, half a side from the top.</summary>
    public const double WidthInIcons = 1.5, HeightInIcons = 5 / 3.0;

    private const double Left = 0.25, Top = 0.5;
    // Seconds: until it burns well, until it is gone, until the ash has settled.
    private const double Lighting = 0.8, Eating = 1.7, Settling = 0.9;
    // How far the fire has come: before it is lit, while it waits, and when nothing is left. The ends are out of reach of rim and noise.
    private const double Unlit = -0.32, Waiting = 0.12, Eaten = 1.06;
    private const int Flakes = 60, Sparks = 30;

    /// <summary>The colours of the fire in the picture of NaRa, see tools/make-fire.cs.</summary>
    private static readonly (double At, double R, double G, double B)[] Ramp =
        [(0, 0, 0, 0), (0.10, 0x10, 0, 0x1F), (0.30, 0x41, 0x08, 0x8A), (0.52, 0x7D, 0x14, 0xEA), (0.72, 0xA9, 0x3B, 0xFF), (0.88, 0xCF, 0x7D, 0xFF), (1, 0xF3, 0xD6, 0xFF)];

    private readonly byte[] _icon;
    private readonly int _side;
    /// <summary>For every pixel of the icon how far the fire has to come to reach it.</summary>
    private readonly float[] _fuse;
    private readonly float[] _front, _fuel, _heat, _spare;
    private readonly float[] _glow, _glowSpare;
    private readonly int _glowWidth, _glowHeight;
    private readonly float[] _heap, _foot;
    private readonly double _ground, _middle, _spread;
    private double _finish = double.PositiveInfinity;

    /// <param name="icon">Square, B-G-R-A bytes with premultiplied alpha, top row first.</param>
    public IconFire(byte[] icon, int side)
    {
        (_icon, _side) = (icon, side);
        (Width, Height) = ((int)Math.Round(side * WidthInIcons), (int)Math.Round(side * HeightInIcons));
        (_fuse, _heat) = (new float[side * side], new float[Width * Height]);
        (_front, _fuel, _spare, _heap, _foot) = (new float[Width], new float[Width], new float[Width], new float[Width], new float[Width]);
        (_glowWidth, _glowHeight) = (Math.Max(2, (Width + 3) / 4), Math.Max(2, (Height + 3) / 4));
        (_glow, _glowSpare) = (new float[_glowWidth * _glowHeight], new float[_glowWidth * _glowHeight]);

        // Many icons have empty edges. The fire starts where the picture does.
        int left = side, right = 0, top = side, bottom = 0;
        for (var i = 0; i < side * side; i++)
        {
            if (icon[i * 4 + 3] < 24) continue;
            (left, right) = (Math.Min(left, i % side), Math.Max(right, i % side));
            (top, bottom) = (Math.Min(top, i / side), Math.Max(bottom, i / side));
        }
        if (right < left) (left, right, top, bottom) = (0, side - 1, 0, side - 1);
        double high = bottom - top + 1;
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                double u = x / (double)side, v = y / (double)side;
                var ragged = 0.50 * Noise(3.2 * u, 3.2 * v, 21) + 0.30 * Noise(8 * u, 8 * v, 22) + 0.20 * Noise(21 * u, 21 * v, 23);
                _fuse[y * side + x] = (float)(0.70 * (bottom + 1 - y) / high + 0.30 * Math.Clamp(0.5 + (ragged - 0.5) * 1.9, 0, 1));
            }

        _ground = Math.Min(HeightInIcons - 0.06, Top + (bottom + 1.0) / side + 0.04);
        _middle = Left + (left + right + 1) / 2.0 / side;
        _spread = Math.Max(0.28, 0.48 * (right - left + 1) / side);
        for (var x = 0; x < Width; x++)
        {
            var across = ((x + 0.5) / side - _middle) / _spread;
            var round = Math.Max(0, 1 - across * across);
            _heap[x] = (float)(Math.Pow(round, 1.3) * (0.095 + 0.055 * Noise(4.5 * x / side, 0.5, 31) + 0.022 * Noise(15 * x / side, 0.5, 32) + 0.012 * Noise(48 * x / side, 0.5, 33)));
            _foot[x] = (float)(0.034 * Math.Sqrt(round) + 0.006 * (Noise(30 * x / side, 0.5, 34) - 0.5) * round);
        }
    }

    /// <summary>Of a frame, in pixels.</summary>
    public int Width { get; }
    public int Height { get; }

    /// <summary>Lets the fire have the rest of the icon.</summary>
    /// <param name="now">Seconds since it was lit.</param>
    public void Finish(double now) => _finish = Math.Min(_finish, Math.Max(now, Lighting * 0.6));

    /// <summary>Only the ash is left, and nothing moves any more.</summary>
    public bool IsOver(double now) => now >= _finish + Eating + Settling;

    /// <summary>How much of it was reached by the fire at that time.</summary>
    private double Reach(double now)
    {
        if (now <= 0) return Unlit;
        var lit = Unlit + (Waiting - Unlit) * EaseOut(now / Lighting);
        if (now <= _finish) return lit;
        var part = Math.Clamp((now - _finish) / Eating, 0, 1);
        return lit + (Eaten - lit) * (0.55 * part + 0.45 * part * part);
    }

    /// <summary>Draws the moment into a buffer of Width * Height * 4 bytes, B-G-R-A with premultiplied alpha.</summary>
    /// <param name="now">Seconds since it was lit; 0 shows the icon as it is, infinity the ash.</param>
    public void Draw(double now, byte[] frame)
    {
        if (double.IsPositiveInfinity(now)) { Finish(0); now = _finish + Eating + Settling; }
        var reach = Reach(now);
        // It flares up as soon as it may have everything.
        var fire = Smooth(0, Lighting * 0.7, now) * (1 + 0.30 * Smooth(0, 0.4, now - _finish)) * (1 - Smooth(0.72, 1.02, (now - _finish) / Eating));
        var embers = 1 - Smooth(Eating * 0.9, Eating + Settling, now - _finish);
        Array.Clear(frame);
        MeasureIcon(reach);
        if (fire > 0) { Heat(now, fire); Glow(frame, fire); }
        DrawIcon(reach, frame);
        DrawHeap(now, Smooth(0.10, 1.05, (now - _finish) / (Eating + 0.25)), embers, frame);
        DrawFlakes(now, frame);
        if (fire > 0) DrawFlames(frame);
        DrawSparks(now, frame);
    }

    // ---- What is on fire -------------------------------------------------------------------------

    /// <summary>For every column where the lowest bit of the icon is, on which the flames stand, and whether there is enough left to burn.</summary>
    private void MeasureIcon(double reach)
    {
        Array.Clear(_front);
        Array.Clear(_fuel);
        int left = (int)(Left * _side), top = (int)(Top * _side);
        for (var x = 0; x < _side; x++)
        {
            var count = 0;
            for (var y = _side - 1; y >= 0; y--)
            {
                if (_icon[(y * _side + x) * 4 + 3] < 24 || _fuse[y * _side + x] < reach) continue;
                if (count++ == 0) _front[left + x] = top + y;
            }
            _fuel[left + x] = Math.Min(1, count / (0.14f * _side));
        }
        // Flames stand on a soft line: each spot also burns with what its neighbours have.
        for (var x = 0; x < Width; x++) _front[x] *= _fuel[x];
        for (var pass = 0; pass < 2; pass++) { Blur(_front, _side / 14); Blur(_fuel, _side / 14); }
        var last = 0f;
        for (var x = 0; x < Width; x++) _front[x] = last = _fuel[x] > 0.001f ? _front[x] / _fuel[x] : last;
        for (var x = Width - 1; x >= 0; x--) _front[x] = last = _fuel[x] > 0.001f || _front[x] > 0 ? _front[x] : last;
    }

    private void Blur(float[] line, int radius)
    {
        var sum = 0f;
        for (var x = -radius; x < line.Length; x++)
        {
            if (x + radius < line.Length) sum += line[x + radius];
            if (x - radius - 1 >= 0) sum -= line[x - radius - 1];
            if (x >= 0) _spare[x] = Math.Max(0, sum) / (2 * radius + 1);
        }
        _spare.CopyTo(line, 0);
    }

    private void Heat(double now, double fire)
    {
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                _heat[y * Width + x] = 0;
                double u = (x + 0.5) / _side, v = (y + 0.5) / _side;
                // The higher, the more they sway.
                var (front, fuel) = At(x);
                var over = Math.Clamp(front - v, 0, 0.7);
                u += (Noise(1.9 * u + 7, 2.1 * v + 1.9 * now, 11) - 0.5) * 0.62 * over + (Noise(5.5 * u, 5 * v + 3.4 * now, 13) - 0.5) * 0.20 * over;
                (front, fuel) = At(u * _side - 0.5);
                var above = front - v;
                if (fuel < 0.02 || above < -0.02) continue;
                // Tongues: side by side some are tall and some are low, and they change places.
                var tongue = 0.55 * Noise(5.0 * u, 1.5 * now, 12) + 0.45 * Noise(10.5 * u + 0.6 * now, 2.6 * now, 14);
                var tall = (0.16 + 1.15 * Math.Pow(tongue, 1.8)) * fire * Math.Sqrt(fuel);
                var h = Math.Max(0, above) / Math.Max(0.02, tall);
                if (h > 1.1) continue;
                var ny = v + 1.35 * now;
                var n = 0.55 * Noise(6.5 * u, 3.4 * ny, 1) + 0.30 * Noise(14 * u + 3, 7.5 * ny, 2) + 0.15 * Noise(29 * u + 5, 16 * ny, 3);
                n = Math.Clamp(0.5 + (n - 0.5) * 1.7, 0, 1);
                var heat = 1.20 - 0.75 * h - (1 - n) * (0.55 + 0.75 * h);
                _heat[y * Width + x] = (float)Math.Clamp(heat * Smooth(-0.02, 0.05, above) * Smooth(1.1, 0.75, h) * Smooth(0.02, 0.5, fuel), 0, 1);
            }

        (double Front, double Fuel) At(double x)
        {
            x = Math.Clamp(x, 0, Width - 1.001);
            var i = (int)x;
            return (Mix(_front[i], _front[i + 1], x - i) / _side, Mix(_fuel[i], _fuel[i + 1], x - i));
        }
    }

    // ---- Layers ----------------------------------------------------------------------------------

    private void Glow(byte[] frame, double fire)
    {
        Array.Clear(_glow);
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                _glow[y / 4 * _glowWidth + x / 4] += _heat[y * Width + x] / 16;
        for (var pass = 0; pass < 3; pass++)
        {
            Spread(_glow, _glowSpare, 1, _glowWidth);
            Spread(_glowSpare, _glow, _glowWidth, 1);
        }
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
            {
                double gx = Math.Clamp((x - 1.5) / 4, 0, _glowWidth - 1.001), gy = Math.Clamp((y - 1.5) / 4, 0, _glowHeight - 1.001);
                int ix = (int)gx, iy = (int)gy, at = iy * _glowWidth + ix;
                var light = Mix(Mix(_glow[at], _glow[at + 1], gx - ix), Mix(_glow[at + _glowWidth], _glow[at + _glowWidth + 1], gx - ix), gy - iy);
                // It has to be gone before the picture ends, or its edge would show.
                var edge = Math.Min(Math.Min(x, Width - 1 - x), Math.Min(y, Height - 1 - y)) / (0.16 * _side);
                Put(frame, y * Width + x, 0x86, 0x22, 0xF0, 0.62 * light * fire * Smooth(0, 1, edge));
            }

        void Spread(float[] from, float[] to, int step, int other)
        {
            const int radius = 2;
            int length = step == 1 ? _glowWidth : _glowHeight, lines = step == 1 ? _glowHeight : _glowWidth;
            for (var line = 0; line < lines; line++)
                for (var i = 0; i < length; i++)
                {
                    var sum = 0f;
                    for (var k = Math.Max(0, i - radius); k <= Math.Min(length - 1, i + radius); k++) sum += from[line * other + k * step];
                    to[line * other + i * step] = sum / (2 * radius + 1);
                }
        }
    }

    private void DrawIcon(double reach, byte[] frame)
    {
        int left = (int)(Left * _side), top = (int)(Top * _side);
        for (var y = 0; y < _side; y++)
            for (var x = 0; x < _side; x++)
            {
                var i = y * _side + x;
                var alpha = _icon[i * 4 + 3] / 255.0;
                if (alpha == 0) continue;
                var ahead = _fuse[i] - reach;
                var there = Smooth(-0.010, 0.006, ahead);
                if (there == 0) continue;
                // From the edge inwards: bright, purple, black, and the picture as it was.
                var rim = 1 - Smooth(0.006, 0.042, ahead);
                var ember = (1 - Smooth(0.02, 0.12, ahead)) * (0.55 + 0.45 * Noise(26.0 * x / _side, 26.0 * y / _side, 41));
                var charred = 1 - 0.86 * (1 - Smooth(0.05, 0.26, ahead));
                var (r, g, b) = Fire(0.50 + 0.42 * rim);
                var lit = Math.Max(rim, 0.75 * ember);
                double Channel(int c, double hot) => Mix(_icon[i * 4 + c] / Math.Max(alpha, 0.004) * charred, hot, lit);
                Put(frame, (top + y) * Width + left + x, Math.Min(255, Channel(2, r)), Math.Min(255, Channel(1, g)), Math.Min(255, Channel(0, b)), alpha * there);
            }
    }

    private void DrawFlames(byte[] frame)
    {
        for (var i = 0; i < _heat.Length; i++)
        {
            double heat = _heat[i];
            if (heat <= 0.02) continue;
            var (r, g, b) = Fire(0.30 + 0.72 * heat);
            Put(frame, i, r, g, b, 0.90 * Smooth(0.02, 0.50, heat));
        }
    }

    private void DrawHeap(double now, double grown, double embers, byte[] frame)
    {
        if (grown <= 0) return;
        var aside = _side / 14;
        for (var x = 0; x < Width; x++)
        {
            var high = _heap[x] * grown - 0.03 * (1 - grown); // small at first, not flat
            if (high < 0.004) continue;
            // It lies on the ground like a heap seen from slightly above, so its foot is round. The light comes from the left.
            double top = _ground - high, foot = _ground + _foot[x] * Math.Min(1, high * 25);
            var slope = Math.Clamp((_heap[Math.Min(Width - 1, x + aside)] - _heap[Math.Max(0, x - aside)]) * 14, -1, 1);
            for (var y = Math.Max(0, (int)(top * _side) - 1); y < Math.Min(Height, foot * _side + 1); y++)
            {
                double u = (x + 0.5) / _side, v = (y + 0.5) / _side;
                var cover = Math.Clamp((v - top) * _side + 0.5, 0, 1) * Math.Clamp((foot - v) * _side + 0.5, 0, 1);
                if (cover == 0) continue;
                var deep = (v - top) / (foot - top);
                // Flakes lie on each other: soft folds, fine grain, and a few light and black bits.
                var grain = 0.55 * (Noise(13 * u, 30 * v, 51) - 0.5) + 0.40 * (Noise(52 * u, 80 * v, 52) - 0.5);
                var bit = Noise(40 * u, 62 * v, 55);
                var grey = Math.Clamp(0.66 + 0.15 * slope * (1 - 0.6 * deep) - 0.36 * deep * deep + grain + 0.30 * Smooth(0.80, 0.92, bit) - 0.35 * (1 - Smooth(0.08, 0.20, bit)), 0, 1.3);
                double r = 58 + 132 * grey, g = 54 + 127 * grey, b = 66 + 134 * grey;
                var spot = Smooth(0.54, 0.78, Noise(15 * u, 21 * v, 53)) * (0.62 + 0.38 * Math.Sin(now * 5 + 9 * Noise(6 * u, 6 * v, 54))) * embers * Smooth(0.05, 0.35, deep) * Smooth(1, 0.8, deep);
                var (hr, hg, hb) = Fire(0.55 + 0.45 * spot);
                Put(frame, y * Width + x, Mix(r, hr, spot), Mix(g, hg, spot), Mix(b, hb, spot), cover);
            }
        }
    }

    /// <summary>Bits of ash that come loose where the fire is and sink to the heap.</summary>
    private void DrawFlakes(double now, byte[] frame)
    {
        if (now < _finish) return;
        for (var i = 0; i < Flakes; i++)
        {
            var start = _finish + Eating * (0.04 + 0.90 * (i + Hash(i * 37, 1, 61)) / Flakes);
            var age = now - start;
            if (age < 0) continue;
            var from = Top + (_ground - Top - 0.05) * (1 - Math.Clamp(Reach(start), 0, 1));
            var x = _middle + (Hash(i * 37, 2, 61) - 0.5) * 1.7 * _spread * (1 - 0.35 * Math.Min(1, age)) + 0.035 * Math.Sin(age * 6 + i);
            var column = Math.Clamp((int)(x * _side), 0, Width - 1);
            var y = from + 0.10 * age + 1.1 * age * age;
            if (y > _ground - 0.8 * _heap[column]) continue;
            var grey = 95 + 85 * Hash(i * 37, 3, 61);
            var hot = Math.Max(0, 1 - age * 3.2);
            var (r, g, b) = Fire(0.7);
            Dot(frame, x, y, 0.005 + 0.012 * Hash(i * 37, 4, 61) * Hash(i * 37, 5, 61), Mix(grey, r, hot), Mix(grey - 5, g, hot), Mix(grey + 9, b, hot), 0.9 * Smooth(0, 0.08, age));
        }
    }

    private void DrawSparks(double now, byte[] frame)
    {
        for (var i = 0; i < Sparks; i++)
        {
            // Each rises again and again, every time on another way.
            var life = 0.65 + 0.6 * Hash(i, 1, 71);
            var turn = Math.Floor(now / life + Hash(i, 2, 71));
            var start = (turn - Hash(i, 2, 71)) * life;
            var part = (now - start) / life;
            // The last ones are out before the ash has settled.
            if (start < 0.15 || start > _finish + Eating * 0.75) continue;
            var seed = i + 131 * (int)turn;
            if (Hash(seed, 3, 71) > (start < _finish ? 0.45 : 1)) continue;
            var x = _middle + (Hash(seed, 4, 71) - 0.5) * 1.8 * _spread;
            var column = Math.Clamp((int)(x * _side), 0, Width - 1);
            var from = _ground - 0.05 - (_ground - Top - 0.05) * Math.Clamp(Reach(start), 0, 1);
            var up = EaseOut(part) * (0.28 + 0.42 * Hash(seed, 5, 71));
            x += 0.10 * Math.Sin(5 * part + 6 * Hash(seed, 6, 71)) * part;
            var light = Math.Min(1, part * 8) * (1 - part) * (0.75 + 0.25 * Math.Sin(now * 40 + i));
            var (r, g, b) = Fire(0.60 + 0.40 * (1 - part));
            Dot(frame, x, from - up, 0.005 + 0.012 * Hash(seed, 7, 71) * Hash(seed, 8, 71), r, g, b, Math.Min(1, 1.5 * light));
        }
    }

    // ---- Pixels ----------------------------------------------------------------------------------

    private void Dot(byte[] frame, double x, double y, double radius, double r, double g, double b, double alpha)
    {
        double cx = x * _side, cy = y * _side, size = Math.Max(0.7, radius * _side);
        for (var py = Math.Max(0, (int)(cy - size - 1)); py <= Math.Min(Height - 1, (int)(cy + size + 1)); py++)
            for (var px = Math.Max(0, (int)(cx - size - 1)); px <= Math.Min(Width - 1, (int)(cx + size + 1)); px++)
            {
                double dx = px + 0.5 - cx, dy = py + 0.5 - cy;
                Put(frame, py * Width + px, r, g, b, alpha * Math.Clamp(size + 0.5 - Math.Sqrt(dx * dx + dy * dy), 0, 1));
            }
    }

    private static void Put(byte[] frame, int pixel, double r, double g, double b, double alpha)
    {
        if (alpha <= 0) return;
        var i = pixel * 4;
        var rest = 1 - alpha;
        frame[i] = (byte)(b * alpha + frame[i] * rest + 0.5);
        frame[i + 1] = (byte)(g * alpha + frame[i + 1] * rest + 0.5);
        frame[i + 2] = (byte)(r * alpha + frame[i + 2] * rest + 0.5);
        frame[i + 3] = (byte)(255 * alpha + frame[i + 3] * rest + 0.5);
    }

    private static (double R, double G, double B) Fire(double heat)
    {
        heat = Math.Clamp(heat, 0, 1);
        var k = 1;
        while (Ramp[k].At < heat) k++;
        var (a, b) = (Ramp[k - 1], Ramp[k]);
        var part = (heat - a.At) / (b.At - a.At);
        return (Mix(a.R, b.R, part), Mix(a.G, b.G, part), Mix(a.B, b.B, part));
    }

    private static double Mix(double a, double b, double part) => a + (b - a) * part;

    private static double EaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    private static double Smooth(double from, double to, double value)
    {
        var t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Smooth noise from 0 to 1.</summary>
    private static double Noise(double x, double y, int seed)
    {
        int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
        double fx = x - ix, fy = y - iy;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        return Mix(Mix(Hash(ix, iy, seed), Hash(ix + 1, iy, seed), fx), Mix(Hash(ix, iy + 1, seed), Hash(ix + 1, iy + 1, seed), fx), fy);
    }

    private static double Hash(int x, int y, int seed)
    {
        var h = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 974711));
        h = unchecked((h ^ (h >> 13)) * 1274126177);
        h = unchecked((h ^ (h >> 16)) * 2246822519);
        return ((h ^ (h >> 15)) & 0xFFFFFF) / (double)0x1000000;
    }
}
