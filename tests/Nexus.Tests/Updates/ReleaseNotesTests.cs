using Nexus.Core.Updates;

namespace Nexus.Tests.Updates;

public sealed class ReleaseNotesTests
{
    [Fact]
    public void A_whole_release_text_becomes_readable()
    {
        const string source = """
            The **first** public version.

            ## Install

            1. Download **NEXUS-Setup-1.1.0.exe** below and run it.

            ### In detail
            More about it.

            ## New since 1.0.0

            - Finds `*.lnk` files, see [the guide](https://example.com/a_b_c)
              * Also _faster_
            - [x] Follows contrast themes &amp; scaling

            ![Screenshot](https://example.com/x.png)
            <!-- not for
            the reader -->
            ## Is it the real file?

            ```
            0123abcd
            ```
            """;
        Assert.Equal("The first public version.\n\nNew since 1.0.0\n\n• Finds *.lnk files, see the guide\n  • Also faster\n• Follows contrast themes & scaling",
            ReleaseNotes.ToText(source));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("  \r\n ", "")]
    [InlineData("One\r\nTwo", "One\nTwo")]
    [InlineData("a\n\n\n\nb", "a\n\nb")]
    [InlineData("a\n---\nb", "a\n\nb")]
    [InlineData("### Title ###", "Title")]
    [InlineData("#hashtag", "#hashtag")]
    [InlineData("## INSTALL\nx\n# Rest\ny", "Rest\ny")]
    [InlineData("## Installing apps\nx", "Installing apps\nx")]
    [InlineData("some_file_name and 2 * 3 * 4", "some_file_name and 2 * 3 * 4")]
    [InlineData("***very*** and __this__", "very and this")]
    [InlineData("<b>bold</b> a < b", "bold a < b")]
    [InlineData("x <!-- never closed", "x")]
    [InlineData("bell\u0007", "bell")]
    [InlineData("**متصفح** جديد", "متصفح جديد")]
    public void Pieces(string? source, string text) => Assert.Equal(text, ReleaseNotes.ToText(source));

    [Fact]
    public void Long_texts_end_somewhere()
    {
        var text = ReleaseNotes.ToText(string.Concat(Enumerable.Repeat("- A line about something\n", 5000)));
        Assert.InRange(text.Length, 3000, 4100);
        Assert.EndsWith("…", text);
        Assert.InRange(ReleaseNotes.ToText(new string('x', 100_000)).Length, 3000, 4100);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("[")]
    [InlineData("_a")]
    [InlineData("<a ")]
    [InlineData("# ")]
    [InlineData("- ")]
    [InlineData("**a ")]
    [InlineData("[a](")]
    [InlineData("<!--")]
    public void Strange_texts_do_not_keep_it_busy(string piece)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ReleaseNotes.ToText(string.Concat(Enumerable.Repeat(piece, 50_000)));
        Assert.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
    }
}
