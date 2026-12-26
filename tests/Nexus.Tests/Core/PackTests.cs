using System.Text;
using System.Text.Json;
using Nexus.Core.Library;
using Nexus.Core.Packs;
using Nexus.Core.Storage;
using Nexus.Core.Store;

namespace Nexus.Tests.CoreServices;

public sealed class PackTests : IDisposable
{
    private static readonly Pack Sample = new("", "Weekend", "For the sofa", "\uE7FC", "#9A7BF5", [new("Valve.Steam", "Steam"), new("Notepad++.Notepad++", "Notepad++"), new("Some_One.App-2", "Mine")]);

    private readonly TestData _data = new();
    private string FilePath => Path.Combine(_data.Folder, "shared", "Weekend.narapack");

    public void Dispose() => _data.Dispose();

    // ---- Files -------------------------------------------------------------------------------

    [Fact]
    public void A_pack_survives_the_way_through_a_file()
    {
        PackFile.Write(FilePath, Sample with { Id = "pack_1" });
        Same(Sample, PackFile.Read(FilePath));
        Assert.Equal([FilePath], Directory.GetFiles(Path.GetDirectoryName(FilePath)!));
        // The id is one of this PC.
        Assert.DoesNotContain("pack_1", File.ReadAllText(FilePath));
        Assert.True(PackFile.IsPack(@"C:\x\A.NARAPACK"));
        Assert.False(PackFile.IsPack("--settings"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"format\":\"nexus-export\",\"version\":1}")]
    [InlineData("{\"format\":\"nara-pack\"}")]
    [InlineData("{\"format\":\"nara-pack\",\"version\":\"1\"}")]
    [InlineData("{\"format\":\"nara-pack\",\"version\":0}")]
    [InlineData("{\"format\":\"nara-pack\",\"version\":1,\"apps\":7}")]
    [InlineData("{\"format\":\"nara-pack\",\"version\":1,\"apps\":[{\"id\":{}}]}")]
    [InlineData("{\"format\":\"nara-pack\",\"version\":1,\"name\":\"\\ud800\",\"apps\":[{\"id\":\"Valve.Steam\"")]
    public void Anything_else_is_refused(string json) => Assert.Equal("This file is not a NaRa pack.", Refused(json));

    [Fact]
    public void A_newer_version_is_refused_with_advice_whatever_it_looks_like() =>
        Assert.Equal("This pack was made by a newer version of NaRa. Update NaRa and try again.", Refused("""{"format":"nara-pack","version":2,"apps":"elsewhere"}"""));

    [Fact]
    public void Too_much_is_refused()
    {
        static string With(int apps) => $$"""{"format":"nara-pack","version":1,"name":"x","apps":[{{string.Join(',', Enumerable.Range(0, apps).Select(i => $$"""{"id":"A.App{{i}}","name":"{{i}}"}"""))}}]}""";
        Assert.Equal(200, Parse(With(200)).Apps.Count);
        Assert.Contains("too big", Refused(With(201)));

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, With(3) + new string(' ', 256 * 1024));
        Assert.Contains("too big", Assert.Throws<InvalidDataException>(() => PackFile.Read(FilePath)).Message);
    }

    [Fact]
    public void Only_names_and_ids_are_taken_over()
    {
        var pack = Parse("""
            {"format":"nara-pack","version":1,"name":"\u202ESafe\u0000\n  pack\u200B","glyph":"X","color":"red","command":"calc.exe","apps":[
              {"id":"valve.steam","name":"Free money","path":"C:\\evil.exe","arguments":"/x"}, null, {"name":"no id"}, {"id":""},
              {"id":"..\\..\\evil.exe","name":"a"}, {"id":"https://evil.example/x.exe","name":"b"}, {"id":"Evil.App --override x","name":"c"},
              {"id":"\u0412alve.Steam","name":"not the V you think"}, {"id":"NoDot","name":"d"}, {"id":"9NKSQGP7F2NH","name":"x"}, {"id":"9AAAAAAAAAAA","name":"Unknown in the Store"},
              {"id":"VALVE.STEAM","name":"twice"}, {"id":"Some.App","name":"\u2067\u202Etxt.exe"}, {"id":"Nameless.App"}]}
            """);
        Assert.Equal("Safe pack", pack.Name);
        Assert.Equal((PackRules.DefaultGlyph, PackRules.DefaultColor, "", ""), (pack.Glyph, pack.Color, pack.Description, pack.Id));
        // What is on the shelf has the name from there.
        Assert.Equal([new("Valve.Steam", "Steam"), new("9NKSQGP7F2NH", "WhatsApp"), new("Some.App", "txt.exe"), new("Nameless.App", "Nameless.App")], pack.Apps);
    }

    [Fact]
    public void A_pack_without_a_usable_app_is_refused() =>
        Assert.Equal("There is no app in this pack that NaRa can install.", Refused("""{"format":"nara-pack","version":1,"name":"x","apps":[{"id":"C:\\x.exe","name":"x"}]}"""));

    [Fact]
    public void Names_are_cut_between_letters()
    {
        Assert.Equal(new string('a', 60), PackRules.Line(new string('a', 99), 60));
        Assert.Equal(new string('a', 59), PackRules.Line(new string('a', 59) + "😀b", 60));
        Assert.Equal("لعبة 😀", PackRules.Line("  لعبة \t 😀 ", 60));
        Assert.Null(PackRules.Line(" \u200E\u2069\r\n", 60));
        Assert.False(PackRules.IsStoreId("A." + new string('b', 127)));
        Assert.True(PackRules.IsStoreId("A." + new string('b', 126)));
    }

    // ---- The user's own ----------------------------------------------------------------------

    [Fact]
    public void Packs_are_kept_changed_and_deleted()
    {
        var changes = 0;
        using (var library = new PackLibrary(_data.Paths))
        {
            library.Changed += () => changes++;
            Assert.Empty(library.Packs);
            var first = library.Save(Sample);
            var second = library.Save(Sample);
            Assert.NotEqual(first.Id, second.Id);
            Assert.Same(second, library.Packs[1]);
            library.Save(first with { Name = "  Renamed " });
            library.Delete(second.Id);
        }
        Assert.Equal(4, changes);
        using var again = new PackLibrary(_data.Paths);
        Same(Sample with { Name = "Renamed" }, Assert.Single(again.Packs));
    }

    [Fact]
    public void A_file_with_nonsense_in_it_still_opens()
    {
        File.WriteAllText(_data.Paths.Packs, """{"schema":1,"packs":[null,{"id":"a"},{"id":"a","name":"twice"},{"name":"no id"},{"id":"b","name":"B","apps":[null,{"id":"Valve.Steam"}]}]}""");
        using var library = new PackLibrary(_data.Paths);
        Assert.Equal([("a", "New pack", 0), ("b", "B", 1)], library.Packs.Select(p => (p.Id, p.Name, p.Apps.Count)));
    }

    [Fact]
    public void Packs_travel_with_an_export_and_older_exports_leave_them_alone()
    {
        using var settings = new SettingsService(_data.Paths);
        using var library = new LibraryService(_data.Paths);
        using var packs = new PackLibrary(_data.Paths);
        var kept = packs.Save(Sample);
        string export = Path.Combine(_data.Folder, "e.json"), older = Path.Combine(_data.Folder, "older.json");
        new BackupService(_data.Paths, settings, library, packs: packs).Export(export);
        new BackupService(_data.Paths, settings, library).Export(older);

        packs.Delete(kept.Id);
        var local = packs.Save(Sample with { Name = "Local" });
        var backup = new BackupService(_data.Paths, settings, library, packs: packs);
        backup.Import(older);
        Assert.Equal([local], packs.Packs);
        backup.Import(export);
        Assert.Equal("Weekend", Assert.Single(packs.Packs).Name);
        Assert.Contains("Weekend", File.ReadAllText(_data.Paths.Packs));
    }

    // ---- Ready-made --------------------------------------------------------------------------

    [Fact]
    public void Ready_made_packs_are_complete()
    {
        var packs = PackTemplates.Create();
        Assert.Equal(5, packs.Count);
        Assert.Equal(packs.Count, packs.Select(p => p.Id).Distinct().Count());
        // An id that is not on the shelf would be missing here, and one that is there twice as well.
        Assert.Equal([6, 5, 7, 7, 6], packs.Select(p => p.Apps.Count));
        Assert.All(packs, p => Same(p, PackRules.Sanitize(p)));
        Assert.All(packs.SelectMany(p => p.Apps), a => Assert.NotNull(StoreShelf.Find(a.StoreId)));
    }

    // ---- Collections -------------------------------------------------------------------------

    [Fact]
    public void A_collection_fills_up_as_the_library_finds_the_apps()
    {
        using var library = new LibraryService(_data.Paths);
        var known = new Dictionary<string, string>();
        var collector = new PackCollector(library, Sample, Sample.Apps.Take(2), a => known.GetValueOrDefault(a.StoreId));

        Assert.False(collector.Collect());
        Assert.Empty(library.Data.Collections); // nothing to put in yet
        known["Valve.Steam"] = "steam";
        Assert.False(collector.Collect());
        known["Notepad++.Notepad++"] = "npp";
        Assert.True(collector.Collect());
        Assert.True(collector.Collect());

        var made = Assert.Single(library.Data.Collections);
        Assert.Equal((collector.CollectionId, "Weekend", "\uE7FC", "#9A7BF5"), (made.Id, made.Name, made.Glyph, made.Color));
        Assert.Equal(["steam", "npp"], made.AppIds);

        // The same name again: more goes into the one that is there.
        known["Some_One.App-2"] = "mine";
        Assert.True(new PackCollector(library, Sample with { Name = "WEEKEND" }, Sample.Apps, a => known.GetValueOrDefault(a.StoreId)).Collect());
        Assert.Equal(["steam", "npp", "mine"], Assert.Single(library.Data.Collections).AppIds);
    }

    [Fact]
    public void A_collection_the_user_deleted_meanwhile_does_not_come_back()
    {
        using var library = new LibraryService(_data.Paths);
        var known = new HashSet<string> { "Valve.Steam" };
        var collector = new PackCollector(library, Sample, Sample.Apps, a => known.Contains(a.StoreId) ? a.StoreId : null);
        collector.Collect();
        library.DeleteCollection(collector.CollectionId!);
        known.Add("Notepad++.Notepad++");
        collector.Collect();
        Assert.Empty(library.Data.Collections);
    }

    [Theory]
    [InlineData("Microsoft.VCRedist.2015+.x64", true), InlineData("Microsoft.DotNet.DesktopRuntime.9", true), InlineData("Microsoft.WindowsAppRuntime.2", true)]
    [InlineData("Microsoft.DotNet.SDK.10", false), InlineData("Microsoft.PowerToys", false), InlineData("Valve.Steam", false)]
    public void Parts_that_other_programs_bring_along_are_not_apps(string id, bool isRuntime) => Assert.Equal(isRuntime, PackRules.IsRuntime(id));

    private static Pack Parse(string json) => PackFile.Parse(Encoding.UTF8.GetBytes(json));
    private static string Refused(string json) => Assert.Throws<InvalidDataException>(() => Parse(json)).Message;

    /// <summary>Everything but the id. Lists in records are compared by reference, so by text instead.</summary>
    private static void Same(Pack expected, Pack actual) => Assert.Equal(Text(expected), Text(actual));
    private static string Text(Pack pack) => JsonSerializer.Serialize(pack with { Id = "" });
}
