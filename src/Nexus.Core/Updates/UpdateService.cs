using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nexus.Core.Updates;

/// <summary>The only part of NaRa that goes online by itself. It talks to GitHub, and says nothing there but its own name and version.</summary>
/// <param name="handler">For tests. It must not follow redirects by itself.</param>
public sealed class UpdateService(NexusPaths paths, Version current, HttpMessageHandler? handler = null) : IUpdateService, IDisposable
{
    private const int LargestAnswer = 2 * 1024 * 1024;
    private const int MostRedirects = 5;

    private static string NoConnection => L.T("NaRa can't reach GitHub. Check your internet connection, then try again.");
    private static string NotGitHub => L.T("The answer didn't come from GitHub. If this network has a sign-in page, sign in there first, then try again.");
    private static string Refused => L.T("GitHub isn't answering this network right now. Try again in an hour.");
    private static string OutOfOrder => L.T("GitHub has a problem right now. Try again later.");
    private static string Interrupted => L.T("The download stopped before it was complete. Check your internet connection, then try again.");
    private static string Changed => L.T("The file on GitHub is not the one that was announced, so NaRa didn't use it. Check for updates again in Settings.");
    private static string Replaced => L.T("This update was changed or replaced on GitHub in the meantime. Check for updates again in Settings.");

    // One at a time: the clean-up must not take away what a download is just finishing.
    private readonly SemaphoreSlim _files = new(1, 1);
    private HttpClient? _http;
    private UpdateInfo? _confirmed;

    /// <summary>How long GitHub may stay silent.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(30);

    public Version Current { get; } = new(current.Major, current.Minor, Math.Max(current.Build, 0));

    private string KnownFile => Path.Combine(paths.Updates, "release.json");

    // Made on first use, because loading the network code costs time and memory that most sessions never need.
    private HttpClient Http
    {
        get
        {
            if (_http is not null) return _http;
            var http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = Patience,
                MaxResponseContentBufferSize = LargestAnswer,
            };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NaRa", Current.ToString(3)));
            return _http = http;
        }
    }

    public void Dispose()
    {
        _http?.Dispose();
        _files.Dispose();
    }

    // ---- Asking ------------------------------------------------------------------------------

    // On another thread: before anything is sent, Windows may search the network for a proxy, which can hold the caller up for seconds.
    public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) => Task.Run(() => AskAsync(ct), ct);

    private async Task<UpdateInfo?> AskAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseFeed.LatestRelease);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
            // No release, or a repository that is not public yet.
            if (response.StatusCode == HttpStatusCode.NotFound) { _confirmed = null; ForgetKnown(); return null; }
            if (Problem(response.StatusCode) is { } problem) throw new UpdateException(problem, Status(response));

            var json = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var update = ReleaseFeed.Parse(json, Current);
            _confirmed = update;
            if (update is null) ForgetKnown();
            else Remember(json);
            return update;
        }
        catch (Exception ex) when (ToUpdateException(ex, NoConnection, ct) is { } error) { throw error; }
    }

    public UpdateInfo? LoadKnown()
    {
        try
        {
            return new FileInfo(KnownFile) is { Exists: true, Length: <= LargestAnswer } ? ReleaseFeed.Parse(File.ReadAllBytes(KnownFile), Current) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn("Reading what the last update check found", ex);
            return null;
        }
    }

    public void ForgetKnown() => TryDelete(KnownFile);

    /// <summary>So that the hint is there again after a restart, without asking GitHub more often. Nothing breaks without it.</summary>
    private void Remember(byte[] json)
    {
        try
        {
            Directory.CreateDirectory(paths.Updates);
            File.WriteAllBytes(KnownFile, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Remembering the update", ex); }
    }

    // ---- Downloading -------------------------------------------------------------------------

    public Task DownloadAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default) => Task.Run(() => FetchAsync(update, progress, ct), ct);

    private async Task FetchAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken ct)
    {
        // What an earlier session noted down is only good for the hint: any program can write to that folder, a setup and its SHA-256 included.
        if (!IsSame(_confirmed, update) && !IsSame(await AskAsync(ct).ConfigureAwait(false), update)) throw new UpdateException(Replaced) { IsOutdated = true };
        await _files.WaitAsync(ct).ConfigureAwait(false);
        var part = SetupPath(update) + ".part";
        try
        {
            Directory.CreateDirectory(paths.Updates);
            if (await IsCompleteAsync(update, ct).ConfigureAwait(false)) return;
            // Setups of other versions and what a crash left behind. A part is not continued: the whole takes a minute, and this is simpler to trust.
            DeleteFiles(_ => true);
            using var response = await RequestAsync(update, ct).ConfigureAwait(false);
            await SaveAsync(response, update, part, progress, ct).ConfigureAwait(false);
            File.Move(part, SetupPath(update), overwrite: true);
            Log.Info($"Downloaded {update.FileName}");
        }
        catch (Exception ex) when (ToUpdateException(ex, Interrupted, ct) is { } error) { throw error; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw FileProblem(ex, update.Size); }
        finally
        {
            TryDelete(part);
            _files.Release();
        }
    }

    public async Task<FileStream> OpenSetupAsync(UpdateInfo update, CancellationToken ct = default)
    {
        // Even if it lies there complete: what GitHub did not confirm in this session, or has taken back since, is not started.
        if (!IsSame(_confirmed, update)) throw new UpdateException(Replaced) { IsOutdated = true };
        FileStream? file = null;
        try
        {
            // Sharing only reading: from here on the file can be started, but not written, renamed or deleted.
            file = new FileStream(SetupPath(update), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (await MatchesAsync(file, update, ct).ConfigureAwait(false)) return file;
            throw new UpdateException(L.T("The downloaded file was changed on this PC, so NaRa didn't open it. Try again to download it anew."));
        }
        catch (Exception ex)
        {
            if (file is not null) await file.DisposeAsync().ConfigureAwait(false);
            if (ex is IOException or UnauthorizedAccessException)
                throw new UpdateException(L.T("The downloaded file can't be opened. A virus scanner may have taken it. Try again to download it anew."), ex);
            throw;
        }
    }

    public bool HasNewerSetup()
    {
        try { return Directory.Exists(paths.Updates) && Directory.EnumerateFiles(paths.Updates).Any(IsNewerSetup); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void RemoveOldFiles()
    {
        if (!_files.Wait(0)) return;
        try
        {
            if (Directory.Exists(paths.Updates)) DeleteFiles(file => !IsNewerSetup(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Removing old updates", ex); }
        finally { _files.Release(); }
    }

    /// <summary>A corrected description does not make it another update.</summary>
    private static bool IsSame(UpdateInfo? confirmed, UpdateInfo update) => confirmed is not null && confirmed with { Notes = update.Notes } == update;

    private string SetupPath(UpdateInfo update) => Path.Combine(paths.Updates, update.FileName);

    private bool IsNewerSetup(string file) => ReleaseFeed.VersionOfFile(Path.GetFileName(file)) is { } version && version > Current;

    /// <summary>Only files that NaRa puts there itself, whatever else the folder holds.</summary>
    private void DeleteFiles(Func<string, bool> unwanted)
    {
        foreach (var file in (string[])[.. Directory.GetFiles(paths.Updates, OwnName.Now + "-Setup-*"), .. Directory.GetFiles(paths.Updates, OwnName.Before + "-Setup-*")])
            if (Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".part" && unwanted(file)) TryDelete(file);
    }

    /// <summary>Follows GitHub to its storage, one checked step at a time.</summary>
    private async Task<HttpResponseMessage> RequestAsync(UpdateInfo update, CancellationToken ct)
    {
        var address = update.Address;
        for (var step = 0; step <= MostRedirects; step++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                    throw new UpdateException(Problem(response.StatusCode) ?? NotGitHub, Status(response)) { IsOutdated = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone };
                if (response.Headers.Location is not { } next) throw new UpdateException(NotGitHub);
                address = new Uri(address, next);
                if (ReleaseFeed.IsAllowedRedirect(address)) continue;
                Log.Warn($"The download was sent to {address.Host}, which is not GitHub");
                throw new UpdateException(NotGitHub);
            }
        }
        throw new UpdateException(NotGitHub);
    }

    private async Task SaveAsync(HttpResponseMessage response, UpdateInfo update, string part, IProgress<double>? progress, CancellationToken ct)
    {
        // A sign-in page or a file that was replaced since shows here already, before anything is written.
        if (response.Content.Headers.ContentLength is { } length && length != update.Size) throw Mismatch($"{length} bytes instead of {update.Size}");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
        {
            // Claims the space now, so a full drive is known at the start rather than at the end.
            target.SetLength(update.Size);
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var buffer = new byte[1 << 17];
            long done = 0;
            var percent = -1;
            while (true)
            {
                silence.CancelAfter(Patience);
                var count = await ReadAsync(source, buffer, silence.Token).ConfigureAwait(false);
                if (count == 0) break;
                done += count;
                if (done > update.Size) throw Mismatch($"more than {update.Size} bytes");
                hash.AppendData(buffer, 0, count);
                await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                if ((int)(done * 100 / update.Size) is var now && now == percent) continue;
                percent = now;
                progress?.Report(now / 100.0);
            }
            if (done < update.Size) throw new UpdateException(Interrupted);
            target.Flush(flushToDisk: true);
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != update.Sha256) throw Mismatch("another SHA-256");

        static UpdateException Mismatch(string detail)
        {
            Log.Warn($"The download is not the announced file: {detail}");
            return new UpdateException(Changed) { IsOutdated = true };
        }
    }

    /// <summary>A connection that breaks is reported as an IOException, just like a full drive. Here it is clear which one it was.</summary>
    private static async Task<int> ReadAsync(Stream source, byte[] buffer, CancellationToken ct)
    {
        try { return await source.ReadAsync(buffer, ct).ConfigureAwait(false); }
        catch (IOException ex) { throw new UpdateException(Interrupted, ex); }
    }

    private async Task<bool> IsCompleteAsync(UpdateInfo update, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(SetupPath(update))) return false;
            await using var file = new FileStream(SetupPath(update), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await MatchesAsync(file, update, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<bool> MatchesAsync(FileStream file, UpdateInfo update, CancellationToken ct) =>
        file.Length == update.Size && Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)) == update.Sha256;

    // ---- What went wrong ---------------------------------------------------------------------

    private static string? Problem(HttpStatusCode status) => (int)status switch
    {
        200 => null,
        403 or 429 => Refused,
        404 or 410 => L.T("This version is no longer on GitHub. Check for updates again in Settings."),
        >= 500 => OutOfOrder,
        _ => NotGitHub,
    };

    private static HttpRequestException Status(HttpResponseMessage response) =>
        new(string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)response.StatusCode}"), null, response.StatusCode);

    /// <summary>Null for what is not about the network, and for a cancellation the caller asked for.</summary>
    private static UpdateException? ToUpdateException(Exception ex, string whenSilent, CancellationToken ct) => ex switch
    {
        OperationCanceledException when !ct.IsCancellationRequested => new UpdateException(whenSilent, ex),
        // An answer without end, or a network that puts itself between NaRa and GitHub.
        HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded or HttpRequestError.SecureConnectionError } => new UpdateException(NotGitHub, ex),
        HttpRequestException => new UpdateException(NoConnection, ex),
        JsonException => new UpdateException(NotGitHub, ex),
        _ => null,
    };

    internal static UpdateException FileProblem(Exception ex, long size)
    {
        const int diskFull = unchecked((int)0x80070070), handleDiskFull = unchecked((int)0x80070027);
        // The setup unpacks itself next to that, so ask for more than the file alone needs.
        return ex.HResult is diskFull or handleDiskFull
            ? new UpdateException(L.T("There isn't enough space for the update. Free about {0} MB, then try again.", (size * 6 >> 20) + 1), ex)
            : new UpdateException(L.T("The update couldn't be saved. Restart your PC, then try again."), ex);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not delete {file}", ex); }
    }
}
