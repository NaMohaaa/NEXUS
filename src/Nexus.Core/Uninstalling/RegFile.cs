using System.Text;

namespace Nexus.Core.Uninstalling;

/// <summary>Text of the .reg files NEXUS writes itself. Whole keys are exported by Windows' own reg.exe.</summary>
public static class RegFile
{
    private const string Header = "Windows Registry Editor Version 5.00\r\n";

    /// <summary>Puts one text value back when it is opened.</summary>
    public static string Value(string key, string name, string text, bool expandable)
    {
        // Text with line breaks cannot be written in quotes; the byte form can hold anything.
        var plain = !expandable && !text.Any(char.IsControl);
        var data = plain ? $"\"{Escape(text)}\"" : $"hex({(expandable ? 2 : 1)}):{string.Join(',', Encoding.Unicode.GetBytes(text + '\0').Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)))}";
        return $"{Header}\r\n[{key}]\r\n\"{Escape(name)}\"={data}\r\n";
    }

    /// <summary>Removes exactly these keys and values when it is imported.</summary>
    public static string Removal(IEnumerable<Leftover> items)
    {
        var text = new StringBuilder(Header);
        foreach (var item in items)
            text.Append(item.ValueName is null ? $"\r\n[-{item.Path}]\r\n" : $"\r\n[{item.Path}]\r\n\"{Escape(item.ValueName)}\"=-\r\n");
        return text.ToString();
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
