using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Core.Fire;
using Nexus.Core.Model;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>
/// A small fire that stands on the desktop, behind every other window. A plain window on a thread of its own, because one of WinUI
/// cannot be transparent and would cost many times as much. All events are raised on that thread.
/// </summary>
public sealed unsafe partial class DesktopFlame : IDisposable
{
    private const nuint FrameTimer = 1, SettleTimer = 2;
    private const uint FrameMs = 50, RestMs = 500, SettleMs = 600;
    private const uint Changed = WM_APP + 1, PutOut = WM_APP + 2;

    private readonly string _filmPath;
    private readonly Lock _gate = new();
    private readonly FlameMood _mood = new();
    // Windows holds only a raw pointer to it.
    private readonly WindowProc _procedure;
    private uint _taskbarCreated;
    private nint _window;
    private bool _closing;
    private volatile bool _animate, _followPc;

    // From here on only for the thread of the window.
    private FlameSpot? _spot;
    private FireFilm? _film;
    private FirePainter? _painter;
    private nint _canvas, _bitmap;
    private uint* _pixels;
    private IDisposable? _following;
    private uint _interval;
    private long _lastStep, _lastLook;
    private bool _covered, _locked, _displayOff;
    private bool _pressed, _dragging, _menuOpen;
    private POINT _grip;
    private nint _tip;

    /// <param name="film">Assets\nara.fire</param>
    /// <param name="spot">Where the user put it, or null for a corner of the desktop.</param>
    public DesktopFlame(string film, FlameSpot? spot, bool animate, bool followPc)
    {
        (_filmPath, _spot, _animate, _followPc, _procedure) = (film, spot, animate, followPc, Procedure);
        var thread = new Thread(Run, 256 * 1024) { IsBackground = true, Name = "Desktop fire" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public IReadOnlyList<TrayMenuItem> Menu { get; init; } = [];

    public event Action? Clicked;
    /// <summary>The Id of the chosen menu item.</summary>
    public event Action<string>? MenuInvoked;
    /// <summary>The user dragged it somewhere else.</summary>
    public event Action<FlameSpot>? Moved;

    /// <summary>May be called on any thread, like Dispose.</summary>
    public void Set(bool animate, bool followPc)
    {
        if (animate == _animate && followPc == _followPc) return;
        (_animate, _followPc) = (animate, followPc);
        lock (_gate) if (_window != 0) PostMessageW(_window, Changed, 0, 0);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closing = true;
            if (_window != 0) PostMessageW(_window, PutOut, 0, 0);
        }
    }

    // ---- The window --------------------------------------------------------------------------

    private void Run()
    {
        var className = $"NaRa.DesktopFlame.{Environment.ProcessId}.{GetCurrentThreadId()}";
        var instance = GetModuleHandleW(null);
        BottomMostWindow? bottom = null;
        nint display = 0;
        try
        {
            _film = FireFilm.Open(_filmPath);
            const nint hand = 32649;
            var windowClass = new WNDCLASSEX
            {
                Size = Marshal.SizeOf<WNDCLASSEX>(), Procedure = Marshal.GetFunctionPointerForDelegate(_procedure), Instance = instance, ClassName = className, Cursor = LoadCursorW(0, hand),
            };
            if (RegisterClassExW(ref windowClass) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not register the window of the fire");
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            var window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, className, "NaRa", WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
            if (window == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the window of the fire");
            lock (_gate) _window = window;

            _canvas = CreateCompatibleDC(0);
            bottom = new BottomMostWindow(window);
            Place();
            ShowWindow(window, SW_SHOWNA);
            // Both only save work. Without them it burns on where nobody sees it.
            _ = WTSRegisterSessionNotification(window, 0);
            display = RegisterPowerSettingNotification(window, DisplayState, 0);
            Rest();

            lock (_gate) if (_closing) PostMessageW(window, PutOut, 0, 0);
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                TranslateMessage(message);
                DispatchMessageW(message);
            }
        }
        catch (Exception ex) { Log.Error("The fire on the desktop went out", ex); }
        finally
        {
            nint window;
            lock (_gate) (window, _window) = (_window, 0);
            if (window != 0)
            {
                _ = WTSUnRegisterSessionNotification(window);
                if (display != 0) _ = UnregisterPowerSettingNotification(display);
                DestroyWindow(window);
            }
            bottom?.Dispose();
            _following?.Dispose();
            if (_canvas != 0) DeleteDC(_canvas);
            if (_bitmap != 0) DeleteObject(_bitmap);
            UnregisterClassW(className, instance);
            GC.KeepAlive(_procedure);
        }
    }

    private nint Procedure(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (React(message, wParam, lParam) is { } result) return result;
        }
        catch (Exception ex)
        {
            // An exception must not travel through Windows' own frames; that ends the process without a trace.
            Log.Error($"The fire on the desktop failed at message 0x{message:X}", ex);
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private nint? React(uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WM_TIMER when (nuint)wParam == FrameTimer:
                Tick();
                return 0;
            case WM_TIMER when (nuint)wParam == SettleTimer:
                KillTimer(_window, SettleTimer);
                if (!_pressed) Place();
                return 0;
            case Changed:
                Rest();
                return 0;

            case WM_MOUSEACTIVATE:
                const nint noActivate = 3;
                return noActivate;
            case WM_LBUTTONDOWN:
                Press();
                return 0;
            case WM_MOUSEMOVE:
                if (_pressed) Drag();
                else if (_tip == 0) CreateTip();
                return null;
            case WM_LBUTTONUP when _pressed:
                var click = !_dragging;
                ReleaseCapture();
                if (click) Clicked?.Invoke();
                return 0;
            case WM_CAPTURECHANGED when _pressed:
                Drop();
                return 0;
            case WM_CONTEXTMENU:
                OpenMenu((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF));
                return 0;
            case WM_NOTIFY:
                AnswerTip(lParam);
                return null;

            case WM_DPICHANGED when _dragging:
                // Carried to a monitor with other scaling. It keeps the point under the mouse.
                var before = _painter!.Side;
                Resize((int)Math.Round(SizeDip * (wParam & 0xFFFF) / 96));
                (_grip.X, _grip.Y) = (_grip.X * _painter.Side / before, _grip.Y * _painter.Side / before);
                Drag();
                return 0;
            case WM_DPICHANGED or WM_DISPLAYCHANGE:
            case WM_SETTINGCHANGE when wParam == SPI_SETWORKAREA:
                // Monitors come and go one after the other. The place the user chose is kept, so the fire returns with its monitor.
                SetTimer(_window, SettleTimer, SettleMs, 0);
                return 0;
            case WM_WTSSESSION_CHANGE when wParam is WTS_SESSION_LOCK or WTS_SESSION_UNLOCK:
                _locked = wParam == WTS_SESSION_LOCK;
                Rest();
                return 0;
            case WM_POWERBROADCAST when wParam == PBT_POWERSETTINGCHANGE && *(Guid*)lParam == DisplayState:
                _displayOff = ((int*)lParam)[5] == 0;
                Rest();
                return 1;

            case PutOut:
                PostQuitMessage(0);
                return 0;
            case WM_CLOSE:
                return 0; // Alt+F4 was meant for another window. The settings and the menu put it out.
        }
        // A new desktop after a restart of Explorer may have come up over the fire.
        if (message == _taskbarCreated && message != 0) SetTimer(_window, SettleTimer, SettleMs, 0);
        return null;
    }

    // ---- Burning -----------------------------------------------------------------------------

    private void Tick()
    {
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastLook, now).TotalMilliseconds >= RestMs)
        {
            _lastLook = now;
            _covered = !_dragging && IsCovered(_window);
            Rest();
        }
        if (_interval != FrameMs) return;
        if (!_followPc) _mood.Relax();
        else if (PcLoad.Current is { } load) _mood.Feel(load.Highest);
        _mood.Step(Stopwatch.GetElapsedTime(_lastStep, now).TotalSeconds);
        _lastStep = now;
        Show();
    }

    /// <summary>Decides how often there is something to do. A fire that nobody can see does not move, and nothing is measured for it.</summary>
    private void Rest()
    {
        var interval = !_animate || _locked || _displayOff ? 0 : _covered ? RestMs : FrameMs;
        if (interval != _interval)
        {
            _interval = interval;
            if (interval == 0) KillTimer(_window, FrameTimer);
            else SetTimer(_window, FrameTimer, interval, 0);
        }
        var follow = interval == FrameMs && _followPc;
        if (follow) _following ??= PcLoad.Follow();
        else if (_following is not null) { _following.Dispose(); _following = null; }
    }

    private void Show()
    {
        if (_painter is null || !_painter.Paint(new Span<uint>(_pixels, _painter.Side * _painter.Side), _mood.Moment, _mood.Strength)) return;
        var size = new POINT { X = _painter.Side, Y = _painter.Side };
        var from = default(POINT);
        // BLENDFUNCTION: draw over, fully, with the alpha of every pixel.
        const uint useAlpha = 2;
        var blend = 255u << 16 | 1u << 24;
        UpdateLayeredWindow(_window, 0, null, &size, _canvas, &from, 0, &blend, useAlpha);
    }

    private void Resize(int side)
    {
        if (_painter?.Side == side) return;
        var info = new BITMAPINFOHEADER { Size = sizeof(BITMAPINFOHEADER), Width = side, Height = -side, Planes = 1, BitCount = 32 };
        var bitmap = CreateDIBSection(_canvas, info, 0, out var pixels, 0, 0);
        if (bitmap == 0) throw new Win32Exception("Windows has no memory for the picture of the fire");
        SelectObject(_canvas, bitmap);
        if (_bitmap != 0) DeleteObject(_bitmap);
        _bitmap = bitmap;
        _pixels = (uint*)pixels;
        _painter = new FirePainter(_film!, side, plate: false);
        Show();
    }

    // ---- Its place ---------------------------------------------------------------------------

    private void Place()
    {
        if (Find(_spot, MonitorLayout.Current(), L.IsArabic) is not { } place) return;
        Resize(place.Width);
        MoveTo(place.Left, place.Top);
    }

    private void MoveTo(int x, int y) => SetWindowPos(_window, 0, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

    private void Press()
    {
        if (!GetCursorPos(out var cursor) || !GetWindowRect(_window, out var rect)) return;
        (_grip.X, _grip.Y) = (cursor.X - rect.Left, cursor.Y - rect.Top);
        (_pressed, _dragging) = (true, false);
        SetCapture(_window);
    }

    private void Drag()
    {
        if (!GetCursorPos(out var cursor) || !GetWindowRect(_window, out var rect)) return;
        int x = cursor.X - _grip.X, y = cursor.Y - _grip.Y;
        // A hand is never quite still while it clicks.
        const int dragWidth = 68;
        if (!_dragging && Math.Max(Math.Abs(x - rect.Left), Math.Abs(y - rect.Top)) <= GetSystemMetricsForDpi(dragWidth, GetDpiForWindow(_window))) return;
        _dragging = true;
        MoveTo(x, y);
    }

    private void Drop()
    {
        var moved = _dragging;
        (_pressed, _dragging) = (false, false);
        if (!moved || !GetWindowRect(_window, out var rect)) return;
        _spot = new FlameSpot(rect.Left, rect.Top);
        Place();
        if (GetWindowRect(_window, out rect)) _spot = new FlameSpot(rect.Left, rect.Top);
        Moved?.Invoke(_spot);
    }

    private void OpenMenu(int x, int y)
    {
        if (_menuOpen || Menu.Count == 0) return;
        _menuOpen = true;
        string? chosen;
        var before = GetForegroundWindow();
        try { chosen = NativeMenu.Show(_window, Menu, x, y); }
        finally { _menuOpen = false; }
        if (chosen is not null) MenuInvoked?.Invoke(chosen);
        // A menu needs the focus. Whoever had it gets it back.
        else if (before != 0 && GetForegroundWindow() == _window) SetForegroundWindow(before);
    }

    // ---- "CPU 34%, graphics 12%" -------------------------------------------------------------

    private void CreateTip()
    {
        const int alwaysTip = 1, noPrefix = 2;
        const uint idIsWindow = 1, subclass = 0x10, addTool = WM_USER + 50;
        _tip = CreateWindowExW(WS_EX_TOPMOST | (L.IsArabic ? WS_EX_LAYOUTRTL : 0), "tooltips_class32", null, WS_POPUP | alwaysTip | noPrefix, 0, 0, 0, 0, _window, 0, 0, 0);
        var tool = new TOOLINFO { Size = sizeof(TOOLINFO), Flags = idIsWindow | subclass, Window = _window, Id = _window, Text = -1 };
        SendMessageW(_tip, addTool, 0, (nint)(&tool));
    }

    /// <summary>The tip asks for its text every time it is about to appear. Without one it stays away.</summary>
    private static void AnswerTip(nint question)
    {
        const int getText = -530;
        var info = (NMTTDISPINFO*)question;
        if (info->Code != getText) return;
        var text = PcLoad.Current is not { } now ? ""
            : now.Graphics is { } graphics ? L.T("CPU {0}%, graphics {1}%", Percent(now.Cpu), Percent(graphics))
            : L.T("CPU {0}%", Percent(now.Cpu));
        var buffer = new Span<char>(info->Buffer, 80);
        buffer.Clear();
        text.AsSpan(0, Math.Min(text.Length, buffer.Length - 1)).CopyTo(buffer);
        info->Text = info->Buffer;

        static int Percent(double part) => (int)Math.Round(part * 100);
    }

    // ---- Windows -----------------------------------------------------------------------------

    private const uint WM_NOTIFY = 0x004E, WM_MOUSEACTIVATE = 0x0021, WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_CAPTURECHANGED = 0x0215;
    private const uint WM_POWERBROADCAST = 0x0218, WM_WTSSESSION_CHANGE = 0x02B1, WM_DPICHANGED = 0x02E0;
    private const nint SPI_SETWORKAREA = 0x2F, PBT_POWERSETTINGCHANGE = 0x8013, WTS_SESSION_LOCK = 7, WTS_SESSION_UNLOCK = 8;
    private const int SW_SHOWNA = 8;
    /// <summary>GUID_CONSOLE_DISPLAY_STATE</summary>
    private static readonly Guid DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public nint Window; public uint Message; public nint WParam, LParam; public uint Time; public POINT Point; public uint Private; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER { public int Size, Width, Height; public ushort Planes, BitCount; public uint Compression, ImageSize; public int XPerMeter, YPerMeter; public uint Used, Important; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOOLINFO { public int Size; public uint Flags; public nint Window, Id; public RECT Rect; public nint Instance, Text, Parameter, Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NMTTDISPINFO { public nint From; public nuint Id; public int Code; public char* Text; public fixed char Buffer[80]; public nint Instance; public uint Flags; public nint Parameter; }

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out MSG message, nint window, uint first, uint last);

    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(in MSG message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(in MSG message);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int code);

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport("user32.dll")]
    private static partial nint SetCapture(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseCapture();

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial int UpdateLayeredWindow(nint window, nint screen, POINT* place, POINT* size, nint source, POINT* from, uint key, uint* blend, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint RegisterPowerSettingNotification(nint window, in Guid setting, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int UnregisterPowerSettingNotification(nint registration);

    [LibraryImport("wtsapi32.dll")]
    private static partial int WTSUnRegisterSessionNotification(nint window);

    [LibraryImport("wtsapi32.dll")]
    private static partial int WTSRegisterSessionNotification(nint window, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint device);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint device);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint device, in BITMAPINFOHEADER info, uint usage, out nint pixels, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint device, nint item);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint item);
}
