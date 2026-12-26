using System.Reflection;
using System.Text.RegularExpressions;
using Nexus.Core;
using Nexus.Core.Localization;
using Nexus.Core.Model;

namespace Nexus.Tests.CoreServices;

public sealed partial class TranslationTests
{
    [GeneratedRegex("""\bL\.T\(\s*"((?:[^"\\]|\\.)*)"(?!\s*\+)""")]
    private static partial Regex Text();

    [GeneratedRegex("""\bL\.N\((?:[^"]*?),\s*"((?:[^"\\]|\\.)*)",\s*"((?:[^"\\]|\\.)*)"(?!\s*\+)""")]
    private static partial Regex Number();

    [GeneratedRegex("""\{controls:T Text='((?:[^'\\]|\\.)*)'\}""")]
    private static partial Regex Xaml();

    [GeneratedRegex(@"\{(\d)(?::[^}]*)?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"[\u0600-\u06FF]")]
    private static partial Regex ArabicLetter();

    /// <summary>Shown through a variable, from tables that hold them in English.</summary>
    private static readonly string[] Indirect =
    [
        "Blue", "Cyan", "Mint", "Lime", "Amber", "Coral", "Rose", "Violet", "Graphite", "Windows app list", "Start menu", "Desktop",
        "Installed programs", "App Paths", "Program folders", "Game libraries", "Added by you", "Name", "Most used", "Recently used",
        "Recently installed", "My order", "Folder", "Star", "Game", "Code", "Color", "Music", "Video", "Message", "Globe", "Document", "Work",
        "Education", "Repair", "Lightning", "Home", "Heart", "Cloud", "Shop", "Current icon", "Current color", "Games", "Creative", "Development", "Media",
        "Communication", "Internet", "Productivity", "Hardware", "Utilities", "Windows", "Other", "its location is not clear",
        "it belongs to Windows", "other programs use that folder too", "it is among your own files",
        "it is on a removable or network drive, or on one that is not connected", "it is a link to another place, or in the cloud",
        "the folder is directly on the drive, where anything could be in it", "it changed in the meantime, so NaRa left it alone",
        "Windows did not allow it", "it is kept because the program's folder is still there", "it could not be saved first",
        "administrator rights were not given", "this drive has no Recycle Bin, or it is switched off", "Windows could not open it",
        "it was cancelled", "something in it is in use. Restart Windows and try again",
    ];

    [Fact]
    public void Every_text_in_the_sources_is_translated()
    {
        var (texts, counts) = Used();
        Assert.True(texts.Count > 150, "The sources were not found");
        Assert.Equal([], texts.Except(Arabic.Texts.Keys).Order());
        Assert.Equal([], counts.Except(Arabic.Counts.Keys).Order());
    }

    [Fact]
    public void Nothing_is_translated_that_no_longer_exists()
    {
        var sources = string.Join('\n', Sources().Select(File.ReadAllText));
        var (texts, counts) = Used();
        // A text from a table is at least somewhere in the sources.
        Assert.Equal([], Arabic.Texts.Keys.Except(texts).Where(t => !sources.Contains('"' + Escaped(t) + '"')).Order());
        Assert.Equal([], Arabic.Counts.Keys.Except(counts).Order());
    }

    [Fact]
    public void Translations_are_Arabic_and_use_the_same_values()
    {
        foreach (var (english, arabic) in Arabic.Texts)
        {
            Assert.Equal(Values(english), Values(arabic));
        }
        foreach (var (english, forms) in Arabic.Counts)
        {
            Assert.Equal(5, forms.Length);
            foreach (var form in forms[2..]) Assert.Equal(Values(english), Values(form));
            // "One app" needs no digit.
            foreach (var form in forms[..2]) Assert.Equal(Values(english).Where(v => v != "0"), Values(form).Where(v => v != "0"));
            Assert.All(forms, f => Assert.Matches(ArabicLetter(), f));
        }
    }

    [Theory]
    [InlineData(1, 0), InlineData(2, 1), InlineData(3, 2), InlineData(10, 2), InlineData(11, 3), InlineData(99, 3), InlineData(0, 4), InlineData(100, 4), InlineData(102, 4)]
    [InlineData(103, 2), InlineData(111, 3), InlineData(1000, 4)]
    public void Arabic_plurals(int count, int form) => Assert.Equal(form, Arabic.Form(count));

    [Fact]
    public void Names_keep_their_direction_inside_a_sentence()
    {
        Assert.Equal("تمت إضافة \u2068\u200EPaint.NET (x64)\u200E\u2069.", Arabic.Fill("تمت إضافة {0}.", ["Paint.NET (x64)"]));
        // Windows would show a text that starts with a name or a number from left to right.
        Assert.Equal("\u200F\u2068\u200EPaint\u200E\u2069 جاهز", Arabic.Fill("{0} جاهز", ["Paint"]));
        Assert.Equal("تمت إضافة \u2068حاسبة 2\u2069.", Arabic.Fill("تمت إضافة {0}.", ["حاسبة 2"]));
        Assert.Equal("\u200F12 تطبيقًا", Arabic.Fill("{0} تطبيقًا", [12]));
    }

    [Fact]
    public void English_stays_as_it_is_written()
    {
        Assert.False(L.IsArabic);
        Assert.Equal("Settings", L.T("Settings"));
        Assert.Equal("1 app", L.N(1, "{0} app", "{0} apps"));
        Assert.Equal("0 apps", L.N(0, "{0} app", "{0} apps"));
        Assert.Equal("3 of 4 moved", L.N(3, "{0} of {1} moved", "{0} of {1} moved", 4));
        Assert.Equal(UiLanguage.Arabic, L.Resolve(UiLanguage.Arabic));
        Assert.Equal(UiLanguage.English, L.Resolve(UiLanguage.English));
    }

    private static string[] Values(string text) => [.. Placeholder().Matches(text).Select(m => m.Groups[1].Value).Distinct().Order()];

    private static (HashSet<string> Texts, HashSet<string> Counts) Used()
    {
        HashSet<string> texts = [.. Indirect], counts = [];
        foreach (var file in Sources())
        {
            var source = File.ReadAllText(file);
            foreach (Match m in Text().Matches(source)) texts.Add(Regex.Unescape(m.Groups[1].Value));
            foreach (Match m in Xaml().Matches(source)) texts.Add(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Replace(@"\'", "'").Replace(@"\\", @"\")));
            foreach (Match m in Number().Matches(source)) counts.Add(Regex.Unescape(m.Groups[2].Value));
        }
        return (texts, counts);
    }

    private static string Escaped(string text) => text.Replace(@"\", @"\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\t", "\\t");

    private static IEnumerable<string> Sources()
    {
        // Written into the test program by its project file.
        var folder = typeof(TranslationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "Sources").Value!;
        return new[] { "Nexus.App", "Nexus.Core", "Nexus.Windows" }.SelectMany(p => Directory.EnumerateFiles(Path.Combine(folder, p), "*.*", SearchOption.AllDirectories))
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.EndsWith("L.cs") && !f.EndsWith("Arabic.cs"));
    }
}
