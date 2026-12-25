using System.Text;

namespace Nexus.Core.Search;

/// <summary>
/// Re-reads text typed with the wrong keyboard layout: "ؤاقخةث" are the keys of "chrome" on the standard Arabic (101) layout,
/// "сркщьу" on the Russian one.
/// </summary>
internal static class KeyboardLayout
{
    // Same physical keys, row by row. The B key types two letters (lam-alef), which is written as '\uFEFB' here.
    private const string Latin = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./";
    private const string Arabic = "ذضصثقفغعهخحجدشسيبلاتنمكطئءؤر\uFEFBىةوزظ";
    private const string LatinShifted = "QWERTYUIOP" + "ASDFGHJK" + "ZXCVBNM";
    private const string ArabicShifted = "\u064E\u064B\u064F\u064C\uFEF9إ\u2018÷×؛" + "\u0650\u064D][\uFEF7أـ،" + "~\u0652}{\uFEF5آ\u2019";

    private static readonly Dictionary<char, char> ToLatinKey = BuildToLatin();
    private static readonly Dictionary<char, string> ToArabicText = BuildToArabic();

    // The layouts on which every key types one letter. A space stands for a key without a letter.
    private static readonly (string Letters, Dictionary<char, char> ToLatin, Dictionary<char, char> FromLatin)[] Simple =
    [
        Map("ёйцукенгшщзхъфывапролджэячсмитьбю "), // Russian
        Map(" йцукенгшщзхїфівапролджєячсмитьбю "), // Ukrainian
        Map("  ςερτυθιοπ  ασδφγηξκλ  ζχψωβνμ   "), // Greek
        Map("   קראטוןםפ  שדגכעיחלךף זסבהנמצתץ "), // Hebrew
    ];

    /// <summary>What the same keys type on a Latin layout, for text in another alphabet than Arabic.</summary>
    public static IEnumerable<string> FromOtherAlphabet(string text) =>
        Simple.Where(l => text.Any(c => char.IsLetter(c) && l.Letters.Contains(char.ToLowerInvariant(c)))).Select(l => Translate(text, l.ToLatin)).Distinct();

    /// <summary>What the same keys type on the layouts of the other alphabets.</summary>
    public static IEnumerable<string> ToOtherAlphabets(string text) => Simple.Select(l => Translate(text, l.FromLatin)).Distinct();

    private static string Translate(string text, Dictionary<char, char> keys) =>
        string.Create(text.Length, (text, keys), static (to, from) =>
        {
            for (var i = 0; i < to.Length; i++) to[i] = from.keys.GetValueOrDefault(char.ToLowerInvariant(from.text[i]), from.text[i]);
        });

    private static (string, Dictionary<char, char>, Dictionary<char, char>) Map(string letters)
    {
        var keys = letters.Zip(Latin).Where(k => k.First != ' ').ToList();
        return (letters, keys.ToDictionary(k => k.First, k => k.Second), keys.ToDictionary(k => k.Second, k => k.First));
    }

    public static bool HasArabic(string text)
    {
        foreach (var c in text)
            if (c is >= '\u0621' and <= '\u064A' or >= '\uFEF5' and <= '\uFEFC') return true;
        return false;
    }

    /// <summary>
    /// The Latin readings, most likely first. There can be several: "لا" is what the B key types, but also G followed by H.
    /// </summary>
    public static IReadOnlyList<string> ToLatin(string text)
    {
        const int maxReadings = 8;
        var readings = new List<StringBuilder> { new(text.Length) };
        for (var i = 0; i < text.Length; i++)
        {
            var pair = i + 1 < text.Length ? LamAlef(text[i], text[i + 1]) : default;
            if (pair != default)
            {
                var single = ToLatinKey[pair];
                var first = ToLatinKey['ل'];
                var second = ToLatinKey[text[i + 1]];
                var count = readings.Count;
                for (var r = 0; r < count && readings.Count < maxReadings; r++)
                    readings.Add(new StringBuilder(readings[r].ToString()).Append(first).Append(second));
                for (var r = 0; r < count; r++) readings[r].Append(single);
                i++;
                continue;
            }
            var key = ToLatinKey.GetValueOrDefault(text[i], text[i]);
            foreach (var reading in readings) reading.Append(key);
        }
        return readings.Select(r => r.ToString()).ToArray();
    }

    public static string ToArabic(string text)
    {
        var sb = new StringBuilder(text.Length + 4);
        foreach (var c in text)
        {
            if (ToArabicText.TryGetValue(c, out var typed)) sb.Append(typed);
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static char LamAlef(char first, char second) => first != 'ل' ? default : second switch
    {
        'ا' => '\uFEFB',
        'أ' => '\uFEF7',
        'إ' => '\uFEF9',
        'آ' => '\uFEF5',
        _ => default,
    };

    private static Dictionary<char, char> BuildToLatin()
    {
        var map = new Dictionary<char, char>();
        for (var i = 0; i < Arabic.Length; i++) map[Arabic[i]] = Latin[i];
        // Search ignores case, so what Shift typed is as good as the plain key.
        for (var i = 0; i < ArabicShifted.Length; i++) map.TryAdd(ArabicShifted[i], char.ToLowerInvariant(LatinShifted[i]));
        map.TryAdd('\uFEFC', 'b');
        return map;
    }

    private static Dictionary<char, string> BuildToArabic()
    {
        var map = new Dictionary<char, string>();
        for (var i = 0; i < Latin.Length; i++) map[Latin[i]] = Spell(Arabic[i]);
        for (var i = 0; i < LatinShifted.Length; i++) map[LatinShifted[i]] = Spell(ArabicShifted[i]);
        return map;

        static string Spell(char c) => c switch
        {
            '\uFEFB' => "لا",
            '\uFEF7' => "لأ",
            '\uFEF9' => "لإ",
            '\uFEF5' => "لآ",
            _ => c.ToString(),
        };
    }
}
