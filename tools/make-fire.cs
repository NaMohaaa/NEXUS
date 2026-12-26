// Draws the picture of NaRa, purple fire on black, and writes it in every form it is needed in:
//   Assets\nara.fire     the moving one in the app, as heat in two strengths (read by Nexus.Core/Fire/FireFilm.cs)
//   Assets\nara.ico      for Windows, which only shows icons that stand still
//   docs\images\nara.gif the one for the page on GitHub
// Run it in the root folder of the project: dotnet run tools\make-fire.cs
#:property PublishAot=false
using System.IO.Compression;

const int Frames = 60, Hundredths = 4; // 2.4 seconds that end where they began
const double IconMoment = 0.49;        // where the loop starts, and what the icon shows
const int FilmFrames = 48, FilmSide = 80;

var assets = Path.Combine("src", "Nexus.App", "Assets");
if (!Directory.Exists(assets)) throw new DirectoryNotFoundException("Run this in the root folder of the project.");
Directory.CreateDirectory(Path.Combine("docs", "images"));

// The same flames at the same moments, only bigger and hotter, so that everything in between can be mixed. A calm fire is the normal one, made lower.
var normal = new Shape(Width: 1, Taper: 0.74, Heat: 0, Sparks: 9);
var wild = new Shape(Width: 1.25, Taper: 0.52, Heat: 0.17, Sparks: 22);

var ramp = Ramp((0, 0x000000), (0.10, 0x10001F), (0.30, 0x41088A), (0.52, 0x7D14EA), (0.72, 0xA93BFF), (0.88, 0xCF7DFF), (1, 0xF3D6FF));
WriteFilm(Path.Combine(assets, "nara.fire"), normal, wild);
WriteGif(Path.Combine("docs", "images", "nara.gif"), 256);
WriteIcon(Path.Combine(assets, "nara.ico"), 16, 20, 24, 32, 40, 48, 64, 96, 128, 256);

// ---- The fire ------------------------------------------------------------------------------------

// How hot it is at a point, 0 to 1. x runs from -1 to 1, y from 0 at the bottom to 1 at the top, t once through the loop.
static double Heat(double x, double y, double t, Shape shape)
{
    // The flames lick upwards: the noise scrolls through, each octave a whole number of its own periods, so the loop has no seam.
    var sway = (Noise(1.1 * x + 7, 2.2 * y - 4 * t, 4, 11) - 0.5) * 0.75 * y + 0.06 * Math.Sin(2 * Math.PI * (t + 0.6 * y)) * y;
    x += sway;
    var n = 0.46 * Noise(2.6 * x, 2.8 * y - 5 * t, 5, 1) + 0.33 * Noise(5.6 * x + 3, 5.4 * y - 11 * t, 11, 2) + 0.21 * Noise(11 * x + 5, 10 * y - 23 * t, 23, 3);
    n = Math.Clamp(0.5 + (n - 0.5) * 1.7, 0, 1);
    // A body that is round at the bottom and runs out into a point.
    var bottom = 0.13;
    var h = (y - bottom) / 0.85;
    if (h < -0.12) return 0;
    var width = 0.74 * shape.Width * Math.Sqrt(Math.Clamp((h + 0.10) / 0.22, 0, 1)) * Math.Pow(Math.Clamp(1 - h, 0, 1), shape.Taper);
    if (width <= 0) return 0;
    var across = Math.Abs(x) / width;
    var body = 1.22 + shape.Heat - across * across * 0.95 - 0.30 * Math.Max(0, h);
    // The higher, the more the noise tears it apart.
    var heat = body - (1 - n) * (0.72 + 0.95 * Math.Max(0, h));
    return Math.Clamp(heat * 0.94, 0, 1);
}

// Sparks: each rises once per loop on its own way and goes out.
static double Sparks(double x, double y, double t, Shape shape)
{
    var light = 0.0;
    for (var i = 0; i < shape.Sparks; i++)
    {
        var life = (t + Hash(i, 1, 90)) % 1;
        var sx = (Hash(i, 2, 90) - 0.5) * 0.9 + 0.13 * Math.Sin(2 * Math.PI * (life + Hash(i, 3, 90)));
        var sy = 0.30 + life * (0.45 + 0.25 * Hash(i, 4, 90));
        var size = 0.010 + 0.009 * Hash(i, 5, 90);
        var d = ((x - sx) * (x - sx) * 0.25 + (y - sy) * (y - sy)) / (size * size);
        light = Math.Max(light, Math.Exp(-d) * Math.Sin(Math.PI * life));
    }
    return light * 0.9;
}

// Smooth noise from 0 to 1 that repeats after "period" steps in y.
static double Noise(double x, double y, int period, int seed)
{
    int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
    double fx = x - ix, fy = y - iy;
    fx = fx * fx * fx * (fx * (fx * 6 - 15) + 10);
    fy = fy * fy * fy * (fy * (fy * 6 - 15) + 10);
    double At(int dx, int dy) => Hash(ix + dx, ((iy + dy) % period + period) % period, seed);
    var low = At(0, 0) + (At(1, 0) - At(0, 0)) * fx;
    var high = At(0, 1) + (At(1, 1) - At(0, 1)) * fx;
    return low + (high - low) * fy;
}

static double Hash(int x, int y, int seed)
{
    var h = unchecked((uint)(x * 374761393 + y * 668265263 + seed * 974711));
    h = unchecked((h ^ (h >> 13)) * 1274126177);
    h = unchecked((h ^ (h >> 16)) * 2246822519);
    return ((h ^ (h >> 15)) & 0xFFFFFF) / (double)0x1000000;
}

// One picture as heat, sampled several times per pixel. zoom > 1 brings the flame closer, for tiny icons.
static double[] Draw(int size, double t, double zoom, bool sparks, Shape shape)
{
    var picture = new double[size * size];
    var fine = size <= 48 ? 6 : size <= 128 ? 4 : 3;
    Parallel.For(0, size, row =>
    {
        for (var column = 0; column < size; column++)
        {
            var sum = 0.0;
            for (var i = 0; i < fine * fine; i++)
            {
                var x = ((column + (i % fine + 0.5) / fine) / size * 2 - 1) / zoom;
                var y = 0.5 + (0.5 - (row + (i / fine + 0.5) / fine) / size) / zoom;
                var heat = Heat(x, y, t, shape);
                sum += sparks ? Math.Max(heat, Sparks(x, y, t, shape)) : heat;
            }
            picture[row * size + column] = sum / (fine * fine);
        }
    });
    return picture;
}

static int[] Ramp(params (double At, int Color)[] stops)
{
    var colors = new int[256];
    for (var i = 0; i < 256; i++)
    {
        var at = i / 255.0;
        var k = 1;
        while (stops[k].At < at) k++;
        var part = (at - stops[k - 1].At) / (stops[k].At - stops[k - 1].At);
        int Channel(int shift) { double a = stops[k - 1].Color >> shift & 255, b = stops[k].Color >> shift & 255; return (int)Math.Round(a + (b - a) * part); }
        colors[i] = Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }
    return colors;
}

// ---- Files ---------------------------------------------------------------------------------------

// Four bytes (version, strengths, frames, side), then compressed: the 256 colors, and every strength, frame and row as heat from 0 to 255.
// Each byte is the difference to what its neighbours left and above suggest, which is small in something as soft as fire.
void WriteFilm(string path, params Shape[] strengths)
{
    using (var file = File.Create(path))
    {
        file.Write([1, (byte)strengths.Length, FilmFrames, FilmSide]);
        using var packed = new ZLibStream(file, CompressionLevel.SmallestSize);
        foreach (var c in ramp) packed.Write([(byte)(c >> 16), (byte)(c >> 8), (byte)c]);
        foreach (var shape in strengths)
            for (var i = 0; i < FilmFrames; i++)
            {
                var pixels = Draw(FilmSide, IconMoment + i / (double)FilmFrames, 1, sparks: true, shape).Select(h => (byte)Math.Round(h * 255)).ToArray();
                for (var at = 0; at < pixels.Length; at++)
                {
                    int left = at % FilmSide > 0 ? pixels[at - 1] : 0, above = at >= FilmSide ? pixels[at - FilmSide] : 0;
                    packed.WriteByte((byte)(pixels[at] - (left + above) / 2));
                }
            }
    }
    Console.WriteLine($"{path}: {new FileInfo(path).Length / 1024} KB");
}

// The ramp has 256 colours, which is what a GIF can hold: nothing is lost.
void WriteGif(string path, int size)
{
    using var file = new BinaryWriter(File.Create(path));
    file.Write("GIF89a"u8);
    file.Write((ushort)size); file.Write((ushort)size);
    file.Write((byte)0xF7); file.Write((byte)0); file.Write((byte)0);
    foreach (var c in ramp) { file.Write((byte)(c >> 16)); file.Write((byte)(c >> 8)); file.Write((byte)c); }
    file.Write([0x21, 0xFF, 0x0B, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0]); // for ever
    for (var i = 0; i < Frames; i++)
    {
        var pixels = Draw(size, IconMoment + i / (double)Frames, 1, sparks: true, normal).Select(h => (byte)Math.Round(h * 255)).ToArray();
        file.Write([0x21, 0xF9, 4, 0, Hundredths, 0, 0, 0]);
        file.Write((byte)0x2C); file.Write(0); file.Write((ushort)size); file.Write((ushort)size); file.Write((byte)0);
        file.Write((byte)8);
        var data = Lzw(pixels);
        for (var at = 0; at < data.Length; at += 255)
        {
            var part = data.AsSpan(at, Math.Min(255, data.Length - at));
            file.Write((byte)part.Length); file.Write(part);
        }
        file.Write((byte)0);
    }
    file.Write((byte)0x3B);
    Console.WriteLine($"{path}: {file.BaseStream.Length / 1024} KB");
}

static byte[] Lzw(byte[] pixels)
{
    const int clear = 256, end = 257;
    var output = new List<byte>(pixels.Length);
    int buffer = 0, bits = 0, width = 9, next = 258;
    var known = new Dictionary<int, int>();
    void Put(int code)
    {
        buffer |= code << bits;
        for (bits += width; bits >= 8; bits -= 8) { output.Add((byte)buffer); buffer >>= 8; }
    }
    Put(clear);
    int current = pixels[0];
    foreach (var pixel in pixels.AsSpan(1))
    {
        if (known.TryGetValue(current << 8 | pixel, out var longer)) { current = longer; continue; }
        Put(current);
        if (next < 4096)
        {
            known[current << 8 | pixel] = next++;
            if (next > 1 << width && width < 12) width++;
        }
        else { Put(clear); known.Clear(); (width, next) = (9, 258); }
        current = pixel;
    }
    Put(current); Put(end);
    if (bits > 0) output.Add((byte)buffer);
    return [.. output];
}

void WriteIcon(string path, params int[] sizes)
{
    var pictures = sizes.Select(IconPicture).ToArray();
    using var file = new BinaryWriter(File.Create(path));
    file.Write((ushort)0); file.Write((ushort)1); file.Write((ushort)sizes.Length);
    var offset = 6 + 16 * sizes.Length;
    for (var i = 0; i < sizes.Length; i++)
    {
        var side = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
        file.Write(side); file.Write(side); file.Write((ushort)0); file.Write((ushort)1); file.Write((ushort)32);
        file.Write(pictures[i].Length); file.Write(offset);
        offset += pictures[i].Length;
    }
    foreach (var picture in pictures) file.Write(picture);
    Console.WriteLine($"{path}: {file.BaseStream.Length / 1024} KB");
}

// A black plate with round corners. A thin purple edge separates it from a black taskbar.
byte[] IconPicture(int size)
{
    var small = size <= 32;
    var heat = Draw(size, IconMoment, small ? 1.05 : 1, sparks: !small, normal);
    var rows = new MemoryStream();
    double half = size / 2.0, radius = size * (small ? 0.20 : 0.23), edge = Math.Max(1, size * 0.012);
    for (var y = 0; y < size; y++)
    {
        rows.WriteByte(0);
        for (var x = 0; x < size; x++)
        {
            // Distance to the edge of the plate, negative inside.
            double dx = Math.Abs(x + 0.5 - half) - half + radius, dy = Math.Abs(y + 0.5 - half) - half + radius;
            var d = Math.Sqrt(Math.Pow(Math.Max(dx, 0), 2) + Math.Pow(Math.Max(dy, 0), 2)) + Math.Min(Math.Max(dx, dy), 0) - radius;
            var cover = Math.Clamp(0.5 - d, 0, 1);
            var rim = Math.Clamp(1 - Math.Abs(d + edge / 2 + 0.25) / edge, 0, 1) * 0.55;
            var color = ramp[(int)Math.Round(Math.Clamp(small ? heat[y * size + x] * 1.12 : heat[y * size + x], 0, 1) * 255)];
            byte Mix(int shift, int line) { var c = color >> shift & 255; return (byte)Math.Max(c, line * rim); }
            rows.Write([Mix(16, 0x7A), Mix(8, 0x18), Mix(0, 0xE0), (byte)Math.Round(cover * 255)]);
        }
    }
    var png = new MemoryStream();
    png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
    byte[] side = [0, 0, (byte)(size >> 8), (byte)size];
    Chunk(png, "IHDR"u8, [.. side, .. side, 8, 6, 0, 0, 0]);
    var packed = new MemoryStream();
    using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(rows.ToArray());
    Chunk(png, "IDAT"u8, packed.ToArray());
    Chunk(png, "IEND"u8, []);
    return png.ToArray();
}

static void Chunk(Stream file, ReadOnlySpan<byte> name, byte[] data)
{
    static byte[] Number(uint n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
    byte[] body = [.. name, .. data];
    file.Write(Number((uint)data.Length)); file.Write(body);
    var crc = 0xFFFFFFFFu;
    foreach (var b in body)
    {
        crc ^= b;
        for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320u : crc >> 1;
    }
    file.Write(Number(~crc));
}

/// <param name="Taper">Smaller keeps the flame wide further up.</param>
/// <param name="Heat">Added everywhere, so the bright core grows or shrinks.</param>
record Shape(double Width, double Taper, double Heat, int Sparks);
