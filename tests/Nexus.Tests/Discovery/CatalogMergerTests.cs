using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Tests.Discovery;

public class CatalogMergerTests
{
    // ---- One app, many findings --------------------------------------------------------------------

    [Fact]
    public void App_found_by_every_source_is_one_entry_with_the_best_of_each()
    {
        const string exe = @"C:\Program Files\obs-studio\bin\64bit\obs64.exe";
        var entry = Assert.Single(Merge(
            Find.StartMenu("OBS Studio", exe),
            Find.Desktop("OBS Studio", exe),
            Find.ShellEntry("OBS Studio", exe),
            Find.Registry("OBS Studio", exe, publisher: "OBS Project", version: "31.0.1", folder: @"C:\Program Files\obs-studio"),
            Find.InFolder("OBS Studio", exe, @"C:\Program Files\obs-studio")));

        Assert.Equal("OBS Studio", entry.Name);
        Assert.Equal(new LaunchSpec(LaunchKind.ShellItem, @"C:\Start\OBS Studio.lnk"), entry.Launch);
        Assert.Equal(exe, entry.TargetPath);
        Assert.Equal("OBS Project", entry.Publisher);
        Assert.Equal("31.0.1", entry.Version);
        Assert.Equal(AppSources.StartMenu | AppSources.Desktop | AppSources.AppsFolder | AppSources.Registry | AppSources.ProgramFolders, entry.Sources);
    }

    [Fact]
    public void Paths_that_differ_in_case_and_slashes_are_the_same_program()
    {
        Assert.Single(Merge(
            Find.StartMenu("Riot Client", @"C:\Riot Games\Riot Client\RiotClientServices.exe"),
            Find.Desktop("Riot Client", "c:/riot games/riot client/riotclientservices.exe")));
    }

    [Fact]
    public void Arguments_that_only_say_where_the_app_was_started_from_are_ignored()
    {
        const string exe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        Assert.Single(Merge(
            Find.StartMenu("Google Chrome", exe, "--source-shortcut-location=start-menu"),
            Find.Desktop("Google Chrome", exe, "--source-shortcut-location=desktop"),
            Find.Desktop("Chrome", exe)));
    }

    [Fact]
    public void Command_that_removes_a_program_is_its_uninstaller_in_every_language()
    {
        const string app = @"C:\Program Files\Foto\foto.exe", remover = @"C:\Program Files\Foto\fmclean.exe";
        var record = Find.Registry("Foto", app) with { UninstallKey = IdentityKeys.ExeKeys(remover, "/all").First() };
        var entries = Merge(record, Find.StartMenu("Foto", app), Find.StartMenu("Foto törlése", remover, "/all"), Find.StartMenu("Foto rensning", remover));
        Assert.Equal(EntryKind.App, entries.Single(e => e.Name == "Foto").Kind);
        Assert.Equal(EntryKind.Uninstaller, entries.Single(e => e.Name == "Foto törlése").Kind);
        Assert.Equal(EntryKind.App, entries.Single(e => e.Name == "Foto rensning").Kind); // other arguments, another purpose
    }

    [Fact]
    public void App_that_is_registered_as_its_own_uninstaller_stays_an_app()
    {
        const string app = @"C:\Program Files\Foto\foto.exe";
        var record = Find.Registry("Foto", app) with { UninstallKey = IdentityKeys.ExeKeys(app, null).First() };
        Assert.Equal(EntryKind.App, Assert.Single(Merge(record, Find.StartMenu("Foto Deluxe", app))).Kind);
    }

    [Fact]
    public void Store_app_wins_over_shortcuts_to_it()
    {
        var entry = Assert.Single(Merge(
            Find.Packaged("TikTok", "BytedancePte.Ltd.TikTok_6yccndn6064se!App", "Bytedance Pte. Ltd."),
            Find.Desktop("TikTok", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge_proxy.exe", "--app-id=nlalbmkafgmoifbeooblidblkmlhhpnc") with
            { Aumid = "BytedancePte.Ltd.TikTok_6yccndn6064se!App" }));

        Assert.Equal(LaunchKind.AppsFolder, entry.Launch.Kind);
        Assert.Null(entry.TargetPath); // the browser stub is not where the app lives
        Assert.True(entry.IsPackaged);
    }

    [Fact]
    public void Squirrel_apps_are_one_entry_whatever_starts_them()
    {
        const string local = @"C:\Users\me\AppData\Local\Discord";
        var entry = Assert.Single(Merge(
            Find.StartMenu("Discord", local + @"\Update.exe", "--processStart Discord.exe") with { Aumid = "com.squirrel.Discord.Discord" },
            Find.Desktop("Discord", local + @"\app-1.0.9001\Discord.exe"),
            Find.Registry("Discord", local + @"\app.ico", publisher: "Discord Inc.", folder: local),
            Find.InFolder("Discord", local + @"\app-1.0.9001\Discord.exe", local)));
        Assert.Equal("Discord Inc.", entry.Publisher);
    }

    [Fact]
    public void Update_exe_starting_two_programs_gives_two_apps()
    {
        const string update = @"C:\Users\me\AppData\Local\Suite\Update.exe";
        Assert.Equal(2, Merge(Find.StartMenu("Suite Mail", update, "--processStart Mail.exe"), Find.StartMenu("Suite Chat", update, "--processStart Chat.exe")).Count);
    }

    [Theory]
    [InlineData("Battle.net", @"C:\Program Files (x86)\Battle.net\Battle.net Launcher.exe", @"C:\Program Files (x86)\Battle.net\Battle.net.exe")]
    [InlineData("TikTok LIVE Studio", @"C:\Program Files\TikTok LIVE Studio\TikTok LIVE Studio Launcher.exe", @"C:\Program Files\TikTok LIVE Studio\1.37.2\TikTok LIVE Studio.exe")]
    public void Launcher_stub_and_real_program_are_one_app_started_through_the_start_menu(string name, string stub, string real)
    {
        var entry = Assert.Single(Merge(Find.StartMenu(name, stub), Find.Desktop(name, real), Find.Registry(name, real, creates: true)));
        Assert.Equal(stub, entry.TargetPath);
        Assert.Equal(LaunchKind.ShellItem, entry.Launch.Kind);
        Assert.EndsWith(".lnk", entry.Launch.Target);
    }

    [Fact]
    public void Two_shortcuts_with_different_names_meet_through_the_uninstall_entry()
    {
        const string folder = @"C:\Program Files\LGHUB";
        var entry = Assert.Single(Merge(
            Find.StartMenu("LGHUB", folder + @"\lghub.exe"),
            Find.StartMenu("Logitech G HUB", folder + @"\system_tray\lghub_system_tray.exe"),
            Find.Registry("Logitech G HUB", folder + @"\lghub.exe", publisher: "Logitech", folder: folder)));
        Assert.Equal("Logitech G HUB", entry.Name);
        Assert.Equal(@"C:\Start\Logitech G HUB.lnk", entry.Launch.Target);
    }

    [Fact]
    public void Program_on_the_desktop_that_only_starts_the_installed_browser_is_not_a_second_browser()
    {
        var entry = Assert.Single(Merge(
            Find.StartMenu("Firefox", @"C:\Program Files\Mozilla Firefox\firefox.exe") with { Publisher = "Mozilla Corporation" },
            Find.LooseProgram("Firefox", @"C:\Users\me\Desktop\Firefox.exe") with { Publisher = "Mozilla" }));
        Assert.Equal(@"C:\Program Files\Mozilla Firefox\firefox.exe", entry.TargetPath);
    }

    [Fact]
    public void Steam_shortcut_and_library_manifest_are_the_same_game()
    {
        var entry = Assert.Single(Merge(
            Find.Game("Dead by Daylight", "steam://rungameid/381210", @"G:\SteamLibrary\steamapps\common\Dead by Daylight"),
            Find.Desktop("Dead by Daylight", "steam://rungameid/381210"),
            Find.StartMenu("DbD", @"C:\Program Files (x86)\Steam\steam.exe", "-applaunch 381210")));
        Assert.Equal(EntryKind.Game, entry.Kind);
        Assert.Equal("Dead by Daylight", entry.Name);
        Assert.Null(entry.TargetPath);
    }

    [Fact]
    public void Epic_shortcut_matches_its_manifest_despite_other_options()
    {
        Assert.Single(Merge(
            Find.Game("Kena", "com.epicgames.launcher://apps/abc?action=launch&silent=true", @"D:\Epic\Kena"),
            Find.Desktop("Kena", "com.epicgames.launcher://apps/abc?action=launch")));
    }

    // ---- Things that must stay apart -----------------------------------------------------------------

    [Fact]
    public void Same_name_alone_never_merges()
    {
        var entries = Merge(
            Find.StartMenu("Some Remote", @"C:\Users\me\AppData\Local\Programs\Some Remote\Some Remote.exe") with { Publisher = "Some Company" },
            Find.StartMenu("Some Remote", @"C:\Program Files\Brave\Application\chrome_proxy.exe", "--profile-directory=Default --app-id=abcdefghijklmnopabcdefghijklmnop", folder: "Brave Apps"));
        Assert.Equal(2, entries.Count);
        Assert.Equal(2, entries.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public void Web_apps_are_told_apart_by_id_even_if_windows_lists_them_without_arguments()
    {
        const string proxy = @"C:\Program Files\Brave\Application\chrome_proxy.exe";
        var a = new string('a', 32);
        var b = new string('b', 32);
        var entries = Merge(
            Find.StartMenu("Mail", proxy, "--app-id=" + a) with { Aumid = "Brave._crx_a" }, Find.ShellEntry("Mail", proxy) with { Aumid = "Brave._crx_a" },
            Find.StartMenu("Maps", proxy, "--app-id=" + b) with { Aumid = "Brave._crx_b" }, Find.ShellEntry("Maps", proxy) with { Aumid = "Brave._crx_b" });
        Assert.Equal(["Mail", "Maps"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Two_versions_side_by_side_are_two_apps()
    {
        var entries = Merge(
            Find.StartMenu("Blender 5.0", @"C:\Program Files\Blender Foundation\Blender 5.0\blender-launcher.exe"),
            Find.StartMenu("Blender 5.1", @"C:\Program Files\Blender Foundation\Blender 5.1\blender-launcher.exe"),
            Find.Registry("Blender", @"C:\Program Files\Blender Foundation\Blender 5.0\blender-launcher.exe", version: "5.0.1", creates: true),
            Find.Registry("Blender", @"C:\Program Files\Blender Foundation\Blender 5.1\blender-launcher.exe", version: "5.1.1", creates: true));
        Assert.Equal([("Blender 5.0", "5.0.1"), ("Blender 5.1", "5.1.1")], entries.Select(e => (e.Name, e.Version!)));
    }

    [Fact]
    public void Two_modes_of_one_game_are_two_entries()
    {
        Assert.Equal(2, Merge(
            Find.Desktop("Call of Duty Black Ops II - Multiplayer", "steam://rungameid/202990"),
            Find.Desktop("Call of Duty Black Ops II - Zombies", "steam://rungameid/212910")).Count);
    }

    [Fact]
    public void Meaningful_arguments_make_separate_apps()
    {
        const string cmd = @"C:\Windows\System32\cmd.exe";
        var entries = Merge(
            Find.StartMenu("Command Prompt", cmd),
            Find.StartMenu("Node.js command prompt", cmd, @"/k ""C:\Program Files\nodejs\nodevars.bat"""),
            Find.StartMenu("Sticky Notes (new)", @"C:\Office\ONENOTE.EXE", "/memoryWindow start"),
            Find.StartMenu("OneNote", @"C:\Office\ONENOTE.EXE"));
        Assert.Equal(["Command Prompt", "Node.js command prompt", "OneNote", "Sticky Notes (new)"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Store_app_and_web_link_with_the_same_name_stay_apart()
    {
        var entries = Merge(
            Find.Packaged("Get Help", "Microsoft.GetHelp_8wekyb3d8bbwe!App"),
            Find.StartMenu("Get Help", "https://java.com/help", folder: "Java") with { Kind = EntryKind.WebLink });
        Assert.Equal(2, entries.Count);
        Assert.Single(entries, e => e.IsHelper);
    }

    [Fact]
    public void Two_editions_the_vendor_lists_next_to_each_other_keep_their_full_names()
    {
        const string folder = @"C:\Program Files\Cheat Engine";
        var entries = Merge(
            Find.StartMenu("Cheat Engine", folder + @"\Cheat Engine.exe"),
            Find.StartMenu("Cheat Engine (32-bit)", folder + @"\cheatengine-i386.exe"),
            Find.StartMenu("Cheat Engine (64-bit)", folder + @"\cheatengine-x86_64.exe"),
            Find.Registry("Cheat Engine 7.6", null, folder: folder));
        Assert.Equal(["Cheat Engine", "Cheat Engine (32-bit)", "Cheat Engine (64-bit)"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Programs_of_one_suite_are_not_welded_together_by_a_shared_product_name()
    {
        const string office = @"C:\Program Files\Microsoft Office\root\Office16\";
        var entries = Merge(
            Find.StartMenu("Word", office + "WINWORD.EXE"), Find.StartMenu("Excel", office + "EXCEL.EXE"), Find.StartMenu("PowerPoint", office + "POWERPNT.EXE"),
            Find.AppPath("Microsoft Office", office + "WINWORD.EXE"), Find.AppPath("Microsoft Office", office + "EXCEL.EXE"), Find.AppPath("Microsoft Office", office + "POWERPNT.EXE"));
        Assert.Equal(["Excel", "PowerPoint", "Word"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Id_copied_from_a_sample_program_does_not_unite_strangers()
    {
        Assert.Equal(2, Merge(
            Find.StartMenu("ESET Online Scanner", @"C:\Program Files\ESET\scan.exe") with { Aumid = "Microsoft.Samples.DesktopToasts" },
            Find.StartMenu("Other Tool", @"C:\Program Files\Other\tool.exe") with { Aumid = "Microsoft.Samples.DesktopToasts" }).Count);
    }

    [Fact]
    public void Uninstaller_never_joins_its_app()
    {
        const string exe = @"C:\Program Files\Thing\thing.exe";
        var entries = Merge(Find.StartMenu("Thing", exe), Find.StartMenu("Uninstall Thing", exe) with { Kind = EntryKind.Uninstaller });
        Assert.Equal(2, entries.Count);
    }

    // ---- Dead and disconnected targets ---------------------------------------------------------------

    [Fact]
    public void Dead_shortcut_is_dropped_and_the_next_best_route_takes_over()
    {
        var missing = new FakePaths { Missing = { @"C:\Program Files (x86)\Steam\Steam\Steam.exe" } };
        var entry = Assert.Single(Merge([
            Find.StartMenu("Steam", @"C:\Program Files (x86)\Steam\Steam\Steam.exe"),
            Find.Desktop("steam - Shortcut", @"C:\Program Files (x86)\Steam\steam.exe"),
            Find.InFolder("Steam", @"C:\Program Files (x86)\Steam\steam.exe", @"C:\Program Files (x86)\Steam")], paths: missing));
        Assert.Equal("Steam", entry.Name);
        Assert.Equal(@"C:\Users\me\Desktop\steam - Shortcut.lnk", entry.Launch.Target);
    }

    [Fact]
    public void Target_on_an_unplugged_drive_is_kept()
    {
        var paths = new FakePaths { Away = { @"X:\Tools\tool.exe" } };
        Assert.Single(Merge([Find.StartMenu("Tool", @"X:\Tools\tool.exe")], paths: paths));
    }

    [Fact]
    public void Uninstalled_game_is_gone_although_its_manifest_was_cached()
    {
        var paths = new FakePaths { Missing = { @"G:\SteamLibrary\steamapps\common\Gone" } };
        Assert.Empty(Merge([Find.Game("Gone", "steam://rungameid/1", @"G:\SteamLibrary\steamapps\common\Gone")], paths: paths));
    }

    // ---- Guesses -------------------------------------------------------------------------------------

    [Fact]
    public void Registry_only_enriches()
    {
        Assert.Empty(Merge(Find.Registry("Microsoft Visual C++ 2015 Redistributable (x64)", null)));
    }

    [Fact]
    public void Entry_left_behind_by_an_older_version_does_not_win()
    {
        const string exe = @"C:\Program Files\SoundSwitch\SoundSwitch.exe";
        var newer = Find.Registry("SoundSwitch 7.3.3.0", exe, version: "7.3.3.0") with { InstalledAt = Now };
        var older = Find.Registry("SoundSwitch 7.2.0.0", exe, version: "7.2.0.0") with { InstalledAt = Now.AddDays(-16) };
        Assert.Equal("7.3.3.0", Assert.Single(Merge([Find.StartMenu("SoundSwitch", exe), older, newer])).Version);
    }

    [Fact]
    public void Registry_can_create_an_app_that_has_no_shortcut()
    {
        var entry = Assert.Single(Merge(Find.Registry("RivaTuner Statistics Server 7.3.7", @"C:\Program Files (x86)\RivaTuner Statistics Server\RTSS.exe", publisher: "Unwinder", creates: true)));
        Assert.Equal("RivaTuner Statistics Server", entry.Name);
        Assert.Equal(LaunchKind.ShellItem, entry.Launch.Kind);
    }

    [Fact]
    public void Programs_found_in_folders_disappear_behind_a_shortcut_to_the_same_product()
    {
        const string folder = @"C:\Program Files\Vendor\Product";
        var entry = Assert.Single(Merge(
            Find.StartMenu("Product", folder + @"\bin\product.exe"),
            Find.InFolder("Product Helper Thing", folder + @"\tools\other.exe", @"C:\Program Files\Vendor"),
            Find.AppPath("Product Shell", folder + @"\bin\shell.exe")));
        Assert.Equal("Product", entry.Name);
    }

    [Fact]
    public void Second_product_of_a_vendor_is_not_hidden_by_the_first()
    {
        var entries = Merge(
            Find.StartMenu("First", @"C:\Program Files\Vendor\First\first.exe"),
            Find.Registry("Second", @"C:\Program Files\Vendor\Second\second.exe", creates: true));
        Assert.Equal(["First", "Second"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Folder_the_user_added_shows_its_programs_even_next_to_a_known_app()
    {
        var entries = Merge([
            Find.StartMenu("Known", @"D:\Tools\known.exe"),
            Find.InFolder("Extra", @"D:\Tools\extra.exe", null)], extra: [@"D:\Tools"]);
        Assert.Equal(["Extra", "Known"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Desktop_program_of_a_store_app_does_not_show_twice()
    {
        Assert.Single(Merge(
            Find.Packaged("Copilot", "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!App", "Microsoft Corporation"),
            Find.Registry("Copilot", @"C:\Program Files (x86)\Microsoft\Copilot\Application\copilotapp.exe", publisher: "Microsoft Corporation", creates: true)));
    }

    // ---- Ids -----------------------------------------------------------------------------------------

    [Fact]
    public void Ids_survive_everything_that_keeps_one_key()
    {
        const string v1 = @"C:\Program Files\App\1.0.0\app.exe", v2 = @"C:\Program Files\App\2.0.0\app.exe";
        var first = Merge(Find.StartMenu("App", v1), Find.Desktop("App", v1));
        var id = first[0].Id;

        // Update moves the program, the shortcut stays.
        var second = Merge([Find.StartMenu("App", v2)], previous: first);
        Assert.Equal(id, Assert.Single(second).Id);
        Assert.Equal(first[0].FirstSeen, second[0].FirstSeen);

        // The Start Menu shortcut is replaced by a desktop one to the same program, with another name.
        var third = Merge([Find.Desktop("My App", v2)], previous: second);
        Assert.Equal(id, Assert.Single(third).Id);
        Assert.Equal("My App", third[0].Name);
    }

    [Fact]
    public void Ids_are_unique_when_one_old_entry_falls_into_two()
    {
        const string exe = @"C:\App\app.exe";
        var before = Merge(Find.StartMenu("App", exe), Find.Desktop("App", exe));
        var after = Merge([Find.StartMenu("App", exe), Find.Desktop("App", @"C:\Other\other.exe")], previous: before);
        Assert.Equal(2, after.Select(e => e.Id).Distinct().Count());
        Assert.Single(after, e => e.Id == before[0].Id);
    }

    [Fact]
    public void Fresh_id_does_not_depend_on_time_or_machine_state()
    {
        var a = Merge(Find.StartMenu("App", @"C:\App\app.exe"));
        var b = Merge(Find.StartMenu("App", @"C:\App\app.exe"));
        Assert.Equal(a[0].Id, b[0].Id);
        Assert.Matches("^[0-9a-f]{12}$", a[0].Id);
    }

    [Fact]
    public void Adding_a_known_program_by_hand_keeps_its_proper_name()
    {
        var exe = @"C:\Program Files\7-Zip\7zFM.exe";
        Assert.Equal("7-Zip File Manager", Assert.Single(Merge([Find.StartMenu("7-Zip File Manager", exe), Find.Manual("7zFM", exe, "m1")])).Name);
        Assert.Equal("Zipper", Assert.Single(Merge([Find.StartMenu("7-Zip File Manager", exe), Find.Manual("Zipper", exe, "m1")])).Name);
        Assert.Equal("7zFM", Assert.Single(Merge([Find.Manual("7zFM", exe, "m1")])).Name);
    }

    [Fact]
    public void Manual_app_keeps_its_name_and_joins_the_scanned_one()
    {
        const string exe = @"C:\Program Files\App\app.exe";
        var before = Merge(Find.StartMenu("App", exe));
        var entry = Assert.Single(Merge([Find.StartMenu("App", exe), Find.Manual("My own name 2.0.1", exe, "m1")], previous: before));
        Assert.Equal("My own name 2.0.1", entry.Name);
        Assert.Equal(before[0].Id, entry.Id);
        Assert.True(entry.Sources.HasFlag(AppSources.Manual));
    }

    [Fact]
    public void Input_order_does_not_matter()
    {
        const string hub = @"C:\Program Files\LGHUB", ce = @"C:\Program Files\Cheat Engine", local = @"C:\Users\me\AppData\Local\Discord";
        AppCandidate[] all =
        [
            Find.StartMenu("LGHUB", hub + @"\lghub.exe"), Find.StartMenu("Logitech G HUB", hub + @"\system_tray\lghub_system_tray.exe"),
            Find.Registry("Logitech G HUB", hub + @"\lghub.exe", publisher: "Logitech", folder: hub), Find.InFolder("LGHUB", hub + @"\lghub.exe", hub),
            Find.StartMenu("Cheat Engine", ce + @"\Cheat Engine.exe"), Find.StartMenu("Cheat Engine (64-bit)", ce + @"\cheatengine-x86_64.exe"),
            Find.InFolder("Cheat Engine", ce + @"\cheatengine-x86_64.exe", ce), Find.Registry("Cheat Engine 7.6", null, folder: ce),
            Find.StartMenu("Discord", local + @"\Update.exe", "--processStart Discord.exe"), Find.Desktop("Discord", local + @"\app-1.0.9001\Discord.exe"),
            Find.Packaged("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), Find.Game("Dead Space", "steam://rungameid/1693980", @"G:\s\Dead Space"),
            Find.Desktop("Dead Space", "steam://rungameid/1693980"), Find.Manual("Mine", @"D:\mine.exe", "x"),
        ];
        var expected = Merge(all);
        var random = new Random(12345);
        for (var round = 0; round < 50; round++)
        {
            random.Shuffle(all);
            Assert.True(CatalogDiff.Identical(expected, Merge(all)), $"round {round}");
        }
    }

    [Fact]
    public void Merging_an_unchanged_pc_twice_changes_nothing()
    {
        AppCandidate[] all = [Find.StartMenu("A", @"C:\A\a.exe"), Find.Packaged("B", "B_1234567890abc!App"), Find.Registry("C", @"C:\Program Files\C\c.exe", creates: true)];
        var first = Merge(all);
        var second = Merge([.. all], previous: first, now: Now.AddDays(3));
        Assert.True(CatalogDiff.Identical(first, second));
    }

    // ---- Names, publishers, categories ---------------------------------------------------------------

    [Theory]
    [InlineData("Revo Uninstaller", "Revo Uninstaller")]
    [InlineData("Blender 5.1", "Blender 5.1")]
    [InlineData("Movie Box 8.7.0", "Movie Box")]
    [InlineData("SoundSwitch - Shortcut", "SoundSwitch")]
    [InlineData("Dead Space 2", "Dead Space 2")]
    public void Start_menu_names_are_cleaned_but_not_mutilated(string raw, string expected) =>
        Assert.Equal(expected, Assert.Single(Merge(Find.StartMenu(raw, @"C:\Program Files\X\x.exe"))).Name);

    [Fact]
    public void Store_name_beats_file_name_and_registry_beats_version_info()
    {
        var entry = Assert.Single(Merge(
            Find.InFolder("RTSS", @"C:\Program Files (x86)\RTSS\RTSS.exe", @"C:\Program Files (x86)\RTSS"),
            Find.Registry("RivaTuner Statistics Server 7.3.7 (x86)", @"C:\Program Files (x86)\RTSS\RTSS.exe", folder: @"C:\Program Files (x86)\RTSS")));
        Assert.Equal("RivaTuner Statistics Server", entry.Name);
    }

    [Fact]
    public void Failing_categorizer_does_not_fail_the_scan()
    {
        var entry = Assert.Single(CatalogMerger.Merge([Find.StartMenu("A", @"C:\A\a.exe")], Catalog.Empty,
            new MergeContext { Now = Now, Categorizer = new Categorizer(_ => throw new InvalidOperationException("no")) }));
        Assert.Equal(BuiltInCategories.Other, entry.AutoCategory);
    }

    [Fact]
    public void Category_comes_from_the_categorizer_that_sees_the_finished_entry()
    {
        var entry = Assert.Single(CatalogMerger.Merge([Find.Game("Dead Space", "steam://rungameid/1", @"G:\x")], Catalog.Empty,
            new MergeContext { Now = Now, Categorizer = new Categorizer(e => e.Kind == EntryKind.Game && e.Name == "Dead Space" ? BuiltInCategories.Games : BuiltInCategories.Other) }));
        Assert.Equal(BuiltInCategories.Games, entry.AutoCategory);
    }

    // ---- Helpers -------------------------------------------------------------------------------------

    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static List<AppEntry> Merge(params AppCandidate[] candidates) => Merge(candidates, previous: null);

    private static List<AppEntry> Merge(AppCandidate[] candidates, IReadOnlyList<AppEntry>? previous = null, IPathProbe? paths = null, string[]? extra = null, DateTimeOffset? now = null) =>
        CatalogMerger.Merge(candidates, new Catalog { Entries = previous ?? [] }, new MergeContext { Now = now ?? Now, Paths = paths, ExtraFolders = extra ?? [] });
}

internal sealed class Categorizer(Func<AppEntry, string> rule) : ICategorizer
{
    public string Categorize(AppEntry entry) => rule(entry);
}

internal sealed class FakePaths : IPathProbe
{
    public HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Away { get; } = new(StringComparer.OrdinalIgnoreCase);
    public PathState Check(string path) => Missing.Contains(path) ? PathState.Missing : Away.Contains(path) ? PathState.Away : PathState.Exists;
}

/// <summary>Candidates as the real sources would deliver them.</summary>
internal static class Find
{
    public static AppCandidate StartMenu(string name, string target, string? arguments = null, string? folder = null) =>
        Shortcut(AppSources.StartMenu, @"C:\Start\" + (folder is null ? "" : folder + "\\") + name + ".lnk", name, target, arguments);

    public static AppCandidate Desktop(string name, string target, string? arguments = null) =>
        Shortcut(AppSources.Desktop, $@"C:\Users\me\Desktop\{name}.lnk", name, target, arguments);

    public static AppCandidate LooseProgram(string name, string path) =>
        new() { Source = AppSources.Desktop, Name = name, OriginPath = path, TargetPath = path, Launch = new LaunchSpec(LaunchKind.ShellItem, path) };

    public static AppCandidate ShellEntry(string name, string target) =>
        new() { Source = AppSources.AppsFolder, Name = name, TargetPath = target, Launch = new LaunchSpec(LaunchKind.AppsFolder, target) };

    public static AppCandidate Packaged(string name, string aumid, string? publisher = null) => new()
    {
        Source = AppSources.AppsFolder, Name = name, Aumid = aumid, PackageFamilyName = aumid.Split('!')[0], Publisher = publisher, Launch = new LaunchSpec(LaunchKind.AppsFolder, aumid),
    };

    public static AppCandidate Registry(string name, string? icon, string? publisher = null, string? version = null, string? folder = null, bool creates = false) => new()
    {
        Source = AppSources.Registry, Name = name, OriginPath = $@"HKEY_LOCAL_MACHINE\Uninstall\{name}|{icon}", TargetPath = icon?.EndsWith(".exe") == true ? icon : null,
        Publisher = publisher, Version = version, InstallLocation = folder, EnrichOnly = !creates, Launch = creates ? new LaunchSpec(LaunchKind.ShellItem, icon!) : null,
    };

    public static AppCandidate AppPath(string name, string target) => new()
    {
        Source = AppSources.AppPaths, Name = name, OriginPath = @"HKEY_LOCAL_MACHINE\App Paths\" + PathRules.FileName(target), TargetPath = target, Launch = new LaunchSpec(LaunchKind.ShellItem, target),
    };

    public static AppCandidate InFolder(string name, string target, string? folder) => new()
    {
        Source = AppSources.ProgramFolders, Name = name, OriginPath = target, TargetPath = target, InstallLocation = folder, Launch = new LaunchSpec(LaunchKind.ShellItem, target),
    };

    public static AppCandidate Game(string name, string uri, string folder) => new()
    {
        Source = AppSources.Games, Kind = EntryKind.Game, Name = name, OriginPath = $@"C:\Steam\steamapps\{name}.acf", InstallLocation = folder, Launch = new LaunchSpec(LaunchKind.Uri, uri),
    };

    public static AppCandidate Manual(string name, string target, string id) => new()
    {
        Source = AppSources.Manual, Name = name, OriginPath = "manual:" + id, TargetPath = target, Launch = new LaunchSpec(LaunchKind.ShellItem, target),
    };

    private static AppCandidate Shortcut(AppSources source, string file, string name, string target, string? arguments) =>
        new() { Source = source, Name = name, OriginPath = file, TargetPath = target, Arguments = arguments, Launch = new LaunchSpec(LaunchKind.ShellItem, file) };
}
