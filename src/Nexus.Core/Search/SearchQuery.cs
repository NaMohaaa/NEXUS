namespace Nexus.Core.Search;

/// <summary>One reading of what the user typed: its words, all of which a document has to match.</summary>
internal sealed class SearchQuery
{
    private const int MaxTokens = 10;

    private SearchQuery(FoldedText folded)
    {
        Whole = new SearchToken(folded.Text);
        var tokens = new List<SearchToken>();
        var from = 0;
        for (var i = 1; i <= folded.Text.Length && tokens.Count < MaxTokens; i++)
        {
            if (i < folded.Text.Length && (folded.Marks[i] & Mark.Word) == 0) continue;
            tokens.Add(new SearchToken(folded.Text[from..i]));
            from = i;
        }
        Tokens = [.. tokens];
    }

    /// <summary>The words run together, so "pot player" and "potplayer" both find PotPlayer.</summary>
    public SearchToken Whole { get; }
    public SearchToken[] Tokens { get; }

    /// <summary>
    /// Some Arabic letters share their key with punctuation, so an Arabic word can fall apart into single letters when read as
    /// Latin keys. Those match nearly everything and mean nothing.
    /// </summary>
    public bool IsOnlyLetters => Array.TrueForAll(Tokens, t => t.Length == 1);

    /// <summary>Null when the text holds nothing to search for.</summary>
    public static SearchQuery? Parse(string text)
    {
        var folded = FoldedText.Of(text);
        return folded.Text.Length == 0 ? null : new SearchQuery(folded);
    }
}

internal sealed class SearchToken
{
    public SearchToken(string text)
    {
        Text = text;
        foreach (var c in text)
        {
            Mask |= FoldedText.MaskOf(c);
            HasSigns |= c is >= '\u3040' and <= '\u30FF' or >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';
        }
    }

    public string Text { get; }
    /// <summary>Chinese or Japanese: written without spaces, and one or two signs are a word.</summary>
    public bool HasSigns { get; }
    public ulong Mask { get; }
    public int Length => Text.Length;

    /// <summary>Short words are too easily turned into other short words.</summary>
    public int AllowedTypos => Length switch { >= 8 => 2, >= 4 => 1, _ => 0 };
}
