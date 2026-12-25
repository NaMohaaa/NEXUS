using System.Globalization;
using System.Text;
using Nexus.Core;

namespace Nexus.Windows.Discovery;

/// <summary>An internet shortcut: an INI file with URL=, IconFile= and IconIndex=.</summary>
public sealed record UrlFile(string Url, string? IconPath, int IconIndex)
{
    /// <summary>Null when the file has no URL.</summary>
    public static UrlFile? Read(string path)
    {
        try
        {
            return Parse(Lines(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Unreadable internet shortcut {path}", ex);
            return null;
        }
    }

    /// <summary>
    /// Windows writes these in UTF-16 with a mark or in the ANSI code page without one, some programs in UTF-8. The icon can be
    /// in the user's own folder, and "C:\Users\Jürgen" read the wrong way leads nowhere.
    /// </summary>
    internal static IEnumerable<string> Lines(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var isUtf8 = System.Text.Unicode.Utf8.IsValid(bytes);
        var encoding = isUtf8 ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(0) ?? Encoding.Latin1; // 0: the code page of this PC
        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line) yield return line;
    }

    internal static UrlFile? Parse(IEnumerable<string> lines)
    {
        string? url = null, icon = null;
        var index = 0;
        var inSection = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inSection = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var equals = line.IndexOf('=');
            if (!inSection || equals <= 0) continue;
            var value = line[(equals + 1)..].Trim();
            switch (line[..equals].TrimEnd().ToUpperInvariant())
            {
                case "URL": url ??= value; break;
                case "ICONFILE": icon ??= ShellLinkReader.Expand(value); break;
                case "ICONINDEX": _ = int.TryParse(value, CultureInfo.InvariantCulture, out index); break;
            }
        }
        return string.IsNullOrEmpty(url) ? null : new UrlFile(url, icon, index);
    }
}
