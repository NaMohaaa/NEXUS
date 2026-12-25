using Nexus.Windows.Integration;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Tests.WindowsModule;

public class MonitorLayoutTests
{
    private const int Taskbar = 48;

    private static Screen At(string name, int x, int y, int width, int height, int dpi = 96) =>
        new(name, new(x, y, x + width, y + height), new(x, y, x + width, y + height - Taskbar), dpi);

    private static readonly Screen Main = At("D1", 0, 0, 2560, 1440), Portrait = At("D2", 2560, -952, 1440, 2560), Left = At("D3", -1920, 360, 1920, 1080);
    private static readonly Screen[] All = [Main, Portrait, Left];

    private static RECT Box(int x, int y, int width, int height) => new(x, y, x + width, y + height);

    private static void AssertInside(RECT rect, Screen screen) =>
        Assert.True(rect.Left >= screen.Work.Left && rect.Top >= screen.Work.Top && rect.Right <= screen.Work.Right && rect.Bottom <= screen.Work.Bottom, $"{rect} is not inside {screen.Work}");

    [Theory]
    [InlineData(100, 100, "D1")]
    [InlineData(-1800, 500, "D3")]
    [InlineData(2700, -900, "D2")]
    // The invisible resize border of a window at the screen edge lies outside the monitor.
    [InlineData(-7, 0, "D1")]
    public void Visible_windows_stay_exactly_where_they_were(int x, int y, string monitor) =>
        Assert.Equal(Box(x, y, 1100, 700), MonitorLayout.Restore(Box(x, y, 1100, 700), 96, monitor, All));

    [Fact]
    public void A_window_of_an_unplugged_monitor_moves_to_the_nearest_one()
    {
        var saved = Box(-1800, 500, 1100, 700);
        var restored = MonitorLayout.Restore(saved, 96, "D3", [Main, Portrait]);
        AssertInside(restored, Main);
        Assert.Equal((1100, 700), (restored.Width, restored.Height));
        AssertInside(MonitorLayout.Restore(Box(2700, -900, 1100, 700), 96, "D2", [Main, Left]), Main);
    }

    [Fact]
    public void A_window_mostly_off_screen_is_pulled_in()
    {
        AssertInside(MonitorLayout.Restore(Box(100, 1300, 1100, 700), 96, "D1", All), Main);
        // Fully visible except for the title bar, which is what the mouse needs.
        AssertInside(MonitorLayout.Restore(Box(100, -200, 1100, 700), 96, "D1", All), Main);
    }

    [Fact]
    public void A_window_larger_than_the_monitor_is_made_to_fit()
    {
        var restored = MonitorLayout.Restore(Box(5000, 5000, 4000, 3000), 96, "D1", All);
        Assert.Equal(Main.Work, restored);
    }

    [Fact]
    public void Size_follows_the_scaling_of_the_monitor()
    {
        var scaled = At("D1", 0, 0, 3840, 2160, dpi: 144);
        var restored = MonitorLayout.Restore(Box(100, 100, 1000, 600), 96, "D1", [scaled]);
        Assert.Equal(Box(100, 100, 1500, 900), restored);
        var back = MonitorLayout.Restore(restored, 144, "D1", [Main]);
        Assert.Equal(Box(100, 100, 1000, 600), back);
    }

    [Fact]
    public void A_maximised_window_returns_to_its_own_monitor()
    {
        // Its normal position is still on the main monitor, but it was maximised on the left one.
        AssertInside(MonitorLayout.Restore(Box(200, 200, 1000, 600), 96, "D3", All, mustBeOnMonitor: true), Left);
        Assert.Equal(Box(200, 200, 1000, 600), MonitorLayout.Restore(Box(200, 200, 1000, 600), 96, "D3", All));
    }

    [Fact]
    public void Centres_with_a_vertical_bias()
    {
        Assert.Equal(Box(780, 446, 1000, 500), MonitorLayout.Centre(Main, 1000, 500, 0.5));
        Assert.Equal(Main.Work.Top, MonitorLayout.Centre(Main, 1000, 500, 0).Top);
        Assert.Equal(Box(2560 + 220, -952 + 604, 1000, 500), MonitorLayout.Centre(Portrait, 1000, 500, 0.3));
        var wide = MonitorLayout.Centre(Portrait, 3000, 500, 0.5);
        Assert.Equal((Portrait.Work.Left, Portrait.Work.Right), (wide.Left, wide.Right));
        Assert.Equal(1500, MonitorLayout.Centre(At("X", 0, 0, 3840, 2160, 144), 1000, 500, 0.5).Width);
    }

    [Fact]
    public void The_smallest_window_grows_with_the_scaling_but_always_fits()
    {
        Assert.Equal((620, 460), MonitorLayout.FittingSize(Main, 620, 460));
        Assert.Equal((930, 690), MonitorLayout.FittingSize(At("X", 0, 0, 1920, 1080, 144), 620, 460));
        // A 1366 x 768 laptop set to 175 %.
        Assert.Equal((1085, 768 - Taskbar), MonitorLayout.FittingSize(At("X", 0, 0, 1366, 768, 168), 620, 460));
    }

    [Theory]
    [InlineData(1366, 768, 96)]
    [InlineData(1920, 1080, 144)]
    [InlineData(1366, 768, 144)]
    [InlineData(1280, 720, 120)]
    public void The_first_window_and_the_quick_search_fit_small_screens(int width, int height, int dpi)
    {
        var small = At("X", 0, 0, width, height, dpi);
        AssertInside(MonitorLayout.Centre(small, 1240, 800, 0.5), small);
        AssertInside(MonitorLayout.Centre(small, 660, 486, 0.36), small);
    }

    [Fact, Trait("Category", "Machine")]
    public void Finds_the_monitors_of_this_PC()
    {
        var screens = MonitorLayout.Current();
        Assert.NotEmpty(screens);
        Assert.All(screens, s => Assert.True(s.Bounds.Width > 0 && s.Dpi >= 96 && s.Device.Length > 0));
    }
}
