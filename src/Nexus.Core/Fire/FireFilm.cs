using System.IO.Compression;

namespace Nexus.Core.Fire;

/// <summary>
/// The fire of NaRa as tools/make-fire.cs drew it: how hot every point is, for a loop of frames in several strengths. Heat instead of
/// pictures, because it stays sharp when it is enlarged before it gets its colors, and because two strengths can be mixed.
/// </summary>
public sealed class FireFilm
{
    private const int Version = 1, Colors = 256, HighestSide = 256, MostFrames = 120, MostStrengths = 8;
    private static readonly Lock Gate = new();
    private static WeakReference<FireFilm>? _shared;

    private readonly byte[] _heat;

    private FireFilm(int strengths, int frames, int side, byte[] ramp, byte[] heat) =>
        (Strengths, Frames, Side, Ramp, _heat) = (strengths, frames, side, ramp, heat);

    public int Strengths { get; }
    public int Frames { get; }
    public int Side { get; }

    /// <summary>Red, green and blue for each heat, from black to nearly white.</summary>
    internal byte[] Ramp { get; }

    /// <summary>Rows from top to bottom.</summary>
    internal ReadOnlySpan<byte> Frame(int strength, int frame) => _heat.AsSpan((strength * Frames + frame) * Side * Side, Side * Side);

    /// <summary>For flames so small that they would skip points of the large one, which flickers.</summary>
    internal FireFilm Halved()
    {
        var side = Side / 2;
        var heat = new byte[Strengths * Frames * side * side];
        for (int frame = 0, to = 0; frame < Strengths * Frames; frame++)
        {
            var from = _heat.AsSpan(frame * Side * Side, Side * Side);
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                {
                    var at = 2 * (y * Side + x);
                    heat[to++] = (byte)((from[at] + from[at + 1] + from[at + Side] + from[at + Side + 1] + 2) / 4);
                }
        }
        return new FireFilm(Strengths, Frames, side, Ramp, heat);
    }

    /// <summary>The same film for every flame, for as long as one of them keeps it.</summary>
    public static FireFilm Open(string path)
    {
        lock (Gate)
        {
            if (_shared is not null && _shared.TryGetTarget(out var film)) return film;
            using var file = File.OpenRead(path);
            film = Read(file);
            _shared = new WeakReference<FireFilm>(film);
            return film;
        }
    }

    /// <exception cref="InvalidDataException">It is not such a film, or an incomplete one.</exception>
    public static FireFilm Read(Stream file)
    {
        Span<byte> head = stackalloc byte[4];
        if (file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || head[0] != Version) throw new InvalidDataException("Not a film of fire");
        int strengths = head[1], frames = head[2], side = head[3];
        if (strengths is 0 or > MostStrengths || frames is 0 or > MostFrames || side is < 4 or > HighestSide) throw new InvalidDataException("A film of impossible size");

        var ramp = new byte[Colors * 3];
        var heat = new byte[strengths * frames * side * side];
        try
        {
            using var packed = new ZLibStream(file, CompressionMode.Decompress);
            packed.ReadExactly(ramp);
            packed.ReadExactly(heat);
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("The film ends too early", ex); }

        // Stored as differences to the mean of the neighbours left and above.
        for (var frame = 0; frame < heat.Length; frame += side * side)
            for (var at = 0; at < side * side; at++)
            {
                int left = at % side > 0 ? heat[frame + at - 1] : 0, above = at >= side ? heat[frame + at - side] : 0;
                heat[frame + at] += (byte)((left + above) / 2);
            }
        return new FireFilm(strengths, frames, side, ramp, heat);
    }
}
