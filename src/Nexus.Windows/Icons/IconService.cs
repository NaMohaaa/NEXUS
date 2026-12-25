using System.Collections.Concurrent;
using Nexus.Core;
using Nexus.Core.Model;

namespace Nexus.Windows.Icons;

/// <summary>
/// Extracts app icons into PNG files. A file is named after everything that decides how the icon looks, so an updated
/// app simply gets a new file and nothing has to be kept in an index.
/// </summary>
public sealed class IconService(NexusPaths paths) : IIconService
{
    /// <summary>Pixels per side of the stored icons.</summary>
    public const int Size = 128;

    private const string PngExtension = ".png";
    /// <summary>An empty file with this extension means "looked, found nothing", so it is not looked for on every start.</summary>
    private const string NoneExtension = ".none";
    private const string TempExtension = ".tmp";

    private const int TrustMs = 30_000;
    private const int RetryAfterFailureMs = 5 * 60_000;
    private static readonly TimeSpan NoneIsValidFor = TimeSpan.FromDays(7);

    private readonly string _folder = paths.Icons;
    private readonly IconWorkers _workers = new(count: 2);
    private readonly ConcurrentDictionary<(string Id, string? Custom), Known> _known = new();
    private readonly ConcurrentDictionary<string, int> _generations = new();
    private readonly ConcurrentDictionary<string, long> _failed = new();
    private readonly Dictionary<string, Pending> _pending = [];

    private enum State { Missing, NoIcon, Ready }

    /// <summary>What was last found out about one entry; trusted for a while so that scrolling does not touch the disk.</summary>
    private sealed record Known(AppEntry Entry, IconRequest Request, State State, long CheckedAt);

    private sealed class Pending
    {
        public readonly TaskCompletionSource<string?> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
        public bool Started, Dropped;
    }

    /// <summary>How young a file must be for Prune to leave it alone: it may belong to an app the caller has not heard of yet.</summary>
    internal TimeSpan PruneGrace { get; init; } = TimeSpan.FromMinutes(10);

    public string? TryGetCached(AppEntry entry, string? customIcon = null)
    {
        if (!string.IsNullOrWhiteSpace(customIcon))
        {
            var custom = Look(entry, customIcon);
            if (custom.State == State.Ready) return PathOf(custom.Request.Key, PngExtension);
            // Still to be extracted: showing the app's own icon first and swapping it a moment later would flicker.
            if (custom.State == State.Missing) return null;
        }
        var own = Look(entry, null);
        return own.State == State.Ready ? PathOf(own.Request.Key, PngExtension) : null;
    }

    public async Task<string?> GetOrCreateAsync(AppEntry entry, string? customIcon = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(customIcon) && await ProduceAsync(entry, customIcon, ct).ConfigureAwait(false) is { } custom) return custom;
        return await ProduceAsync(entry, null, ct).ConfigureAwait(false);
    }

    public void Invalidate(AppEntry entry)
    {
        var old = Look(entry, null).Request.Key;
        // A new name as well, because the UI framework caches pictures by path and would keep showing the old one.
        _generations.AddOrUpdate(entry.Id, 1, (_, g) => g + 1);
        foreach (var key in _known.Keys)
            if (key.Id == entry.Id) _known.TryRemove(key, out _);
        _failed.TryRemove(old, out _);
        TryDelete(PathOf(old, PngExtension));
        TryDelete(PathOf(old, NoneExtension));
    }

    public void Prune(IReadOnlyList<AppEntry> entries, IReadOnlyList<string> customIcons)
    {
        if (!Directory.Exists(_folder)) return;
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries) keep.Add(RequestFor(entry).Key);
        foreach (var icon in customIcons)
            if (!string.IsNullOrWhiteSpace(icon) && IconRequest.ForCustom(icon) is { } request) keep.Add(request.Key);

        var newest = DateTime.UtcNow - PruneGrace;
        var deleted = 0;
        foreach (var file in new DirectoryInfo(_folder).EnumerateFiles())
        {
            if (file.Extension.ToLowerInvariant() is not (PngExtension or NoneExtension or TempExtension)) continue;
            if (file.LastWriteTimeUtc > newest || (file.Extension != TempExtension && keep.Contains(Path.GetFileNameWithoutExtension(file.Name)))) continue;
            if (TryDelete(file.FullName)) deleted++;
        }
        if (deleted == 0) return;
        _known.Clear();
        Log.Info($"Removed {deleted} unused icon files");
    }

    // ---- Looking up -------------------------------------------------------------------------

    private IconRequest RequestFor(AppEntry entry) => IconRequest.ForEntry(entry, _generations.GetValueOrDefault(entry.Id));

    private Known Look(AppEntry entry, string? customIcon)
    {
        var now = Environment.TickCount64;
        if (_known.TryGetValue((entry.Id, customIcon), out var known) && ReferenceEquals(known.Entry, entry) && now - known.CheckedAt < TrustMs) return known;
        var request = customIcon is null ? RequestFor(entry) : IconRequest.ForCustom(customIcon) ?? RequestFor(entry);
        known = new Known(entry, request, StateOf(request.Key), now);
        _known[(entry.Id, customIcon)] = known;
        return known;
    }

    private State StateOf(string key)
    {
        if (File.Exists(PathOf(key, PngExtension))) return State.Ready;
        var none = new FileInfo(PathOf(key, NoneExtension));
        return none.Exists && DateTime.UtcNow - none.LastWriteTimeUtc < NoneIsValidFor ? State.NoIcon : State.Missing;
    }

    private string PathOf(string key, string extension) => Path.Combine(_folder, key + extension);

    // ---- Producing --------------------------------------------------------------------------

    private async Task<string?> ProduceAsync(AppEntry entry, string? customIcon, CancellationToken ct)
    {
        var known = Look(entry, customIcon);
        var key = known.Request.Key;
        // Unlike TryGetCached this may spend a disk access on being certain.
        var state = known.State == State.Ready && !File.Exists(PathOf(key, PngExtension)) ? State.Missing : known.State;
        if (state == State.Ready) return PathOf(key, PngExtension);
        if (state == State.NoIcon || (_failed.TryGetValue(key, out var failedAt) && Environment.TickCount64 - failedAt < RetryAfterFailureMs)) return null;

        var path = await Enqueue(known.Request, ct).ConfigureAwait(false);
        _known[(entry.Id, customIcon)] = known with { State = path is null ? State.NoIcon : State.Ready, CheckedAt = Environment.TickCount64 };
        return path;
    }

    /// <summary>Requests for the same icon share one extraction, which is skipped if everybody has lost interest before it starts.</summary>
    private async Task<string?> Enqueue(IconRequest request, CancellationToken ct)
    {
        Pending? pending;
        lock (_pending)
        {
            if (!_pending.TryGetValue(request.Key, out pending))
            {
                var created = pending = new Pending();
                _pending.Add(request.Key, created);
                _workers.Post(() => Work(request, created));
            }
            pending.Waiters++;
        }
        try { return await pending.Done.Task.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            lock (_pending)
            {
                if (--pending.Waiters == 0 && !pending.Started && !pending.Dropped)
                {
                    pending.Dropped = true;
                    _pending.Remove(request.Key);
                }
            }
            throw;
        }
    }

    private void Work(IconRequest request, Pending pending)
    {
        lock (_pending)
        {
            if (pending.Dropped) return;
            pending.Started = true;
        }
        string? path = null;
        try { path = ExtractToFile(request); }
        catch (Exception ex)
        {
            Log.Warn($"Could not create the icon for {request.Sources.FirstOrDefault().Location}", ex);
            _failed[request.Key] = Environment.TickCount64;
        }
        lock (_pending) _pending.Remove(request.Key);
        pending.Done.SetResult(path);
    }

    private string? ExtractToFile(IconRequest request)
    {
        var path = PathOf(request.Key, PngExtension);
        // Another request may have finished it between the caller's check and now.
        if (File.Exists(path)) return path;
        var icon = IconExtractor.Extract(request, Size, out var complete);
        if (icon is not null)
        {
            WriteAtomically(path, PngWriter.Encode(icon));
            return path;
        }
        if (complete) WriteAtomically(PathOf(request.Key, NoneExtension), []);
        else _failed[request.Key] = Environment.TickCount64;
        return null;
    }

    private void WriteAtomically(string path, byte[] content)
    {
        Directory.CreateDirectory(_folder);
        var temp = $"{path}.{Environment.CurrentManagedThreadId}{TempExtension}";
        File.WriteAllBytes(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    private static bool TryDelete(string file)
    {
        try { File.Delete(file); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not delete {file}", ex);
            return false;
        }
    }
}
