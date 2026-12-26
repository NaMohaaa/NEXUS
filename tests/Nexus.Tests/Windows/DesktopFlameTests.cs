using Nexus.Core.Model;
using Nexus.Windows.Integration;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Tests.WindowsModule;

public sealed class DesktopFlameTests
{
    private static readonly Screen Main = new(@"\\.\DISPLAY1", new RECT(0, 0, 1920, 1080), new RECT(0, 0, 1920, 1032), 96);
    private static readonly Screen Large = new(@"\\.\DISPLAY2", new RECT(1920, -200, 1920 + 3840, 1960), new RECT(1920, -200, 1920 + 3840, 1888), 192);

    [Fact]
    public void It_starts_in_a_lower_corner_of_the_main_monitor_with_its_foot_on_the_taskbar()
    {
        var place = DesktopFlame.Find(null, [Large, Main], left: false)!.Value;
        Assert.Equal(new RECT(1920 - 24 - 96, 1032 + 9 - 96, 1920 - 24, 1032 + 9), place);
        Assert.Equal(24, DesktopFlame.Find(null, [Large, Main], left: true)!.Value.Left);
        Assert.Null(DesktopFlame.Find(null, [], left: false));
    }

    [Fact]
    public void It_stays_where_the_user_put_it_in_the_size_of_that_monitor()
    {
        Assert.Equal(new RECT(300, 400, 396, 496), DesktopFlame.Find(new FlameSpot(300, 400), [Main, Large], false));
        Assert.Equal(new RECT(3000, -100, 3192, 92), DesktopFlame.Find(new FlameSpot(3000, -100), [Main, Large], false));
    }

    [Theory]
    [InlineData(3000, 500), InlineData(-900, -900), InlineData(int.MaxValue, int.MinValue), InlineData(int.MinValue, int.MaxValue), InlineData(1900, 1070)]
    public void It_comes_back_onto_a_monitor_that_exists(int x, int y)
    {
        var place = DesktopFlame.Find(new FlameSpot(x, y), [Main], false)!.Value;
        Assert.Equal((96, 96), (place.Width, place.Height));
        Assert.True(place.Left >= 0 && place.Right <= 1920 && place.Top >= 0 && place.Bottom <= 1041, place.ToString());
    }

    [Theory]
    [InlineData(0xC00000, 0x200000, false, false)] // a maximised browser
    [InlineData(0, 0x200000, true, false)] // its full-screen video
    [InlineData(0, 0x200000, false, true)]
    [InlineData(0xC00000, 0x200008, true, true)] // the bar of a game, always on top
    [InlineData(0xC00000, 0x80000, true, true)]
    [InlineData(0, 0, false, false)] // a game
    public void Only_windows_nothing_shines_through_let_it_rest(int style, int extended, bool isFront, bool shines) => Assert.Equal(shines, DesktopFlame.CanShineThrough(style, extended, isFront));

    [Fact]
    public void The_processor_is_busy_when_it_is_not_idle()
    {
        // The time in the kernel includes the idle time.
        Assert.Equal(0.25, PcLoad.Busy(idle: 75, kernel: 80, user: 20), 6);
        Assert.Equal(0, PcLoad.Busy(100, 100, 0));
        Assert.Equal(1, PcLoad.Busy(0, 30, 70));
        Assert.Equal(0, PcLoad.Busy(0, 0, 0));
        Assert.Equal(0, PcLoad.Busy(120, 100, 0));
    }

    [Fact]
    public async Task The_load_is_measured_only_while_somebody_follows_it()
    {
        Assert.Null(PcLoad.Current);
        var first = PcLoad.Follow();
        var second = PcLoad.Follow();
        Assert.True(await Wait.For(() => PcLoad.Current is not null));
        Assert.InRange(PcLoad.Current!.Highest, 0, 1);
        first.Dispose();
        first.Dispose();
        Assert.NotNull(PcLoad.Current);
        second.Dispose();
        Assert.Null(PcLoad.Current);
    }
}
