using System.Text.RegularExpressions;

namespace Nexus.Core.Diary;

/// <summary>Version numbers as programs write them: "v2.1", "2, 1, 0, 0", "1.1.0+c711620".</summary>
public static partial class AppVersions
{
    private const int LongestShown = 40;

    /// <summary>False when both mean the same version in another notation, and when one of them says nothing.</summary>
    public static bool Differ(string? a, string? b) => Numbers(a) is { Count: > 0 } x && Numbers(b) is { Count: > 0 } y && !x.SequenceEqual(y);

    /// <summary>For people: without quotes, a leading "v" and the id of the build. Null if that says nothing, like "0.0.0.0".</summary>
    public static string? Show(string? version)
    {
        var text = Main(version).Trim(' ', '"', '\'');
        if (text.Length > 1 && text[0] is 'v' or 'V' && char.IsAsciiDigit(text[1])) text = text[1..];
        return text.All(c => c is '0' or '.') ? null : text.Length > LongestShown ? text[..LongestShown] + "…" : text;
    }

    private static List<string> Numbers(string? version)
    {
        var numbers = Digits().Matches(Main(version)).Select(m => m.Value.TrimStart('0')).ToList();
        while (numbers.Count > 1 && numbers[^1].Length == 0) numbers.RemoveAt(numbers.Count - 1); // "2.1.0.0" is 2.1
        return numbers;
    }

    /// <summary>What follows a plus sign names the build, not the version.</summary>
    private static string Main(string? version) => version?.Split('+')[0] ?? "";

    [GeneratedRegex("[0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();
}
