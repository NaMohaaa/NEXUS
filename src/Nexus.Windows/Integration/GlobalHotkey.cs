using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Core.Model;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>One system-wide keyboard shortcut. Use it on the thread that owns the message window.</summary>
public sealed class GlobalHotkey : IDisposable
{
    private const uint MOD_NOREPEAT = 0x4000;
    private const int AlreadyRegistered = 1409;

    private static readonly Lock Gate = new();
    private static readonly HashSet<HotkeyGesture> Ours = [];
    private static int _nextId = 0x4E00;

    private readonly MessageWindow _window;
    private int _id;
    private HotkeyGesture? _current;

    public GlobalHotkey(MessageWindow window)
    {
        _window = window;
        _window.Hotkey += OnHotkey;
    }

    public event Action? Pressed;

    /// <summary>The shortcut that is active now, if any.</summary>
    public HotkeyGesture? Current => _current;

    /// <summary>Replaces the shortcut; null turns it off. When this fails, the previous shortcut keeps working.</summary>
    /// <param name="error">A sentence for the user, or null on success.</param>
    public bool TrySet(HotkeyGesture? gesture, out string? error)
    {
        error = null;
        if (gesture == _current) return true;
        if (gesture is not { } wanted)
        {
            Release();
            return true;
        }
        if (!wanted.IsValid)
        {
            error = L.T("Use Ctrl, Alt or Win together with another key, or a function key.");
            return false;
        }

        // The new one is claimed first, under an id of its own, so that failing changes nothing.
        var id = Interlocked.Increment(ref _nextId);
        if (!RegisterHotKey(_window.Handle, id, (uint)wanted.Modifiers | MOD_NOREPEAT, (uint)wanted.VirtualKey))
        {
            var code = Marshal.GetLastPInvokeError();
            error = code == AlreadyRegistered
                ? wanted.Modifiers.HasFlag(HotkeyModifiers.Win)
                    ? L.T("{0} is reserved by Windows or used by another app. Pick a different shortcut.", wanted.ToString())
                    : L.T("{0} is already used by another app. Pick a different shortcut.", wanted.ToString())
                : L.T("Windows did not accept {0} as a shortcut (code {1}).", wanted.ToString(), code);
            Log.Warn($"Hotkey {wanted} was refused with code {code}");
            return false;
        }
        Release();
        (_id, _current) = (id, wanted);
        lock (Gate) Ours.Add(wanted);
        return true;
    }

    /// <summary>Whether the shortcut could be set right now. One that NaRa already holds counts as available.</summary>
    public static bool IsAvailable(HotkeyGesture gesture)
    {
        if (!gesture.IsValid) return false;
        lock (Gate)
            if (Ours.Contains(gesture)) return true;
        var id = Interlocked.Increment(ref _nextId);
        if (!RegisterHotKey(0, id, (uint)gesture.Modifiers | MOD_NOREPEAT, (uint)gesture.VirtualKey)) return false;
        UnregisterHotKey(0, id);
        return true;
    }

    public void Dispose()
    {
        _window.Hotkey -= OnHotkey;
        Release();
    }

    private void Release()
    {
        if (_current is not { } old) return;
        if (!UnregisterHotKey(_window.Handle, _id)) Log.Warn($"Could not release hotkey {old} (code {Marshal.GetLastPInvokeError()})");
        lock (Gate) Ours.Remove(old);
        _current = null;
    }

    private void OnHotkey(int id)
    {
        if (_current is not null && id == _id) Pressed?.Invoke();
    }
}
