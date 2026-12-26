using System.Runtime.InteropServices;
using Nexus.Core;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>One line of a menu that Windows draws.</summary>
/// <param name="Text">Shown as Windows menus do: a tab starts the shortcut column, "&" underlines the next letter, "&&" is a plain "&".</param>
public sealed record TrayMenuItem(string Id, string Text, bool IsDefault = false, bool IsSeparator = false, bool Checked = false, bool Enabled = true);

/// <summary>The menu of the tray icon and of the fire on the desktop. Its colours are those of <see cref="TrayIcon.SetDarkMenu"/>.</summary>
internal static partial class NativeMenu
{
    /// <summary>Waits for the choice, on the thread of the window. Null when the menu was dismissed.</summary>
    public static string? Show(nint window, IReadOnlyList<TrayMenuItem> items, int x, int y)
    {
        var menu = CreatePopupMenu();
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
            SetForegroundWindow(window);
            var chosen = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN | (L.IsArabic ? TPM_LAYOUTRTL : 0), x, y, window, 0);
            // Documented companion of the line above: lets the menu mode end cleanly before the next click arrives.
            PostMessageW(window, WM_NULL, 0, 0);
            return chosen >= 1 && chosen <= items.Count ? items[(int)chosen - 1].Id : null;
        }
        finally { DestroyMenu(menu); }
    }

    private const uint MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100, TPM_LAYOUTRTL = 0x8000;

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
}
