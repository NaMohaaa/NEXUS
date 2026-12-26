using System.Runtime.InteropServices;
using Nexus.Core.Model;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

public sealed partial class DesktopFlame
{
    private const double SizeDip = 96, MarginDip = 24;
    /// <summary>The picture is empty below the fire. Without that part the fire stands on the taskbar.</summary>
    private const double EmptyBelow = 0.10;

    /// <summary>Where the fire goes on the monitors that exist now: as close as possible to where the user put it, otherwise in a lower corner.</summary>
    /// <param name="left">In Arabic the desktop icons are on the right, so the fire starts on the left.</param>
    internal static RECT? Find(FlameSpot? spot, IReadOnlyList<Screen> screens, bool left)
    {
        if (screens.Count == 0) return null;
        if (spot is null)
        {
            // The main monitor is the one that begins at 0, 0.
            var main = screens.FirstOrDefault(s => s.Bounds is { Left: 0, Top: 0 }) ?? screens[0];
            int size = main.Scale(SizeDip), margin = main.Scale(MarginDip);
            return Keep(Square(left ? main.Work.Left + margin : main.Work.Right - margin - size, main.Work.Bottom, size), main);
        }
        // Its size depends on the monitor, so the corner decides which one that is. A damaged file can hold any number.
        const int far = 1 << 20;
        int x = Math.Clamp(spot.X, -far, far), y = Math.Clamp(spot.Y, -far, far);
        var screen = screens.MinBy(s => Distance(s))!;
        return Keep(Square(x, y, screen.Scale(SizeDip)), screen);

        long Distance(Screen s)
        {
            var half = s.Scale(SizeDip) / 2;
            long dx = Math.Max(Math.Max(s.Bounds.Left - (x + half), x + half - s.Bounds.Right), 0), dy = Math.Max(Math.Max(s.Bounds.Top - (y + half), y + half - s.Bounds.Bottom), 0);
            return dx * dx + dy * dy;
        }
    }

    private static RECT Square(int x, int y, int size) => new(x, y, x + size, y + size);

    private static RECT Keep(RECT rect, Screen screen) => MonitorLayout.Clamp(rect, screen.Work with { Bottom = screen.Work.Bottom + (int)(rect.Height * EmptyBelow) });

    /// <summary>Whether one window hides all of it, as a maximised or full-screen one does.</summary>
    private static bool IsCovered(nint window)
    {
        if (!GetWindowRect(window, out var ours)) return false;
        // Its empty foot hangs over the edge of the work area, and lower than a maximised window does.
        ours.Bottom -= (int)(ours.Height * EmptyBelow);
        var front = GetForegroundWindow();
        var steps = 0;
        for (var w = GetWindow(window, GW_HWNDPREV); w != 0 && steps < 5000; w = GetWindow(w, GW_HWNDPREV), steps++)
        {
            if (!IsWindowVisible(w) || !GetWindowRect(w, out var r) || r.Left > ours.Left || r.Top > ours.Top || r.Right < ours.Right || r.Bottom < ours.Bottom) continue;
            const uint cloaked = 14;
            if (IsIconic(w) || CanShineThrough(GetWindowLongW(w, GWL_STYLE), GetWindowLongW(w, GWL_EXSTYLE), w == front)) continue;
            // On another virtual desktop, or an app that Windows has put to sleep.
            if (DwmGetWindowAttribute(w, cloaked, out var hidden, sizeof(int)) >= 0 && hidden != 0) continue;
            return true;
        }
        return false;
    }

    /// <summary>The bars of games and recorders for example, which lie over everything.</summary>
    internal static bool CanShineThrough(int style, int extended, bool isFront)
    {
        if ((extended & (WS_EX_LAYERED | WS_EX_TRANSPARENT)) != 0) return true;
        // Browsers and Store apps draw like such a bar does, but have a title or are in front while they fill the screen.
        return (extended & WS_EX_NOREDIRECTIONBITMAP) != 0 && ((extended & WS_EX_TOPMOST) != 0 || ((style & WS_CAPTION) != WS_CAPTION && !isFront));
    }

    private const int WS_CAPTION = 0xC00000;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOREDIRECTIONBITMAP = 0x200000, WS_EX_NOACTIVATE = 0x8000000;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint window, uint attribute, out int value, int size);
}
