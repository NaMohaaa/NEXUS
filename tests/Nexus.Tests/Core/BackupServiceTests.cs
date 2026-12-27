using System.Text.Json;
using Nexus.Core;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Tests.CoreServices;

public sealed class BackupServiceTests : IDisposable
{
    private sealed class Pc : IDisposable
    {
        public Pc()
        {
            Settings = new SettingsService(Data.Paths);
            Library = new LibraryService(Data.Paths);
            Backup = new BackupService(Data.Paths, Settings, Library, Clock);
        }

        public TestData Data { get; } = new();
        public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
        public SettingsService Settings { get; }
        public LibraryService Library { get; }
        public BackupService Backup { get; }
        public string[] BackupNames => Directory.GetFiles(Data.Paths.Backups).Select(f => Path.GetFileName(f)!).Order().ToArray();

        public void Dispose()
        {
            Settings.Dispose();
            Library.Dispose();
            Data.Dispose();
        }
    }

    private readonly Pc _here = new();
    private readonly Pc _there = new();
    private string ExportPath => Path.Combine(_here.Data.Folder, "export", "my nexus.json");

    public void Dispose()
    {
        _here.Dispose();
        _there.Dispose();
    }

    [Fact]
    public void Everything_travels_except_the_window_position()
    {
        _here.Settings.Update(s => s with { Theme = ThemeMode.Light, ExtraFolders = [@"D:\Apps"], Placement = new(1, 1, 500, 500, false, null, 96) });
        _here.Library.SetFavorite("a", true);
        _here.Library.SetCategory(["a"], _here.Library.CreateCategory("Mine").Id);
        _here.Library.AddManual("Tool", @"C:\t.exe");
        _here.Library.AddToCollection(_here.Library.CreateCollection("C").Id, ["a"]);
        _here.Backup.Export(ExportPath);

        var placement = new WindowPlacement(9, 9, 900, 900, true, "Other", 144);
        _there.Settings.Update(s => s with { Placement = placement, FirstRunDone = true });
        _there.Library.SetFavorite("local", true);
        _there.Backup.Import(ExportPath);

        Assert.Equal(ThemeMode.Light, _there.Settings.Current.Theme);
        Assert.Equal([@"D:\Apps"], _there.Settings.Current.ExtraFolders);
        Assert.Equal(placement, _there.Settings.Current.Placement);
        Assert.True(_there.Settings.Current.FirstRunDone);
        Assert.Equal(Json(_here.Library.Data), Json(_there.Library.Data));

        // Saved right away, and the state from before is available as a backup that can itself be imported.
        Assert.Equal(["a"], JsonFile.Load(_there.Data.Paths.Library, NexusJson.Default.LibraryData)!.FavoriteOrder);
        var safety = Assert.Single(_there.Backup.ListBackups());
        _there.Backup.Import(safety.Path);
        Assert.Equal(["local"], _there.Library.Data.FavoriteOrder);

        static string Json(LibraryData d) => JsonSerializer.Serialize(d, NexusJson.Default.LibraryData);
    }

    [Fact]
    public void Exporting_leaves_only_the_file_and_can_overwrite()
    {
        _here.Backup.Export(ExportPath);
        _here.Library.SetFavorite("a", true);
        _here.Backup.Export(ExportPath);
        Assert.Equal([ExportPath], Directory.GetFiles(Path.GetDirectoryName(ExportPath)!));
        Assert.Contains("\"nexus-export\"", File.ReadAllText(ExportPath));
    }

    [Fact]
    public void Shortcuts_archived_on_this_pc_stay_known()
    {
        var existing = Path.Combine(_there.Data.Folder, "exists.lnk");
        File.WriteAllText(existing, "");
        ArchivedShortcut Shortcut(string path) => new(@"C:\Desktop\x.lnk", path, DateTimeOffset.UnixEpoch);
        _here.Library.SetArchivedShortcuts([Shortcut(existing), Shortcut(@"Q:\only\on\the\other\pc.lnk")]);
        _here.Backup.Export(ExportPath);

        var local = Shortcut(@"C:\Archive\local.lnk");
        _there.Library.SetArchivedShortcuts([local]);
        _there.Backup.Import(ExportPath);
        Assert.Equal([local, Shortcut(existing)], _there.Library.Data.ArchivedShortcuts);
    }

    [Fact]
    public void An_import_shows_what_it_would_start_before_it_changes_anything()
    {
        _here.Library.SetFavorite("plain", true);
        _here.Library.SetEdits("chrome", new AppEdits(null, null, null, "powershell.exe", "-File\n\n\n   evil.ps1", null, AlwaysAdmin: true));
        _here.Library.SetEdits("icon", new AppEdits(null, null, "//server.invalid/x.ico", null, null, null, false));
        _here.Library.SetEdits("same", new AppEdits(null, null, null, @"C:\same.exe", null, null, false));
        _here.Library.AddManual("Tool\nCalculator: calc.exe\u202E", @"C:\t.exe");
        _here.Library.AddManual("Known", @"C:\known.exe");
        _here.Settings.Update(s => s with { ExtraFolders = [@"\\server.invalid\apps", @"D:\Known"] });
        _here.Backup.Export(ExportPath);

        _there.Library.SetEdits("same", new AppEdits(null, null, null, @"C:\same.exe", null, null, false));
        _there.Library.AddManual("Known", @"C:\known.exe");
        _there.Settings.Update(s => s with { ExtraFolders = [@"D:\Known"] });
        var (library, settings) = (_there.Library.Data, _there.Settings.Current);

        Assert.Equal(
            [("chrome", "powershell.exe -File evil.ps1", true), ("icon", "//server.invalid/x.ico", false), (null, @"C:\t.exe", false), (null, @"\\server.invalid\apps", false)],
            _there.Backup.Review(ExportPath).Select(c => (c.AppId, c.Command, c.AsAdmin)));
        Assert.DoesNotContain(_there.Backup.Review(ExportPath), c => c.Name.Contains('\n') || c.Name.Contains('\u202E')); // the second turns the text around
        Assert.Same(library, _there.Library.Data);
        Assert.Same(settings, _there.Settings.Current);

        _there.Backup.Import(ExportPath);
        Assert.Empty(_there.Backup.Review(ExportPath)); // the same file again brings nothing new
    }

    /// <summary>What the review shows of a library that somebody wrote by hand.</summary>
    private IReadOnlyList<ImportedCommand> Shown(string library, params AppEntry[] entries)
    {
        var path = Path.Combine(_there.Data.Folder, "strange.json");
        File.WriteAllText(path, $$"""{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": {{library}} }""");
        return _there.Backup.Review(path, entries).Commands;
    }

    [Theory]
    [InlineData(@"\\evil.invalid\s\a.ico"), InlineData(@" \\evil.invalid\s\a.ico"), InlineData("\u200B \u200B\\\\evil.invalid\\s\\a.ico"), InlineData("\" \"//evil.invalid/s/a.ico\"")]
    [InlineData(@"%LOGONSERVER%.evil.invalid\s\a.ico"), InlineData(@"\%HOMEPATH%\a.ico")]
    public void An_icon_on_a_server_cannot_hide_from_the_review(string icon)
    {
        var library = JsonSerializer.Serialize(new { schema = 1, apps = new { chrome = new { iconPath = icon } } });
        var shown = Assert.Single(Shown(library)).Command;
        _here.Backup.Import(Path.Combine(_there.Data.Folder, "strange.json"));
        Assert.Equal(Signs.OneLine(_here.Library.Data.Apps["chrome"].IconPath!), shown); // as it is stored
    }

    [Theory]
    [InlineData("\u2800", true), InlineData("\u3164", true), InlineData("\U000E0041", false), InlineData("\uFE0F", false), InlineData("\n", true), InlineData("\u202E", false), InlineData("\u00A0", true)]
    public void Nothing_in_a_command_pushes_the_rest_out_of_sight(string hidden, bool isSpace)
    {
        string Command(string arguments) => Shown(JsonSerializer.Serialize(new { schema = 1, apps = new { chrome = new { target = @"C:\c.exe", arguments, workingDirectory = @"D:\w" } } }))[0].Command;
        Assert.Equal($@"C:\c.exe a{(isSpace ? " " : "")}--evil (in D:\w)", Command("a" + string.Concat(Enumerable.Repeat(hidden, 300)) + "--evil"));
        Assert.Equal(@"C:\c.exe □ (in D:\w)", Command("\u2800"));
        Assert.Equal($@"C:\c.exe {new string('x', 200)}… (+100) …{new string('x', 100)} (in D:\w)", Command(new string('x', 400)));
    }

    /// <summary>The keys of a program are easy to guess, and by them its new tile finds what the user had chosen for the old one.</summary>
    [Fact]
    public void A_command_is_shown_at_the_app_that_will_have_it()
    {
        var chrome = TestData.Entry("chrome", "Google Chrome", "exe:chrome");
        var shown = Assert.Single(Shown("""{ "schema": 1, "apps": { "zzz": { "lastKnownName": "My old backup tool", "target": "C:\\e.exe", "keys": ["exe:chrome"] } } }""", chrome));
        Assert.Equal(("chrome", "Google Chrome", @"C:\e.exe"), (shown.AppId, shown.Name, shown.Command));
        _there.Backup.Import(Path.Combine(_there.Data.Folder, "strange.json"));
        _there.Library.Reconcile([chrome]);
        Assert.Equal(@"C:\e.exe", _there.Library.Data.Apps["chrome"].Target);
    }

    [Fact]
    public void What_was_reviewed_is_what_is_imported()
    {
        _there.Backup.Export(ExportPath);
        var import = _there.Backup.Review(ExportPath, []);
        File.WriteAllText(ExportPath, "something else");
        _there.Library.SetFavorite("a", true);
        _there.Backup.Import(import);
        Assert.Empty(_there.Library.Data.Apps);
    }

    [Fact]
    public void A_small_file_cannot_take_all_the_memory()
    {
        var zeros = string.Join(',', Enumerable.Repeat("0", 1_100_000));
        Assert.Contains("not a NaRa export", Assert.Throws<InvalidDataException>(() => Shown($$"""{ "schema": 1, "apps": { "x": { "keys": [{{zeros}}] } } }""")).Message);
    }

    [Fact]
    public void A_backup_stays_even_if_others_are_from_the_future()
    {
        _here.Backup.Export(ExportPath);
        for (var day = 1; day <= 14; day++)
        {
            File.WriteAllText(Path.Combine(_here.Data.Paths.Backups, $"nexus-2031-01-{day:00}.json"), "");
            File.WriteAllText(Path.Combine(_here.Data.Paths.Backups, $"nexus-before-import-2031-01-{day:00}-100000-000.json"), "");
        }
        _here.Backup.Import(ExportPath);
        _here.Backup.BackupIfDue();
        Assert.Equal((19, 2), (_here.BackupNames.Length, _here.BackupNames.Count(n => n.Contains("2026-12-25"))));
    }

    [Fact]
    public void An_import_cannot_name_a_document_as_an_archived_shortcut()
    {
        var thesis = Path.Combine(_there.Data.Folder, "thesis.docx");
        File.WriteAllText(thesis, "");
        _here.Library.SetArchivedShortcuts([new ArchivedShortcut(@"C:\Elsewhere\thesis.docx", thesis, DateTimeOffset.UnixEpoch)]);
        _here.Backup.Export(ExportPath);
        _there.Backup.Import(ExportPath);
        Assert.Empty(_there.Library.Data.ArchivedShortcuts); // "Put back" would move it away
    }

    [Fact]
    public void An_export_from_before_a_setting_existed_leaves_that_setting_at_its_default()
    {
        var path = Path.Combine(_there.Data.Folder, "old.json");
        File.WriteAllText(path, """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1, "theme": "Light" }, "library": { "schema": 1, "apps": { "a": { "favorite": true } } } }""");
        _there.Backup.Import(path);
        Assert.Equal((ThemeMode.Light, true, AppSources.All), (_there.Settings.Current.Theme, _there.Settings.Current.CloseToTray, _there.Settings.Current.Sources));
        Assert.Equal(["a"], _there.Library.Data.FavoriteOrder);
    }

    public static TheoryData<string, string> BadFiles => new()
    {
        { "text", "hello" },
        { "empty", "" },
        { "other json", """{ "name": "something else" }""" },
        { "array", "[]" },
        { "settings.json", """{ "schema": 1, "theme": "Dark" }""" },
        { "cut off", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": { "a": {""" },
        { "newer", """{ "format": "nexus-export", "schema": 2, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": {} } }""" },
        { "newer library", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 2, "apps": {} } }""" },
        { "no schema", """{ "format": "nexus-export", "settings": { "schema": 1 }, "library": { "schema": 1, "apps": {} } }""" },
        { "no library", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 } }""" },
        { "hollow library", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1 } }""" },
        { "null settings", """{ "format": "nexus-export", "schema": 1, "settings": null, "library": { "schema": 1, "apps": {} } }""" },
        { "wrong type", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": { "a": { "favorite": 3 } } } }""" },
        { "null app", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": { "a": null } } }""" },
        { "null id", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": {}, "favoriteOrder": [null] } }""" },
        { "nameless collection", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": {}, "collections": [ { "id": "c" } ] } }""" },
        { "manual without target", """{ "format": "nexus-export", "schema": 1, "settings": { "schema": 1 }, "library": { "schema": 1, "apps": {}, "manualApps": [ { "id": "m", "name": "n", "target": " " } ] } }""" },
    };

    [Theory]
    [MemberData(nameof(BadFiles))]
    public void A_bad_file_changes_nothing(string what, string content)
    {
        _there.Library.SetFavorite("local", true);
        var (library, settings) = (_there.Library.Data, _there.Settings.Current);
        var path = Path.Combine(_there.Data.Folder, "bad.json");
        File.WriteAllText(path, content);

        var error = Assert.Throws<InvalidDataException>(() => _there.Backup.Import(path));

        Assert.EndsWith(".", error.Message);
        Assert.Contains("NaRa", error.Message);
        Assert.Equal(what.StartsWith("newer"), error.Message.Contains("newer version"));
        Assert.Same(library, _there.Library.Data);
        Assert.Same(settings, _there.Settings.Current);
        Assert.Empty(_there.Backup.ListBackups());
    }

    [Fact]
    public void A_missing_file_is_reported_as_missing() =>
        Assert.Throws<FileNotFoundException>(() => _here.Backup.Import(Path.Combine(_here.Data.Folder, "nope.json")));

    [Fact]
    public void One_backup_per_day_and_fourteen_in_total()
    {
        var mine = Path.Combine(_here.Data.Paths.Backups, "nexus-notes.json");
        File.WriteAllText(mine, "the user's own file");
        for (var day = 0; day < 20; day++)
        {
            _here.Backup.BackupIfDue();
            _here.Clock.Now = _here.Clock.Now.AddHours(5);
            _here.Backup.BackupIfDue();
            _here.Clock.Now = _here.Clock.Now.AddHours(19);
        }
        var names = _here.BackupNames;
        Assert.Equal(15, names.Length);
        Assert.Contains("nexus-notes.json", names);
        Assert.Equal("nexus-2026-12-31.json", names[0]);
        Assert.Equal("nexus-2027-01-13.json", names[13]);

        var listed = _here.Backup.ListBackups();
        Assert.Equal(14, listed.Count);
        Assert.EndsWith("nexus-2027-01-13.json", listed[0].Path);
        Assert.Equal(listed.OrderByDescending(b => b.When).Select(b => b.Path), listed.Select(b => b.Path));
    }

    [Fact]
    public void Todays_backup_is_not_overwritten()
    {
        _here.Library.SetFavorite("a", true);
        _here.Backup.BackupIfDue();
        _here.Library.SetFavorite("b", true);
        _here.Backup.BackupIfDue();
        var backup = Assert.Single(_here.Backup.ListBackups());
        Assert.Equal(["a"], JsonFile.Load(backup.Path, NexusJson.Default.ExportFile)!.Library.FavoriteOrder);
    }

    [Fact]
    public void A_backup_that_cannot_be_written_is_not_the_callers_problem()
    {
        Directory.Delete(_here.Data.Paths.Backups);
        File.WriteAllText(_here.Data.Paths.Backups, "a file where the folder should be");
        _here.Backup.BackupIfDue();
        Assert.Empty(_here.Backup.ListBackups());
        // Without a safety net there is no import either.
        _there.Backup.Export(ExportPath);
        Assert.ThrowsAny<IOException>(() => _here.Backup.Import(ExportPath));
    }

    [Fact]
    public void Safety_backups_do_not_pile_up()
    {
        _here.Backup.Export(ExportPath);
        for (var i = 0; i < 8; i++)
        {
            _here.Clock.Now = _here.Clock.Now.AddMinutes(1);
            _here.Backup.Import(ExportPath);
        }
        Assert.Equal(5, _here.Backup.ListBackups().Count);
    }
}
