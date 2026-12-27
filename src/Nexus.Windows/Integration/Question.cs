using System.Runtime.InteropServices;

namespace Nexus.Windows.Integration;

/// <summary>A question in a window of its own, for when the dialogs of NaRa are taken by something that must not be disturbed.</summary>
public static partial class Question
{
    /// <summary>Waits for the answer without holding up the thread that asks. "No" is the first choice.</summary>
    public static Task<bool> AskAsync(nint owner, string title, string text, bool rightToLeft)
    {
        const uint yesNo = 0x4, warning = 0x30, secondButton = 0x100, foreground = 0x10000, right = 0x80000, rtl = 0x100000;
        const int yes = 6;
        var how = yesNo | warning | secondButton | foreground | (rightToLeft ? right | rtl : 0);
        return Task.Run(() => MessageBoxW(owner, text, title, how) == yes);
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string title, uint how);
}
