using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using static Nexus.Tests.CoreServices.UninstallWorld;

namespace Nexus.Tests.CoreServices;

public sealed class UninstallPlannerTests
{
    private const string Exe = Files + @"\Super App\super.exe", Uninstaller = Files + @"\Super App\unins000.exe", Key = Machine + @"\Uninstall\SuperApp_is1", Lnk = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Super App.lnk";

    private readonly FakePc _pc = new() { Paths = { Exe, Uninstaller, @"C:\Windows\system32\msiexec.exe" } };
    private readonly UninstallPlanner _planner;

    public UninstallPlannerTests() => _planner = new UninstallPlanner(Places, Registry, _pc, @"C:\Windows\system32");

    private static AppEntry App(string name, string? target, string? publisher = null, string? arguments = null, AppSources sources = AppSources.StartMenu, string[]? origins = null, string[]? keys = null, EntryKind kind = EntryKind.App, string? location = null, string? family = null) => new()
    {
        Id = $"{name}|{target}|{arguments}", Name = name, Publisher = publisher, Launch = new LaunchSpec(LaunchKind.ShellItem, target ?? "x"), TargetPath = target, Arguments = arguments,
        Sources = sources, OriginPaths = origins ?? [], Keys = keys ?? [], Kind = kind, InstallLocation = location, PackageFamilyName = family,
    };

    private static UninstallRecord Record(string key = Key, string? name = "Super App 2.1", string? location = Files + @"\Super App", string? uninstall = "\"" + Uninstaller + "\"", string? icon = Exe, string? publisher = "Maker Inc.") =>
        new() { Key = key, Name = name, Publisher = publisher, InstallLocation = location, UninstallString = uninstall, Icon = icon };

    private static AppEntry Super => App("Super App", Exe, "Maker Inc.", origins: [Lnk]);

    private (UninstallPlan Plan, LeftoverList Left) Run(AppEntry entry, PcFacts facts)
    {
        facts = facts with { Entries = [entry, .. facts.Entries] };
        var plan = _planner.Plan(entry, entry.Name, facts);
        return (plan, _planner.Leftovers(plan, facts));
    }

    private static Leftover? Find(LeftoverList left, LeftoverKind kind) => left.Items.FirstOrDefault(i => i.Kind == kind);

    // ---- The ordinary case -----------------------------------------------------------------------

    [Fact]
    public void An_installed_app_is_found_with_all_its_parts()
    {
        _pc.Paths.UnionWith([Roaming + @"\Super App\settings.json", Local + @"\Maker\SuperApp\cache", Local + @"\Maker\Other\x", Roaming + @"\Other\x"]);
        _pc.Keys.UnionWith([@"HKEY_CURRENT_USER\Software\Maker\Super App", @"HKEY_CURRENT_USER\Software\Maker\Other", @"HKEY_CURRENT_USER\Software\Other"]);
        var (plan, left) = Run(Super, new PcFacts
        {
            Records = [Record(), Record(User + @"\Uninstall\Other", "Other", Files + @"\Other", null, null, "Else")],
            AppPaths = [new(Machine + @"\App Paths\super.exe", null, Exe), new(Machine + @"\App Paths\other.exe", null, Files + @"\Other\other.exe")],
            RunEntries = [new(User + @"\Run", "Super", Exe), new(User + @"\Run", "Other", Files + @"\Other\other.exe")],
            Shortcuts = [new(Lnk, Exe), new(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Other.lnk", Files + @"\Other\other.exe")],
        });

        Assert.Equal(Uninstaller, plan.Command!.Target);
        Assert.Equal(new[]
        {
            (LeftoverKind.InstallFolder, Files + @"\Super App", true), (LeftoverKind.Shortcut, Lnk, true), (LeftoverKind.UninstallRecord, Key, true), (LeftoverKind.AppPath, Machine + @"\App Paths\super.exe", true),
            (LeftoverKind.RunEntry, User + @"\Run", true), (LeftoverKind.DataFolder, Roaming + @"\Super App", false), (LeftoverKind.DataFolder, Local + @"\Maker\SuperApp", false),
            (LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\Maker\Super App", false),
        }, left.Items.Select(i => (i.Kind, i.Path, i.Ticked)));
        Assert.All(left.Items.Where(i => i.Kind is LeftoverKind.DataFolder or LeftoverKind.SoftwareKey), i => Assert.True(i.MayHoldUserData));
        Assert.All(left.Items, i => Assert.Null(_planner.RefuseNow(i, plan)));
    }

    [Fact]
    public void Office_apps_find_the_uninstaller_they_share()
    {
        const string root = Files + @"\Microsoft Office", word = root + @"\root\Office16\WINWORD.EXE", excel = root + @"\root\Office16\EXCEL.EXE", remover = Files + @"\Common Files\Microsoft Shared\ClickToRun\OfficeClickToRun.exe";
        _pc.Paths.UnionWith([word, excel, remover]);
        var office = Record(Machine + @"\Uninstall\O365ProPlusRetail - en-us", "Microsoft 365", root, $"\"{remover}\" scenario=install productstoremove=O365ProPlusRetail.16_en-us_x-none", remover, "Microsoft Corporation");
        var facts = new PcFacts { Entries = [App("Excel", excel, "Microsoft Corporation")], Records = [office] };
        var (plan, _) = Run(App("Word", word, "Microsoft Corporation"), facts);
        Assert.Equal(remover, plan.Command!.Target);
        Assert.Equal(["Excel"], plan.Together);

        // With Visio beside it, nothing says which of the two uninstallers is meant.
        var visio = office with { Key = Machine + @"\Uninstall\VisioProRetail - en-us", Name = "Visio", UninstallString = office.UninstallString!.Replace("O365ProPlus", "VisioPro") };
        Assert.Null(Run(App("Word", word, "Microsoft Corporation"), facts with { Records = [office, visio] }).Plan.Command);

        // An older one beside it was not installed by it, and must not take it along.
        const string old = root + @"\Office14\VISIO.EXE";
        _pc.Paths.Add(old);
        Assert.Null(Run(App("Visio 2010", old, "Microsoft Corporation"), facts).Plan.Command);
        Assert.DoesNotContain("Visio 2010", Run(App("Word", word, "Microsoft Corporation"), facts with { Entries = [App("Visio 2010", old, "Microsoft Corporation")] }).Plan.Together);
    }

    [Fact]
    public void After_its_uninstaller_ran_only_what_is_left_is_listed()
    {
        var facts = new PcFacts { Entries = [Super], Records = [Record()], Shortcuts = [new(Lnk, Exe)] };
        var plan = _planner.Plan(Super, "Super App", facts);
        Assert.True(_planner.IsStillInstalled(plan, facts.Records));

        _pc.Paths.Remove(Exe);
        _pc.Paths.Remove(Uninstaller);
        Assert.False(_planner.IsStillInstalled(plan, facts.Records));
        var left = _planner.Leftovers(plan, new PcFacts { Shortcuts = facts.Shortcuts });
        Assert.Equal((LeftoverKind.Shortcut, true), (Assert.Single(left.Items).Kind, left.Items[0].Ticked));
    }

    [Fact]
    public void Still_installed_means_program_and_record()
    {
        var plan = _planner.Plan(Super, "Super App", new PcFacts { Entries = [Super], Records = [Record()] });
        Assert.False(_planner.IsStillInstalled(plan, []));
        Assert.True(_planner.IsStillInstalled(plan, [Record()]));
        var web = _planner.Plan(App("Page", Exe, arguments: "--app-id=abcdefghijklmnopabcdefghijklmnop"), "Page", new PcFacts { Records = [Record(uninstall: $"\"{Exe}\" --uninstall-app-id=abcdefghijklmnopabcdefghijklmnop")] });
        Assert.True(_planner.IsStillInstalled(web, web.Records));
        Assert.False(_planner.IsStillInstalled(web, []));
    }

    // ---- Never offered ---------------------------------------------------------------------------

    [Fact]
    public void Windows_nexus_and_helpers_are_not_offered()
    {
        Assert.True(UninstallPlanner.Offers(Super));
        Assert.False(UninstallPlanner.Offers(App("Notepad", @"C:\Windows\notepad.exe")));
        Assert.False(UninstallPlanner.Offers(Super with { Kind = EntryKind.Helper }));
        Assert.False(UninstallPlanner.Offers(Super with { Kind = EntryKind.SystemTool }));
        Assert.False(UninstallPlanner.Offers(App("NaRa", Local + @"\Programs\NaRa\NaRa.exe")));
        Assert.False(UninstallPlanner.Offers(App("Remote", @"\\server\share\app.exe")));
        Assert.False(UninstallPlanner.Offers(App("Nowhere", null)));
        Assert.False(UninstallPlanner.Offers(App("Store", null, family: "Microsoft.WindowsStore_8wekyb3d8bbwe")));
        Assert.False(UninstallPlanner.Offers(App("Settings", null, family: "windows.immersivecontrolpanel_cw5n1h2txyewy")));
        Assert.True(UninstallPlanner.Offers(App("Spotify", null, family: "SpotifyAB.SpotifyMusic_zpdnekdrzrea0")));
        Assert.NotNull(_planner.Plan(App("Media Player", Files + @"\Windows Media Player\wmplayer.exe"), "x", new PcFacts()).Refusal);
    }

    [Fact]
    public void An_app_whose_maker_forbids_it_is_refused()
    {
        Assert.NotNull(Run(Super, new PcFacts { Records = [Record() with { NoRemove = true }] }).Plan.Refusal);
        var (plan, left) = Run(Super, new PcFacts { Records = [Record() with { IsHidden = true }] });
        Assert.NotNull(plan.Refusal);
        Assert.Empty(left.Items);
    }

    // ---- Records from strangers ------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\"), InlineData(@"C:\Users\me"), InlineData(@"C:\Users"), InlineData("%ProgramFiles%"), InlineData(Files), InlineData(Files86), InlineData(Files + @"\Common Files"), InlineData(@"C:\Windows"), InlineData(@"C:\Users\me\Documents")]
    [InlineData(@"C:\Program Files\Super App\.."), InlineData(@"\\server\share"), InlineData(@"C:\ProgramData"), InlineData(Local), InlineData(Roaming), InlineData(@"D:\Games"), InlineData("relative")]
    public void A_hostile_install_location_leads_to_no_folder_at_all(string location)
    {
        var (_, left) = Run(Super, new PcFacts { Records = [Record(location: location)] });
        Assert.DoesNotContain(left.Items, i => i.IsFolder);
        Assert.NotEmpty(left.Notes);
        // The program stays, so nothing around it is ticked either.
        Assert.DoesNotContain(left.Items, i => i.Ticked);
    }

    [Fact]
    public void A_hostile_location_stays_harmless_when_the_program_is_gone()
    {
        _pc.Paths.Clear();
        _pc.Paths.Add(Files + @"\Other\other.exe");
        var (_, left) = Run(Super, new PcFacts { Records = [Record(location: Files)], AppPaths = [new(Machine + @"\App Paths\other.exe", null, Files + @"\Other\other.exe")], RunEntries = [new(User + @"\Run", "Other", Files + @"\Other\other.exe")], Shortcuts = [new(Lnk, Files + @"\Other\other.exe")] });
        Assert.DoesNotContain(left.Items, i => i.Kind != LeftoverKind.UninstallRecord);
    }

    [Fact]
    public void The_same_name_alone_does_not_connect_a_record()
    {
        var (plan, left) = Run(Super, new PcFacts { Records = [Record(location: null, uninstall: @"MsiExec.exe /X{01234567-89AB-CDEF-0123-456789ABCDEF}", icon: null)] });
        Assert.Empty(plan.Records);
        Assert.Null(plan.Command);
        Assert.Equal("Super App 2.1", plan.Namesake);
        Assert.Null(Find(left, LeftoverKind.UninstallRecord));
        Assert.False(Find(left, LeftoverKind.InstallFolder)!.Ticked);
    }

    [Fact]
    public void A_product_code_in_its_shortcut_connects_a_record()
    {
        const string code = "{01234567-89AB-CDEF-0123-456789ABCDEF}";
        var (plan, _) = Run(Super, new PcFacts { Records = [Record(Machine + @"\Uninstall\" + code, location: null, uninstall: "MsiExec.exe /I" + code, icon: null)], Shortcuts = [new(Lnk, Exe, null, code)] });
        Assert.Equal("/X" + code, plan.Command!.Arguments);
    }

    [Fact]
    public void Two_different_uninstallers_for_one_program_are_one_too_many()
    {
        var (plan, _) = Run(Super, new PcFacts { Records = [Record(), Record(Machine + @"\Uninstall\Second", uninstall: "\"" + Uninstaller + "\" /other")] });
        Assert.Null(plan.Command);
        Assert.Empty(plan.Records);
        Assert.Equal(2, Run(Super, new PcFacts { Records = [Record(), Record(Machine + @"\Uninstall\Second")] }).Plan.Records.Count);
    }

    [Fact]
    public void An_uninstaller_that_is_gone_is_no_uninstaller()
    {
        _pc.Paths.Remove(Uninstaller);
        var (plan, left) = Run(Super, new PcFacts { Records = [Record()] });
        Assert.Null(plan.Command);
        Assert.True(Find(left, LeftoverKind.InstallFolder)!.Ticked);
        Assert.True(Find(left, LeftoverKind.UninstallRecord)!.Ticked);
    }

    // ---- Other people's things -------------------------------------------------------------------

    [Fact]
    public void A_folder_with_another_app_in_it_is_left_alone()
    {
        _pc.Paths.Add(Files + @"\Super App\Guest\guest.exe");
        var (_, left) = Run(Super, new PcFacts { Entries = [App("Guest", Files + @"\Super App\Guest\guest.exe", "Else", origins: [Lnk + "2"])], Records = [Record(), Record(Machine + @"\Uninstall\Guest", "Guest", Files + @"\Super App\Guest", null, null, "Else")] });
        Assert.DoesNotContain(left.Items, i => i.IsFolder || i.Ticked);
        Assert.Contains(left.Notes, n => n.Contains(PathGuard.SharedFolder));
    }

    [Fact]
    public void A_record_that_appeared_since_the_plan_protects_the_folder_too()
    {
        var plan = _planner.Plan(Super, "Super App", new PcFacts { Entries = [Super], Records = [Record()] });
        _pc.Paths.Add(Files + @"\Super App\New\new.exe");
        var left = _planner.Leftovers(plan, new PcFacts { Records = [Record(), Record(Machine + @"\Uninstall\New", "New", Files + @"\Super App\New", null, null)] });
        Assert.DoesNotContain(left.Items, i => i.IsFolder);
    }

    [Fact]
    public void The_folder_of_a_maker_is_not_the_app_s()
    {
        const string program = Files + @"\Maker\super.exe";
        _pc.Paths.Add(program);
        var (_, left) = Run(App("Super App", program, "Maker Inc."), new PcFacts { Records = [Record(location: Files + @"\Maker", icon: program)] });
        Assert.DoesNotContain(left.Items, i => i.IsFolder);
    }

    [Fact]
    public void A_folder_only_the_program_points_to_is_named_but_not_ticked()
    {
        Assert.False(Find(Run(Super, new PcFacts()).Left, LeftoverKind.InstallFolder)!.Ticked);
        const string suite = Files + @"\Big Suite\super.exe";
        _pc.Paths.Add(suite);
        Assert.Null(Find(Run(App("Super App", suite), new PcFacts()).Left, LeftoverKind.InstallFolder));
    }

    [Fact]
    public void Folders_that_may_hold_work_are_not_ticked()
    {
        _pc.Paths.Add(Files + @"\Super App\Saves\1.sav");
        var folder = Find(Run(Super, new PcFacts { Records = [Record()] }).Left, LeftoverKind.InstallFolder)!;
        Assert.False(folder.Ticked);
        Assert.True(folder.MayHoldUserData);

        const string roaming = Roaming + @"\Super App\super.exe";
        _pc.Paths.Add(roaming);
        Assert.False(Find(Run(App("Super App", roaming), new PcFacts { Records = [Record(location: Roaming + @"\Super App", icon: roaming)] }).Left, LeftoverKind.InstallFolder)!.Ticked);
    }

    [Fact]
    public void Data_another_app_could_own_is_not_listed()
    {
        _pc.Paths.UnionWith([Roaming + @"\Super App\x", Files + @"\Other\Super App.exe"]);
        var (_, left) = Run(Super, new PcFacts { Entries = [App("Super-App", Files + @"\Other\Super App.exe", "Else", origins: [Lnk + "2"])], Records = [Record()] });
        Assert.Null(Find(left, LeftoverKind.DataFolder));
    }

    [Fact]
    public void Links_in_place_of_folders_are_not_followed()
    {
        _pc.Links.UnionWith([Files + @"\Super App", Roaming + @"\Super App"]);
        _pc.Paths.Add(Roaming + @"\Super App\x");
        Assert.DoesNotContain(Run(Super, new PcFacts { Records = [Record()] }).Left.Items, i => i.IsFolder);
    }

    // ---- Special kinds of apps -------------------------------------------------------------------

    [Fact]
    public void A_loose_program_is_only_its_file()
    {
        const string tool = @"D:\Stuff\Tools\tool.exe", desk = Me + @"\Desktop\tool.exe";
        _pc.Paths.UnionWith([tool, desk, @"D:\Stuff\Tools\thesis.docx"]);
        var item = Assert.Single(Run(App("Tool", tool, sources: AppSources.Manual), new PcFacts()).Left.Items);
        Assert.Equal((LeftoverKind.ProgramFile, tool, true), (item.Kind, item.Path, item.Ticked));
        Assert.False(Assert.Single(Run(App("Tool", desk, sources: AppSources.Desktop), new PcFacts()).Left.Items).Ticked);
    }

    [Fact]
    public void A_web_app_never_takes_its_browser_along()
    {
        const string browser = Files + @"\Browser\browser.exe", id = "--app-id=abcdefghijklmnopabcdefghijklmnop", link = @"C:\Users\me\Desktop\Page.lnk", own = User + @"\Uninstall\page";
        _pc.Paths.Add(browser);
        var page = App("Page", browser, arguments: id, origins: [link]);
        var facts = new PcFacts
        {
            Entries = [App("Browser", browser, "Browser Inc", origins: [Lnk])],
            Records = [Record(Machine + @"\Uninstall\Browser", "Browser", Files + @"\Browser", "\"" + browser + "\" --uninstall", browser), Record(own, "Page", null, $"\"{browser}\" --uninstall-app-id=abcdefghijklmnopabcdefghijklmnop", browser)],
            Shortcuts = [new(Lnk, browser), new(link, browser, id)],
            RunEntries = [new(User + @"\Run", "Browser", browser)],
        };
        var (plan, left) = Run(page, facts);
        Assert.Equal(own, Assert.Single(plan.Records).Key);
        Assert.Equal([link, own], left.Items.Select(i => i.Path));

        // And the browser is not taken from under the web app.
        var (_, browserLeft) = Run(facts.Entries[0], facts with { Entries = [page] });
        Assert.DoesNotContain(browserLeft.Items, i => i.IsFolder || i.Ticked || i.Path == link || i.Path == own);
    }

    [Fact]
    public void A_steam_game_goes_through_steam_and_keeps_its_folder_unticked()
    {
        const string game = @"D:\SteamLibrary\steamapps\common\Game";
        _pc.Paths.Add(game + @"\game.exe");
        var entry = App("Game", null, kind: EntryKind.Game, keys: ["steam:440"], location: game);
        var (plan, left) = Run(entry, new PcFacts { Shortcuts = [new(Lnk, "steam://rungameid/440"), new(Lnk + "2", "steam://rungameid/441")] });
        Assert.Equal("steam://uninstall/440", plan.Command!.Target);
        Assert.Equal([(game, false), (Lnk, false)], left.Items.Select(i => (i.Path, i.Ticked)));
        Assert.DoesNotContain(Run(entry with { InstallLocation = @"D:\SteamLibrary\steamapps\common" }, new PcFacts()).Left.Items, i => i.IsFolder);
    }

    [Fact]
    public void Entries_of_the_same_program_are_named()
    {
        const string second = Files + @"\Super App\editor.exe";
        _pc.Paths.Add(second);
        var (plan, left) = Run(Super, new PcFacts { Entries = [App("Super Editor", second, "Maker Inc.", origins: [Lnk + "2"])], Records = [Record()] });
        Assert.Equal(["Super Editor"], plan.Together);
        Assert.True(Find(left, LeftoverKind.InstallFolder)!.Ticked);
    }

    [Fact]
    public void Store_apps_have_no_leftovers_step()
    {
        var (plan, left) = Run(App("Spotify", null, family: "SpotifyAB.SpotifyMusic_zpdnekdrzrea0"), new PcFacts());
        Assert.Equal("SpotifyAB.SpotifyMusic_zpdnekdrzrea0", plan.PackageFamily);
        Assert.Empty(left.Items);
    }

    // ---- Apps that lie in the folder of another one ----------------------------------------------

    private const string Suite = Files + @"\Moonlight Suite", Aurora = Suite + @"\Aurora.exe", Borealis = Suite + @"\Borealis\Borealis.exe", Unwise = Suite + @"\Borealis\unwise.exe";

    /// <summary>Aurora lies directly in the folder of the suite, Borealis in one below it.</summary>
    private (AppEntry Aurora, AppEntry Borealis) PutSuite()
    {
        _pc.Paths.Clear();
        _pc.Paths.UnionWith([Aurora, Borealis, Unwise]);
        return (App("Aurora", Aurora, "Aurora Team"), App("Borealis", Borealis, "Borealis Ltd"));
    }

    [Fact]
    public void The_uninstaller_of_an_app_further_down_is_not_this_app_s()
    {
        var (aurora, borealis) = PutSuite();
        var theirs = Record(Machine + @"\Uninstall\Borealis", "Borealis", null, $"\"{Unwise}\"", Borealis, "Else");
        var facts = new PcFacts { Entries = [borealis], Records = [theirs] };
        var (plan, left) = Run(aurora, facts);
        Assert.Null(plan.Command);
        Assert.Empty(plan.Records);
        Assert.Empty(plan.Together);
        Assert.DoesNotContain(left.Items, i => i.Ticked || i.Kind == LeftoverKind.InstallFolder);
        // Unless somebody has forbidden it, for whatever part.
        Assert.NotNull(Run(aurora, facts with { Records = [theirs with { NoRemove = true }] }).Plan.Refusal);
        // It still is that of the app it belongs to.
        Assert.Equal(Unwise, Run(borealis, facts with { Entries = [aurora] }).Plan.Command!.Target);
    }

    [Fact]
    public void A_folder_is_shared_however_the_other_uninstaller_is_written()
    {
        PutSuite();
        const string shortName = @"C:\PROGRA~1\MOONLI~1";
        _pc.Long[shortName] = Suite;
        var moonlight = App("Moonlight", Aurora);
        var own = Record(Machine + @"\Uninstall\Moonlight", "Moonlight", Suite, null, Aurora, "Else");
        Assert.NotNull(Find(Run(moonlight, new PcFacts { Records = [own] }).Left, LeftoverKind.InstallFolder));
        foreach (var command in (string[])[Unwise, shortName + @"\Borealis\unwise.exe"])
        {
            var (_, left) = Run(moonlight, new PcFacts { Records = [own, Record(Machine + @"\Uninstall\Borealis", "Borealis", null, command, null, "Else")] });
            Assert.DoesNotContain(left.Items, i => i.Ticked || i.Kind == LeftoverKind.InstallFolder);
            Assert.Contains(left.Notes, n => n.Contains(PathGuard.SharedFolder));
        }
    }

    [Fact]
    public void A_program_that_is_part_of_an_installation_is_no_loose_file()
    {
        const string program = @"C:\msys64\ucrt64\bin\gimp.exe";
        _pc.Paths.Add(program);
        var gimp = App("GIMP", program, sources: AppSources.Desktop);
        PcFacts Whole(string location) => new() { Records = [Record(Machine + @"\Uninstall\MSYS2", "MSYS2", location, null, null, "Else")] };
        var (plan, left) = Run(gimp, Whole(@"C:\msys64"));
        Assert.True(plan.IsLoose);
        Assert.Empty(left.Items);
        Assert.Contains(left.Notes, n => n.Contains(PathGuard.SharedFolder));
        // A record that claims a whole drive says nothing.
        Assert.True(Find(Run(gimp, Whole(@"C:\")).Left, LeftoverKind.ProgramFile)!.Ticked);
    }

    [Fact]
    public void A_folder_is_never_offered_as_a_program()
    {
        const string work = Me + @"\Documents\Thesis v1.2";
        _pc.Paths.Add(work + @"\chapter1.docx");
        var (plan, left) = Run(App("Thesis", work, sources: AppSources.Desktop), new PcFacts());
        Assert.True(plan.IsLoose);
        Assert.Empty(left.Items);
        Assert.Equal(PathGuard.Unclear, _planner.RefuseNow(new Leftover(LeftoverKind.ProgramFile, work), plan));
    }

    [Fact]
    public void A_folder_that_cannot_be_listed_may_hold_work()
    {
        bool Ticked() => Find(Run(Super, new PcFacts { Records = [Record()] }).Left, LeftoverKind.InstallFolder)!.Ticked;
        Assert.True(Ticked());
        _pc.Closed.Add(Files + @"\Super App");
        Assert.False(Ticked());
    }

    /// <summary>One long text in the registry, or many apps, must not make every uninstall wait.</summary>
    [Fact]
    public void Crowded_PCs_are_answered_quickly()
    {
        static string Number(int i) => Files + @"\App " + i;
        var facts = new PcFacts
        {
            Entries = [.. Enumerable.Range(0, 500).Select(i => App("App " + i, Number(i) + @"\app.exe"))],
            Records = [.. Enumerable.Range(0, 800).Select(i => Record(Machine + @"\Uninstall\App " + i, "App " + i, Number(i), $"\"{Number(i)}\\unins000.exe\"", null, "Else")),
                Record(), Record(Machine + @"\Uninstall\Endless", "Endless", null, string.Concat(Enumerable.Repeat("a.exe ", 200_000)), null, "Else")],
        };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Single(Run(Super, facts).Plan.Records);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10); // far more than it needs
    }
}
