using Nexus.Core.Diary;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Tests.CoreServices;

public sealed class DiaryTests
{
    private const AppSources Installed = AppSources.AppsFolder | AppSources.StartMenu | AppSources.Registry;
    private static readonly DateTimeOffset Start = new(new DateTime(2026, 12, 20, 12, 0, 0));

    /// <summary>A PC whose scans take place when the test says so.</summary>
    private sealed class Pc : IPathProbe
    {
        public DateTimeOffset Now = Start;
        public List<AppEntry> Apps = [];
        public List<StartupProgram>? Startup = [];
        public HashSet<string> Missing = [], Away = [];
        public Dictionary<string, DateTimeOffset> Created = [];
        public AppSources Enabled = AppSources.All, Failing;
        public string[] Folders = [];
        public string Reader = "1";
        public HashSet<(string, DiaryKind)> Own = [];
        public string? Disk;
        public DateTimeOffset? Watching;
        public DiaryData Data = new();

        public PathState Check(string path) => Away.Contains(path) ? PathState.Away : Missing.Contains(path) ? PathState.Missing : PathState.Exists;

        public void Scan(double minutesLater = 0)
        {
            Now = Now.AddMinutes(minutesLater);
            Data = DiaryRules.Compare(Data, new DiaryScan
            {
                Now = Now, Apps = [.. Apps], Enabled = Enabled, Sources = Enabled & ~Failing, Folders = Folders, Reader = Reader, WatchingSince = Watching, Startup = Startup?.ToArray(),
                Paths = this, CreatedAt = p => Created.TryGetValue(p, out var time) ? time : null, Describe = p => "About " + PathRules.FileName(p), IsOwnWork = (name, kind) => Own.Contains((name, kind)), DiskOf = p => p.StartsWith('E') ? Disk : null,
            });
        }

        /// <summary>Like NaRa does after a change: once more after a good minute.</summary>
        public void ScanTwice(double minutesLater = 5) { Scan(minutesLater); Scan(1.25); }

        public AppEntry Install(string name, string version = "1.0", string? publisher = "Maker", string? file = null, AppSources sources = Installed)
        {
            file ??= $@"C:\Program Files\{name}\{name}.exe";
            Missing.Remove(file);
            Created[file] = Now;
            var app = App(name, version, publisher, file, sources) with { FirstSeen = Now };
            Apps.Add(app);
            return app;
        }

        public void Uninstall(AppEntry app)
        {
            Apps.RemoveAll(a => a.Id == app.Id);
            if (app.TargetPath is { } file) Missing.Add(file);
        }

        public void Change(AppEntry app, Func<AppEntry, AppEntry> change) => Apps[Apps.FindIndex(a => a.Id == app.Id)] = change(app);

        public string[] Lines => [.. Data.Entries.Select(e => $"{e.Kind} {e.Name}{(e.FromVersion is null ? "" : $" {e.FromVersion}>{e.ToVersion}")}{(e.DayOnly ? $" {e.When:MM-dd}" : "")}{(e.After is { } a ? $" after {a:MM-dd HH:mm}" : "")}")];
    }

    private static AppEntry App(string name, string? version, string? publisher, string? file, AppSources sources) => new()
    {
        Id = "id-" + name, Name = name, Version = version, Publisher = publisher, TargetPath = file, Sources = sources, FirstSeen = Start.AddYears(-1),
        Launch = new LaunchSpec(LaunchKind.ShellItem, file ?? name), Keys = file is null ? [] : [.. IdentityKeys.ExeKeys(file, null)],
    };

    private static Pc With(params string[] names)
    {
        var pc = new Pc();
        foreach (var name in names) pc.Install(name);
        pc.Scan();
        return pc;
    }

    // ---- The first scan ----

    [Fact]
    public void The_first_scan_adds_nothing_but_what_Windows_has_dated()
    {
        var pc = new Pc();
        pc.Install("Dated");
        pc.Install("Undated");
        pc.Install("Ancient");
        pc.Install("Hand-made shortcut", sources: AppSources.Desktop);
        pc.Apps = [.. pc.Apps.Select(a => a with
        {
            InstalledAt = a.Name switch { "Undated" => null, "Ancient" => Start.AddYears(-3), _ => new DateTimeOffset(new DateTime(2026, 11, 2, 9, 30, 0)) },
        })];
        pc.ScanTwice(0);
        Assert.Equal(["Added Dated 11-02"], pc.Lines);
        Assert.Equal(Start, pc.Data.Since);
        Assert.False(DiaryRules.IsWaiting(pc.Data));
    }

    [Fact]
    public void What_is_not_an_app_on_this_PC_is_never_listed()
    {
        var pc = With();
        foreach (var (kind, name) in new[] { (EntryKind.Uninstaller, "Uninstall X"), (EntryKind.Helper, "Crash reporter"), (EntryKind.SystemTool, "Event Viewer"), (EntryKind.WebLink, "Website") })
            pc.Change(pc.Install(name), a => a with { Kind = kind });
        pc.Install("Command prompt for X", file: @"C:\Windows\System32\cmd.exe");
        pc.Install("Only in NaRa", sources: AppSources.Manual);
        pc.Change(pc.Install("Link to a game"), a => a with { TargetPath = null, InstallLocation = null });
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        Assert.Empty(pc.Data.Apps);
    }

    // ---- Added ----

    [Fact]
    public void A_new_app_is_written_down_once_a_second_scan_confirms_it()
    {
        var pc = With("Old");
        pc.Now = pc.Now.AddMinutes(9);
        pc.Install("New", "2.0");
        pc.Scan();
        Assert.Empty(pc.Data.Entries);
        Assert.True(DiaryRules.IsWaiting(pc.Data));
        pc.Scan(0.3);
        Assert.Empty(pc.Data.Entries);
        Assert.True(DiaryRules.IsWaiting(pc.Data));
        pc.Scan(1);
        var entry = Assert.Single(pc.Data.Entries);
        Assert.Equal((DiaryKind.Added, "New", "id-New", "2.0", Start.AddMinutes(9), false), (entry.Kind, entry.Name, entry.AppId, entry.ToVersion, entry.When, entry.ByNaRa));
        Assert.False(DiaryRules.IsWaiting(pc.Data));
        pc.ScanTwice();
        Assert.Single(pc.Data.Entries);
    }

    [Fact]
    public void What_only_shows_up_during_a_setup_is_not_written_down()
    {
        var pc = With("Old");
        var helper = pc.Install("Setup part");
        pc.Scan(5);
        pc.Uninstall(helper);
        pc.ScanTwice(1);
        Assert.Empty(pc.Data.Entries);
        Assert.DoesNotContain(pc.Data.Apps, a => a.Name == "Setup part");
    }

    [Fact]
    public void What_NaRa_finds_by_looking_in_more_places_is_not_new()
    {
        var pc = new Pc { Enabled = AppSources.All & ~AppSources.ProgramFolders };
        pc.Install("Old");
        pc.Scan();
        pc.Enabled = AppSources.All;
        pc.Install("Portable", sources: AppSources.ProgramFolders);
        pc.ScanTwice();
        pc.Folders = [@"D:\Tools"];
        pc.Install("Tool", file: @"D:\Tools\tool.exe", sources: AppSources.ProgramFolders);
        pc.ScanTwice();
        pc.Reader = "2";
        pc.Install("Found by the new version");
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        Assert.Equal(4, pc.Data.Apps.Count);
    }

    [Fact]
    public void A_source_that_fails_for_a_while_changes_nothing()
    {
        var pc = new Pc { Failing = AppSources.AppsFolder };
        pc.Install("Old");
        pc.Scan();
        // It never answered before, so what it finds may have been there for years.
        pc.Failing = AppSources.None;
        var store = pc.Install("Store app", sources: AppSources.AppsFolder);
        pc.Change(store, a => a with { PackageFamilyName = "Family", TargetPath = null });
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);

        pc.Failing = AppSources.AppsFolder;
        pc.Apps.RemoveAll(a => a.Name == "Store app");
        pc.ScanTwice();
        pc.ScanTwice(300);
        Assert.Empty(pc.Data.Entries);
        // Heard before, so a new app that it finds together with its recovery is one.
        pc.Failing = AppSources.None;
        pc.Install("New");
        pc.ScanTwice();
        Assert.Equal(["Added New"], pc.Lines.Where(l => l.StartsWith("Added")));
    }

    [Fact]
    public void An_old_program_does_not_become_new_by_a_shortcut()
    {
        var pc = With("Old", "Suite");
        var portable = pc.Install("Portable", sources: AppSources.Desktop);
        pc.Created[portable.TargetPath!] = Start.AddDays(-40);
        var registered = pc.Install("Registered");
        pc.Created.Remove(registered.TargetPath!);
        pc.Change(registered, a => a with { InstalledAt = new DateTimeOffset(new DateTime(2026, 3, 1)) });
        pc.Install("Suite with other arguments", file: @"C:\Program Files\Suite\Suite.exe");
        pc.Change(pc.Install("Was a helper"), a => a with { FirstSeen = Start.AddDays(-5) });
        pc.ScanTwice();
        // Not today, but on the day that Windows has for it.
        Assert.Equal(["Added Registered 03-01"], pc.Lines);
    }

    [Fact]
    public void After_a_long_pause_the_day_is_the_one_Windows_knows()
    {
        var pc = With("Old", "Updated");
        pc.Now = Start.AddDays(10);
        var app = pc.Install("New");
        pc.Created[app.TargetPath!] = Start.AddDays(4);
        pc.Install("New today");
        pc.Change(pc.Apps.Find(a => a.Name == "Updated")!, a => a with { Version = "1.1", InstalledAt = new DateTimeOffset(Start.AddDays(6).Date) });
        pc.ScanTwice(0);
        Assert.Equal(["Added New today 12-30", "Updated Updated 1.0>1.1 12-26", "Added New 12-24"], pc.Lines);
    }

    [Fact]
    public void What_happened_while_NaRa_was_closed_has_no_time_of_its_own()
    {
        var pc = With("Gone", "Browser", "Dated on its first day");
        pc.Change(pc.Apps[2], a => a with { InstalledAt = new DateTimeOffset(Start.Date) });
        pc.Scan(30);
        pc.Now = Start.AddDays(5);
        pc.Uninstall(pc.Apps[0]);
        pc.Apps = [.. pc.Apps.Select(a => a with { Version = "2.0" })];
        pc.Startup = [Starts("Chat")];
        pc.ScanTwice(0);
        Assert.Equal(["Removed Gone after 12-20 12:30", "StartsWithWindows About Chat.exe after 12-20 12:30", "Updated Browser 1.0>2.0 after 12-20 12:30", "Updated Dated on its first day 1.0>2.0 after 12-20 12:30"], pc.Lines.Order());
        // The hour between two scans is no such pause.
        pc.Uninstall(pc.Apps[0]);
        pc.ScanTwice(60);
        Assert.Equal("Removed Browser", pc.Lines[0]);
    }

    [Fact]
    public void A_clock_that_was_ahead_holds_nothing_up()
    {
        var pc = With("Old", "Gone");
        pc.Now = Start.AddHours(6);
        pc.Uninstall(pc.Apps[1]);
        pc.Install("New");
        pc.Startup = [Starts("Chat")];
        pc.Scan();
        pc.Now = Start.AddHours(1); // put right
        pc.Scan();
        Assert.True(DiaryRules.IsWaiting(pc.Data));
        pc.Scan(1.25);
        Assert.False(DiaryRules.IsWaiting(pc.Data));
        Assert.Equal(3, pc.Data.Entries.Count);
        Assert.All(pc.Data.Entries, e => Assert.Equal(Start.AddHours(1), e.When));
    }

    [Fact]
    public void NaRas_own_work_is_marked()
    {
        var pc = With("Old");
        pc.Own.Add(("New", DiaryKind.Added));
        var app = pc.Install("New");
        pc.ScanTwice();
        Assert.True(Assert.Single(pc.Data.Entries).ByNaRa);
        // Installed by NaRa, but removed in Windows' settings.
        pc.Uninstall(app);
        pc.ScanTwice();
        Assert.False(pc.Data.Entries[0].ByNaRa);
    }

    [Fact]
    public void A_program_that_kept_the_day_it_was_built_is_new_with_its_folder()
    {
        var pc = With("Old");
        var app = pc.Install("OBS Studio");
        pc.Created[app.TargetPath!] = Start.AddDays(-70);
        pc.Created[@"C:\Program Files\OBS Studio"] = pc.Now;
        pc.ScanTwice();
        Assert.Equal(["Added OBS Studio"], pc.Lines);
    }

    [Fact]
    public void A_second_shortcut_of_a_new_app_is_no_history()
    {
        var pc = With("Old");
        var app = pc.Install("Player");
        pc.Change(app, a => a with { InstalledAt = new DateTimeOffset(Start.Date) });
        pc.Change(pc.Install("Player safe mode", file: app.TargetPath), a => a with { InstalledAt = new DateTimeOffset(Start.Date) });
        pc.ScanTwice();
        Assert.Equal(["Added Player"], pc.Lines);
    }

    [Fact]
    public void The_plain_entry_speaks_for_a_program_with_several()
    {
        var pc = With("Old");
        const string file = @"C:\Program Files\Resolve\Resolve.exe";
        void Version(string version)
        {
            pc.Apps.RemoveAll(a => a.TargetPath == file);
            pc.Change(pc.Install("Blackmagic Proxy", version, file: file), a => a with { Arguments = "-pg" });
            pc.Install("DaVinci Resolve", version, file: file);
        }
        Version("1.0");
        pc.ScanTwice();
        Assert.Equal(["Added DaVinci Resolve"], pc.Lines);
        Version("2.0");
        pc.ScanTwice();
        Assert.Equal("Updated DaVinci Resolve 1.0>2.0", pc.Lines[0]);
        foreach (var app in pc.Apps.Where(a => a.TargetPath == file).ToList()) pc.Uninstall(app);
        pc.ScanTwice();
        Assert.Equal(["Removed DaVinci Resolve", "Updated DaVinci Resolve 1.0>2.0", "Added DaVinci Resolve"], pc.Lines);
    }

    [Fact]
    public void A_game_that_took_days_to_download_is_new()
    {
        var pc = With("Old");
        pc.Scan(60 * 24 * 3);
        const string manifest = @"D:\steamapps\appmanifest_7.acf";
        pc.Change(pc.Install("Big game", sources: AppSources.Games), a => a with { TargetPath = null, OriginPaths = [manifest], Kind = EntryKind.Game });
        pc.Created[manifest] = pc.Now.AddDays(-2);
        pc.ScanTwice(1);
        Assert.Equal(["Added Big game"], pc.Lines);
    }

    [Fact]
    public void An_app_that_begins_as_a_mere_link_is_new()
    {
        var pc = With("Old");
        var app = pc.Install("From a launcher");
        pc.Change(app, a => a with { TargetPath = null });
        pc.Scan(5);
        Assert.Single(pc.Data.Apps);
        pc.Change(app, _ => app);
        pc.ScanTwice(0.25);
        Assert.Equal(["Added From a launcher"], pc.Lines);
    }

    [Fact]
    public void While_NaRa_watches_the_time_is_the_right_one()
    {
        var pc = With("Old");
        pc.Watching = Start.AddMinutes(-1);
        pc.Now = Start.AddHours(20);
        pc.Install("New");
        pc.ScanTwice(0);
        Assert.Equal(["Added New"], pc.Lines);
        Assert.Equal(Start.AddHours(20), pc.Data.Entries[0].When);
    }

    // ---- Removed ----

    [Fact]
    public void What_NaRa_removed_and_somebody_installs_again_are_two_lines()
    {
        var pc = With("Old", "Broken");
        pc.Own.Add(("Broken", DiaryKind.Removed));
        pc.Uninstall(pc.Apps[1]);
        pc.ScanTwice();
        pc.Install("Broken");
        pc.ScanTwice(20);
        Assert.Equal(["Added Broken", "Removed Broken"], pc.Lines);
    }

    [Fact]
    public void Installed_again_after_days_without_NaRa_is_a_removal_and_an_addition()
    {
        var pc = With("Old", "Gone");
        pc.Uninstall(pc.Apps[1]);
        pc.ScanTwice();
        pc.Now = Start.AddDays(3);
        pc.Install("Gone", "2.0");
        pc.ScanTwice(0);
        Assert.Equal(["Added Gone 12-23", "Removed Gone"], pc.Lines);
    }

    [Fact]
    public void Another_disk_with_the_same_letter_removes_nothing()
    {
        var pc = new Pc { Disk = "1" };
        var app = pc.Install("Portable", file: @"E:\Tools\portable.exe");
        pc.Scan();
        pc.Disk = "2";
        pc.Uninstall(app);
        pc.ScanTwice();
        pc.ScanTwice(300);
        Assert.Empty(pc.Data.Entries);
        pc.Disk = "1";
        pc.Missing.Clear();
        pc.Apps = [app];
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        pc.Uninstall(app);
        pc.ScanTwice();
        Assert.Equal(["Removed Portable"], pc.Lines);
    }

    [Fact]
    public void A_removed_app_is_written_down_after_a_second_scan_with_the_time_it_was_missed()
    {
        var pc = With("Old", "Gone");
        pc.Uninstall(pc.Apps[1]);
        pc.Scan(30);
        Assert.Empty(pc.Data.Entries);
        pc.Scan(1.25);
        var entry = Assert.Single(pc.Data.Entries);
        Assert.Equal((DiaryKind.Removed, "Gone", "Maker", Start.AddMinutes(30)), (entry.Kind, entry.Name, entry.Publisher, entry.When));
        pc.ScanTwice(200);
        Assert.Single(pc.Data.Entries);
        Assert.Single(pc.Data.Apps);

        // Installed again much later, with the same id and the old date of its folder.
        var back = pc.Install("Gone");
        pc.Created[back.TargetPath!] = Start.AddDays(-90);
        pc.ScanTwice(60 * 24);
        Assert.Equal(["Added Gone after 12-20 15:52", "Removed Gone"], pc.Lines);
    }

    [Fact]
    public void An_app_whose_program_is_still_there_was_not_removed()
    {
        var pc = With("Shortcut deleted", "Drive away");
        pc.Away.Add(pc.Apps[1].TargetPath!);
        var apps = pc.Apps.ToList();
        pc.Apps.Clear();
        pc.ScanTwice();
        pc.ScanTwice(600);
        Assert.Empty(pc.Data.Entries);
        Assert.False(DiaryRules.IsWaiting(pc.Data));
        // Back again, with new ids because the catalog had forgotten them.
        pc.Away.Clear();
        pc.Apps = [.. apps.Select(a => a with { Id = a.Id + "2", FirstSeen = pc.Now })];
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        Assert.Equal(2, pc.Data.Apps.Count);
        // And later really removed.
        foreach (var app in pc.Apps.ToList()) pc.Uninstall(app);
        pc.ScanTwice();
        Assert.Equal(2, pc.Data.Entries.Count);
    }

    [Fact]
    public void Switching_a_source_off_removes_no_Store_apps()
    {
        var pc = new Pc();
        var app = pc.Install("Store app", sources: AppSources.AppsFolder);
        pc.Change(app, a => a with { PackageFamilyName = "Family", TargetPath = null });
        pc.Scan();
        pc.Enabled &= ~AppSources.AppsFolder;
        var kept = pc.Apps.ToList();
        pc.Apps.Clear();
        pc.ScanTwice();
        pc.Enabled = AppSources.All;
        pc.Apps = kept;
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        pc.Apps.Clear();
        pc.ScanTwice();
        Assert.Equal(["Removed Store app"], pc.Lines);
    }

    [Fact]
    public void A_game_is_gone_with_its_manifest_even_if_its_folder_stays()
    {
        var pc = With();
        pc.Change(pc.Install("Game", version: null!, file: null, sources: AppSources.Games), a => a with { TargetPath = null, InstallLocation = @"D:\steamapps\common\Game", OriginPaths = [@"D:\steamapps\appmanifest_1.acf"], Kind = EntryKind.Game });
        pc.ScanTwice();
        pc.Apps.Clear();
        pc.Missing.Add(@"D:\steamapps\appmanifest_1.acf");
        pc.ScanTwice();
        Assert.Equal(["Removed Game", "Added Game"], pc.Lines);
    }

    [Fact]
    public void Squirrel_and_shared_launchers_do_not_vouch_for_an_app()
    {
        var discord = App("Discord", "1", "Discord", @"C:\Local\Discord\Update.exe", Installed);
        Assert.True(DiaryRules.IsListed(discord));
        Assert.Null(DiaryRules.ProofOf(discord));
        var riot = App("VALORANT", "1", "Riot", @"C:\Riot Games\Riot Client\RiotClientServices.exe", Installed) with { Arguments = "--launch-product=valorant", InstallLocation = @"C:\Riot Games\VALORANT\live" };
        Assert.Equal(riot.InstallLocation, DiaryRules.ProofOf(riot));
        Assert.Equal(riot.TargetPath, DiaryRules.ProofOf(riot with { InstallLocation = @"C:\Riot Games\Riot Client" }));
    }

    // ---- Updated ----

    [Fact]
    public void An_update_that_takes_the_app_away_for_a_moment_is_an_update()
    {
        var pc = With("Editor");
        var old = pc.Apps[0];
        pc.Uninstall(old);
        pc.ScanTwice(); // the setup takes its time, so the removal is written down …
        Assert.Equal(["Removed Editor"], pc.Lines);
        pc.Install("Editor", "2.0");
        pc.ScanTwice(3); // … and taken back
        Assert.Equal(["Updated Editor 1.0>2.0"], pc.Lines);
        pc.ScanTwice(600);
        Assert.Single(pc.Data.Entries);
    }

    [Fact]
    public void A_version_in_the_name_is_an_update_unless_both_stay()
    {
        var pc = With("Blender 5.1");
        var old = pc.Apps[0];
        var next = pc.Install("Blender 5.2", "5.2.0");
        pc.Change(next, a => a with { TargetPath = @"C:\Program Files\Blender 5.2\blender.exe" });
        pc.Change(old, a => a with { TargetPath = @"C:\Program Files\Blender 5.1\blender.exe", Version = "5.1.1" });
        var side = new Pc { Apps = [pc.Apps[0]] };
        side.Scan();
        side.Apps.Add(pc.Apps[1]);
        side.ScanTwice();
        Assert.Equal(["Added Blender 5.2"], side.Lines);

        var replaced = new Pc { Apps = [pc.Apps[0]] };
        replaced.Scan();
        replaced.Missing.Add(pc.Apps[0].TargetPath!);
        replaced.Apps = [pc.Apps[1]];
        replaced.ScanTwice();
        Assert.Equal(["Updated Blender 5.2 5.1.1>5.2.0"], replaced.Lines);
    }

    [Fact]
    public void Only_another_version_from_the_same_place_is_an_update()
    {
        var pc = With("App");
        var app = pc.Apps[0];
        void Becomes(Func<AppEntry, AppEntry> change) { pc.Change(app, change); pc.ScanTwice(); }

        Becomes(a => a with { Name = "App!", IconPath = "x", WorkingDirectory = "y" });
        Becomes(a => a with { Version = "v1.0.0.0" });
        Becomes(a => a with { Version = null });
        Becomes(a => a with { Version = "7.3.1", Sources = AppSources.StartMenu }); // the number in the file, while Windows' list says another
        Becomes(a => a with { Version = "1.0" });
        Becomes(a => a with { Version = "12.0", TargetPath = @"C:\Program Files\App\launcher.exe" });
        Becomes(a => a with { Version = "1.0" });
        Assert.Empty(pc.Data.Entries);
        pc.Scan(90); // no longer in Windows' list for good
        Becomes(a => a with { Version = "1.0.1" });
        Assert.Equal(["Updated App 1.0>1.0.1"], pc.Lines);
        pc.Reader = "2";
        Becomes(a => a with { Version = "5.5" });
        Assert.Single(pc.Data.Entries);
    }

    [Fact]
    public void An_update_that_is_not_in_Windows_list_for_a_moment_is_still_one()
    {
        var pc = With("App");
        pc.Change(pc.Apps[0], a => a with { Version = "2.0.0", Sources = AppSources.StartMenu });
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        pc.Change(pc.Apps[0], a => a with { Version = "2.0", Sources = Installed });
        pc.ScanTwice();
        Assert.Equal(["Updated App 1.0>2.0"], pc.Lines);
    }

    [Theory]
    [InlineData("2.1", "v2.1.0.0", false), InlineData("7, 0, 1", "7.0.1", false), InlineData("\"2.4.1\"", "2.4.1", false), InlineData("1.1.0+c711", "1.1.0+d8", false)]
    [InlineData("2.1", null, false), InlineData("beta", "2.1", false), InlineData("2026.08", "2026.8", false)]
    [InlineData("2.1", "2.10", true), InlineData("1.3-beta1", "1.3-beta2", true), InlineData("2.1", "2.1.1", true), InlineData("10", "1", true)]
    public void Versions_are_compared_by_their_numbers(string? a, string? b, bool differ)
    {
        Assert.Equal(differ, AppVersions.Differ(a, b));
        Assert.Equal(differ, AppVersions.Differ(b, a));
    }

    [Theory]
    [InlineData("\"2.4.1\"", "2.4.1"), InlineData("v7.3", "7.3"), InlineData("1.1.0+c7116200965d24ae0f36d77e6b55fe45f02224a1", "1.1.0"), InlineData("vNext", "vNext"), InlineData("0.0.0.0", null), InlineData("0.1", "0.1"), InlineData(" ", null), InlineData(null, null)]
    public void Versions_are_shown_without_ornaments(string? version, string? shown) => Assert.Equal(shown, AppVersions.Show(version));

    // ---- Startup ----

    private static StartupProgram Starts(string name, string? path = null, bool allowed = true, string hive = "User") => new($@"{hive}\{name}", name, path ?? $@"C:\Program Files\{name}\{name}.exe", null, allowed);

    [Fact]
    public void Programs_that_begin_or_stop_to_start_with_Windows()
    {
        var pc = With("Chat", "Game");
        pc.Startup = [Starts("Chat", allowed: false), Starts("Game")];
        pc.Data = new DiaryData();
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);

        pc.Startup = [Starts("Chat"), Starts("xyz1", @"C:\Users\me\AppData\Local\Temp\eld2.exe")];
        pc.Scan(5);
        Assert.Empty(pc.Data.Entries);
        Assert.True(DiaryRules.IsWaiting(pc.Data));
        pc.Scan(1.25);
        Assert.Equal(["NoLongerStarts Game", "StartsWithWindows About eld2.exe", "StartsWithWindows Chat"], pc.Lines.Order());
        Assert.Equal(["id-Chat", "id-Game"], pc.Data.Entries.Select(e => e.AppId).OfType<string>().Order());
        Assert.All(pc.Data.Entries, e => Assert.Equal(Start.AddMinutes(5 + 1.25 + 5), e.When));

        pc.Startup = null; // could not be read
        pc.ScanTwice();
        pc.Startup = [Starts("Chat", allowed: false)];
        pc.ScanTwice();
        Assert.Equal(["NoLongerStarts About eld2.exe", "NoLongerStarts Chat"], pc.Lines.Take(2).Order());
        Assert.Equal(5, pc.Data.Entries.Count);
        pc.Scan(60);
        Assert.Single(pc.Data.Startup!);
    }

    [Fact]
    public void Another_entry_of_the_same_program_is_no_news()
    {
        var pc = With("Chat");
        pc.Startup = [Starts("Chat")];
        pc.ScanTwice();
        var path = pc.Apps[0].TargetPath;
        pc.Data = pc.Data with { Entries = [] };
        pc.Startup = [Starts("Chat"), Starts("Chat for all", path, hive: "Machine")];
        pc.ScanTwice();
        pc.Startup = [Starts("Chat 2", path)];
        pc.ScanTwice();
        Assert.Empty(pc.Data.Entries);
        // A program with several entries is still one line.
        pc.Startup = [];
        pc.ScanTwice();
        Assert.Equal(["NoLongerStarts Chat"], pc.Lines);
    }

    [Fact]
    public void Updates_and_removals_say_nothing_about_startup()
    {
        var pc = new Pc { Startup = [Starts("Chat")] };
        pc.Install("Chat");
        pc.Scan();
        pc.Uninstall(pc.Apps[0]);
        pc.Startup = [];
        pc.ScanTwice();
        pc.Install("Chat", "2.0");
        pc.Startup = [Starts("Chat")];
        pc.ScanTwice(3);
        Assert.Equal(["Updated Chat 1.0>2.0"], pc.Lines);

        pc.Uninstall(pc.Apps[0]); // leaves its entry behind, which starts nothing
        pc.ScanTwice();
        pc.ScanTwice();
        pc.Startup = [];
        pc.ScanTwice(300);
        pc.ScanTwice();
        Assert.Equal(["Removed Chat", "Updated Chat 1.0>2.0"], pc.Lines);
    }

    [Fact]
    public void A_new_app_that_starts_with_Windows_is_two_lines()
    {
        var pc = With("Old");
        pc.Install("Chat");
        // Registered through another program in its folder, and before the catalog knows the folder.
        pc.Startup = [Starts("ChatTray", @"C:\Program Files\Chat\tray\tray.exe")];
        pc.Scan(5);
        pc.Change(pc.Apps[1], a => a with { InstallLocation = @"C:\Program Files\Chat" });
        pc.Scan(1.25);
        Assert.Equal(["Added Chat", "StartsWithWindows Chat"], pc.Lines.Order());
    }

    // ---- Keeping ----

    [Fact]
    public void Old_entries_go()
    {
        var pc = With("Old");
        pc.Data = pc.Data with { Entries = [.. Enumerable.Range(0, DiaryRules.EntriesKept + 50).Select(i => new DiaryEntry { When = Start.AddHours(-i * 5), Kind = DiaryKind.Added, Name = "x" + i })] };
        pc.Install("New");
        pc.ScanTwice();
        Assert.Equal(DiaryRules.EntriesKept, pc.Data.Entries.Count);
        Assert.Equal("New", pc.Data.Entries[0].Name);
        pc.Now = Start.AddYears(1);
        pc.Install("Newer");
        pc.ScanTwice();
        Assert.All(pc.Data.Entries, e => Assert.True(e.When >= Start.AddYears(-1)));
    }

    [Fact]
    public void Survives_a_restart_and_clearing()
    {
        using var data = new TestData();
        var pc = new Pc();
        pc.Install("Old");
        DiaryScan Scan(double minutes) => new()
        {
            Now = pc.Now = pc.Now.AddMinutes(minutes), Apps = [.. pc.Apps], Enabled = AppSources.All, Sources = AppSources.All, Startup = [], Paths = pc,
        };
        var diary = new PcDiary(data.Paths);
        var changes = 0;
        diary.Changed += () => changes++;
        Assert.False(diary.Record(Scan(0)));
        pc.Install("Old friend");
        diary.NoteOwnWork("Old friend 2.0", DiaryKind.Added); // by the clock of the PC, which the scans of this test do not follow
        Assert.True(diary.Record(Scan(5)));
        diary.Flush();

        diary = new PcDiary(data.Paths);
        diary.Changed += () => changes++;
        diary.Record(Scan(2));
        Assert.Equal(1, changes);
        Assert.Equal("Old friend", Assert.Single(diary.Data.Entries).Name);
        diary.Clear();
        Assert.Equal(2, changes);
        diary.Record(Scan(60));
        diary.Flush();
        Assert.Empty(new PcDiary(data.Paths).Data.Entries);
        Assert.Equal(2, new PcDiary(data.Paths).Data.Apps.Count);
    }

    [Fact]
    public void The_last_look_is_kept_when_NaRa_ends()
    {
        using var data = new TestData();
        var pc = With("Old");
        DiaryScan Scan(double hours) => new() { Now = Start.AddHours(hours), Apps = [.. pc.Apps], Enabled = AppSources.All, Sources = AppSources.All, Startup = [], Paths = pc };
        var diary = new PcDiary(data.Paths);
        foreach (var hours in new[] { 0, 12, 1, 2.5 }) // the clock was ahead for a while
        {
            diary.Record(Scan(hours));
            diary.Flush();
            Assert.Equal(Start.AddHours(hours), new PcDiary(data.Paths).Data.LastScan);
        }
    }

    [Fact]
    public void A_damaged_file_does_not_get_in_the_way()
    {
        using var data = new TestData();
        File.WriteAllText(data.Paths.Diary, $$"""
            {"schema":1,"since":"2026-12-01T00:00:00+03:00","lastScan":"2026-12-02T00:00:00+03:00","sources":"All","apps":[null,{"id":null,"name":"x"},{"id":"a","name":"A"}],"startup":[null],
             "entries":[null,{"when":"2026-12-02T00:00:00+03:00","kind":"Exploded","name":"B"},{"when":"2026-12-02T00:00:00+03:00","kind":"Removed","name":null},
             {"when":"2026-12-02T00:00:00+03:00","kind":"Removed","name":"{{new string('n', 5000)}}"}]}
            """);
        var diary = new PcDiary(data.Paths).Data;
        Assert.Equal(200, Assert.Single(diary.Entries).Name.Length);
        Assert.Equal("a", Assert.Single(diary.Apps).Id);
        Assert.Empty(diary.Startup!);
        Assert.NotNull(diary.Folders);
    }

    // ---- The page ----

    [Fact]
    public void Shows_what_was_asked_for_newest_day_first()
    {
        var today = Start.Date;
        DiaryEntry Entry(string name, DiaryKind kind, double daysAgo, bool dayOnly = false) =>
            new() { Name = name, Kind = kind, When = dayOnly ? new DateTimeOffset(today.AddDays(-daysAgo)) : Start.AddDays(-daysAgo), DayOnly = dayOnly };
        DiaryEntry[] entries = [Entry("Tray", DiaryKind.StartsWithWindows, 3.4), Entry("Émile", DiaryKind.Added, 3, dayOnly: true), Entry("Notepad++", DiaryKind.Updated, 0), Entry("ألعاب", DiaryKind.Removed, 0.2), Entry("Old", DiaryKind.NoLongerStarts, 40)];
        string[] Names(DiaryTopic topic = DiaryTopic.All, DiarySpan span = DiarySpan.Any, string text = "") => [.. DiaryQuery.Select(entries, topic, span, text, today).Select(e => e.Name)];

        Assert.Equal(["Notepad++", "ألعاب", "Tray", "Émile", "Old"], Names());
        Assert.Equal(["Tray", "Old"], Names(DiaryTopic.Startup));
        Assert.Equal(["Émile"], Names(DiaryTopic.Added));
        Assert.Equal(["Notepad++", "ألعاب"], Names(span: DiarySpan.Today));
        Assert.Equal(["Notepad++", "ألعاب", "Tray", "Émile"], Names(span: DiarySpan.ThreeDays));
        Assert.Equal(4, Names(span: DiarySpan.Month).Length);
        Assert.Equal(["Émile"], Names(text: " emil"));
        Assert.Equal(["ألعاب"], Names(text: "العاب"));
    }
}
