using System.Text;
using System.Text.Json;
using Nexus.Core.Updates;

namespace Nexus.Tests.Updates;

public sealed class ReleaseFeedTests
{
    private static UpdateInfo? Parse(string json, string current = "1.1.0") => ReleaseFeed.Parse(Encoding.UTF8.GetBytes(json), Version.Parse(current));

    [Fact]
    public void A_newer_release_is_an_update()
    {
        var update = Parse(FakeGitHub.Release(body: "## New\n- One"))!;
        Assert.Equal("1.2.0", update.Name);
        Assert.Equal("NEXUS-Setup-1.2.0.exe", update.FileName);
        Assert.Equal(FakeGitHub.AddressOf("1.2.0"), update.Address.AbsoluteUri);
        Assert.Equal(FakeGitHub.Setup.Length, update.Size);
        Assert.Equal(64, update.Sha256.Length);
        Assert.Equal("New\n• One", update.Notes);
    }

    [Theory]
    [InlineData("1.1.0", "1.1.1", true)]
    [InlineData("1.9.0", "1.10.0", true)] // as numbers, not as text
    [InlineData("1.10.0", "1.9.0", false)]
    [InlineData("1.1.0", "1.1.0", false)]
    [InlineData("1.1.0", "1.0.9", false)]
    [InlineData("1.1.0", "2.0.0", true)]
    public void Only_a_higher_version_counts(string current, string released, bool isUpdate) => Assert.Equal(isUpdate, Parse(FakeGitHub.Release(released), current) is not null);

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("v1.2", null)]
    [InlineData("v1.2.0.4", null)]
    [InlineData("v1.2.0-beta", null)]
    [InlineData("v1.2.0\n", null)]
    [InlineData("v1.2.0/../..", null)]
    [InlineData("v-1.2.0", null)]
    [InlineData("v99999999999.0.0", null)]
    [InlineData("nightly", null)]
    [InlineData("v١.٢.٠", null)] // digits too, but not for Version.Parse
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Version_tags(string? tag, string? version) => Assert.Equal(version, ReleaseFeed.ParseVersion(tag)?.ToString());

    public static TheoryData<string, string> Refused => new()
    {
        { "draft", FakeGitHub.Release(draft: true) },
        { "prerelease", FakeGitHub.Release(prerelease: true) },
        { "tag without a version", FakeGitHub.Release(tag: "latest") },
        { "setup under another name", FakeGitHub.Release(name: "NEXUS-Setup-1.3.0.exe") },
        { "no digest", FakeGitHub.Release(digest: "") },
        { "weaker digest", FakeGitHub.Release(digest: "md5:d41d8cd98f00b204e9800998ecf8427e") },
        { "digest cut short", FakeGitHub.Release(digest: "sha256:abcd") },
        { "digest is not text", FakeGitHub.Release(digest: 5) },
        { "no size", FakeGitHub.Release(size: 0) },
        { "negative size", FakeGitHub.Release(size: -1) },
        { "size is not a whole number", FakeGitHub.Release(size: 1.5) },
        { "size is text", FakeGitHub.Release(size: "1") },
        { "far too large", FakeGitHub.Release(size: ReleaseFeed.LargestSetup + 1) },
        { "no assets", "{\"tag_name\":\"v1.2.0\"}" },
        { "assets of another shape", "{\"tag_name\":\"v1.2.0\",\"assets\":[1,null,\"x\"]}" },
    };

    [Theory, MemberData(nameof(Refused))]
    public void Releases_that_cannot_be_trusted_or_used_are_ignored(string why, string json) => Assert.True(Parse(json) is null, why);

    [Theory]
    [InlineData("http://github.com/NaMohaaa/NEXUS/releases/download/v1.2.0/NEXUS-Setup-1.2.0.exe")]
    [InlineData("https://github.com/Someone/NEXUS/releases/download/v1.2.0/NEXUS-Setup-1.2.0.exe")]
    [InlineData("https://github.com/NaMohaaa/NEXUS/releases/download/../../../../Someone/x/NEXUS-Setup-1.2.0.exe")]
    [InlineData("https://github.com/NaMohaaa/NEXUS/releases/download/v1.0.0/NEXUS-Setup-1.2.0.exe")]
    [InlineData("https://github.com.example.com/NaMohaaa/NEXUS/releases/download/v1.2.0/NEXUS-Setup-1.2.0.exe")]
    [InlineData("https://github.com@example.com/NaMohaaa/NEXUS/releases/download/v1.2.0/NEXUS-Setup-1.2.0.exe")]
    [InlineData("https://github.com:444/NaMohaaa/NEXUS/releases/download/v1.2.0/NEXUS-Setup-1.2.0.exe")]
    [InlineData("file:///C:/NEXUS-Setup-1.2.0.exe")]
    [InlineData("")]
    public void Downloads_come_from_this_repository_only(string address) => Assert.Null(Parse(FakeGitHub.Release(address: address)));

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"tag_name\":5}")]
    [InlineData("{\"tag_name\":\"\\ud800\"}")] // half a character
    [InlineData("<html>Sign in</html>")]
    [InlineData("")]
    public void What_is_no_release_at_all_is_an_error(string answer) => Assert.ThrowsAny<JsonException>(() => Parse(answer));

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/a?b", true)]
    [InlineData("https://objects.githubusercontent.com/a", true)]
    [InlineData("https://github.com/a", true)]
    [InlineData("https://codeload.GITHUB.com/a", true)]
    [InlineData("http://objects.githubusercontent.com/a", false)]
    [InlineData("https://objects.githubusercontent.com:8443/a", false)]
    [InlineData("https://user@objects.githubusercontent.com/a", false)]
    [InlineData("https://evilgithub.com/a", false)]
    [InlineData("https://github.com.example.com/a", false)]
    [InlineData("https://github.io/a", false)]
    [InlineData("https://127.0.0.1/a", false)]
    [InlineData("ftp://github.com/a", false)]
    [InlineData("file://github.com/a", false)]
    public void Redirects_stay_with_github(string address, bool allowed) => Assert.Equal(allowed, ReleaseFeed.IsAllowedRedirect(new Uri(address)));
}
