using Nexus.Core.Model;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>Remembers and restores window positions across monitors with different scaling. Call on the window's own thread.</summary>
public static class WindowPlacementHelper
{
    private const uint WPF_RESTORETOMAXIMIZED = 0x0002;

    /// <summary>Moves the buttons for closing and minimizing to the left, where they are in Arabic.</summary>
    public static void MirrorFrame(nint hwnd) => SetWindowLongW(hwnd, GWL_EXSTYLE, GetWindowLongW(hwnd, GWL_EXSTYLE) | WS_EX_LAYOUTRTL);

    /// <summary>The window's normal position, also while it is maximised or minimised. Null when it cannot be read.</summary>
    public static unsafe WindowPlacement? Capture(nint hwnd)
    {
        var placement = new WINDOWPLACEMENT { Length = sizeof(WINDOWPLACEMENT) };
        if (!GetWindowPlacement(hwnd, ref placement)) return null;
        var maximised = IsZoomed(hwnd) || (IsIconic(hwnd) && (placement.Flags & WPF_RESTORETOMAXIMIZED) != 0);
        var screen = MonitorLayout.Describe(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST));
        if (screen is null) return null;

        RECT rect;
        if (IsZoomed(hwnd) || IsIconic(hwnd))
        {
            // "Workspace coordinates": measured from the work area, so off by the taskbar when that is at the left or top.
            int x = screen.Work.Left - screen.Bounds.Left, y = screen.Work.Top - screen.Bounds.Top;
            var normal = placement.NormalPosition;
            rect = new RECT(normal.Left + x, normal.Top + y, normal.Right + x, normal.Bottom + y);
        }
        else if (!GetWindowRect(hwnd, out rect)) return null;
        if (rect.Width <= 0 || rect.Height <= 0) return null;
        return new WindowPlacement(rect.Left, rect.Top, rect.Width, rect.Height, maximised, screen.Device, screen.Dpi);
    }

    /// <summary>
    /// Puts the window back, or centres it on the monitor with the mouse pointer when nothing was saved. A hidden window
    /// stays hidden and opens maximised later if that was its state.
    /// </summary>
    public static void Apply(nint hwnd, WindowPlacement? saved, double defaultWidthDip, double defaultHeightDip)
    {
        if (saved is not { Width: > 0, Height: > 0 })
        {
            CenterOnCursorMonitor(hwnd, defaultWidthDip, defaultHeightDip, 0.5);
            return;
        }
        var screens = MonitorLayout.Current();
        if (screens.Count == 0) return;
        var rect = new RECT(saved.X, saved.Y, saved.X + saved.Width, saved.Y + saved.Height);
        Move(hwnd, MonitorLayout.Restore(rect, saved.Dpi, saved.Monitor, screens, saved.Maximized));
        if (saved.Maximized) Show(hwnd, SW_SHOWMAXIMIZED);
    }

    /// <summary>In physical pixels of the monitor the window is on, and never more than fits on it.</summary>
    public static (int Width, int Height)? MinimumSize(nint hwnd, double widthDip, double heightDip) =>
        MonitorLayout.Describe(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)) is { } screen ? MonitorLayout.FittingSize(screen, widthDip, heightDip) : null;

    /// <summary>False when the monitor the window was on has gone. Windows moves open windows then, but may leave hidden ones where they are.</summary>
    public static bool IsOnScreen(nint hwnd) => MonitorFromWindow(hwnd, MONITOR_DEFAULTTONULL) != 0;

    /// <param name="verticalBias">0 is the top of the monitor, 0.5 the middle, 1 the bottom.</param>
    public static void CenterOnCursorMonitor(nint hwnd, double widthDip, double heightDip, double verticalBias)
    {
        GetCursorPos(out var cursor);
        if (MonitorLayout.Describe(MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST)) is { } screen)
            Move(hwnd, MonitorLayout.Centre(screen, widthDip, heightDip, verticalBias));
    }

    private static void Move(nint hwnd, RECT rect)
    {
        // Moving a maximised or minimised window would not touch its normal position.
        if (IsZoomed(hwnd) || IsIconic(hwnd)) Show(hwnd, SW_SHOWNOACTIVATE);

        // Crossing to a monitor with other scaling makes the window resize itself in response; the second call, which
        // no longer crosses, has the last word.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            SetWindowPos(hwnd, 0, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            if (GetWindowRect(hwnd, out var now) && now == rect) return;
        }
    }

    /// <summary>
    /// Changes to a shown state, but keeps a hidden window hidden: Windows only knows "show maximised", so that happens
    /// cloaked, and the hidden window keeps the state for when it opens.
    /// </summary>
    private static void Show(nint hwnd, int command)
    {
        if (IsWindowVisible(hwnd))
        {
            ShowWindow(hwnd, command);
            return;
        }
        const uint cloak = 13;
        _ = DwmSetWindowAttribute(hwnd, cloak, 1, sizeof(int));
        var foreground = GetForegroundWindow();
        ShowWindow(hwnd, command);
        ShowWindow(hwnd, SW_HIDE);
        _ = DwmSetWindowAttribute(hwnd, cloak, 0, sizeof(int));
        if (foreground != 0 && GetForegroundWindow() != foreground) SetForegroundWindow(foreground);
    }
}
