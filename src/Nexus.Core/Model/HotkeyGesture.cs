namespace Nexus.Core.Model;

[Flags]
public enum HotkeyModifiers { None = 0, Alt = 1, Control = 2, Shift = 4, Win = 8 } // same values as MOD_*

/// <summary>A global shortcut, stored as text such as "Alt+Space" or "Ctrl+Shift+K".</summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, int VirtualKey)
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Backspace"] = 0x08, ["Insert"] = 0x2D, ["Delete"] = 0x2E,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["`"] = 0xC0, ["-"] = 0xBD, ["="] = 0xBB, ["["] = 0xDB, ["]"] = 0xDD, ["\\"] = 0xDC,
        [";"] = 0xBA, ["'"] = 0xDE, [","] = 0xBC, ["."] = 0xBE, ["/"] = 0xBF,
    };

    /// <summary>At least one of Ctrl/Alt/Win plus a real key, or a bare function key. Shift alone would swallow typing.</summary>
    public bool IsValid => VirtualKey != 0
        && ((Modifiers & ~HotkeyModifiers.Shift) != 0 || VirtualKey is >= 0x70 and <= 0x87);

    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var mods = HotkeyModifiers.None;
        var key = 0;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "ctrl" or "control": mods |= HotkeyModifiers.Control; continue;
                case "shift": mods |= HotkeyModifiers.Shift; continue;
                case "win" or "windows": mods |= HotkeyModifiers.Win; continue;
            }
            if (key != 0) return false;
            if (Named.TryGetValue(part, out var named)) key = named;
            else if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) key = char.ToUpperInvariant(part[0]);
            else if (part.Length is 2 or 3 && part[0] is 'F' or 'f' && int.TryParse(part.AsSpan(1), out var f) && f is >= 1 and <= 24) key = 0x6F + f;
            else return false;
        }
        gesture = new HotkeyGesture(mods, key);
        return gesture.IsValid;
    }

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        var vk = VirtualKey;
        if (vk is >= 0x70 and <= 0x87) parts.Add($"F{vk - 0x6F}");
        else if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9') parts.Add(((char)vk).ToString());
        else if (Named.FirstOrDefault(p => p.Value == vk).Key is { } name) parts.Add(name);
        return string.Join('+', parts);
    }
}
