using System.Runtime.InteropServices;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>One monitor in physical pixels of the virtual screen; coordinates may be negative.</summary>
/// <param name="Work">Bounds without the taskbar.</param>
internal sealed record Screen(string Device, RECT Bounds, RECT Work, int Dpi)
{
    public int Scale(double dip) => (int)Math.Round(dip * Dpi / 96);
}

/// <summary>Pure geometry of window positions, separate from the windows themselves so that monitor changes can be tested.</summary>
internal static unsafe class MonitorLayout
{
    /// <summary>How much of a window must be visible for its position to be kept as it is.</summary>
    private const double EnoughVisible = 0.6;

    public static List<Screen> Current()
    {
        var handles = new List<nint>();
        var state = GCHandle.Alloc(handles);
        try { EnumDisplayMonitors(0, 0, &Collect, GCHandle.ToIntPtr(state)); }
        finally { state.Free(); }
        return handles.Select(Describe).OfType<Screen>().ToList();
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint monitor, nint dc, nint rect, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(monitor);
        return 1;
    }

    public static Screen? Describe(nint monitor)
    {
        var info = new MONITORINFOEX { Size = sizeof(MONITORINFOEX) };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) return null;
        return new Screen(new string(info.Device), info.Monitor, info.Work, GetDpiForMonitor(monitor, 0, out var dpi, out _) >= 0 ? (int)dpi : 96);
    }

    /// <summary>Where a saved window goes on the monitors that exist now.</summary>
    /// <param name="mustBeOnMonitor">For maximised windows, which fill whatever monitor their normal position is on.</param>
    public static RECT Restore(RECT saved, int savedDpi, string? monitor, IReadOnlyList<Screen> screens, bool mustBeOnMonitor = false)
    {
        var named = screens.FirstOrDefault(s => string.Equals(s.Device, monitor, StringComparison.OrdinalIgnoreCase));
        var host = screens.MaxBy(s => Overlap(saved, s.Work))!;
        var visible = screens.Sum(s => Overlap(saved, s.Work));
        var area = Math.Max(1L, (long)saved.Width * saved.Height);

        var keep = visible >= area * EnoughVisible && TitleBarReachable(saved, screens) && !(mustBeOnMonitor && named is not null && named != host);
        var target = keep ? host : named ?? screens.MinBy(s => Distance(saved, s.Bounds))!;
        // The same window should look equally large on a monitor with other scaling.
        var ratio = savedDpi > 0 ? (double)target.Dpi / savedDpi : 1;
        if (keep && Math.Abs(ratio - 1) < 0.001) return saved;
        var (width, height) = ((int)Math.Round(saved.Width * ratio), (int)Math.Round(saved.Height * ratio));
        return Clamp(new RECT(saved.Left, saved.Top, saved.Left + width, saved.Top + height), target.Work);
    }

    /// <param name="verticalBias">0 puts the window at the top of the monitor, 0.5 in the middle.</param>
    public static RECT Centre(Screen screen, double widthDip, double heightDip, double verticalBias)
    {
        var (width, height) = FittingSize(screen, widthDip, heightDip);
        var left = screen.Work.Left + (screen.Work.Width - width) / 2;
        var top = screen.Work.Top + (int)Math.Round((screen.Work.Height - height) * Math.Clamp(verticalBias, 0, 1));
        return new RECT(left, top, left + width, top + height);
    }

    public static (int Width, int Height) FittingSize(Screen screen, double widthDip, double heightDip) =>
        (Math.Min(screen.Scale(widthDip), screen.Work.Width), Math.Min(screen.Scale(heightDip), screen.Work.Height));

    public static RECT Clamp(RECT rect, RECT area)
    {
        var width = Math.Min(rect.Width, area.Width);
        var height = Math.Min(rect.Height, area.Height);
        var left = Math.Clamp(rect.Left, area.Left, area.Right - width);
        var top = Math.Clamp(rect.Top, area.Top, area.Bottom - height);
        return new RECT(left, top, left + width, top + height);
    }

    /// <summary>A window whose title bar is off-screen cannot be moved back with the mouse.</summary>
    private static bool TitleBarReachable(RECT window, IReadOnlyList<Screen> screens)
    {
        const int barHeight = 32, grip = 100;
        return screens.Any(s =>
        {
            var bar = new RECT(window.Left, window.Top, window.Right, window.Top + s.Scale(barHeight));
            var width = Math.Min(bar.Right, s.Work.Right) - Math.Max(bar.Left, s.Work.Left);
            var height = Math.Min(bar.Bottom, s.Work.Bottom) - Math.Max(bar.Top, s.Work.Top);
            return width >= Math.Min(s.Scale(grip), window.Width) && height >= s.Scale(barHeight) / 2;
        });
    }

    internal static long Overlap(RECT a, RECT b)
    {
        long width = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left), height = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private static double Distance(RECT window, RECT screen)
    {
        double x = (window.Left + window.Right) / 2.0, y = (window.Top + window.Bottom) / 2.0;
        double dx = Math.Max(Math.Max(screen.Left - x, x - screen.Right), 0), dy = Math.Max(Math.Max(screen.Top - y, y - screen.Bottom), 0);
        return dx * dx + dy * dy;
    }
}
