using System.ComponentModel;
using System.Runtime.InteropServices;
using Nexus.Core;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>
/// Keeps a window directly above the desktop and below everything else, like desktop icons. Create and dispose it on
/// the window's own thread; disposing lets the window behave normally again.
/// </summary>
public sealed class BottomMostWindow : IDisposable
{
    private const nuint SubclassId = 0x4E58, RecheckTimer = 0x4E59;
    private const uint RecheckMs = 200;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0;
    private const nint SC_MINIMIZE = 0xF020, SIZE_MINIMIZED = 1;
    private const uint KeepPlace = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;

    private readonly nint _window;
    private readonly Func<nint> _findDesktop;
    // Windows holds only raw pointers to these.
    private readonly SubclassProc _procedure;
    private readonly WinEventProc _foregroundChanged;
    private nint _hook;
    private nint _insertAfter = HWND_BOTTOM;
    private bool _raised, _overTaskbar, _disposed;

    public BottomMostWindow(nint hwnd) : this(hwnd, FindDesktop) { }

    /// <param name="findDesktop">Returns the window that is the desktop; replaced in tests.</param>
    internal BottomMostWindow(nint hwnd, Func<nint> findDesktop)
    {
        _window = hwnd;
        _findDesktop = findDesktop;
        _procedure = Procedure;
        _foregroundChanged = (_, _, _, _, _, _, _) => FollowDesktop();
        if (!SetWindowSubclass(hwnd, Marshal.GetFunctionPointerForDelegate(_procedure), SubclassId, 0))
            throw new Win32Exception("The window belongs to another thread or no longer exists");
        // "Show desktop" changes the active window, which is the only notice of it that Windows gives.
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, Marshal.GetFunctionPointerForDelegate(_foregroundChanged), 0, 0, WINEVENT_OUTOFCONTEXT);
        if (_hook == 0) Log.Warn("The desktop window cannot follow \"Show desktop\"");
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, KeepPlace);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hook != 0) UnhookWinEvent(_hook);
        _hook = 0;
        KillTimer(_window, RecheckTimer);
        RemoveWindowSubclass(_window, Marshal.GetFunctionPointerForDelegate(_procedure), SubclassId);
        GC.KeepAlive(_foregroundChanged);
    }

    private unsafe nint Procedure(nint window, uint message, nint wParam, nint lParam, nuint id, nint data)
    {
        switch (message)
        {
            case WM_WINDOWPOSCHANGING:
                var position = (WINDOWPOS*)lParam;
                if (_raised && (position->Flags & SWP_NOZORDER) != 0)
                {
                    // Only moved or resized while the desktop is raised: the bottom is behind the desktop now.
                    position->Flags |= SWP_NOOWNERZORDER;
                    break;
                }
                // Every attempt to reorder the window, including the one that comes with activating it, is redirected.
                position->InsertAfter = _insertAfter;
                // Without NOOWNERZORDER our own menus and dialogs would be pulled down as well.
                position->Flags = (position->Flags & ~SWP_NOZORDER) | SWP_NOOWNERZORDER;
                break;
            case WM_SYSCOMMAND when (wParam & 0xFFF0) == SC_MINIMIZE:
                return 0;
            case WM_SIZE when wParam == SIZE_MINIMIZED:
                // "Minimise all" does not ask first. Restoring has to wait until this change is complete.
                ShowWindowAsync(window, SW_SHOWNOACTIVATE);
                break;
            case WM_TIMER when (nuint)wParam == RecheckTimer:
                KillTimer(window, RecheckTimer);
                PlaceAboveDesktop();
                return 0;
            case WM_NCDESTROY:
                Dispose();
                break;
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void FollowDesktop()
    {
        if (_disposed) return;
        try
        {
            PlaceAboveDesktop();
            // The desktop may be raised a moment after it became active.
            SetTimer(_window, RecheckTimer, RecheckMs, 0);
        }
        catch (Exception ex) { Log.Error("Following the desktop failed", ex); }
    }

    /// <summary>"Show desktop" does not minimise windows, it lifts the desktop over them. We go up with it and down again.</summary>
    internal void PlaceAboveDesktop()
    {
        var desktop = _findDesktop();
        if (desktop == 0 || desktop == _window) return;
        if (!IsAbove(_window, desktop))
        {
            // Directly above the desktop: below whatever else Windows keeps in front of it, such as the taskbar.
            Insert(GetWindow(desktop, GW_HWNDPREV));
            // Nobody may stand next to some windows of Windows itself, such as the one of the task switcher.
            _overTaskbar = false;
            if (!IsAbove(_window, desktop))
            {
                _overTaskbar = IsTopmost(desktop);
                Insert(_overTaskbar ? HWND_TOPMOST : HWND_TOP);
            }
            _raised = true;
        }
        else if (_raised && (_overTaskbar ? !IsTopmost(desktop) || !IsDirectlyAbove(_window, desktop, IsTopmost) : !IsDirectlyAbove(_window, desktop, _ => false)))
        {
            // The desktop went back down and left us between or over normal windows.
            _raised = _overTaskbar = false;
            if (IsTopmost(_window)) Insert(HWND_NOTOPMOST);
            Insert(HWND_BOTTOM);
        }
    }

    private void Insert(nint after)
    {
        _insertAfter = after;
        try { SetWindowPos(_window, after, 0, 0, 0, 0, KeepPlace); }
        finally { _insertAfter = HWND_BOTTOM; }
    }

    /// <summary>Walks up from the lower window. The list can change underneath us, hence the limit.</summary>
    private static bool IsAbove(nint upper, nint lower)
    {
        var steps = 0;
        for (var w = GetWindow(lower, GW_HWNDPREV); w != 0 && steps < 5000; w = GetWindow(w, GW_HWNDPREV), steps++)
            if (w == upper) return true;
        return false;
    }

    private static bool IsTopmost(nint window) => (GetWindowLongW(window, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;

    /// <summary>Only invisible windows in between, and those that do not count, such as the taskbar.</summary>
    private static bool IsDirectlyAbove(nint upper, nint lower, Func<nint, bool> ignore)
    {
        var steps = 0;
        for (var w = GetWindow(lower, GW_HWNDPREV); w != 0 && steps < 5000; w = GetWindow(w, GW_HWNDPREV), steps++)
        {
            if (w == upper) return true;
            if (IsWindowVisible(w) && !ignore(w)) return false;
        }
        return false;
    }

    private static nint FindDesktop() => DesktopIcons.FindHost(out _);
}
