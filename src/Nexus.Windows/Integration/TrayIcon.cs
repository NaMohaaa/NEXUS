using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Windows.Icons;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>One line of the tray menu.</summary>
/// <param name="Text">Shown as Windows menus do: a tab starts the shortcut column, "&" underlines the next letter, "&&" is a plain "&".</param>
public sealed record TrayMenuItem(string Id, string Text, bool IsDefault = false, bool IsSeparator = false, bool Checked = false, bool Enabled = true);

/// <summary>The icon next to the clock. Use it on the thread that owns the message window.</summary>
public sealed unsafe partial class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const nuint RetryTimer = 10;
    private const int MostRetries = 20;
    private const uint RetryMs = 1500;
    private const int DoubledMs = 150;

    private readonly MessageWindow _window;
    private readonly string _iconPath;
    private string _tooltip;
    private nint _icon, _largeIcon;
    private int _iconSize, _retries;
    private bool _wanted, _added, _menuOpen;
    private long _lastKeySelect = long.MinValue / 2;

    /// <param name="iconPath">An .ico file, or a program whose first icon is used.</param>
    public TrayIcon(MessageWindow window, string iconPath, string tooltip)
    {
        _window = window;
        _iconPath = iconPath;
        _tooltip = tooltip;
        _window.Tray += OnTray;
        _window.TaskbarCreated += OnTaskbarCreated;
        _window.DisplayChanged += OnDisplayChanged;
    }

    /// <summary>Asked for the menu each time it opens, so checks and texts are current.</summary>
    public Func<IReadOnlyList<TrayMenuItem>>? MenuProvider { get; set; }

    /// <summary>Left click, or Enter/Space with the keyboard.</summary>
    public event Action? Activated;
    /// <summary>The Id of the chosen menu item.</summary>
    public event Action<string>? MenuInvoked;
    public event Action? NotificationClicked;

    public void Show()
    {
        _wanted = true;
        _retries = 0;
        if (!_added) Add();
    }

    public void Hide()
    {
        _wanted = false;
        _window.Cancel(RetryTimer);
        if (!_added) return;
        var data = Data(0);
        Shell_NotifyIconW(NIM_DELETE, ref data);
        _added = false;
    }

    public void SetTooltip(string tooltip)
    {
        _tooltip = tooltip;
        if (_added) Modify(NIF_TIP | NIF_SHOWTIP);
    }

    public void ShowNotification(string title, string text)
    {
        if (!_added) return;
        var data = Data(NIF_INFO);
        Copy(title, new Span<char>(data.InfoTitle, 64));
        // An empty text would remove the current notification instead of showing one.
        Copy(string.IsNullOrEmpty(text) ? " " : text, new Span<char>(data.Info, 256));
        const int largeIconWidth = 11;
        if (_largeIcon == 0) _largeIcon = Extract(GetSystemMetricsForDpi(largeIconWidth, TaskbarDpi()));
        data.BalloonIcon = _largeIcon;
        data.InfoFlags = NIIF_USER | NIIF_LARGE_ICON | NIIF_RESPECT_QUIET_TIME;
        if (!Shell_NotifyIconW(NIM_MODIFY, ref data)) Log.Warn("Windows did not show a notification");
    }

    /// <summary>Colours of the popup menu. Uses what Explorer itself uses; without it menus are light.</summary>
    public void SetDarkMenu(bool dark)
    {
        try
        {
            const int forceDark = 2, forceLight = 3;
            _ = SetPreferredAppMode(dark ? forceDark : forceLight);
            FlushMenuThemes();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { Log.Warn("Dark menus are not available", ex); }
    }

    public void Dispose()
    {
        Hide();
        _window.Tray -= OnTray;
        _window.TaskbarCreated -= OnTaskbarCreated;
        _window.DisplayChanged -= OnDisplayChanged;
        if (_icon != 0) IconInterop.DestroyIcon(_icon);
        if (_largeIcon != 0) IconInterop.DestroyIcon(_largeIcon);
        _icon = _largeIcon = 0;
    }

    // ---- Icon -------------------------------------------------------------------------------

    private void Add()
    {
        LoadIcon();
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIconW(NIM_ADD, ref data);
        if (!_added)
        {
            // After a hang of Explorer the icon may still be there although Windows reported failure.
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = Shell_NotifyIconW(NIM_ADD, ref data);
        }
        if (_added)
        {
            data.Version = NOTIFYICON_VERSION_4;
            Shell_NotifyIconW(NIM_SETVERSION, ref data);
        }
        // Right after sign-in the taskbar may not be ready yet.
        else if (_retries++ < MostRetries) _window.After(RetryTimer, RetryMs, () => { if (_wanted && !_added) Add(); });
        else Log.Warn("The tray icon could not be added");
    }

    /// <summary>Explorer restarted and forgot every icon.</summary>
    private void OnTaskbarCreated()
    {
        _added = false;
        _retries = 0;
        if (_wanted) Add();
    }

    private void OnDisplayChanged()
    {
        if (_added && LoadIcon()) Modify(NIF_ICON);
    }

    private void Modify(uint flags)
    {
        var data = Data(flags);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    /// <summary>Loads the picture at exactly the size the taskbar shows, which avoids blurry scaling. False when nothing changed.</summary>
    private bool LoadIcon()
    {
        const int smallIconWidth = 49;
        var size = GetSystemMetricsForDpi(smallIconWidth, TaskbarDpi());
        if (_icon != 0 && size == _iconSize) return false;
        var icon = Extract(size);
        if (icon == 0) return false;
        if (_icon != 0) IconInterop.DestroyIcon(_icon);
        (_icon, _iconSize) = (icon, size);
        return true;
    }

    private nint Extract(int size)
    {
        if (IconInterop.PrivateExtractIconsW(_iconPath, 0, size, size, out var icon, out _, 1, 0) is not (0 or uint.MaxValue) && icon != 0) return icon;
        Log.Warn($"Could not load the tray icon from {_iconPath}");
        return 0;
    }

    private static uint TaskbarDpi()
    {
        var taskbar = FindWindowW("Shell_TrayWnd", null);
        return taskbar != 0 && GetDpiForMonitor(MonitorFromWindow(taskbar, MONITOR_DEFAULTTONEAREST), 0, out var dpi, out _) >= 0 ? dpi : GetDpiForSystem();
    }

    private NOTIFYICONDATA Data(uint flags)
    {
        var data = new NOTIFYICONDATA
        {
            Size = sizeof(NOTIFYICONDATA), Window = _window.Handle, Id = IconId, Flags = flags, CallbackMessage = MessageWindow.TrayMessage, Icon = _icon,
        };
        Copy(_tooltip, new Span<char>(data.Tip, 128));
        return data;
    }

    // ---- Events -----------------------------------------------------------------------------

    private void OnTray(nint wParam, nint lParam)
    {
        // Version 4: the event in the low word of lParam, the position in wParam.
        var what = (uint)(lParam & 0xFFFF);
        int x = (short)(wParam & 0xFFFF), y = (short)((wParam >> 16) & 0xFFFF);
        switch (what)
        {
            case NIN_SELECT:
                Activated?.Invoke();
                break;
            case NIN_KEYSELECT:
                // Enter is reported twice, on key down and up.
                var now = Environment.TickCount64;
                if (now - _lastKeySelect > DoubledMs) Activated?.Invoke();
                _lastKeySelect = now;
                break;
            case WM_CONTEXTMENU:
                OpenMenu(x, y);
                break;
            case NIN_BALLOONUSERCLICK:
                NotificationClicked?.Invoke();
                break;
        }
    }

    private void OpenMenu(int x, int y)
    {
        if (_menuOpen || MenuProvider?.Invoke() is not { Count: > 0 } items) return;
        var menu = CreatePopupMenu();
        _menuOpen = true;
        uint chosen;
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var flags = item.IsSeparator ? MF_SEPARATOR : (item.Checked ? MF_CHECKED : 0) | (item.Enabled ? 0 : MF_GRAYED);
                AppendMenuW(menu, flags, (nuint)(i + 1), item.IsSeparator ? null : item.Text);
                if (item is { IsDefault: true, IsSeparator: false }) SetMenuDefaultItem(menu, (uint)(i + 1), 0);
            }
            // Without being the foreground window, the menu would not close when the user clicks somewhere else.
            SetForegroundWindow(_window.Handle);
            chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | (L.IsArabic ? TPM_LAYOUTRTL : 0), x, y, _window.Handle, 0);
            // Documented companion of the line above: lets the menu mode end cleanly before the next click arrives.
            PostMessageW(_window.Handle, WM_NULL, 0, 0);
        }
        finally
        {
            DestroyMenu(menu);
            _menuOpen = false;
        }
        if (chosen >= 1 && chosen <= items.Count) MenuInvoked?.Invoke(items[(int)chosen - 1].Id);
        else if (_added)
        {
            // Dismissed: keyboard users get the focus back on the icon.
            var data = Data(0);
            Shell_NotifyIconW(NIM_SETFOCUS, ref data);
        }
    }

    private static void Copy(string text, Span<char> target)
    {
        target.Clear();
        text.AsSpan(0, Math.Min(text.Length, target.Length - 1)).CopyTo(target);
    }

    // ---- Windows ----------------------------------------------------------------------------

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint NIIF_USER = 0x04, NIIF_LARGE_ICON = 0x20, NIIF_RESPECT_QUIET_TIME = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint NIN_SELECT = WM_USER, NIN_KEYSELECT = WM_USER + 1, NIN_BALLOONUSERCLICK = WM_USER + 5;
    private const uint MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100, TPM_LAYOUTRTL = 0x8000;

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONDATA
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);

    [LibraryImport("user32.dll")]
    private static partial uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

    // Undocumented but unchanged since Windows 10 1903, and what every desktop app with dark menus calls.
    [LibraryImport("uxtheme.dll", EntryPoint = "#135")]
    private static partial int SetPreferredAppMode(int mode);

    [LibraryImport("uxtheme.dll", EntryPoint = "#136")]
    private static partial void FlushMenuThemes();
}
