using System.Runtime.InteropServices;
using Nexus.Core;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>Brings a window of ours to the front although another program is active.</summary>
public static unsafe partial class ForegroundHelper
{
    public static void Activate(nint hwnd)
    {
        if (!IsWindow(hwnd)) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        else if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_SHOW);

        // Enough right after a hotkey, a tray click, or when the other instance passed its rights on.
        SetForegroundWindow(hwnd);
        if (GetForegroundWindow() == hwnd) return;

        // Windows grants the foreground to the process that received the last input. An empty mouse event counts and does nothing.
        var nothing = new INPUT();
        _ = SendInput(1, &nothing, sizeof(INPUT));
        SetForegroundWindow(hwnd);
        if (GetForegroundWindow() == hwnd) return;

        // Last resort: share the input state of the active program for a moment. A hung program would hang us too.
        var active = GetForegroundWindow();
        if (active != 0 && !IsHungAppWindow(active))
        {
            var other = GetWindowThreadProcessId(active, out _);
            var own = GetCurrentThreadId();
            var attached = other != own && AttachThreadInput(own, other, true);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            if (attached) AttachThreadInput(own, other, false);
        }
        if (GetForegroundWindow() != hwnd) Log.Warn("Windows did not let NEXUS come to the front");
    }

    /// <summary>INPUT with its largest member, MOUSEINPUT. All zeros is a mouse event without movement or buttons.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        private readonly uint _alignment;
        public int X, Y;
        public uint Data, Flags, Time;
        public nint Extra;
    }

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, INPUT* inputs, int size);
}
