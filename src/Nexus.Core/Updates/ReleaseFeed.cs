using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexus.Core.Updates;

/// <summary>Where updates come from, and which answers from there count.</summary>
public static partial class ReleaseFeed
{
    /// <summary>Still under the old name: copies of NEXUS 1.1.0 look for their updates here, and only here.</summary>
    public const string Repository = "NaMohaaa/NEXUS";
    public const string DownloadPage = $"https://github.com/{Repository}/releases/latest";
    public const long LargestSetup = 500L * 1024 * 1024;

    internal const string LatestRelease = $"https://api.github.com/repos/{Repository}/releases/latest";
    private const string Downloads = $"https://github.com/{Repository}/releases/download/";

    [GeneratedRegex(@"^v?([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();

    [GeneratedRegex(@"^(?:NaRa|NEXUS)-Setup-(.+)\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupName();

    /// <summary>"v1.2.0" or "1.2.0". Anything else, such as "v1.2.0-beta", is not a version for everybody.</summary>
    public static Version? ParseVersion(string? tag) =>
        tag is not null && VersionTag().Match(tag) is { Success: true } match ? Version.Parse(match.Groups[1].Value) : null;

    /// <summary>A release also carries the same file as NEXUS-Setup-….exe, for whoever still has NEXUS.</summary>
    internal static string FileNameOf(Version version) => $"NaRa-Setup-{version.ToString(3)}.exe";

    internal static Version? VersionOfFile(string fileName) =>
        SetupName().Match(fileName) is { Success: true } match ? ParseVersion(match.Groups[1].Value) : null;

    /// <summary>The release in GitHub's answer if this NaRa can use it. Throws JsonException when the answer is not a release at all.</summary>
    internal static UpdateInfo? Parse(ReadOnlyMemory<byte> json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (release.ValueKind != JsonValueKind.Object || Text(release, "tag_name") is not { } tag) throw new JsonException("Not a release");
        if (IsTrue(release, "draft") || IsTrue(release, "prerelease")) return null;
        if (ParseVersion(tag) is not { } version || version <= current) return null;

        var name = FileNameOf(version);
        // Known in advance, so an answer can only confirm it and never point somewhere else.
        var address = $"{Downloads}{tag}/{name}";
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") != name) continue;
                if (!string.Equals(Text(asset, "browser_download_url"), address, StringComparison.OrdinalIgnoreCase)) break;
                if (Digest().Match(Text(asset, "digest") ?? "") is not { Success: true } digest) break;
                if (!asset.TryGetProperty("size", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt64(out var size) || size is <= 0 or > LargestSetup) break;
                return new UpdateInfo(version, ReleaseNotes.ToText(Text(release, "body")), name, new Uri(address), size, digest.Groups[1].Value.ToLowerInvariant());
            }
        }
        Log.Warn(string.Create(CultureInfo.InvariantCulture, $"Version {version} is out, but without a setup that can be checked"));
        return null;
    }

    /// <summary>GitHub hands downloads over to its storage. Nobody else may take part in that.</summary>
    internal static bool IsAllowedRedirect(Uri address) =>
        address is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo: "" }
        && (IsWithin(address.IdnHost, "github.com") || IsWithin(address.IdnHost, "githubusercontent.com"));

    private static bool IsWithin(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool IsTrue(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement parent, string name)
    {
        try { return parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null; }
        // Half a character. It only shows when the text is read.
        catch (InvalidOperationException ex) { throw new JsonException("Not text", ex); }
    }
}
