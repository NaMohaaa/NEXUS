using System.Globalization;
using System.Text;

namespace Nexus.Core.Library;

/// <summary>Signs that nobody can see. In a text from somebody else they can hide the part that matters.</summary>
internal static class Signs
{
    /// <summary>Has no width. Some of these turn the direction of writing around.</summary>
    public static bool IsInvisible(Rune sign) =>
        // The first ones only choose how the sign before them looks.
        sign.Value is 0x034F or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F) or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0000 and <= 0xE0FFF)
        || Rune.GetUnicodeCategory(sign) == UnicodeCategory.Format;

    /// <summary>Looks like a space, and is one or is not.</summary>
    public static bool IsEmpty(Rune sign) => sign.Value is 0x115F or 0x1160 or 0x2800 or 0x3164 or 0xFFA0 || Rune.IsWhiteSpace(sign) || Rune.IsControl(sign);

    public static bool HasAnyToSee(string text) => text.EnumerateRunes().Any(r => !IsInvisible(r) && !IsEmpty(r));

    /// <summary>On one line, and without anything that cannot be seen.</summary>
    public static string OneLine(string text)
    {
        var line = new StringBuilder(text.Length);
        foreach (var sign in text.EnumerateRunes())
            if (!IsInvisible(sign)) line.Append(IsEmpty(sign) ? " " : sign.ToString());
        return string.Join(' ', line.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
