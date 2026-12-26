using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexus.Core.Updates;

namespace Nexus.Tests.Updates;

/// <summary>Answers like GitHub, from a list of addresses. Anything not on it fails the test, so nothing goes online.</summary>
internal sealed class FakeGitHub : HttpMessageHandler
{
    public const string Api = "https://api.github.com/repos/NaMohaaa/NEXUS/releases/latest";
    public const string Storage = "https://release-assets.githubusercontent.com/setup?token=1";

    private readonly Dictionary<string, Func<HttpResponseMessage>> _answers = [];

    public List<HttpRequestMessage> Requests { get; } = [];
    public int CountOf(string address) => Requests.Count(r => r.RequestUri!.AbsoluteUri == address);

    public Func<HttpResponseMessage> this[string address] { set => _answers[address] = value; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request);
        Assert.True(_answers.TryGetValue(request.RequestUri!.AbsoluteUri, out var answer), $"Unexpected request: {request.RequestUri}");
        return Task.FromResult(answer!());
    }

    public static byte[] Setup { get; } = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7 % 251))];

    public static string AddressOf(string version) => $"https://github.com/NaMohaaa/NEXUS/releases/download/v{version}/NEXUS-Setup-{version}.exe";

    /// <summary>A release the way GitHub describes it, with one thing changed at a time by the tests.</summary>
    public static string Release(string version = "1.2.0", string? tag = null, bool draft = false, bool prerelease = false, string? name = null, string? address = null,
        object? digest = null, object? size = null, string body = "New things")
    {
        var asset = new Dictionary<string, object?>
        {
            ["name"] = name ?? $"NEXUS-Setup-{version}.exe",
            ["size"] = size ?? Setup.Length,
            ["browser_download_url"] = address ?? AddressOf(version),
            ["digest"] = digest ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Setup)),
        };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tag_name"] = tag ?? "v" + version, ["draft"] = draft, ["prerelease"] = prerelease, ["body"] = body,
            ["assets"] = new object[] { new Dictionary<string, object?> { ["name"] = "Source.zip", ["size"] = 1 }, asset },
        });
    }

    public static UpdateInfo Update(string version = "1.2.0") => ReleaseFeed.Parse(Encoding.UTF8.GetBytes(Release(version)), new Version(1, 1, 0))!;

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Status(HttpStatusCode status) => new(status) { Content = new StringContent("{\"message\":\"no\"}") };

    public static HttpResponseMessage Redirect(string address) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(address, UriKind.RelativeOrAbsolute) } };

    /// <summary>Without a length, as a server may send it, so that only counting reveals what is wrong.</summary>
    public static HttpResponseMessage Body(Stream body) => new() { Content = new Unmeasured(body) };

    public static HttpResponseMessage Body(byte[] body) => Body(new MemoryStream(body));

    private sealed class Unmeasured(Stream body) : HttpContent
    {
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(body);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => body.CopyToAsync(stream);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) => body.CopyToAsync(stream, ct);
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }
}

/// <summary>Delivers some bytes and then does what the test says: break, or wait for ever.</summary>
internal sealed class TroubledStream(byte[] start, Func<CancellationToken, Task> then) : Stream
{
    private bool _started;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (!_started)
        {
            _started = true;
            start.CopyTo(buffer);
            return start.Length;
        }
        await then(ct);
        return 0;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
