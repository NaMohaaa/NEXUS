using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Nexus.Core.Localization;
using Nexus.Core.Store;

namespace Nexus.Tests.CoreServices;

public sealed partial class StoreShelfTests
{
    /// <summary>Publisher.Name, as WinGet writes it: 2 to 8 parts without spaces.</summary>
    [GeneratedRegex(@"^[^\s.\\/:*?""<>|]+(\.[^\s.\\/:*?""<>|]+){1,7}$")]
    private static partial Regex Id();

    [GeneratedRegex("^#[0-9A-F]{6}$")]
    private static partial Regex Color();

    private static readonly StoreOffer[] Offers = [.. StoreShelf.Sections.SelectMany(s => s.Offers)];

    [Fact]
    public void Every_section_has_a_name_of_its_own_and_offers()
    {
        Assert.InRange(StoreShelf.Sections.Count, 7, 8);
        Assert.All(StoreShelf.Sections, s => Assert.False(string.IsNullOrWhiteSpace(s.Name)));
        Assert.All(StoreShelf.Sections, s => Assert.NotEmpty(s.Offers));
        Assert.Equal([], Twice(StoreShelf.Sections.Select(s => s.Name)));
    }

    [Fact]
    public void Ids_are_well_formed_and_nothing_is_offered_twice()
    {
        Assert.All(Offers, o => { if (o.StorePage is null) Assert.Matches(Id(), o.Id); else Assert.Equal($"ms-windows-store://pdp/?ProductId={o.Id}", o.StorePage); });
        Assert.Equal([], Twice(Offers.Select(o => o.Id)));
        Assert.Equal([], Twice(Offers.Select(o => o.Name)));
        Assert.Equal([], Twice(Offers.Select(o => o.Text)));
    }

    [Fact]
    public void Every_offer_has_an_icon_and_every_icon_an_offer()
    {
        var sources = typeof(StoreShelfTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "Sources").Value!;
        var icons = Directory.GetFiles(Path.Combine(sources, "Nexus.App", "Assets", "apps")).Select(Path.GetFileName).Order(StringComparer.Ordinal);
        Assert.Equal(Offers.Select(o => o.Id + ".png").Order(StringComparer.Ordinal), icons);
    }

    [Fact]
    public void Texts_are_one_short_line()
    {
        Assert.All(Offers, o => Assert.False(string.IsNullOrWhiteSpace(o.Name)));
        Assert.All(Offers, o => Assert.InRange(o.Text.Length, 5, 45));
        Assert.All(Offers, o => Assert.Equal(o.Text.Trim().TrimEnd('.'), o.Text));
    }

    [Fact]
    public void A_white_letter_is_readable_on_every_color()
    {
        Assert.All(Offers, o => Assert.Matches(Color(), o.Color));
        Assert.Equal([], Offers.Where(o => ContrastWithWhite(o.Color) < 3).Select(o => $"{o.Name} {o.Color} {ContrastWithWhite(o.Color):0.00}"));
    }

    /// <summary>TranslationTests can't see these: they reach L.T through a variable.</summary>
    [Fact]
    public void Everything_is_translated()
    {
        string[] texts = [.. StoreShelf.Sections.Select(s => s.Name), .. Offers.Select(o => o.Text)];
        Assert.Equal([], texts.Except(Arabic.Texts.Keys).Order());
        // Windows would show such a text from left to right.
        Assert.Equal([], texts.Select(Arabic.Text).Where(t => char.IsAsciiLetterOrDigit(t[0])));
    }

    private static string[] Twice(IEnumerable<string> texts) =>
        [.. texts.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)];

    /// <summary>As WCAG defines it.</summary>
    private static double ContrastWithWhite(string color)
    {
        double Channel(int start)
        {
            var value = int.Parse(color.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 1.05 / (0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5) + 0.05);
    }
}
