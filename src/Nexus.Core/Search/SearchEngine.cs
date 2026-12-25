namespace Nexus.Core.Search;

/// <summary>
/// Search over a few thousand names on every key press. The kind of match decides the order; how well it fits and how much the
/// app is used only decide between matches of the same kind.
/// </summary>
public sealed class SearchEngine : ISearchEngine
{
    private const int MaxQueryLength = 200;
    private const int MaxGuesses = 10;

    // Together below 100, the distance between two levels, so a weak match can never pass a stronger one.
    private const double FitWeight = 45;
    private const double OtherWordsWeight = 10;
    private const double BoostWeight = 25;
    private const double HighestScore = Level.ExactName + 100;

    private volatile IndexedDocument[] _index = [];

    public void Rebuild(IEnumerable<SearchDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        _index = documents.Select(d => new IndexedDocument(d)).ToArray();
    }

    public IReadOnlyList<SearchHit> Search(string query, int limit = 60)
    {
        var index = _index;
        if (string.IsNullOrWhiteSpace(query) || limit <= 0 || index.Length == 0) return [];
        if (query.Length > MaxQueryLength) query = query[..MaxQueryLength];

        var matcher = new Matcher();
        var literal = Run(index, query, matcher);
        var others = new List<Reading>();
        if (KeyboardLayout.HasArabic(query))
        {
            foreach (var text in KeyboardLayout.ToLatin(query))
                // Common Arabic letters sit on punctuation keys that no app name needs: this is a word, not another layout.
                if (text.AsSpan().IndexOfAny(",;[]`") < 0 && Run(index, text, matcher, isOtherLayout: true) is { Found.Count: > 0 } reading) others.Add(reading);
        }
        else if (!literal.IsConvincing)
        {
            if (Run(index, KeyboardLayout.ToArabic(query), matcher, isOtherLayout: true) is { Found.Count: > 0 } reading) others.Add(reading);
            var isLatin = query.Any(char.IsAsciiLetter);
            foreach (var text in isLatin ? KeyboardLayout.ToOtherAlphabets(query) : KeyboardLayout.FromOtherAlphabet(query))
                if (Run(index, text, matcher, isOtherLayout: true) is { IsConvincing: true } other) others.Add(other);
        }

        // A guess at what was typed is worth less than a real match of the other keyboard reading, and the other way round.
        if (literal.IsConvincing || others.Any(r => r.IsConvincing))
        {
            others.RemoveAll(r => !r.IsConvincing);
            if (!literal.IsConvincing) literal = literal with { Found = [] };
        }
        return BuildHits(index, Merge(index, literal, others), limit, matcher);
    }

    private readonly record struct Found(int Document, double Score);
    private sealed record Reading(SearchQuery? Query, List<Found> Found, bool IsConvincing);

    private static Reading Run(IndexedDocument[] index, string text, Matcher matcher, bool isOtherLayout = false)
    {
        var query = SearchQuery.Parse(text);
        var found = new List<Found>();
        if (query is null || (isOtherLayout && query.IsOnlyLetters)) return new Reading(null, found, false);

        var convincing = Collect(allowGuesses: false);
        if (!convincing)
        {
            found.Clear();
            Collect(allowGuesses: true);
        }
        Sort(index, found);
        if (!convincing) KeepBestGuesses(found);
        return new Reading(query, found, convincing);

        bool Collect(bool allowGuesses)
        {
            var any = false;
            for (var i = 0; i < index.Length; i++)
            {
                var score = Score(index[i], query, matcher, allowGuesses);
                if (score == 0) continue;
                found.Add(new Found(i, score));
                any |= score >= Level.Convincing;
            }
            return any;
        }
    }

    /// <summary>With "Excel" found for "exel" nobody wants to see "Explorer" as well.</summary>
    private static void KeepBestGuesses(List<Found> sorted)
    {
        if (sorted.Exists(f => f.Score is >= Level.Scattered and < Level.InsideField)) sorted.RemoveAll(f => f.Score < Level.Scattered);
        var first = sorted.FindIndex(f => f.Score < Level.InsideField);
        if (first >= 0 && sorted.Count - first > MaxGuesses) sorted.RemoveRange(first + MaxGuesses, sorted.Count - first - MaxGuesses);
    }

    /// <summary>0 when any word of the query is missing.</summary>
    private static double Score(IndexedDocument doc, SearchQuery query, Matcher matcher, bool allowGuesses)
    {
        var nameLength = doc.Name.Text.Length;
        var whole = MatchWhole(doc, query);
        if (whole.Level > 0) return Total(whole.Level, (double)whole.Length / nameLength, whole.Quality, whole.Level, doc.Boost);

        var level = int.MaxValue;
        double coverage = 0, quality = 0, levels = 0;
        foreach (var token in query.Tokens)
        {
            var match = matcher.Match(doc, token, allowGuesses);
            if (match.Level == Level.None) return 0;
            level = Math.Min(level, match.Level);
            levels += match.Level;
            quality += match.Quality;
            if (match.Kind != MatchKind.None) coverage += (double)token.Length / nameLength;
        }
        var count = query.Tokens.Length;
        // One word can be the whole name while the others match elsewhere; only the whole query makes an exact match.
        if (count > 1) level = Math.Min(level, Level.NamePrefix);
        return Total(level, Math.Min(1, coverage), quality / count, levels / count, doc.Boost);
    }

    private static double Total(int level, double coverage, double quality, double averageLevel, double boost) =>
        level + FitWeight * (coverage + quality) / 2 + OtherWordsWeight * averageLevel / Level.ExactName + BoostWeight * boost;

    /// <summary>"visual studio" or "pot player" typed as the beginning of the name, wherever the spaces are.</summary>
    private static TokenMatch MatchWhole(IndexedDocument doc, SearchQuery query)
    {
        if (query.Tokens.Length < 2) return default;
        var (name, whole) = (doc.Name, query.Whole);
        if (!name.Text.StartsWith(whole.Text, StringComparison.Ordinal)) return default;
        if (name.Text.Length == whole.Length) return new TokenMatch(Level.ExactName, 1, MatchKind.Run, 0, whole.Length);
        var endsWord = (name.Marks[whole.Length] & Mark.AnyStart) != 0;
        return new TokenMatch(Level.NamePrefix, endsWord ? 1 : 0.6, MatchKind.Run, 0, whole.Length);
    }

    private static void Sort(IndexedDocument[] index, List<Found> found) => found.Sort((a, b) =>
    {
        var order = b.Score.CompareTo(a.Score);
        if (order == 0) order = string.Compare(index[a.Document].DisplayName, index[b.Document].DisplayName, StringComparison.OrdinalIgnoreCase);
        return order != 0 ? order : string.CompareOrdinal(index[a.Document].Id, index[b.Document].Id);
    });

    /// <summary>The literal reading first; what only the other keyboard layout finds follows, with scores scaled to fit below.</summary>
    private static List<(Found Hit, SearchQuery Query)> Merge(IndexedDocument[] index, Reading literal, List<Reading> others)
    {
        var merged = literal.Found.ConvertAll(f => (f, literal.Query!));
        if (others.Count == 0) return merged;

        var taken = literal.Found.Select(f => f.Document).ToHashSet();
        var scale = literal.Found.Count == 0 ? 1 : literal.Found[^1].Score / HighestScore;
        var best = new Dictionary<int, (Found Hit, SearchQuery Query)>();
        foreach (var reading in others)
            foreach (var hit in reading.Found)
                if (!taken.Contains(hit.Document) && (!best.TryGetValue(hit.Document, out var known) || hit.Score > known.Hit.Score))
                    best[hit.Document] = (hit, reading.Query!);

        var order = best.Values.Select(b => b.Hit).ToList();
        Sort(index, order);
        merged.AddRange(order.Select(f => (f with { Score = f.Score * scale }, best[f.Document].Query)));
        return merged;
    }

    private static SearchHit[] BuildHits(IndexedDocument[] index, List<(Found Hit, SearchQuery Query)> found, int limit, Matcher matcher)
    {
        var hits = new SearchHit[Math.Min(limit, found.Count)];
        for (var i = 0; i < hits.Length; i++)
        {
            var (hit, query) = found[i];
            var doc = index[hit.Document];
            hits[i] = new SearchHit(doc.Id, hit.Score, Ranges(doc, query, matcher));
        }
        return hits;
    }

    private static IReadOnlyList<TextRange> Ranges(IndexedDocument doc, SearchQuery query, Matcher matcher)
    {
        var covered = new bool[doc.Name.Text.Length];
        if (MatchWhole(doc, query) is { Level: > 0 } whole) covered.AsSpan(whole.Start, whole.Length).Fill(true);
        else
            foreach (var token in query.Tokens)
                matcher.Collect(doc, token, matcher.Match(doc, token, allowGuesses: true), covered);

        var ranges = new List<TextRange>();
        for (var i = 0; i < covered.Length; i++)
        {
            if (!covered[i]) continue;
            var start = doc.Name.Starts[i];
            // Within a word the highlight also spans what folding dropped, such as an apostrophe. Several folded characters can
            // come from one original one (æ), so the last of them decides where it ends.
            while (i + 1 < covered.Length && ((covered[i + 1] && (doc.Name.Marks[i + 1] & Mark.Word) == 0) || doc.Name.Starts[i + 1] == doc.Name.Starts[i])) i++;
            var end = doc.Name.Ends[i];
            if (ranges.Count > 0 && ranges[^1].Start + ranges[^1].Length >= start)
                ranges[^1] = ranges[^1] with { Length = Math.Max(ranges[^1].Start + ranges[^1].Length, end) - ranges[^1].Start };
            else
                ranges.Add(new TextRange(start, end - start));
        }
        return ranges;
    }
}
