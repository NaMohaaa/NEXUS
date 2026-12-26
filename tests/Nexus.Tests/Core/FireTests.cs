using System.IO.Compression;
using System.Reflection;
using Nexus.Core.Fire;

namespace Nexus.Tests.CoreServices;

public sealed class FireTests
{
    private static readonly string Real = Path.Combine(typeof(FireTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "Sources").Value!, "Nexus.App", "Assets", "nara.fire");

    [Fact]
    public void The_film_of_NaRa_burns_higher_and_brighter_with_its_strength()
    {
        var film = FireFilm.Open(Real);
        Assert.Same(film, FireFilm.Open(Real));
        Assert.Equal((2, 48, 80), (film.Strengths, film.Frames, film.Side));

        foreach (var side in (int[])[26, 39, 56, 96, 192])
        {
            var painter = new FirePainter(film, side, plate: false);
            var pixels = new uint[side * side];
            long Light(double strength)
            {
                long sum = 0;
                for (var i = 0; i < 6; i++)
                {
                    Assert.True(painter.Paint(pixels, i / 6.0, strength));
                    // Premultiplied: no channel may be brighter than the pixel is opaque.
                    Assert.All(pixels, p => Assert.True((p >> 16 & 255) <= p >> 24 && (p >> 8 & 255) <= p >> 24 && (p & 255) <= p >> 24));
                    sum += pixels.Sum(p => p >> 24);
                }
                return sum;
            }
            long calm = Light(0), normal = Light(0.5), wild = Light(1);
            Assert.True(calm < normal * 0.8 && normal * 1.2 < wild, $"{side}: {calm}, {normal}, {wild}");
        }
    }

    [Fact]
    public void The_same_picture_is_painted_once()
    {
        var painter = new FirePainter(FireFilm.Open(Real), 26, plate: true);
        var pixels = new uint[26 * 26];
        Assert.True(painter.Paint(pixels, 0.5, 0.5));
        Assert.False(painter.Paint(pixels, 0.501, 0.501));
        Assert.True(painter.Paint(pixels, 0.53, 0.5));
        Assert.True(painter.Paint(pixels, 0.53, 0.6));
        // The loop goes on after 1 with its first frame.
        Assert.True(painter.Paint(pixels, 1, 0.6));
        Assert.False(painter.Paint(pixels, 0, 0.6));
    }

    [Fact]
    public void The_plate_is_opaque_except_for_its_round_corners()
    {
        var painter = new FirePainter(FireFilm.Open(Real), 40, plate: true);
        var pixels = new uint[40 * 40];
        painter.Paint(pixels, 0, 1);
        foreach (var corner in (int[])[0, 39, 39 * 40, 40 * 40 - 1]) Assert.Equal(0u, pixels[corner]);
        foreach (var side in (int[])[20, 20 * 40, 20 * 40 + 39, 39 * 40 + 20, 20 * 40 + 20]) Assert.Equal(255u, pixels[side] >> 24);
    }

    [Theory]
    [InlineData(new byte[0]), InlineData(new byte[] { 1, 2, 48 }), InlineData(new byte[] { 2, 2, 48, 80 }), InlineData(new byte[] { 1, 0, 48, 80 }), InlineData(new byte[] { 1, 200, 200, 80 })]
    [InlineData(new byte[] { 1, 2, 48, 1 }), InlineData(new byte[] { 1, 1, 1, 4 }), InlineData(new byte[] { 1, 1, 1, 4, 9, 9, 9, 9 })]
    public void Something_else_is_not_a_film(byte[] file) => Assert.Throws<InvalidDataException>(() => FireFilm.Read(new MemoryStream(file)));

    [Fact]
    public void A_film_may_have_one_strength_and_any_size()
    {
        using var file = new MemoryStream();
        file.Write([1, 1, 1, 4]);
        using (var packed = new ZLibStream(file, CompressionLevel.Fastest, leaveOpen: true)) packed.Write(new byte[768 + 16]);
        file.Position = 0;
        var film = FireFilm.Read(file);
        var pixels = new uint[100];
        Assert.True(new FirePainter(film, 10, plate: false).Paint(pixels, -0.1, 2));
        Assert.All(pixels, p => Assert.Equal(0u, p));
        Assert.True(new FirePainter(film, 1, plate: true).Paint(pixels, 0, 0));
    }
}
