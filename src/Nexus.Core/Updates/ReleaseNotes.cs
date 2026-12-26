using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Core.Updates;

/// <summary>
/// Turns the text of a GitHub release into plain text for the update window. Parts that only help people who download by hand
/// are left out: everything below a heading in <see cref="LeftOut"/>, up to the next heading of the same or a higher level.
/// </summary>
public static partial class ReleaseNotes
{
    private const int LongestSource = 40_000;
    private const int LongestText = 4_000;

    private static readonly HashSet<string> LeftOut = new(StringComparer.OrdinalIgnoreCase) { "Install", "Is it the real file?", "SHA-256" };

    [GeneratedRegex(@"^ {0,3}(#{1,6})\s+(.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(?:\[[ xX]\]\s+)?(.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\s*([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex Line();

    [GeneratedRegex(@"<!--.*?(-->|\z)", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"</?[a-zA-Z][^<>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"!\[[^\[\]]*\]\([^()]*\)")]
    private static partial Regex Image();

    [GeneratedRegex(@"\[([^\[\]]+)\]\([^()]*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<![\w*])(\*{1,3}|_{1,3})(?=[^\s*_])(.+?)(?<=\S)\1(?![\w*])")]
    private static partial Regex Emphasis();

    public static string ToText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        if (markdown.Length > LongestSource) markdown = markdown[..LongestSource];
        markdown = Comment().Replace(markdown.ReplaceLineEndings("\n"), "");

        var text = new StringBuilder();
        var leftOutLevel = 0;
        var code = false;
        var gap = false;
        foreach (var raw in markdown.Split('\n'))
        {
            if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal)) { code = !code; continue; }
            var line = (raw.Length > LongestText ? raw[..LongestText] : raw).TrimEnd();
            if (!code && Heading().Match(line) is { Success: true } heading)
            {
                var level = heading.Groups[1].Length;
                line = Inline(heading.Groups[2].Value.TrimEnd('#', ' '));
                if (leftOutLevel > 0 && level > leftOutLevel) continue;
                leftOutLevel = LeftOut.Contains(line) ? level : 0;
                gap = true;
            }
            else if (!code)
            {
                if (Line().IsMatch(line)) line = "";
                line = ListItem().Match(line) is { Success: true } item ? $"{item.Groups[1].Value}• {Inline(item.Groups[2].Value)}" : Inline(line);
            }
            if (leftOutLevel > 0) continue;

            if (line.Length == 0) { gap = true; continue; }
            if (text.Length > 0) text.Append(gap ? "\n\n" : "\n");
            gap = false;
            if (text.Length + line.Length > LongestText) return text.Append(line.AsSpan(0, Math.Max(0, LongestText - text.Length))).Append('…').ToString();
            text.Append(line);
        }
        return text.ToString();
    }

    /// <summary>What stands between backticks is meant literally, stars and all.</summary>
    private static string Inline(string line)
    {
        var parts = line.Split('`');
        for (var i = 0; i < parts.Length; i += 2)
        {
            var part = Link().Replace(Image().Replace(parts[i], ""), "$1");
            parts[i] = WebUtility.HtmlDecode(Tag().Replace(Emphasis().Replace(part, "$2"), ""));
        }
        return string.Concat(string.Concat(parts).Where(c => !char.IsControl(c) || c == '\t')).TrimEnd();
    }
}
