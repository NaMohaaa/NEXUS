using System.Net;
using System.Security.Cryptography;
using Nexus.Core.Updates;
using Nexus.Tests.CoreServices;

namespace Nexus.Tests.Updates;

public sealed class UpdateServiceTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly FakeGitHub _gitHub = new();
    private readonly UpdateService _service;
    private readonly UpdateInfo _update = FakeGitHub.Update();

    public UpdateServiceTests()
    {
        _service = new UpdateService(_data.Paths, new Version(1, 1, 0, 0), _gitHub) { Patience = TimeSpan.FromSeconds(20) };
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Json(FakeGitHub.Release());
        _gitHub[FakeGitHub.AddressOf("1.2.0")] = () => FakeGitHub.Redirect(FakeGitHub.Storage);
    }

    private string Folder => _data.Paths.Updates;
    private string SetupFile => Path.Combine(Folder, "NaRa-Setup-1.2.0.exe");
    /// <summary>Apart from the note about the last check.</summary>
    private string[] Files => Directory.Exists(Folder) ? [.. Directory.GetFiles(Folder).Select(f => Path.GetFileName(f)!).Where(f => f != "release.json").Order()] : [];

    public void Dispose()
    {
        _service.Dispose();
        _data.Dispose();
    }

    private void Put(string name, string text = "old")
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, name), text);
    }

    // ---- Asking ------------------------------------------------------------------------------

    [Fact]
    public async Task Asks_once_and_says_only_its_name_and_version()
    {
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Json(FakeGitHub.Release());
        Assert.Equal(_update, await _service.CheckAsync());
        var request = Assert.Single(_gitHub.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(["Accept: application/vnd.github+json", "User-Agent: NaRa/1.1.0"], request.Headers.Select(h => $"{h.Key}: {string.Join(' ', h.Value)}").Order());
    }

    [Fact]
    public async Task What_was_found_is_known_after_a_restart_without_asking()
    {
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Json(FakeGitHub.Release());
        await _service.CheckAsync();
        _gitHub.Requests.Clear();
        Assert.Equal(_update, new UpdateService(_data.Paths, new Version(1, 1, 0), _gitHub).LoadKnown());
        Assert.Null(new UpdateService(_data.Paths, new Version(1, 2, 0), _gitHub).LoadKnown());
        Assert.Empty(_gitHub.Requests);

        _service.ForgetKnown();
        Assert.Null(_service.LoadKnown());
        Put("release.json", "<html>");
        Assert.Null(_service.LoadKnown());
        Put("release.json", FakeGitHub.Release(body: "XX").Replace("XX", "\\ud800", StringComparison.Ordinal));
        Assert.Null(_service.LoadKnown());
    }

    [Theory]
    [InlineData("1.1.0", false)]
    [InlineData("1.2.0", true)] // but a preview
    public async Task Nothing_newer_forgets_what_was_known(string version, bool prerelease)
    {
        Put("release.json", FakeGitHub.Release());
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Json(FakeGitHub.Release(version, prerelease: prerelease));
        Assert.Null(await _service.CheckAsync());
        Assert.Null(_service.LoadKnown());
    }

    [Fact]
    public async Task No_release_is_no_update()
    {
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Status(HttpStatusCode.NotFound);
        Assert.Null(await _service.CheckAsync());
    }

    [Theory]
    [InlineData(403, "hour")]
    [InlineData(429, "hour")]
    [InlineData(500, "problem")]
    [InlineData(503, "problem")]
    [InlineData(302, "sign-in page")]
    [InlineData(418, "sign-in page")]
    public async Task Refusals_are_explained_and_keep_what_was_known(int status, string text)
    {
        Put("release.json", FakeGitHub.Release());
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Status((HttpStatusCode)status);
        Assert.Contains(text, (await Assert.ThrowsAsync<UpdateException>(() => _service.CheckAsync())).Message);
        Assert.Equal(_update, _service.LoadKnown());
    }

    [Fact]
    public async Task A_sign_in_page_instead_of_an_answer()
    {
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Json("<html><body>Welcome to the hotel</body></html>");
        Assert.Contains("sign-in page", (await Assert.ThrowsAsync<UpdateException>(() => _service.CheckAsync())).Message);
    }

    [Fact]
    public async Task An_answer_without_end_is_dropped()
    {
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Body(new byte[3 * 1024 * 1024]);
        Assert.Contains("sign-in page", (await Assert.ThrowsAsync<UpdateException>(() => _service.CheckAsync())).Message);
    }

    [Fact]
    public async Task No_network()
    {
        _gitHub[FakeGitHub.Api] = () => throw new HttpRequestException(HttpRequestError.NameResolutionError);
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => _service.CheckAsync())).Message);
    }

    [Fact]
    public async Task A_silent_server_is_given_up()
    {
        using var service = new UpdateService(_data.Paths, new Version(1, 1, 0), _gitHub) { Patience = TimeSpan.FromMilliseconds(200) };
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Body(new TroubledStream([1], ct => Task.Delay(Timeout.Infinite, ct)));
        Assert.Contains("internet connection", (await Assert.ThrowsAsync<UpdateException>(() => service.CheckAsync())).Message);
    }

    // ---- Downloading -------------------------------------------------------------------------

    [Fact]
    public async Task Downloads_checks_and_reuses_the_setup()
    {
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(FakeGitHub.Setup);
        Put("NaRa-Setup-1.1.5.exe");
        Put("notes of the user.txt");
        var progress = new Steps();
        await _service.DownloadAsync(_update, progress);
        Assert.Equal(["NaRa-Setup-1.2.0.exe", "notes of the user.txt"], Files);
        Assert.Equal(FakeGitHub.Setup, File.ReadAllBytes(SetupFile));
        Assert.Equal(1.0, progress.Seen[^1]);
        Assert.Equal(progress.Seen.Order(), progress.Seen);

        await _service.DownloadAsync(_update);
        Assert.Equal(1, _gitHub.CountOf(FakeGitHub.Storage));
    }

    private sealed class Steps : IProgress<double>
    {
        public List<double> Seen { get; } = [];
        public void Report(double value) => Seen.Add(value);
    }

    [Fact]
    public async Task What_a_crash_left_behind_is_replaced()
    {
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(FakeGitHub.Setup);
        Put("NaRa-Setup-1.2.0.exe.part", "half");
        Put("NaRa-Setup-1.2.0.exe", "damaged");
        await _service.DownloadAsync(_update);
        Assert.Equal(["NaRa-Setup-1.2.0.exe"], Files);
        Assert.Equal(FakeGitHub.Setup, File.ReadAllBytes(SetupFile));
    }

    /// <summary>Any program can write to the data folder. NaRa must not lend its name to what it finds there.</summary>
    [Fact]
    public async Task A_release_and_setup_that_were_planted_are_not_used()
    {
        byte[] planted = [1, 2, 3];
        Put("release.json", FakeGitHub.Release("9.0.0", size: planted.Length, digest: "sha256:" + Convert.ToHexStringLower(SHA256.HashData(planted))));
        File.WriteAllBytes(Path.Combine(Folder, "NaRa-Setup-9.0.0.exe"), planted);
        var known = _service.LoadKnown()!;
        Assert.True((await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(known))).IsOutdated);
    }

    [Fact]
    public async Task What_an_earlier_session_found_is_confirmed_once()
    {
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(FakeGitHub.Setup);
        Put("release.json", FakeGitHub.Release());
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Json(FakeGitHub.Release(body: "A corrected description"));
        var known = _service.LoadKnown()!;
        await _service.DownloadAsync(known);
        await _service.DownloadAsync(known);
        Assert.Equal(1, _gitHub.CountOf(FakeGitHub.Api));

        _gitHub[FakeGitHub.Api] = () => throw new HttpRequestException(HttpRequestError.NameResolutionError);
        using var offline = new UpdateService(_data.Paths, new Version(1, 1, 0), _gitHub);
        Assert.False((await Assert.ThrowsAsync<UpdateException>(() => offline.DownloadAsync(known))).IsOutdated);
        Assert.True(File.Exists(SetupFile));
    }

    /// <summary>Looking for a proxy happens before the first wait. The caller is the thread that draws the window.</summary>
    [Fact]
    public async Task The_caller_is_not_held_up()
    {
        using var go = new ManualResetEventSlim();
        _gitHub[FakeGitHub.Api] = () => { go.Wait(TimeSpan.FromSeconds(20)); return FakeGitHub.Status(HttpStatusCode.NotFound); };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var tasks = (Task[])[_service.CheckAsync(), Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update))];
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed}");
        go.Set();
        await Task.WhenAll(tasks);
    }

    public static TheoryData<string, Func<HttpResponseMessage>> Wrong => new()
    {
        { "one byte differs", () => FakeGitHub.Body([.. FakeGitHub.Setup[..^1], (byte)(FakeGitHub.Setup[^1] ^ 1)]) },
        { "too long", () => FakeGitHub.Body([.. FakeGitHub.Setup, 0]) },
        { "announced as longer", () => new HttpResponseMessage { Content = new ByteArrayContent([.. FakeGitHub.Setup, 0]) } },
        { "a web page", () => new HttpResponseMessage { Content = new StringContent("<html>") } },
        { "gone", () => FakeGitHub.Status(HttpStatusCode.NotFound) },
    };

    [Theory, MemberData(nameof(Wrong))]
    public async Task Another_file_than_the_announced_one_is_never_kept(string what, Func<HttpResponseMessage> answer)
    {
        _gitHub[FakeGitHub.Storage] = answer;
        Assert.True((await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update))).IsOutdated, what);
        Assert.Empty(Files);
    }

    [Fact]
    public async Task Never_reads_more_than_announced()
    {
        var delivered = 0;
        // Endless, so the test would not end if the size did not stop it.
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(new Endless(() => delivered++));
        await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update));
        Assert.InRange(delivered, 1, FakeGitHub.Setup.Length / 1000 + 2);
    }

    private sealed class Endless(Action onRead) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { onRead(); return ValueTask.FromResult(1000); }
    }

    [Fact]
    public async Task A_download_that_ends_early_can_be_tried_again()
    {
        foreach (var body in (Func<HttpResponseMessage>[])[
                     () => FakeGitHub.Body(FakeGitHub.Setup[..1000]),
                     () => FakeGitHub.Body(new TroubledStream([1, 2, 3], _ => throw new IOException("reset"))),
                     () => throw new HttpRequestException(HttpRequestError.ConnectionError),
                     () => FakeGitHub.Status(HttpStatusCode.BadGateway)])
        {
            _gitHub[FakeGitHub.Storage] = body;
            Assert.False((await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update))).IsOutdated);
            Assert.Empty(Files);
        }
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(FakeGitHub.Setup);
        await _service.DownloadAsync(_update);
        Assert.Equal(["NaRa-Setup-1.2.0.exe"], Files);
    }

    [Fact]
    public async Task A_download_that_stalls_is_given_up()
    {
        using var service = new UpdateService(_data.Paths, new Version(1, 1, 0), _gitHub) { Patience = TimeSpan.FromMilliseconds(200) };
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(new TroubledStream([1, 2, 3], ct => Task.Delay(Timeout.Infinite, ct)));
        Assert.Contains("stopped", (await Assert.ThrowsAsync<UpdateException>(() => service.DownloadAsync(_update))).Message);
        Assert.Empty(Files);
    }

    [Fact]
    public async Task Cancelling_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(new TroubledStream([1, 2, 3], ct => { cancel.Cancel(); return Task.Delay(Timeout.Infinite, ct); }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.DownloadAsync(_update, null, cancel.Token));
        Assert.Empty(Files);
    }

    [Theory]
    [InlineData("https://example.com/NaRa-Setup-1.2.0.exe")]
    [InlineData("http://release-assets.githubusercontent.com/setup")]
    [InlineData("//example.com/setup")]
    public async Task Redirects_elsewhere_are_not_followed(string address)
    {
        _gitHub[FakeGitHub.AddressOf("1.2.0")] = () => FakeGitHub.Redirect(address);
        await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update));
        Assert.Equal([FakeGitHub.Api, FakeGitHub.AddressOf("1.2.0")], _gitHub.Requests.Select(r => r.RequestUri!.AbsoluteUri));
    }

    [Fact]
    public async Task Later_redirects_are_checked_too_and_do_not_go_on_for_ever()
    {
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Redirect("https://example.com/x");
        await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update));
        Assert.Equal(3, _gitHub.Requests.Count); // the release, its file, the storage

        _gitHub.Requests.Clear();
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Redirect("/setup?token=1"); // relative, to itself
        await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update));
        Assert.InRange(_gitHub.Requests.Count, 3, 10);
    }

    [Fact]
    public async Task A_place_that_cannot_be_written_to()
    {
        File.WriteAllText(Folder, "a file where the folder should be");
        Assert.Contains("couldn't be saved", (await Assert.ThrowsAsync<UpdateException>(() => _service.DownloadAsync(_update))).Message);
        Assert.Contains("Free about", UpdateService.FileProblem(new IOException("", unchecked((int)0x80070070)), 1).Message);
    }

    // ---- Before the start --------------------------------------------------------------------

    [Fact]
    public async Task The_checked_file_cannot_be_exchanged_while_it_is_open()
    {
        _gitHub[FakeGitHub.Storage] = () => FakeGitHub.Body(FakeGitHub.Setup);
        await _service.DownloadAsync(_update);
        await using (await _service.OpenSetupAsync(_update))
        {
            Assert.ThrowsAny<IOException>(() => File.WriteAllText(SetupFile, "evil"));
            Assert.ThrowsAny<IOException>(() => File.Delete(SetupFile));
            Assert.ThrowsAny<IOException>(() => File.Move(SetupFile, SetupFile + ".old"));
            Assert.ThrowsAny<IOException>(() => Directory.Move(Folder, Folder + "2"));
        }
        File.Delete(SetupFile);
    }

    [Fact]
    public async Task A_release_that_was_taken_back_or_never_confirmed_is_not_started()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(SetupFile, FakeGitHub.Setup); // planted, with the right SHA-256
        Assert.True((await Assert.ThrowsAsync<UpdateException>(() => _service.OpenSetupAsync(_update))).IsOutdated);
        await _service.CheckAsync();
        await (await _service.OpenSetupAsync(_update)).DisposeAsync();
        _gitHub[FakeGitHub.Api] = () => FakeGitHub.Status(HttpStatusCode.NotFound);
        Assert.Null(await _service.CheckAsync());
        Assert.True((await Assert.ThrowsAsync<UpdateException>(() => _service.OpenSetupAsync(_update))).IsOutdated);
    }

    [Fact]
    public async Task A_file_that_was_changed_or_taken_is_not_opened()
    {
        await _service.CheckAsync();
        await Assert.ThrowsAsync<UpdateException>(() => _service.OpenSetupAsync(_update));
        Directory.CreateDirectory(Folder);
        var changed = FakeGitHub.Setup.ToArray();
        changed[5] ^= 1;
        File.WriteAllBytes(SetupFile, changed);
        await Assert.ThrowsAsync<UpdateException>(() => _service.OpenSetupAsync(_update));
        File.Delete(SetupFile); // not held open afterwards
    }

    [Fact]
    public void Old_files_go_and_everything_else_stays()
    {
        _service.RemoveOldFiles(); // no folder yet
        Assert.False(_service.HasNewerSetup());
        foreach (var name in (string[])["NaRa-Setup-1.0.0.exe", "NEXUS-Setup-1.0.0.exe", "NaRa-Setup-1.1.0.exe", "NaRa-Setup-1.2.0.exe.part", "NaRa-Setup-x.exe", "NaRa-Setup-1.0.0.txt", "photo.exe"]) Put(name);
        Assert.False(_service.HasNewerSetup());
        Put("NaRa-Setup-1.2.0.exe");
        Put("release.json");
        _service.RemoveOldFiles();
        Assert.Equal(["NaRa-Setup-1.0.0.txt", "NaRa-Setup-1.2.0.exe", "photo.exe"], Files);
        Assert.True(File.Exists(Path.Combine(Folder, "release.json")));
        Assert.True(_service.HasNewerSetup());
    }
}
