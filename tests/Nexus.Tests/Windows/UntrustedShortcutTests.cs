using Nexus.Core.Model;
using Nexus.Windows.Icons;

namespace Nexus.Tests.WindowsModule;

/// <summary>What a shortcut says about its icon was written by whoever made the shortcut.</summary>
public sealed class UntrustedShortcutTests : IDisposable
{
    private readonly TempFolder _temp = new();
    public void Dispose() => _temp.Dispose();

    private static AppEntry Entry(string? icon) =>
        new() { Id = "a", Name = "a", Launch = new(LaunchKind.ShellItem, @"C:\No such folder\app.exe"), IconPath = icon };

    [Theory]
    [InlineData("//server.invalid/share/x.ico")] // "//cdn.example.com/favicon.ico" is how web pages write it
    [InlineData(@"\\server.invalid\share\x.ico")]
    [InlineData(@"\/server.invalid/share/x.ico")]
    [InlineData(@"\??\UNC\server.invalid\share\x.ico")]
    [InlineData(@"\\?\UNC\server.invalid\share\x.ico")]
    [InlineData(@"\\.\UNC\server.invalid\share\x.ico")]
    public void The_server_an_icon_names_is_not_asked(string icon)
    {
        var request = IconRequest.ForEntry(Entry(icon) with { TargetPath = @"\\server.invalid\share\app.exe" });
        Assert.DoesNotContain(request.Sources, s => s.Location.Contains("server.invalid"));
        // The user's own choice is another matter, and must not fail either.
        Assert.Contains("server.invalid", Assert.Single(IconRequest.ForCustom(icon)!.Sources).Location);
    }

    [Fact]
    public void A_program_the_user_added_from_a_server_keeps_its_icon()
    {
        const string tool = @"\\server.invalid\share\tool.exe";
        var request = IconRequest.ForEntry(Entry(null) with { Launch = new(LaunchKind.ShellItem, tool), TargetPath = tool });
        Assert.Equal(tool, Assert.Single(request.Sources).Location);
    }

    [Theory]
    [InlineData("URL=https://example.com\nIconFile=//server.invalid/x.ico", true)]
    [InlineData("URL=https://example.com\nIconFile=\\\\server.invalid\\x.ico", true)]
    [InlineData("URL=https://example.com\nIconFile=\"\\\\server.invalid\\x.ico\"", true)] // Windows takes the quotes off
    [InlineData("URL=file://server.invalid/share/x.exe", true)]
    [InlineData("URL=https://example.com\nIconFile=C:\\x.ico", false)]
    [InlineData("URL=https://example.com\nIconFile=https://example.com/favicon.ico", false)]
    [InlineData("URL=file:///C:/x.exe", false)]
    public void An_internet_shortcut_that_names_a_server_is_recognised(string content, bool expected) =>
        Assert.Equal(expected, IconExtractor.NamesServer(_temp.Write("a.url", "[InternetShortcut]\n" + content)));

    [Fact]
    public void A_shortcut_that_names_a_server_is_recognised()
    {
        using var folder = new Discovery.TestFolder();
        Assert.True(IconExtractor.NamesServer(folder.LinkToServer("far", @"\\server.invalid\share\app.exe")));
        Assert.True(IconExtractor.NamesServer(folder.Link("icon", @"C:\Windows\notepad.exe", l => l.SetIconLocation(@"\\server.invalid\share\x.ico", 0))));
        Assert.False(IconExtractor.NamesServer(folder.Link("near", @"C:\Windows\notepad.exe")));
    }

    [Theory]
    [InlineData(@"@\\server.invalid\share\x.dll,-1")]
    [InlineData("@//server.invalid/share/x.dll,-1")]
    [InlineData("@\"\\\\server.invalid\\share\\x.dll\",-1")]
    public void The_text_of_a_shortcut_does_not_load_a_library_from_a_server(string text)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(Nexus.Windows.Discovery.ShellInterop.LoadIndirect(text));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 500); // a server that does not exist takes seconds to say so
    }
}
