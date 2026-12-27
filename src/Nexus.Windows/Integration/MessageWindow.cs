using System.ComponentModel;
using System.Runtime.InteropServices;
using Nexus.Core;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>
/// An invisible window that receives what Windows tells applications: hotkeys, tray clicks, theme and display changes, sign-out.
/// Events are raised on the thread that created it, which must run a message loop (any UI thread does).
/// </summary>
/// <remarks>A normal top-level window, never shown: message-only windows do not receive broadcasts such as "TaskbarCreated".</remarks>
public sealed class MessageWindow : IDisposable
{
    internal const uint TrayMessage = WM_APP + 1;

    private const nuint SettingTimer = 1, DisplayTimer = 2;
    private const uint SettleMs = 250;
    private static int _count;

    // Windows holds only a raw pointer to it.
    private readonly WindowProc _procedure;
    private readonly string _className = $"NaRa.MessageWindow.{Environment.ProcessId}.{Interlocked.Increment(ref _count)}";
    private readonly uint _taskbarCreated;
    private readonly Dictionary<nuint, Action> _timers = [];
    private bool _ending;

    public MessageWindow()
    {
        _procedure = Procedure;
        var instance = GetModuleHandleW(null);
        var windowClass = new WNDCLASSEX
        {
            Size = Marshal.SizeOf<WNDCLASSEX>(), Procedure = Marshal.GetFunctionPointerForDelegate(_procedure), Instance = instance, ClassName = _className,
        };
        if (RegisterClassExW(ref windowClass) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not register the message window");
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        Handle = CreateWindowExW(WS_EX_TOOLWINDOW, _className, "NaRa", WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
        if (Handle == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not create the message window");
        // When NaRa runs as administrator, Explorer is not allowed to send it this message otherwise.
        const uint allow = 1;
        ChangeWindowMessageFilterEx(Handle, _taskbarCreated, allow, 0);
        ChangeWindowMessageFilterEx(Handle, TrayMessage, allow, 0);
    }

    public nint Handle { get; private set; }

    /// <summary>Theme, accent colour, taskbar or another system setting changed. A burst of changes arrives as one event.</summary>
    public event Action? SettingChanged;
    /// <summary>Resolution, monitors or scaling changed. A burst of changes arrives as one event.</summary>
    public event Action? DisplayChanged;
    /// <summary>Windows is signing out, shutting down, or an installer asks NaRa to close. Save now; the process ends within seconds.</summary>
    public event Action? SessionEnding;
    /// <summary>Another program (Task Manager, taskkill) asked NaRa to exit politely.</summary>
    public event Action? CloseRequested;

    internal event Action<int>? Hotkey;
    internal event Action<nint, nint>? Tray;
    internal event Action? TaskbarCreated;

    /// <summary>Runs an action once after a delay. A second call with the same id restarts the wait.</summary>
    internal void After(nuint id, uint milliseconds, Action action)
    {
        _timers[id] = action;
        SetTimer(Handle, id, milliseconds, 0);
    }

    internal void Cancel(nuint id)
    {
        if (_timers.Remove(id)) KillTimer(Handle, id);
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        var window = Handle;
        Handle = 0;
        if (!DestroyWindow(window)) Log.Warn($"The message window was not disposed on its own thread (error {Marshal.GetLastPInvokeError()})");
        UnregisterClassW(_className, GetModuleHandleW(null));
        GC.KeepAlive(_procedure);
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
            Log.Error($"Handling window message 0x{message:X} failed", ex);
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    /// <returns>The answer to the message, or null for the default behaviour.</returns>
    private nint? React(uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WM_HOTKEY:
                Hotkey?.Invoke((int)wParam);
                return 0;
            case TrayMessage:
                Tray?.Invoke(wParam, lParam);
                return 0;
            case WM_TIMER:
                KillTimer(Handle, (nuint)wParam);
                if (_timers.Remove((nuint)wParam, out var action)) action();
                return 0;
            case WM_SETTINGCHANGE or WM_THEMECHANGED or WM_DWMCOLORIZATIONCOLORCHANGED:
                After(SettingTimer, SettleMs, () => SettingChanged?.Invoke());
                return null;
            case WM_DISPLAYCHANGE:
                After(DisplayTimer, SettleMs, () => DisplayChanged?.Invoke());
                return null;
            case WM_QUERYENDSESSION:
                return 1;
            case WM_ENDSESSION:
                // wParam is 0 when another program stopped the shutdown after all.
                const nint onlyThisProgram = 1; // such as when the setup of something else needs a file that NaRa uses
                if (wParam != 0 && (lParam & onlyThisProgram) != 0)
                {
                    SessionEnding?.Invoke();
                    CloseRequested?.Invoke();
                }
                else if (wParam != 0 && !_ending)
                {
                    _ending = true;
                    SessionEnding?.Invoke();
                }
                return 0;
            case WM_CLOSE:
                // The default would destroy this window and leave NaRa running without hotkey and tray icon.
                CloseRequested?.Invoke();
                return 0;
        }
        if (message == _taskbarCreated && message != 0) TaskbarCreated?.Invoke();
        return null;
    }
}
