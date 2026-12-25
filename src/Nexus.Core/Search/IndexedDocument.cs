namespace Nexus.Core.Search;

/// <summary>Everything about a document that can be worked out before the user types.</summary>
internal sealed class IndexedDocument
{
    public IndexedDocument(SearchDocument source)
    {
        Id = source.Id;
        DisplayName = source.Name ?? "";
        Boost = double.IsFinite(source.Boost) ? Math.Clamp(source.Boost, 0, 1) : 0;
        Name = FoldedText.Of(DisplayName);
        Acronyms = Acronym.Of(Name);
        for (var i = 0; i < Math.Min(64, Name.Text.Length); i++)
            if ((Name.Marks[i] & Mark.AnyStart) != 0) NameStarts |= 1UL << i;
        Fields = new FieldText(source);
    }

    public string Id { get; }
    public string DisplayName { get; }
    public double Boost { get; }
    public FoldedText Name { get; }
    /// <summary>One bit for each of the first 64 characters of Name that begins a word or a part of one.</summary>
    public ulong NameStarts { get; }
    public Acronym[] Acronyms { get; }
    public FieldText Fields { get; }
}

/// <summary>Keywords, publisher and category in one string, so that one vectorised search covers them all.</summary>
internal sealed class FieldText
{
    private const char Separator = '\0'; // never part of a query, so no match runs from one field into the next
    private readonly int _publisherAt;
    private readonly int _categoryAt;

    public FieldText(SearchDocument source)
    {
        var text = new System.Text.StringBuilder();
        var marks = new List<Mark>();
        foreach (var keyword in source.Keywords ?? []) Add(keyword);
        _publisherAt = text.Length;
        Add(source.Publisher);
        _categoryAt = text.Length;
        Add(source.Category);
        Text = text.ToString();
        Marks = [.. marks];

        void Add(string? field)
        {
            var folded = FoldedText.Of(field);
            if (folded.Text.Length == 0) return;
            text.Append(folded.Text).Append(Separator);
            marks.AddRange(folded.Marks);
            marks.Add(Mark.Word); // the separator ends the last word
            Mask |= folded.Mask;
        }
    }

    public string Text { get; }
    public Mark[] Marks { get; }
    public ulong Mask { get; private set; }

    /// <summary>A keyword says more about the app than its publisher, and that more than its category.</summary>
    public double WeightAt(int position) => position < _publisherAt ? 0.6 : position < _categoryAt ? 0.45 : 0.3;
}

/// <summary>Initials of a name with where they are: "Call of Duty: Black Ops 6" is "codbo6".</summary>
internal sealed class Acronym
{
    private readonly bool[] _segmentStarts;

    private Acronym(string text, int[] positions, bool[] segmentStarts)
    {
        Text = text;
        Positions = positions;
        _segmentStarts = segmentStarts;
    }

    public string Text { get; }
    public int[] Positions { get; }

    /// <summary>With whole words only ("dr" for DaVinci Resolve) and, when different, with parts of words too ("dvr").</summary>
    public static Acronym[] Of(FoldedText name)
    {
        var words = Build(name, Mark.Word);
        var parts = Build(name, Mark.AnyStart);
        if (parts is null) return [];
        return words is null || words.Text == parts.Text ? [parts] : [words, parts];
    }

    /// <summary>Position of initials that are complete for the whole name or for one title segment ("bo6"), otherwise -1.</summary>
    public int Find(ReadOnlySpan<char> token)
    {
        for (var from = 0; from + token.Length <= Text.Length; from++)
        {
            var at = Text.AsSpan(from).IndexOf(token, StringComparison.Ordinal);
            if (at < 0) return -1;
            from += at;
            var end = from + token.Length;
            if (_segmentStarts[from] && (end == Text.Length || _segmentStarts[end])) return from;
        }
        return -1;
    }

    private static Acronym? Build(FoldedText name, Mark starts)
    {
        var text = new System.Text.StringBuilder();
        var positions = new List<int>();
        var segments = new List<bool>();
        for (var i = 0; i < name.Text.Length; i++)
        {
            var c = name.Text[i];
            var mark = name.Marks[i];
            // Numbers count in full: people type "gta5" and "w11".
            var restOfNumber = mark == Mark.None && char.IsAsciiDigit(c) && positions.Count > 0
                               && positions[^1] == i - 1 && char.IsAsciiDigit(name.Text[i - 1]);
            if ((mark & starts) == 0 && !restOfNumber) continue;
            text.Append(c);
            positions.Add(i);
            // A number also starts a segment, so that "sh" finds "Silent Hill 2".
            segments.Add((mark & Mark.Segment) != 0 || (char.IsAsciiDigit(c) && !restOfNumber));
        }
        return positions.Count < 2 ? null : new Acronym(text.ToString(), [.. positions], [.. segments]);
    }
}
