using Nexus.Core.Store;

namespace Nexus.Tests.CoreServices;

public sealed class StoreTests
{
    [Fact]
    public void The_name_that_was_typed_comes_first()
    {
        StoreApp[] found = [new("A.Tracker", "Discord History Tracker"), new("B.Bot", "MyDiscordBot"), new("C.Tag", "Chat"), new("D.Discord", "Discord"), new("E.Word", "Better Discord"), new("d.discord", "Discord")];
        Assert.Equal(["D.Discord", "A.Tracker", "E.Word", "B.Bot", "C.Tag"], StoreRanking.Order(found, "discord", 10).Select(a => a.Id));
        Assert.Single(StoreRanking.Order(found, "discord", 1));
    }

    [Theory]
    [InlineData("InstallError", 0, 1223u, "It was cancelled.")]
    [InlineData("InstallError", unchecked((int)0x8A15010C), 0u, "It was cancelled.")]
    [InlineData("InstallError", unchecked((int)0x8A150105), 5u, "There is not enough space on the drive.")]
    [InlineData("DownloadError", unchecked((int)0x8A150008), 0u, "The download didn't finish. Check your internet connection and try again.")]
    [InlineData("DownloadError", unchecked((int)0x8A150011), 0u, "The downloaded file is not the one the maker announced, so it was not opened. Try again in a day or two.")]
    [InlineData("DownloadError", unchecked((int)0x800700E1), 0u, "Windows or your virus scanner blocked the downloaded file, so it was not opened.")]
    [InlineData("InstallError", unchecked((int)0x8A150056), 0u, "This app can't be installed while NaRa runs as administrator. Start NaRa normally and try again.")]
    [InlineData("InstallError", unchecked((int)0x8A150006), 2u, "The app's own setup stopped with error 2.")]
    [InlineData("InternalError", unchecked((int)0x80004005), 0u, "Windows reports error 0x80004005.")]
    [InlineData("InternalError", 0, 0u, "The installation didn't finish.")]
    public void Errors_say_what_happened(string status, int error, uint installer, string expected) => Assert.Equal(expected, StoreErrors.Explain(status, error, installer));

    [Theory]
    [InlineData(0, 0u, false)]
    [InlineData(0, 3010u, true)]
    [InlineData(unchecked((int)0x8A150006), 1641u, true)]
    [InlineData(unchecked((int)0x8A15010B), 0u, true)]
    [InlineData(unchecked((int)0x8A150006), 1603u, false)]
    public void A_missing_restart_is_no_failure(int error, uint installer, bool expected) => Assert.Equal(expected, StoreErrors.IsRestart(error, installer));
}

public sealed class StoreSearchTests
{
    [Fact]
    public void Words_belong_to_apps_that_are_offered() => Assert.Equal([], StoreSearch.Words.Keys.Except(StoreShelf.Sections.SelectMany(s => s.Offers).Select(o => o.Id)));

    [Theory]
    [InlineData("browser", "Google.Chrome")]
    [InlineData("متصفح", "Mozilla.Firefox")]
    [InlineData("واتساب", "9NKSQGP7F2NH")]
    [InlineData("whatsapp", "9NKSQGP7F2NH")]
    [InlineData("ديسكورد", "Discord.Discord")]
    [InlineData("discrod", "Discord.Discord")]
    [InlineData("فك الضغط", "7zip.7zip")]
    [InlineData("ألعاب", "Valve.Steam")]
    [InlineData("password", "Bitwarden.Bitwarden")]
    public void The_shelf_is_found_by_what_its_apps_do(string typed, string id) => Assert.Contains(id, StoreSearch.OnShelf(typed));

    [Fact]
    public void Letters_from_the_wrong_layout_become_a_name()
    {
        Assert.Equal("steam", StoreSearch.ForWinget("سفثشة"));
        Assert.Equal("steam", StoreSearch.ForWinget("steam"));
        Assert.Contains("Valve.Steam", StoreSearch.OnShelf("سفثشة"));
        Assert.Empty(StoreSearch.OnShelf("zzqqxx"));
    }
}
