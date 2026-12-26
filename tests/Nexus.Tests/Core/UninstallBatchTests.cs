using Nexus.Core.Model;
using Nexus.Core.Uninstalling;

namespace Nexus.Tests.CoreServices;

public sealed class UninstallBatchTests
{
    private static UninstallPlan Plan(string name, string? command = null, string? key = null, string? program = null, string? family = null, string? refusal = null, bool hosted = false) => new()
    {
        Name = name, Entry = TestData.Entry(name), Refusal = refusal, Program = program, PackageFamily = family, IsHosted = hosted,
        Command = command is null ? null : new UninstallCommand(command), Records = key is null ? [] : [new UninstallRecord { Key = key }],
    };

    private static string[] Names(IReadOnlyList<UninstallPlan> plans) => [.. plans.Select(p => p.Name)];

    [Fact]
    public void What_NaRa_may_not_remove_stays_and_says_why()
    {
        var batch = UninstallBatch.From([Plan("A", @"C:\A\u.exe"), Plan("Windows", refusal: "It belongs to Windows.")], burn: true);
        Assert.Equal(["A"], Names(batch.Plans));
        Assert.Equal([new KeptApp("Windows", "It belongs to Windows.")], batch.Kept);
    }

    [Fact]
    public void Without_an_uninstaller_only_burning_helps()
    {
        UninstallPlan[] chosen = [Plan("Portable", program: @"C:\P\p.exe"), Plan("Store app", family: "Maker.App_1")];
        var uninstall = UninstallBatch.From(chosen, burn: false);
        Assert.Equal(["Store app"], Names(uninstall.Plans));
        Assert.Equal("Portable", Assert.Single(uninstall.Kept).Name);
        Assert.Equal(["Portable", "Store app"], Names(UninstallBatch.From(chosen, burn: true).Plans));
    }

    [Fact]
    public void What_Windows_lists_under_a_similar_name_is_said()
    {
        var plan = Plan("Word", program: @"C:\O\word.exe") with { Namesake = "Microsoft 365" };
        Assert.Contains("“Microsoft 365”", Assert.Single(UninstallBatch.From([plan], burn: false).Kept).Why);
        Assert.Null(UninstallBatch.SeenElsewhere(plan with { Command = new UninstallCommand(@"C:\O\u.exe") }));
    }

    [Fact]
    public void Programs_of_one_uninstaller_are_asked_once()
    {
        Assert.Equal(["Word"], Names(UninstallBatch.From([Plan("Word", @"C:\O\u.exe", "k1"), Plan("Excel", @"C:\O\u.exe", "k2")], burn: false).Plans));
        Assert.Equal(["Word"], Names(UninstallBatch.From([Plan("Word", @"C:\O\u.exe", "k1"), Plan("Excel", @"C:\O\u2.exe", "K1")], burn: false).Plans));
        Assert.Equal(["B"], Names(UninstallBatch.From([Plan("A", program: @"C:\P\p.exe"), Plan("B", @"C:\P\u.exe", program: @"c:\p\P.exe")], burn: true).Plans));
    }

    [Fact]
    public void Apps_that_only_share_a_host_are_not_the_same()
    {
        const string browser = @"C:\B\browser.exe";
        Assert.Equal(3, UninstallBatch.From([Plan("Page 1", program: browser, hosted: true), Plan("Page 2", program: browser, hosted: true), Plan("Browser", @"C:\B\u.exe", program: browser)], burn: true).Plans.Count);
        Assert.False(UninstallBatch.IsSameProgram(Plan("A", family: "A_1"), Plan("B", @"C:\B\u.exe")));
        Assert.False(UninstallBatch.IsSameProgram(Plan("A"), Plan("B")));
    }
}
