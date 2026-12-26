using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using static Nexus.Tests.CoreServices.UninstallWorld;

namespace Nexus.Tests.CoreServices;

/// <summary>Unlucky PCs: what must not happen to files and programs that are not the app's own.</summary>
public sealed class UninstallHostileTests
{
    private const string Link = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\App.lnk";

    private readonly FakePc _pc = new() { Paths = { @"C:\Windows\system32\msiexec.exe" } };
    private readonly UninstallPlanner _planner;

    public UninstallHostileTests() => _planner = new UninstallPlanner(Places, Registry, _pc, @"C:\Windows\system32");

    private AppEntry App(string name, string target, string? arguments = null, string? publisher = null, AppSources sources = AppSources.StartMenu, string link = Link)
    {
        _pc.Paths.Add(target);
        return new AppEntry { Id = $"{name}|{target}|{arguments}", Name = name, Publisher = publisher, Launch = new LaunchSpec(LaunchKind.ShellItem, target), TargetPath = target, Arguments = arguments, Sources = sources, OriginPaths = [link] };
    }

    private static UninstallRecord Record(string name, string? location, string? uninstall, string? icon = null, string? publisher = null) =>
        new() { Key = $@"{Machine}\Uninstall\{name}", Name = name, Publisher = publisher, InstallLocation = location, UninstallString = uninstall, Icon = icon };

    private (UninstallPlan Plan, LeftoverList Left) Run(AppEntry entry, params UninstallRecord[] records) => Run(entry, new PcFacts { Records = records });

    private (UninstallPlan Plan, LeftoverList Left) Run(AppEntry entry, PcFacts facts)
    {
        var plan = _planner.Plan(entry, entry.Name, facts with { Entries = [entry, .. facts.Entries] });
        return (plan, _planner.Leftovers(plan, facts));
    }

    private static Leftover? Folder(LeftoverList left) => left.Items.FirstOrDefault(i => i.Kind == LeftoverKind.InstallFolder);

    // ---- A game that its launcher starts ----------------------------------------------------------

    [Fact]
    public void A_game_started_by_a_launcher_does_not_take_the_launcher_along()
    {
        const string client = @"C:\Riot Games\Riot Client\RiotClientServices.exe", arguments = "--launch-product=valorant --launch-patchline=live";
        var launcher = App("Riot Client", client, publisher: "Riot Games, Inc", link: Link + "2");
        var game = App("VALORANT", client, arguments, "Riot Games, Inc");
        var records = new[]
        {
            Record("Riot Client", @"C:\Riot Games\Riot Client", $"\"{client}\" --uninstall-product=Riot_Client", client, "Riot Games, Inc"),
            Record("VALORANT", @"C:\Riot Games\VALORANT\live", $"\"{client}\" --uninstall-product=valorant", @"C:\ProgramData\Riot Games\valorant.ico", "Riot Games, Inc"),
        };
        _pc.Paths.Add(@"C:\Riot Games\VALORANT\live\VALORANT.exe");
        var shortcuts = new[] { new ShortcutFact(Link, client, arguments), new ShortcutFact(Link + "2", client) };

        var (plan, left) = Run(game, new PcFacts { Entries = [launcher], Records = records, Shortcuts = shortcuts });
        Assert.Equal("--uninstall-product=valorant", plan.Command!.Arguments);
        Assert.Equal([Link, records[1].Key], left.Items.Select(i => i.Path));

        // Without a record of its own there is nothing to run, least of all the launcher's uninstaller.
        (plan, left) = Run(game, new PcFacts { Entries = [launcher], Records = [records[0]], Shortcuts = shortcuts });
        Assert.Null(plan.Command);
        Assert.Equal([Link], left.Items.Select(i => i.Path));

        // And the launcher stays as long as the game needs it.
        Assert.Null(Folder(Run(launcher, new PcFacts { Entries = [game], Records = records, Shortcuts = shortcuts }).Left));
    }

    [Fact]
    public void An_add_on_with_the_picture_of_the_program_is_not_its_uninstaller()
    {
        var app = App("Super App", Files + @"\Super App\super.exe");
        _pc.Paths.UnionWith([Files + @"\Filter Pack\filter.dll", Files + @"\Filter Pack\unins000.exe"]);
        var (plan, _) = Run(app, Record("Filter Pack for Super App", Files + @"\Filter Pack", $"\"{Files}\\Filter Pack\\unins000.exe\"", app.TargetPath));
        Assert.Null(plan.Command);
        Assert.Empty(plan.Records);
    }

    [Fact]
    public void Arguments_alone_do_not_make_an_app_a_guest()
    {
        var app = App("Super App", Files + @"\Super App\super.exe", "--from-menu");
        Assert.NotNull(Folder(Run(app, Record("Super App", Files + @"\Super App", null)).Left));
    }

    // ---- Work of the user inside the program folder -----------------------------------------------

    [Theory]
    [InlineData(@"C:\Program Files\PostgreSQL\16", @"bin\postgres.exe", @"data\base"), InlineData(@"C:\Program Files\Microsoft SQL Server\MSSQL16", @"MSSQL\Binn\sqlservr.exe", @"MSSQL\DATA\x")]
    [InlineData(Local + @"\Programs\Code App", "code.exe", @"data\user-data"), InlineData(Files86 + @"\Game Launcher", "launcher.exe", @"games\Big Game\x"), InlineData(Files + @"\Paint App", "paint.exe", @"app\My Projects\x")]
    [InlineData(Files + @"\Machines", "vm.exe", @"Virtual Machines\x")]
    public void A_program_folder_with_work_in_it_is_never_ticked(string folder, string program, string inside)
    {
        _pc.Paths.Add($@"{folder}\{inside}");
        var item = Folder(Run(App(folder[(folder.LastIndexOf('\\') + 1)..], $@"{folder}\{program}"), Record("App", folder, null)).Left);
        Assert.True(item is null or { Ticked: false, MayHoldUserData: true });
    }

    // ---- Folders for many programs ----------------------------------------------------------------

    [Theory]
    [InlineData(@"D:\Stuff\Tools"), InlineData(@"D:\Meine Sachen\Werkzeuge"), InlineData(@"D:\Backup\2019"), InlineData(Files + @"\Tools"), InlineData(Files + @"\Adobe"), InlineData(Files + @"\Apps"), InlineData(Local + @"\bin"), InlineData(Local + @"\Programs\Portable Apps"), InlineData(@"C:\ProgramData\chocolatey")]
    public void A_folder_for_many_programs_is_not_offered(string folder)
    {
        var app = App("Super App", folder + @"\super.exe");
        Assert.Null(Folder(Run(app, Record("Super App", folder, $"\"{folder}\\unins000.exe\"", folder + @"\super.exe")).Left));
        Assert.Null(Folder(Run(app, Record("Super App", null, $"\"{folder}\\unins000.exe\"", folder + @"\super.exe")).Left));
    }

    [Theory]
    [InlineData(@"D:\Stuff\Tools", "tool"), InlineData(@"D:\Stuff\Games", "game"), InlineData(@"D:\Stuff\Programs 2", "program"), InlineData(Files + @"\Tools", "tool")]
    public void A_program_with_a_common_name_does_not_own_a_common_folder(string folder, string program)
    {
        var app = App("Super App", $@"{folder}\{program}.exe");
        Assert.Null(Folder(Run(app, Record("Super App", folder, null)).Left));
    }

    [Theory]
    [InlineData(@"D:\Stuff\Super App"), InlineData(@"D:\Stuff\Super"), InlineData(@"D:\Stuff\Super App\2.1"), InlineData(@"G:\Games\super")]
    public void A_folder_of_its_own_on_another_drive_is_offered_unticked(string folder)
    {
        _pc.FixedDrives = "CDG";
        var item = Folder(Run(App("Super App", folder + @"\super.exe"), Record("Super App", folder, null)).Left);
        Assert.False(item!.Ticked);
    }

    // ---- Single files ------------------------------------------------------------------------------

    [Fact]
    public void Only_a_program_is_ticked_not_a_script_or_document()
    {
        foreach (var file in new[] { @"D:\Work\nightly.bat", @"D:\Work\thesis.docx", @"D:\Work\tool.py" })
            Assert.DoesNotContain(Run(App("Thing", file, sources: AppSources.Manual)).Left.Items, i => i.Ticked);
    }

    [Fact]
    public void A_loose_program_that_others_run_on_stays()
    {
        const string python = @"D:\Stuff\py\python.exe";
        var script = App("My Script", python, "script.py", sources: AppSources.Manual);
        Assert.DoesNotContain(Run(script).Left.Items, i => i.Kind == LeftoverKind.ProgramFile);

        const string browser = @"D:\Stuff\browser.exe";
        var page = App("Page", browser, "--app-id=abcdefghijklmnopabcdefghijklmnop", link: Link + "2");
        Assert.DoesNotContain(Run(App("Browser", browser, sources: AppSources.Manual), new PcFacts { Entries = [page] }).Left.Items, i => i.Kind == LeftoverKind.ProgramFile);
    }

    // ---- A drive that is not connected ------------------------------------------------------------

    [Fact]
    public void A_program_on_a_missing_drive_is_not_gone()
    {
        const string folder = @"X:\Games\Super App";
        var app = App("Super App", folder + @"\super.exe");
        _pc.Paths.Remove(folder + @"\super.exe");
        var record = Record("Super App", folder, null, folder + @"\super.exe");
        var (_, left) = Run(app, new PcFacts { Records = [record], Shortcuts = [new(Link, folder + @"\super.exe")], RunEntries = [new(User + @"\Run", "Super", folder + @"\super.exe")] });
        Assert.DoesNotContain(left.Items, i => i.Ticked);
        Assert.Contains(left.Notes, n => n.Contains("X:"));
    }
}
