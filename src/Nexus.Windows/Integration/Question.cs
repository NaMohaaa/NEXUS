using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Integration;

/// <summary>A question in a window of its own, for when the dialogs of NaRa are taken by something that must not be disturbed.</summary>
public static unsafe partial class Question
{
    /// <summary>Waits for the answer without holding up the thread that asks. Not to do it is the first choice, and what closing the window means.</summary>
    public static Task<bool> AskAsync(nint owner, string title, string text, string confirm, string cancel, bool rightToLeft) =>
        StaThread.Run("NaRa question", () => Ask(owner, title, text, confirm, cancel, rightToLeft) ?? AskPlainly(owner, title, text, rightToLeft));

    private static bool? Ask(nint owner, string title, string text, string confirm, string cancel, bool rightToLeft)
    {
        const int yes = 100, no = 101, canBeClosed = 0x8, overOwner = 0x1000, rtl = 0x2000, fits = 0x1000000;
        const nint warning = 0xFFFF;
        fixed (char* name = "NaRa", asked = title, said = text, first = confirm, second = cancel)
        {
            var buttons = stackalloc Button[] { new() { Id = yes, Text = first }, new() { Id = no, Text = second } };
            var config = new Config
            {
                Size = (uint)sizeof(Config), Owner = owner, Flags = canBeClosed | overOwner | fits | (rightToLeft ? rtl : 0),
                Title = name, Icon = warning, Instruction = asked, Content = said, ButtonCount = 2, Buttons = buttons, DefaultButton = no,
            };
            try
            {
                var result = TaskDialogIndirect(in config, out var pressed, 0, 0);
                if (result >= 0) return pressed == yes;
                Log.Warn($"The question has to be asked in the old way: 0x{result:X8}");
            }
            catch (EntryPointNotFoundException ex) { Log.Warn("The question has to be asked in the old way", ex); }
            return null;
        }
    }

    /// <summary>Its buttons speak the language of Windows, which may be another one than NaRa's.</summary>
    private static bool AskPlainly(nint owner, string title, string text, bool rightToLeft)
    {
        const uint yesNo = 0x4, warning = 0x30, secondButton = 0x100, foreground = 0x10000, right = 0x80000, rtl = 0x100000;
        const int yes = 6;
        return MessageBoxW(owner, text, title, yesNo | warning | secondButton | foreground | (rightToLeft ? right | rtl : 0)) == yes;
    }

    /// <summary>TASKDIALOG_BUTTON.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Button
    {
        public int Id;
        public char* Text;
    }

    /// <summary>TASKDIALOGCONFIG, which has no gaps.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Config
    {
        public uint Size;
        public nint Owner, Instance;
        public int Flags, CommonButtons;
        public char* Title;
        public nint Icon;
        public char* Instruction, Content;
        public uint ButtonCount;
        public Button* Buttons;
        public int DefaultButton;
        public uint RadioCount;
        public nint Radios;
        public int DefaultRadio;
        public nint Verification, More, MoreOpen, MoreClosed, FootIcon, Foot, Callback, CallbackData;
        public uint Width;
    }

    [LibraryImport("comctl32.dll")]
    private static partial int TaskDialogIndirect(in Config config, out int button, nint radio, nint verified);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string title, uint how);
}
