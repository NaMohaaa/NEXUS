using System.Globalization;
using System.Text.Json;

namespace Nexus.Core.Localization;

/// <summary>Arabic.json, and the two things that make Arabic more than a list of words: its plurals, and names written from left to right.</summary>
internal static class Arabic
{
    // First strong isolate … pop: what is between them keeps its own direction and does not disturb the rest of the sentence.
    private const char Isolate = '\u2068', EndIsolate = '\u2069';
    // Invisible letters. Windows takes the direction of a text from its first letter, and its text engine does not isolate a dot or
    // a bracket at the edge of a name ("Discord Inc.") unless there is a letter on both sides of it.
    private const char RightToLeft = '\u200F', LeftToRight = '\u200E';

    private static readonly Lazy<(Dictionary<string, string> Texts, Dictionary<string, string[]> Counts)> Table = new(Load);

    public static IReadOnlyDictionary<string, string> Texts => Table.Value.Texts;
    /// <summary>Under the English plural: the forms for 1, 2, 3–10, 11–99 and for whole hundreds.</summary>
    public static IReadOnlyDictionary<string, string[]> Counts => Table.Value.Counts;

    public static string Text(string english) => Texts.GetValueOrDefault(english, english);

    public static string Count(string englishPlural, int count) => Counts.TryGetValue(englishPlural, out var forms) ? forms[Form(count)] : englishPlural;

    /// <summary>The plural rules of Unicode for Arabic.</summary>
    internal static int Form(int count) => count switch
    {
        1 => 0,
        2 => 1,
        _ => (count % 100) switch { >= 3 and <= 10 => 2, >= 11 => 3, _ => 4 },
    };

    public static string Fill(string text, ReadOnlySpan<object?> values)
    {
        var shown = new object?[values.Length];
        for (var i = 0; i < values.Length; i++) shown[i] = values[i] is string s ? Isolate + Steady(s) + EndIsolate : values[i];
        var filled = string.Format(CultureInfo.InvariantCulture, text, shown);
        return filled.Length > 0 && filled[0] is Isolate or >= '0' and <= '9' ? RightToLeft + filled : filled;
    }

    private static string Steady(string value) =>
        value.FirstOrDefault(char.IsLetter) is var first && first is > (char)0 and (< '\u0590' or > '\u08FF') ? LeftToRight + value + LeftToRight : value;

    private static (Dictionary<string, string>, Dictionary<string, string[]>) Load()
    {
        using var stream = typeof(Arabic).Assembly.GetManifestResourceStream("Arabic.json")!;
        using var document = JsonDocument.Parse(stream);
        var texts = document.RootElement.GetProperty("texts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var counts = document.RootElement.GetProperty("counts").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(v => v.GetString()!).ToArray());
        return (texts, counts);
    }
}
