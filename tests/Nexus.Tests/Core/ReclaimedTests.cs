using Nexus.Core.Model;
using Nexus.Core.Uninstalling;

namespace Nexus.Tests.CoreServices;

public sealed class ReclaimedTests
{
    private const long MB = 1 << 20;
    private const string App = @"C:\Program Files\Super App", Data = @"C:\Users\me\AppData\Roaming\Super App";

    [Fact]
    public void What_the_uninstaller_deleted_is_free_and_the_bin_is_not()
    {
        var all = Reclaimed.From([new(App, 300 * MB, 0), new(Data, 50 * MB, 0)], [new(Data, 50 * MB)]);
        Assert.Equal(new Reclaimed(350 * MB, 50 * MB), all);
        Assert.Equal("350 MB burned. 50 MB of it is in the Recycle Bin, and free once you empty it.", all!.Sentence);
    }

    [Theory]
    [InlineData(300 * MB, 0, "300 MB burned, and that space is free again.")]
    [InlineData(300 * MB, 2000, "300 MB burned, and that space is free again.")] // a shortcut is not worth a word
    [InlineData(300 * MB, 300 * MB, "300 MB burned. That space is free once you empty the Recycle Bin.")]
    [InlineData(300 * MB, 300 * MB - 2000, "300 MB burned. That space is free once you empty the Recycle Bin.")]
    [InlineData(3 * 512 * MB, 512 * MB, "1.5 GB burned. 512 MB of it is in the Recycle Bin, and free once you empty it.")]
    [InlineData(2000, 0, "1 KB burned, and that space is free again.")]
    [InlineData(0, 0, null)]
    public void It_is_said_in_one_sentence(long total, long inBin, string? sentence) => Assert.Equal(sentence, new Reclaimed(total, inBin).Sentence);

    [Fact]
    public void Where_things_went_is_not_guessed()
    {
        // Windows may have deleted what is too big for the bin, after asking.
        var some = Reclaimed.From([new(App, 300 * MB, 0)], [new(App, null)]);
        Assert.Equal(new Reclaimed(300 * MB, null), some);
        Assert.Equal("300 MB burned. What went to the Recycle Bin is free once you empty it.", some!.Sentence);
    }

    [Fact]
    public void Half_a_measurement_says_nothing()
    {
        Assert.Null(Reclaimed.From([new(App, 300 * MB, 0), new(Data, null, 0)], []));
        Assert.Null(Reclaimed.From([new(App, 300 * MB, null)], []));
        Assert.Null(Reclaimed.From([new(App, 300 * MB, 0)], [new(Data, null)]));
    }

    [Fact]
    public void What_stays_or_grows_does_not_count()
    {
        Assert.Equal(new Reclaimed(100 * MB, 0), Reclaimed.From([new(App, 300 * MB, 200 * MB), new(Data, MB, 9 * MB)], []));
        Assert.Null(Reclaimed.From([new(App, MB, MB)], [])!.Sentence);
    }

    [Fact]
    public void Things_that_turned_up_later_are_counted_once()
    {
        // Inside a measured folder, and somewhere else.
        Assert.Equal(new Reclaimed(12 * MB, 7 * MB), Reclaimed.From([new(App, 10 * MB, 0)], [new(App + @"\logs", 5 * MB), new(Data, 2 * MB)]));
        // It grew before it went to the bin.
        Assert.Equal(new Reclaimed(10 * MB, 10 * MB), Reclaimed.From([new(App, 10 * MB, 0)], [new(App, 11 * MB)]));
    }

    private static readonly Leftover Folder = new(LeftoverKind.InstallFolder, App), Shortcut = new(LeftoverKind.Shortcut, @"C:\Menu\Super App.lnk"), DataFolder = new(LeftoverKind.DataFolder, Data);

    private static UninstallPlan Plan(string? program = App + @"\super.exe", bool hosted = false) => new()
    {
        Name = "Super App", Entry = new AppEntry { Id = "super", Name = "Super App", Launch = new LaunchSpec(LaunchKind.ShellItem, "super") }, Program = program, IsHosted = hosted,
    };

    [Fact]
    public void Only_a_program_that_goes_burns()
    {
        Assert.True(BurnRules.WillGo(Plan(), [Folder], 3, _ => true));
        Assert.False(BurnRules.WillGo(Plan(), [Shortcut, DataFolder], 3, _ => true));
        Assert.True(BurnRules.WillGo(Plan(), [Shortcut], 3, _ => false)); // its uninstaller took it
        Assert.False(BurnRules.WillGo(Plan(), [new(LeftoverKind.InstallFolder, @"C:\Program Files\Super")], 3, _ => true));

        Assert.True(BurnRules.IsGone(Plan(), 1, 3, _ => false));
        Assert.False(BurnRules.IsGone(Plan(), 2, 3, _ => true));
        Assert.False(BurnRules.IsGone(Plan(), 0, 3, _ => false));
    }

    [Fact]
    public void Web_apps_burn_with_their_last_shortcut_although_the_browser_stays()
    {
        var web = Plan(@"C:\Program Files\Browser\browser.exe", hosted: true) with { IsWebApp = true };
        Assert.True(BurnRules.WillGo(web, [Shortcut], 1, _ => true));
        Assert.False(BurnRules.WillGo(web, [Shortcut], 2, _ => true));
        Assert.True(BurnRules.IsGone(web, 1, 1, _ => true));
        Assert.False(BurnRules.IsGone(Plan(null), 1, 2, _ => false));
    }

    [Fact]
    public void A_game_that_a_launcher_starts_does_not_burn_with_its_shortcuts()
    {
        var game = Plan(@"C:\Riot\RiotClientServices.exe", hosted: true);
        Assert.False(BurnRules.WillGo(game, [Shortcut], 1, _ => true));
        Assert.False(BurnRules.IsGone(game, 1, 1, _ => true));
        Assert.False(BurnRules.IsGone(Plan(null), 1, 1, _ => false));
    }

    [Fact]
    public void Several_apps_are_added_up_only_when_all_are_known()
    {
        Assert.Equal(new Reclaimed(300 * MB, 50 * MB), Reclaimed.Sum([new(200 * MB, 50 * MB), new(100 * MB, 0)]));
        Assert.Equal(new Reclaimed(300 * MB, null), Reclaimed.Sum([new(200 * MB, null), new(100 * MB, 0)]));
        Assert.Null(Reclaimed.Sum([new(200 * MB, 0), null]));
        Assert.Null(Reclaimed.Sum([]));
    }
}
