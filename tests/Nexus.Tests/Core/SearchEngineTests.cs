using System.Diagnostics;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Core.Search;
using Xunit.Abstractions;

namespace Nexus.Tests.CoreServices;

public sealed class SearchEngineTests(ITestOutputHelper output)
{
    private static readonly string[] Library =
    [
        "Visual Studio Code", "Visual Studio 2022", "Discord", "Dead by Daylight", "Dead Space", "Call of Duty", "Call of Duty: Black Ops 6",
        "Call of Duty: Modern Warfare", "Spotify", "Steam", "System Information", "Snipping Tool", "Sticky Notes", "SteelSeries GG", "Streamlabs Desktop",
        "Google Chrome", "Microsoft Edge", "Firefox", "Adobe Photoshop 2025", "DaVinciResolve", "7-Zip File Manager", "PotPlayer 64 bit", "obs64",
        "Battle.net", "Notepad", "Notepad++", "OneNote", "Word", "WordPad", "Excel", "File Explorer", "Tom Clancy's Rainbow Six Siege", "WhatsApp",
        "NVIDIA App", "NVIDIA Broadcast", "GitHub Desktop", "Malwarebytes", "Task Manager", "Team Fortress 2", "Autodesk Fusion", "Settings",
        "Pokémon TCG Live", "القرآن الكريم", "مُذكّرة أحمد", "الآلة الحاسبة", "مكتبة",
    ];

    private static SearchEngine Engine(params string[] names)
    {
        var engine = new SearchEngine();
        engine.Rebuild(names.Select(n => new SearchDocument(n, n, null, null, [], 0)));
        return engine;
    }

    private static readonly SearchEngine Default = Engine(Library);

    private static string[] Ids(ISearchEngine engine, string query) => engine.Search(query).Select(h => h.Id).ToArray();

    /// <summary>The name with matched parts in brackets.</summary>
    private static string Marked(SearchHit hit)
    {
        var text = hit.Id;
        foreach (var m in hit.NameMatches.Reverse()) text = text.Insert(m.Start + m.Length, "]").Insert(m.Start, "[");
        return text;
    }

    [Theory]
    [InlineData("discord", "Discord")]
    [InlineData("DISC", "Discord")]
    [InlineData("vsc", "Visual Studio Code")]
    [InlineData("dbd", "Dead by Daylight")]
    [InlineData("mw", "Call of Duty: Modern Warfare")]
    [InlineData("bo6", "Call of Duty: Black Ops 6")]
    [InlineData("vs", "Visual Studio 2022")]
    [InlineData("tf2", "Team Fortress 2")]
    [InlineData("code", "Visual Studio Code")]
    [InlineData("vscode", "Visual Studio Code")]
    [InlineData("studio code", "Visual Studio Code")]
    [InlineData("code visual", "Visual Studio Code")]
    [InlineData("gchrome", "Google Chrome")]
    [InlineData("davinci resolve", "DaVinciResolve")]
    [InlineData("resolve", "DaVinciResolve")]
    [InlineData("dvr", "DaVinciResolve")]
    [InlineData("7zip", "7-Zip File Manager")]
    [InlineData("7 zip", "7-Zip File Manager")]
    [InlineData("7-zip", "7-Zip File Manager")]
    [InlineData("zip", "7-Zip File Manager")]
    [InlineData("obs", "obs64")]
    [InlineData("pot player", "PotPlayer 64 bit")]
    [InlineData("potplayer", "PotPlayer 64 bit")]
    [InlineData("battlenet", "Battle.net")]
    [InlineData("battle.net", "Battle.net")]
    [InlineData("clancys", "Tom Clancy's Rainbow Six Siege")]
    [InlineData("clancy's", "Tom Clancy's Rainbow Six Siege")]
    [InlineData("pokemon", "Pokémon TCG Live")]
    [InlineData("POKÉMON", "Pokémon TCG Live")]
    [InlineData("notepad++", "Notepad++")]
    [InlineData("notepad", "Notepad")]
    [InlineData("wa", "WhatsApp")]
    public void Finds_first(string query, string expected) => Assert.Equal(expected, Ids(Default, query).FirstOrDefault());

    [Theory]
    [InlineData("discrod", "Discord")]
    [InlineData("photshop", "Adobe Photoshop 2025")]
    [InlineData("phtoshop", "Adobe Photoshop 2025")]
    [InlineData("photohsop", "Adobe Photoshop 2025")]
    [InlineData("spotfy", "Spotify")]
    [InlineData("spottify", "Spotify")]
    [InlineData("chorme", "Google Chrome")]
    [InlineData("fierfox", "Firefox")]
    [InlineData("stean", "Steam")]
    [InlineData("exel", "Excel")]
    [InlineData("wrod", "Word")]
    [InlineData("siscord", "Discord")]
    [InlineData("nvida", "NVIDIA App")]
    [InlineData("malwarebits", "Malwarebytes")]
    [InlineData("davinci resovle", "DaVinciResolve")]
    [InlineData("visaul stuido", "Visual Studio 2022")]
    public void Forgives_typing_errors(string query, string expected) => Assert.Equal(expected, Ids(Default, query).FirstOrDefault());

    [Theory]
    [InlineData("xyzzy")]
    [InlineData("qqqq")]
    [InlineData("discord chrome")]
    [InlineData("dscrd steam")]
    [InlineData("...")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Finds_nothing(string? query) => Assert.Empty(Default.Search(query!));

    [Fact]
    public void Better_kinds_of_matches_always_come_first()
    {
        // One document per kind, in the documented order. The worse ones get the full boost, which must not help them.
        SearchDocument[] documents =
        [
            new("exact", "Abcd", null, null, [], 0),
            new("prefix", "Abcdef Tool", null, null, [], 0),
            new("acronym", "Alpha Bravo Charlie Delta", null, null, [], 0.2),
            new("word", "Tool Abcdef", null, null, [], 0.3),
            new("inside", "Toolabcd", null, null, [], 0.5),
            new("keyword", "Keyword", null, null, ["abcd"], 1),
            new("publisher", "Publisher", "Abcd Inc", null, [], 0.7),
            new("scattered", "Axbcyd", null, null, [], 1),
            new("typo", "Abce", null, null, [], 1),
        ];
        var engine = new SearchEngine();
        engine.Rebuild(documents.Reverse());
        Assert.Equal(["exact", "prefix", "acronym", "word", "inside", "keyword", "publisher"], Ids(engine, "abcd"));

        engine.Rebuild(documents.Skip(7));
        Assert.Equal(["scattered"], Ids(engine, "abcd"));
        engine.Rebuild(documents.Skip(8));
        Assert.Equal(["typo"], Ids(engine, "abcd"));
    }

    [Fact]
    public void Boost_decides_between_similar_matches_only()
    {
        var engine = new SearchEngine();
        engine.Rebuild([
            new("Studio One", "Studio One", null, null, [], 0), new("Studio Two", "Studio Two", null, null, [], 0.4),
            new("OBS Studio", "OBS Studio", null, null, [], 1),
        ]);
        Assert.Equal(["Studio Two", "Studio One", "OBS Studio"], Ids(engine, "studio"));
    }

    [Fact]
    public void Initials_work_with_and_without_the_parts_of_words()
    {
        var engine = Engine("DaVinci Resolve", "Silent Hill 2", "PowerPoint");
        Assert.Equal(["DaVinci Resolve"], Ids(engine, "dr"));
        Assert.Equal(["DaVinci Resolve"], Ids(engine, "dvr"));
        Assert.Equal(["Silent Hill 2"], Ids(engine, "sh"));
        Assert.Equal(["Silent Hill 2"], Ids(engine, "sh2"));
        Assert.Equal(["PowerPoint"], Ids(engine, "pp"));
    }

    [Fact]
    public void Steam_finds_steam_and_no_noise() => Assert.Equal(["Steam"], Ids(Default, "steam"));

    [Fact]
    public void Two_letters_do_not_list_every_name_that_contains_them()
    {
        Assert.Equal(["Notepad", "Notepad++", "OneNote", "Sticky Notes"], Ids(Default, "no").Order());
        Assert.Equal(["Excel"], Ids(Engine("Excel", "Word"), "ce"));
    }

    [Fact]
    public void Every_word_has_to_match_somewhere()
    {
        var engine = new SearchEngine();
        engine.Rebuild([
            new("word", "Word", "Microsoft Corporation", "Productivity", ["winword", "document"], 0),
            new("wordpad", "WordPad", "Microsoft Corporation", "Productivity", [], 0),
            new("edge", "Microsoft Edge", "Microsoft Corporation", "Internet", ["browser"], 0),
            new("chrome", "Google Chrome", "Google LLC", "Internet", ["browser"], 0),
        ]);
        Assert.Equal(["word", "wordpad"], Ids(engine, "microsoft word"));
        Assert.Equal(["edge"], Ids(engine, "browser microsoft"));
        Assert.Equal(["chrome", "edge"], Ids(engine, "browser").Order());
        Assert.Equal(["chrome", "edge"], Ids(engine, "internet").Order());
        Assert.Equal(["word"], Ids(engine, "winword"));
        Assert.Empty(Ids(engine, "chrome productivity"));
        Assert.Empty(engine.Search("winword")[0].NameMatches);
    }

    [Fact]
    public void A_word_of_its_own_beats_the_same_word_inside_another() => Assert.Equal(["Autodesk Fusion", "RGBFusion"], Ids(Engine("RGBFusion", "Autodesk Fusion"), "fusion"));

    // ---- Arabic and keyboard layouts ----

    [Theory]
    [InlineData("القران", "القرآن الكريم")]
    [InlineData("كريم", "القرآن الكريم")]
    [InlineData("مذكره", "مُذكّرة أحمد")]
    [InlineData("احمد", "مُذكّرة أحمد")]
    [InlineData("الاله الحاسبه", "الآلة الحاسبة")]
    [InlineData("مكـــتبة", "مكتبة")]
    [InlineData("مكتبه", "مكتبة")]
    public void Arabic_spelling_variants_match(string query, string expected) => Assert.Equal(expected, Ids(Default, query).FirstOrDefault());

    [Theory]
    [InlineData("ؤاقخةث", "Google Chrome")]
    [InlineData("سفثشة", "Steam")]
    [InlineData("يهسؤخقي", "Discord")]
    [InlineData("لاشففمث", "Battle.net")]      // the B key
    [InlineData("لاشففمثزىثف", "Battle.net")]  // . is on the ز key
    [InlineData("لهفاعلا", "GitHub Desktop")]  // G, then B
    [InlineData("رسؤ", "Visual Studio Code")]
    [InlineData("يهسؤقخي", "Discord")]         // wrong layout and a typo
    public void Latin_names_are_found_with_the_arabic_layout_on(string query, string expected) => Assert.Equal(expected, Ids(Default, query).FirstOrDefault());

    [Fact]
    public void Lam_alef_is_also_read_as_g_and_h() => Assert.Equal(["NightLight"], Ids(Engine("NightLight", "Nib"), "ىهلافمهلاف"));

    [Theory]
    [InlineData("hgrvNk", "القرآن الكريم")] // Shift+N is آ
    [InlineData("l;jfm", "مكتبة")]
    public void Arabic_names_are_found_with_the_latin_layout_on(string query, string expected) => Assert.Equal(expected, Ids(Default, query).FirstOrDefault());

    [Fact]
    public void The_literal_reading_wins_when_both_match()
    {
        var engine = Engine("سفثشة", "Steam", "Steam Link");
        var hits = engine.Search("سفثشة");
        Assert.Equal(["سفثشة", "Steam", "Steam Link"], hits.Select(h => h.Id));
        Assert.True(hits[0].Score > hits[1].Score && hits[1].Score > hits[2].Score);
        // A Latin query that finds something is never reinterpreted.
        Assert.Equal(["Lib"], Ids(Engine("Lib", "مهلا"), "lib"));
        Assert.Equal(["مهلا"], Ids(Engine("Other", "مهلا"), "lib"));
    }

    [Fact]
    public void An_arabic_word_that_falls_apart_on_the_latin_keys_finds_nothing() => Assert.Empty(Default.Search("كروم"));

    [Theory]
    [InlineData("قوقل")]    // r,rg
    [InlineData("تيك توك")] // jd; j,;
    [InlineData("فيديو")]   // td]d,
    [InlineData("وتس")]     // ,js
    public void Arabic_words_with_punctuation_keys_are_not_read_as_another_layout(string word) =>
        Assert.Empty(Engine("RGBFusion", "Rockstar Games Launcher", "vJoy Device List", "Click to Do", "Node.js", "TikTok").Search(word));

    [Theory]
    [InlineData("ؤاقخةث", "chrome")]
    [InlineData("لا", "b", "gh")]
    [InlineData("لالا", "bb", "ghb", "bgh", "ghgh")]
    [InlineData("ضصثقفغعهخحجد شسيبلتنمكط ئءؤرىةوزظذ", "qwertyuiop[] asdfgjkl;' zxcvnm,./`")]
    public void Keyboard_readings(string typed, params string[] expected) => Assert.Equal(expected.Order(), KeyboardLayout.ToLatin(typed).Order());

    [Fact]
    public void The_layout_tables_agree_with_each_other()
    {
        const string keys = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./";
        Assert.Contains(keys, KeyboardLayout.ToLatin(KeyboardLayout.ToArabic(keys))); // g and h also read as b
        Assert.Equal("ذضصثقفغعهخحجدشسيبلاتنمكطئءؤرلاىةوزظ", KeyboardLayout.ToArabic(keys));
    }

    [Theory]
    [InlineData("сркщьу", "Google Chrome")] // Russian
    [InlineData("ψηρομε", "Google Chrome")] // Greek
    [InlineData("בירםצק", "Google Chrome")] // Hebrew
    [InlineData("ntktuhfv", "Телеграм")]
    [InlineData("dsl", "Відео")]            // Ukrainian: і is on the s key
    public void Names_are_found_with_the_layout_of_another_alphabet_on(string query, string expected) =>
        Assert.Equal(expected, Ids(Engine("Google Chrome", "Телеграм", "Відео", "Steam"), query).FirstOrDefault());

    [Fact]
    public void Another_layout_is_not_guessed_when_the_text_itself_matches() => Assert.Equal(["Телеграм"], Ids(Engine("Ntktuhfv", "Телеграм"), "теле"));

    // ---- Chinese and Japanese ----

    [Fact]
    public void Two_signs_are_a_word_wherever_they_stand()
    {
        Assert.Equal(["QQ音乐", "音乐标签", "网易云音乐"], Ids(Engine("QQ音乐", "网易云音乐", "音乐标签", "微信"), "音乐").OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal));
        Assert.Equal(["お絵描き", "絵本"], Ids(Engine("お絵描き", "絵本", "Word"), "絵").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("めも")] // as typed, before it is converted
    [InlineData("ﾒﾓ")]
    [InlineData("メモ")]
    public void Both_japanese_alphabets_match(string query) => Assert.Equal(["メモ帳"], Ids(Engine("メモ帳", "Word"), query));

    // ---- What people call an app besides its name ----

    [Theory]
    [InlineData("متصفح", "Google Chrome")]
    [InlineData("browser", "Google Chrome")]
    [InlineData("واتس", "WhatsApp")]
    [InlineData("الاعدادات", "Settings")]
    [InlineData("this pc", "File Explorer")]
    public void Well_known_apps_answer_to_other_names(string query, string expected)
    {
        AppEntry App(string name, string? target, string? arguments = null, string? package = null) =>
            new() { Id = name, Name = name, Launch = new LaunchSpec(LaunchKind.ShellItem, target ?? "x"), TargetPath = target, Arguments = arguments, PackageFamilyName = package };
        var engine = new SearchEngine();
        engine.Rebuild(new[]
        {
            App("Google Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe"), App("My Web Page", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "--app-id=abc"),
            App("WhatsApp", null, package: "5319275A.WhatsAppDesktop_cv1g1gvanyjgm"), App("Settings", null, package: "windows.immersivecontrolpanel_cw5n1h2txyewy"), App("File Explorer", null),
        }.Select(a => new SearchDocument(a.Id, a.Name, null, null, SearchAliases.For(a), 0)));
        Assert.Equal([expected], Ids(engine, query));
    }

    [Fact]
    public void Explorer_answers_to_its_english_name_on_every_windows()
    {
        var app = new AppEntry { Id = "x", Name = "エクスプローラー", Aumid = "Microsoft.Windows.Explorer", Launch = new LaunchSpec(LaunchKind.AppsFolder, "Microsoft.Windows.Explorer") };
        Assert.Contains("file explorer", SearchAliases.For(app));
    }

    // ---- Highlighting ----

    [Theory]
    [InlineData("vis code", "Visual Studio Code", "[Vis]ual Studio [Code]")]
    [InlineData("vsc", "Visual Studio Code", "[V]isual [S]tudio [C]ode")]
    [InlineData("vscode", "Visual Studio Code", "[V]isual [S]tudio [Code]")]
    [InlineData("pokemon", "Pokémon TCG Live", "[Pokémon] TCG Live")]
    [InlineData("pokemon", "Poke\u0301mon", "[Poke\u0301mon]")]
    [InlineData("clancys", "Tom Clancy's Game", "Tom [Clancy's] Game")]
    [InlineData("battle net", "Battle.net", "[Battle].[net]")]
    [InlineData("تفاح", "أحب التُّفَّاح جداً", "أحب ال[تُّفَّاح] جداً")]
    [InlineData("القران", "القرآن الكريم", "[القرآن] الكريم")]
    [InlineData("strasse", "Große Straße", "Große [Straße]")]
    [InlineData("aeon", "Æon Flux", "[Æon] Flux")]
    [InlineData("spotfy", "Spotify", "[Spot]i[fy]")]
    [InlineData("discrod", "Discord", "[Discord]")]
    [InlineData("rocket", "🚀 Rocket League", "🚀 [Rocket] League")]
    [InlineData("tool tools", "Tools", "[Tools]")]
    [InlineData("ؤاقخةث", "Google Chrome", "Google [Chrome]")]
    [InlineData("bo6", "Call of Duty: Black Ops 6", "Call of Duty: [B]lack [O]ps [6]")]
    [InlineData("ad", "Übung (Äd)", "Übung ([Äd])")]
    public void Matches_point_into_the_original_name(string query, string name, string expected) =>
        Assert.Equal(expected, Marked(Assert.Single(Engine(name).Search(query))));

    [Fact]
    public void Ranges_are_always_sorted_separate_and_inside_the_name()
    {
        var random = new Random(4711);
        const string letters = "abcdeé'- .:STX64شلاأُ🚀ßﬁ";
        string Text(int max) => string.Concat(Enumerable.Range(0, random.Next(1, max)).Select(_ => letters[random.Next(letters.Length)]));
        for (var round = 0; round < 3000; round++)
        {
            var name = Text(24);
            var engine = Engine(name, name + " " + Text(5));
            foreach (var hit in engine.Search(Text(7)))
            {
                var end = -1;
                foreach (var range in hit.NameMatches)
                {
                    Assert.True(range.Start > end && range.Length > 0 && range.Start + range.Length <= hit.Id.Length, $"{name} {range}");
                    end = range.Start + range.Length;
                }
            }
        }
    }

    // ---- Behaviour of the index ----

    [Fact]
    public void Equal_scores_are_ordered_by_name_whatever_the_input_order()
    {
        Assert.Equal(["Tool A", "Tool B", "Tool C"], Ids(Engine("Tool C", "Tool A", "Tool B"), "tool"));
        Assert.Equal(["Tool A", "Tool B", "Tool C"], Ids(Engine("Tool B", "Tool C", "Tool A"), "tool"));
    }

    [Fact]
    public void The_limit_is_respected()
    {
        var engine = Engine(Enumerable.Range(0, 200).Select(i => $"Tool {i:000}").ToArray());
        Assert.Equal(60, engine.Search("tool").Count);
        Assert.Equal(["Tool 000", "Tool 001"], engine.Search("tool", 2).Select(h => h.Id));
        Assert.Empty(engine.Search("tool", 0));
    }

    [Fact]
    public void Strange_documents_and_queries_are_survived()
    {
        var engine = new SearchEngine();
        Assert.Empty(engine.Search("a"));
        engine.Rebuild([
            new("1", "", "", "", [], double.NaN), new("2", "🚀🚀", null, null, ["", "rocket"], 5), new("3", new string('a', 500) + " b", null, null, null!, -1),
        ]);
        Assert.Equal("2", Assert.Single(engine.Search("rocket")).Id);
        Assert.Equal("3", Assert.Single(engine.Search(new string('a', 5000))).Id);
        Assert.NotNull(engine.Search(string.Concat(Enumerable.Repeat("لا ", 60))));
        Assert.NotNull(engine.Search(new string('x', 40) + " " + new string('y', 40)));
        Assert.NotNull(engine.Search("\ud83d"));
    }

    [Fact]
    public async Task Searching_while_rebuilding_sees_one_index_or_the_other()
    {
        var engine = new SearchEngine();
        SearchDocument[] Set(string prefix) => Enumerable.Range(0, 300).Select(i => new SearchDocument($"{prefix}{i}", $"Tool {prefix} {i}", null, null, [], 0)).ToArray();
        var (a, b) = (Set("alpha"), Set("beta"));
        engine.Rebuild(a);
        using var stop = new CancellationTokenSource();
        var rebuilding = Task.Run(() => { while (!stop.IsCancellationRequested) { engine.Rebuild(b); engine.Rebuild(a); } });
        var searches = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 300; i++)
            {
                var hits = engine.Search("tool", 1000);
                Assert.Equal(300, hits.Count);
                Assert.Single(hits.Select(h => h.Id[0]).Distinct());
            }
        }));
        try { await Task.WhenAll(searches); }
        finally { stop.Cancel(); await rebuilding; }
    }

    // ---- Speed ----

    [Fact]
    public void Search_is_fast_enough_for_every_key_press()
    {
        var random = new Random(1);
        string[] words = [.. Library.SelectMany(n => n.Split(' ')), "Studio", "Player", "Manager", "Editor", "Launcher", "Pro", "Tools", "Center"];
        SearchDocument[] Documents(int count) => Enumerable.Range(0, count).Select(i => new SearchDocument(
            $"id{i}", string.Join(' ', Enumerable.Range(0, random.Next(1, 5)).Select(_ => words[random.Next(words.Length)])),
            "Publisher " + words[random.Next(words.Length)], "Productivity", ["keyword" + i, words[random.Next(words.Length)].ToLowerInvariant()], random.NextDouble())).ToArray();
        string[] queries = ["s", "st", "ste", "steam", "vsc", "visual studio code", "discrod", "photshop maneger", "zzzzzzzz", "ؤاقخةث", "microsoft edge pro", "abcdefghijkl"];

        foreach (var (count, bound) in new[] { (500, 15.0), (5000, 75.0) })
        {
            var documents = Documents(count);
            var engine = new SearchEngine();
            var watch = Stopwatch.StartNew();
            engine.Rebuild(documents);
            output.WriteLine($"{count} documents: rebuild {watch.Elapsed.TotalMilliseconds:F1} ms");
            for (var i = 0; i < 40; i++)
                foreach (var q in queries) engine.Search(q);

            foreach (var q in queries)
            {
                var times = new double[21];
                for (var i = 0; i < times.Length; i++)
                {
                    watch.Restart();
                    engine.Search(q);
                    times[i] = watch.Elapsed.TotalMilliseconds;
                }
                Array.Sort(times);
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                var hits = engine.Search(q).Count;
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                output.WriteLine($"  {q,-20} {hits,3} hits  median {times[10]:F3} ms  worst {times[^1]:F3} ms  {allocated / 1024.0:F0} KB");
                Assert.True(times[10] < bound, $"{q} took {times[10]:F2} ms on {count} documents");
            }
        }
    }
}
