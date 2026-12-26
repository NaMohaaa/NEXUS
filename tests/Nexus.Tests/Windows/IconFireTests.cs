using Nexus.Windows.Icons;

namespace Nexus.Tests.WindowsModule;

public sealed class IconFireTests
{
    private const int Side = 48;

    /// <summary>A green square with an empty edge.</summary>
    private static byte[] Icon()
    {
        var pixels = new byte[Side * Side * 4];
        for (var y = 6; y < Side - 6; y++)
            for (var x = 6; x < Side - 6; x++)
                (pixels[(y * Side + x) * 4 + 1], pixels[(y * Side + x) * 4 + 3]) = (200, 255);
        return pixels;
    }

    private static byte[] Draw(IconFire fire, double now)
    {
        var frame = new byte[fire.Width * fire.Height * 4];
        fire.Draw(now, frame);
        return frame;
    }

    private static int Green(byte[] frame) => Enumerable.Range(0, frame.Length / 4).Count(i => frame[i * 4 + 1] > 150 && frame[i * 4] < 40 && frame[i * 4 + 2] < 40);

    [Fact]
    public void Unlit_it_is_the_icon()
    {
        var fire = new IconFire(Icon(), Side);
        var frame = Draw(fire, 0);
        for (var y = 0; y < Side; y++)
            for (var x = 0; x < Side; x++)
                for (var c = 0; c < 4; c++) Assert.InRange(frame[((y + Side / 2) * fire.Width + x + Side / 4) * 4 + c] - Icon()[(y * Side + x) * 4 + c], -1, 1);
        Assert.Equal(36 * 36, Green(frame));
    }

    [Fact]
    public void It_waits_until_it_may_have_everything()
    {
        var fire = new IconFire(Icon(), Side);
        Assert.InRange(Green(Draw(fire, 2)), 300, 36 * 36 - 50);
        Assert.InRange(Green(Draw(fire, 600)), 300, 36 * 36 - 50);
        Assert.False(fire.IsOver(600));

        fire.Finish(600);
        fire.Finish(601); // asked again, it does not start again
        Assert.False(fire.IsOver(602));
        Assert.True(fire.IsOver(603));
        Assert.Equal(0, Green(Draw(fire, 602)));
    }

    [Fact]
    public void In_the_end_the_ash_lies_still()
    {
        var fire = new IconFire(Icon(), Side);
        fire.Finish(1);
        var end = 1.0;
        while (!fire.IsOver(end)) end += 0.01;
        var last = Draw(fire, end);
        Assert.Equal(last, Draw(fire, end + 5));
        Assert.Equal(last, Draw(new IconFire(Icon(), Side), double.PositiveInfinity));
        // On the ground, in the lower quarter, and there is some.
        Assert.All(last.Take(fire.Width * (fire.Height * 3 / 4) * 4), b => Assert.Equal(0, b));
        Assert.Contains(last, b => b != 0);
    }

    [Theory]
    [InlineData(1), InlineData(7), InlineData(128)]
    public void Any_size_and_an_empty_picture_are_fine(int side)
    {
        var fire = new IconFire(new byte[side * side * 4], side);
        fire.Finish(1);
        for (var t = 0.0; t < 4; t += 0.5) Draw(fire, t);
    }

    [Fact]
    public void Colours_never_exceed_their_alpha()
    {
        var fire = new IconFire(Icon(), Side);
        fire.Finish(0.8);
        foreach (var t in new[] { 0.4, 1.0, 1.7, 2.3 })
        {
            var frame = Draw(fire, t);
            for (var i = 0; i < frame.Length; i += 4) Assert.InRange(Math.Max(frame[i], Math.Max(frame[i + 1], frame[i + 2])), 0, frame[i + 3] + 2); // rounding
        }
    }
}
