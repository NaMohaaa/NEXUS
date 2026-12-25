using System.Numerics;

namespace Nexus.Core.Search;

/// <summary>How a word was found, best last. Levels are 100 apart and everything else adds less than that, see SearchEngine.</summary>
internal static class Level
{
    public const int None = 0;
    /// <summary>One or two wrong letters, or letters in order with large gaps.</summary>
    public const int Typo = 100;
    /// <summary>The letters in order with small gaps, too tight a fit to be chance: "phtshp".</summary>
    public const int Scattered = 200;
    public const int InsideField = 300;
    public const int Field = 400;
    public const int InsideName = 500;
    public const int Initials = 600;
    public const int WordStart = 700;
    public const int Acronym = 800;
    public const int NamePrefix = 900;
    public const int ExactName = 1000;

    /// <summary>From here on a match is something the user plausibly meant, and guesses are no longer needed.</summary>
    public const int Convincing = Field;
}

internal enum MatchKind : byte { None, Run, Acronym, Initials, Scattered }

/// <summary>Quality (0..1) compares matches of the same level. Start and Length are positions in the folded name, or in the acronym.</summary>
internal readonly record struct TokenMatch(int Level, double Quality, MatchKind Kind = MatchKind.None, int Start = 0, int Length = 0);

/// <summary>Finds one word in one document. Holds scratch memory, so each search uses its own instance.</summary>
internal sealed class Matcher
{
    private const int MaxFuzzyLength = 32;
    // Path finding looks at the first 64 characters of a name: one machine word of positions.
    private const int Window = 64;

    private readonly ulong[] _reachable = new ulong[MaxFuzzyLength];
    private readonly int[] _path = new int[MaxFuzzyLength];
    private int[] _row = new int[MaxFuzzyLength + 4];
    private int[] _previousRow = new int[MaxFuzzyLength + 4];
    private int[] _rowBefore = new int[MaxFuzzyLength + 4];

    public TokenMatch Match(IndexedDocument doc, SearchToken token, bool allowGuesses)
    {
        var best = default(TokenMatch);
        if ((token.Mask & ~doc.Name.Mask) == 0)
        {
            // Two letters occur inside of half of all names; that only helps when there is nothing else to show.
            best = FindInName(doc.Name, token, insideWords: token.Length >= 3 || token.HasSigns || (allowGuesses && token.Length == 2));
            if (best.Level < Level.Acronym && token.Length >= 2 && FindAcronym(doc, token) is { Level: > 0 } acronym) best = acronym;
            if (best.Level < Level.Initials && token.Length >= 2 && FindPath(doc, token, scattered: false))
                best = new TokenMatch(Level.Initials, _path[0] == 0 ? 0.8 : 0.4, MatchKind.Initials);
        }
        if (best.Level == Level.None && (token.Length >= 2 || token.HasSigns) && (token.Mask & ~doc.Fields.Mask) == 0) best = FindInFields(doc.Fields, token);
        if (best.Level == Level.None && allowGuesses && token.Length >= 3) best = Guess(doc, token);
        return best;
    }

    /// <summary>Marks the characters of the folded name that a match covers.</summary>
    public void Collect(IndexedDocument doc, SearchToken token, TokenMatch match, bool[] covered)
    {
        switch (match.Kind)
        {
            case MatchKind.Run:
                covered.AsSpan(match.Start, match.Length).Fill(true);
                break;
            case MatchKind.Acronym:
                foreach (var acronym in doc.Acronyms)
                {
                    var at = acronym.Find(token.Text);
                    if (at < 0) continue;
                    foreach (var position in acronym.Positions.AsSpan(at, token.Length)) covered[position] = true;
                    break;
                }
                break;
            case MatchKind.Initials or MatchKind.Scattered:
                if (!FindPath(doc, token, match.Kind == MatchKind.Scattered)) break;
                foreach (var position in _path.AsSpan(0, token.Length)) covered[position] = true;
                break;
        }
    }

    private static TokenMatch FindInName(FoldedText name, SearchToken token, bool insideWords)
    {
        var best = default(TokenMatch);
        for (var from = 0; from + token.Length <= name.Text.Length; from++)
        {
            var at = name.Text.AsSpan(from).IndexOf(token.Text, StringComparison.Ordinal);
            if (at < 0) break;
            from += at;
            var match = Judge(name, token, from, insideWords);
            if (match.Level > best.Level || (match.Level == best.Level && match.Quality > best.Quality)) best = match;
            if (from == 0) break; // nothing beats the beginning
        }
        return best;
    }

    private static TokenMatch Judge(FoldedText name, SearchToken token, int at, bool insideWords)
    {
        var end = at + token.Length;
        var endsWord = end == name.Text.Length || (name.Marks[end] & Mark.AnyStart) != 0;
        if (at == 0)
        {
            return end == name.Text.Length
                ? new TokenMatch(Level.ExactName, 1, MatchKind.Run, at, token.Length)
                : new TokenMatch(Level.NamePrefix, endsWord ? 1 : 0.6, MatchKind.Run, at, token.Length);
        }
        if ((name.Marks[at] & Mark.AnyStart) != 0)
        {
            var quality = (endsWord ? 1 : 0.6) - ((name.Marks[at] & Mark.Word) != 0 ? 0 : 0.3);
            return new TokenMatch(Level.WordStart, quality, MatchKind.Run, at, token.Length);
        }
        // From the middle of one word into the next is a coincidence: "lst" in "Visual Studio".
        if (!insideWords || CrossesWord(name.Marks, at, end)) return default;
        return new TokenMatch(Level.InsideName, endsWord ? 0.7 : 0.4, MatchKind.Run, at, token.Length);
    }

    private static bool CrossesWord(Mark[] marks, int at, int end)
    {
        for (var i = at + 1; i < end; i++)
            if ((marks[i] & Mark.Word) != 0) return true;
        return false;
    }

    private static TokenMatch FindAcronym(IndexedDocument doc, SearchToken token)
    {
        foreach (var acronym in doc.Acronyms)
        {
            var at = acronym.Find(token.Text);
            if (at < 0) continue;
            var quality = token.Length == acronym.Text.Length ? 1 : at == 0 ? 0.8 : 0.6;
            return new TokenMatch(Level.Acronym, quality, MatchKind.Acronym, at, token.Length);
        }
        return default;
    }

    private static TokenMatch FindInFields(FieldText fields, SearchToken token)
    {
        var best = default(TokenMatch);
        for (var from = 0; from + token.Length <= fields.Text.Length; from++)
        {
            var at = fields.Text.AsSpan(from).IndexOf(token.Text, StringComparison.Ordinal);
            if (at < 0) break;
            from += at;
            var end = from + token.Length; // the text ends with a separator, so there is always a character here
            var atStart = (fields.Marks[from] & Mark.AnyStart) != 0;
            if (!atStart && (token.Length < 3 && !token.HasSigns || CrossesWord(fields.Marks, from, end))) continue;
            var level = atStart ? Level.Field : Level.InsideField;
            var quality = fields.WeightAt(from) + ((fields.Marks[end] & Mark.AnyStart) != 0 ? 0.4 : 0);
            if (level > best.Level || (level == best.Level && quality > best.Quality)) best = new TokenMatch(level, quality);
        }
        return best;
    }

    private TokenMatch Guess(IndexedDocument doc, SearchToken token)
    {
        var foreign = BitOperations.PopCount(token.Mask & ~doc.Name.Mask);
        var typo = foreign <= token.AllowedTypos ? FindTypo(doc.Name, token) : default;
        if (foreign > 0 || !FindPath(doc, token, scattered: true)) return typo;

        var fit = token.Length / (token.Length + PathGaps(doc.NameStarts, token.Length));
        if (fit >= 0.65) return new TokenMatch(Level.Scattered, fit, MatchKind.Scattered);
        return typo.Level > 0 ? typo : new TokenMatch(Level.Typo, fit / 2, MatchKind.Scattered);
    }

    /// <summary>How much the last path skipped: letters inside a word count one each, a jump to another word counts two.</summary>
    private double PathGaps(ulong starts, int length)
    {
        double gaps = 0;
        for (var i = 1; i < length; i++)
        {
            var step = _path[i] - _path[i - 1];
            if (step > 1) gaps += StartsBetween(starts, _path[i - 1] + 1, _path[i]) ? 2 : step - 1;
        }
        return gaps;
    }

    /// <summary>
    /// Finds the letters in order, beginning at the start of a word. Each next letter either follows directly or starts a later
    /// word ("vscode" in Visual Studio Code); scattered also allows skipping up to two letters inside a word ("phtshp").
    /// All positions a letter can be at are handled as one set of bits, so this costs a few operations per letter.
    /// </summary>
    private bool FindPath(IndexedDocument doc, SearchToken token, bool scattered)
    {
        if (token.Length > MaxFuzzyLength) return false;
        var name = doc.Name.Text;
        var starts = doc.NameStarts;
        var last = token.Length - 1;

        for (var i = 0; i <= last; i++)
        {
            ulong allowed;
            if (i == 0) allowed = starts;
            else
            {
                var before = _reachable[i - 1];
                var next = before << 1;
                // Everything above the lowest reachable position.
                var after = ~((before & (~before + 1)) - 1) << 1;
                allowed = next | (after & starts);
                if (scattered)
                {
                    var skipOne = (next & ~starts) << 1;
                    allowed |= skipOne | ((skipOne & ~starts) << 1);
                }
            }
            _reachable[i] = allowed & PositionsOf(token.Text[i], name);
            if (_reachable[i] == 0) return false;
        }

        // Walk back, staying as close together as possible.
        var runs = 1;
        var position = BitOperations.TrailingZeroCount(_reachable[last]);
        var runEnd = position;
        _path[last] = position;
        for (var i = last - 1; i >= 0; i--)
        {
            var candidates = _reachable[i];
            var startsWord = (starts >> position & 1) != 0;
            var from = -1;
            for (var step = 1; step <= (scattered ? 3 : 1) && from < 0 && position - step >= 0; step++)
            {
                if ((candidates >> (position - step) & 1) != 0 && (step == 1 || !StartsBetween(starts, position - step + 1, position))) from = position - step;
            }
            if (from < 0 && startsWord)
            {
                var earlier = candidates & ((1UL << position) - 1);
                if (earlier != 0) from = 63 - BitOperations.LeadingZeroCount(earlier);
            }
            if (from < 0) return false;
            if (from != position - 1)
            {
                if (!scattered && (IsCutOff(starts, position, runEnd, isLast: runs == 1) || SkipsWord(starts, from, position))) return false;
                runs++;
                runEnd = from;
            }
            _path[i] = position = from;
        }
        if (!scattered && IsCutOff(starts, position, runEnd, isLast: runs == 1)) return false;
        // Letters strewn one by one over a name are chance, not intent.
        return !scattered || runs <= 1 + token.Length / 2;
    }

    /// <summary>
    /// People shorten words to a letter or three and go on with the next one. Four letters and then a jump is more likely a
    /// misspelling: "nvida" is NVIDIA with a letter missing, not "NVID… A…".
    /// </summary>
    private static bool IsCutOff(ulong starts, int from, int to, bool isLast) =>
        !isLast && to - from >= 3 && to < Window - 1 && (starts >> (to + 1) & 1) == 0;

    /// <summary>Only small words may be left out ("callduty"), otherwise long names match nearly any few letters.</summary>
    private static bool SkipsWord(ulong starts, int from, int to)
    {
        var word = to;
        for (var i = to - 1; i > from; i--)
        {
            if ((starts >> i & 1) == 0) continue;
            if (word - i > 3) return true;
            word = i;
        }
        return false;
    }

    private static bool StartsBetween(ulong starts, int from, int to)
    {
        for (var i = from; i <= to; i++)
            if ((starts >> i & 1) != 0) return true;
        return false;
    }

    private static ulong PositionsOf(char c, string text)
    {
        ulong set = 0;
        var span = text.AsSpan(0, Math.Min(Window, text.Length));
        for (var from = 0; from < span.Length; from++)
        {
            var at = span[from..].IndexOf(c);
            if (at < 0) break;
            from += at;
            set |= 1UL << from;
        }
        return set;
    }

    private TokenMatch FindTypo(FoldedText name, SearchToken token)
    {
        var allowed = token.AllowedTypos;
        if (allowed == 0 || token.Length > MaxFuzzyLength) return default;
        var best = default(TokenMatch);
        for (var start = 0; start < Math.Min(Window, name.Text.Length) && start + token.Length - allowed <= name.Text.Length; start++)
        {
            if ((name.Marks[start] & Mark.AnyStart) == 0) continue;
            var match = CompareFrom(name, token.Text, start, allowed);
            if (match.Quality > best.Quality) best = match;
        }
        return best;
    }

    /// <summary>
    /// Edit distance (a swap of neighbours counts once) between the word and the best-fitting beginning of the name from
    /// <paramref name="start"/>, because the user may still be typing.
    /// </summary>
    private TokenMatch CompareFrom(FoldedText name, string word, int start, int allowed)
    {
        var text = name.Text.AsSpan(start);
        var columns = Math.Min(text.Length, word.Length + allowed);
        // One edit cannot make both the first and the second letter differ from everything around them.
        var second = columns > 1 ? text[1] : '\0';
        if (text[0] != word[0] && text[0] != word[1] && second != word[0] && second != word[1]) return default;

        var (row, previous, before) = (_row, _previousRow, _rowBefore);
        for (var j = 0; j <= columns; j++) previous[j] = j;
        for (var i = 1; i <= word.Length; i++)
        {
            row[0] = i;
            var lowest = i;
            for (var j = 1; j <= columns; j++)
            {
                var cost = word[i - 1] == text[j - 1] ? 0 : 1;
                var value = Math.Min(Math.Min(previous[j] + 1, row[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && word[i - 1] == text[j - 2] && word[i - 2] == text[j - 1]) value = Math.Min(value, before[j - 2] + 1);
                row[j] = value;
                lowest = Math.Min(lowest, value);
            }
            if (lowest > allowed) return default;
            (before, previous, row) = (previous, row, before);
        }

        var best = default(TokenMatch);
        for (var j = Math.Max(1, word.Length - allowed); j <= columns; j++)
        {
            var distance = previous[j];
            if (distance > allowed) continue;
            var end = start + j;
            var endsWord = end == name.Text.Length || (name.Marks[end] & Mark.AnyStart) != 0;
            // A wrong first letter is unusual enough that the rest has to be there.
            if (text[0] != word[0] && !endsWord) continue;
            var quality = 1 - 0.3 * distance - (endsWord ? 0 : 0.2) - 0.02 * Math.Abs(j - word.Length);
            if (quality > best.Quality) best = new TokenMatch(Level.Typo, quality, MatchKind.Run, start, j);
        }
        return best;
    }
}
