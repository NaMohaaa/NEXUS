using System.Buffers;
using System.Globalization;
using System.Text;

namespace Nexus.Core.Search;

[Flags]
internal enum Mark : byte
{
    None = 0,
    /// <summary>First character after a space or punctuation.</summary>
    Word = 1,
    /// <summary>First character of a part inside a word: "Pot|Player", "obs|64".</summary>
    Part = 2,
    /// <summary>First character of a title segment: "Call of Duty: |Black Ops".</summary>
    Segment = 4,
    AnyStart = Word | Part,
}

/// <summary>
/// Reduces text to what matters for comparing: lower-case letters and digits without accents, spaces or punctuation.
/// Arabic letters that people write interchangeably become one, and so do the two Japanese alphabets. Keeps where each character came from.
/// </summary>
internal sealed class FoldedText
{
    public static readonly FoldedText Empty = new("", [], [], []);

    private FoldedText(string text, Mark[] marks, int[] starts, int[] ends)
    {
        Text = text;
        Marks = marks;
        Starts = starts;
        Ends = ends;
        foreach (var c in text) Mask |= MaskOf(c);
    }

    /// <summary>All words run together; <see cref="Marks"/> tells where they begin.</summary>
    public string Text { get; }
    public Mark[] Marks { get; }
    /// <summary>Range [Starts[i], Ends[i]) of the original text that became Text[i].</summary>
    public int[] Starts { get; }
    public int[] Ends { get; }
    /// <summary>One bit per kind of character present, to rule out most texts without looking at them.</summary>
    public ulong Mask { get; }

    public static ulong MaskOf(char c) => 1UL << (c switch
    {
        >= 'a' and <= 'z' => c - 'a',
        >= '0' and <= '9' => 26 + c - '0',
        _ => 36 + c % 28,
    });

    public static FoldedText Of(string? source)
    {
        if (string.IsNullOrEmpty(source)) return Empty;
        var text = new StringBuilder(source.Length);
        var marks = new List<Mark>(source.Length);
        var starts = new List<int>(source.Length);
        var ends = new List<int>(source.Length);

        var gap = Mark.Word | Mark.Segment; // what the next character starts
        var previous = Shape.None;
        Span<char> folded = stackalloc char[24];

        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (IsJoiner(c)) continue; // "Tom Clancy's" is searched as "clancys"
            if (IsAttached(c))
            {
                if (ends.Count > 0 && gap == Mark.None) ends[^1] = i + 1;
                continue;
            }

            var isSign = c is '+' or '#' && gap == Mark.None; // C#, Notepad++
            if (!isSign && !char.IsLetterOrDigit(c))
            {
                if (gap == Mark.None) gap = Mark.Word;
                if (SplitsTitle(source, i)) gap |= Mark.Segment;
                previous = Shape.None;
                continue;
            }

            var length = Fold(c, folded);
            if (length == 0) continue;
            var shape = isSign ? previous : ShapeOf(c);
            var mark = gap;
            if (mark == Mark.None && StartsPart(previous, shape, source, i)) mark = Mark.Part;
            for (var k = 0; k < length; k++)
            {
                text.Append(folded[k]);
                marks.Add(k == 0 ? mark : Mark.None);
                starts.Add(i);
                ends.Add(i + 1);
            }
            gap = Mark.None;
            previous = shape;
        }
        return text.Length == 0 ? Empty : new FoldedText(text.ToString(), [.. marks], [.. starts], [.. ends]);
    }

    /// <summary>The words separated by single spaces, for matching whole words and phrases.</summary>
    public string ToWords()
    {
        var sb = new StringBuilder(Text.Length + 8);
        for (var i = 0; i < Text.Length; i++)
        {
            if (i > 0 && (Marks[i] & Mark.Word) != 0) sb.Append(' ');
            sb.Append(Text[i]);
        }
        return sb.ToString();
    }

    private enum Shape : byte { None, Lower, Upper, Digit, Arabic, OtherLetter }

    private static Shape ShapeOf(char c) =>
        char.IsDigit(c) ? Shape.Digit
        : char.IsLower(c) ? Shape.Lower
        : char.IsUpper(c) ? Shape.Upper
        : c is >= '\u0600' and <= '\u06FF' or >= '\uFB50' and <= '\uFEFC' ? Shape.Arabic
        : Shape.OtherLetter;

    private static bool StartsPart(Shape previous, Shape current, string source, int i)
    {
        if (previous == Shape.None) return false;
        if (previous == current)
        {
            // "OBSStudio": the last capital belongs to the word that follows.
            return current == Shape.Upper && i + 1 < source.Length && char.IsLower(source[i + 1]);
        }
        return !(previous == Shape.Upper && current == Shape.Lower);
    }

    private static bool IsJoiner(char c) => c is '\'' or '\u2019' or '\u2018' or '\u02BC' or '`' or '\u00B4' or '\u2122' or '\u00AE' or '\u00A9';

    /// <summary>Accents, vowel signs, the tatweel stretch and invisible formatting: part of the letter before them.</summary>
    private static bool IsAttached(char c) =>
        c == '\u0640'
        || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format;

    private static bool SplitsTitle(string source, int i) => source[i] switch
    {
        ':' or '(' or ')' or '[' or ']' or '|' or '\u2013' or '\u2014' or '/' => true,
        '-' => i > 0 && source[i - 1] == ' ',
        _ => false,
    };

    private static int Fold(char c, Span<char> to)
    {
        if (c < 128)
        {
            to[0] = char.ToLowerInvariant(c);
            return 1;
        }
        switch (c)
        {
            case 'ß': case 'ẞ': return Put("ss", to);
            case 'æ': case 'Æ': return Put("ae", to);
            case 'œ': case 'Œ': return Put("oe", to);
            case 'ø': case 'Ø': return Put("o", to);
            case 'đ': case 'Đ': case 'ð': case 'Ð': return Put("d", to);
            case 'þ': case 'Þ': return Put("th", to);
            case 'ł': case 'Ł': return Put("l", to);
            case 'ı': return Put("i", to);
            case 'ς': return Put("σ", to);
        }
        if (char.IsDigit(c))
        {
            to[0] = (char)('0' + (int)char.GetNumericValue(c)); // Arabic-Indic and other digits
            return 1;
        }

        // Compatibility decomposition takes accents and hamzas off and undoes ligatures and presentation forms.
        var length = 0;
        foreach (var part in c.ToString().Normalize(NormalizationForm.FormKD))
        {
            if (length == to.Length) break;
            if (!char.IsLetterOrDigit(part)) continue;
            to[length++] = part switch
            {
                'ى' or 'ی' => 'ي', // alef maksura, Persian yeh
                'ة' => 'ه',
                'ک' => 'ك',
                'ٱ' => 'ا',
                >= 'ァ' and <= 'ヶ' => (char)(part - 'ァ' + 'ぁ'), // what is typed stays Hiragana until it is converted
                _ => char.ToLowerInvariant(part),
            };
        }
        return length;
    }

    private static int Put(string s, Span<char> to)
    {
        s.CopyTo(to);
        return s.Length;
    }
}
