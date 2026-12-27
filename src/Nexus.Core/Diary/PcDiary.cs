using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Storage;

namespace Nexus.Core.Diary;

/// <summary>
/// diary.json in memory: a few hundred short lines, a few thousand at most. Read when it is first needed. Data is immutable and
/// swapped as a whole; what goes into it is decided in <see cref="DiaryRules"/>.
/// </summary>
public sealed class PcDiary(NexusPaths paths)
{
    private const int LongestName = 200;
    private const int LongestVersion = 100;
    private const int MostKnown = 5000;
    /// <summary>Of a quiet PC only the time of the last scan changes, which is not worth a file every hour.</summary>
    private static readonly TimeSpan SaveAfter = TimeSpan.FromHours(6);

    private readonly DocumentStore<DiaryData> _store = new(paths.Diary, NexusJson.Default.DiaryData, new DiaryData(), DiaryData.CurrentSchema);
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Name, DiaryKind Kind), DateTimeOffset> _own = [];
    private DiaryData? _data;
    private DateTimeOffset _saved;

    public DiaryData Data { get { lock (_gate) return _data ??= Load(); } }

    /// <summary>The entries are different now. Raised on the thread of whoever changed them.</summary>
    public event Action? Changed;

    /// <summary>Compares what a scan found with what was there before.</summary>
    /// <returns>Whether there is something that a second scan has to confirm, see <see cref="DiaryRules.Settle"/>.</returns>
    public bool Record(DiaryScan scan)
    {
        DiaryData before, after;
        lock (_gate)
        {
            before = Data;
            _data = after = DiaryRules.Compare(before, scan with { IsOwnWork = (name, kind) => _own.TryGetValue((KeyOf(name), kind), out var when) && scan.Now - when < DiaryRules.Return });
            if (before with { LastScan = after.LastScan } != after || after.LastScan - _saved > SaveAfter || after.LastScan < _saved)
            {
                _store.Save(after);
                _saved = after.LastScan;
            }
        }
        if (!ReferenceEquals(before.Entries, after.Entries))
        {
            Log.Info($"Diary: {before.Entries.Count} -> {after.Entries.Count} entries");
            Changed?.Invoke();
        }
        return DiaryRules.IsWaiting(after);
    }

    /// <summary>NaRa adds or removes this app now, so the change of this kind that the next scans find is its own doing.</summary>
    public void NoteOwnWork(string name, DiaryKind kind)
    {
        lock (_gate) _own[(KeyOf(name), kind)] = DateTimeOffset.Now;
    }

    /// <summary>Forgets what happened, but not which apps are there: they would look new.</summary>
    public void Clear()
    {
        lock (_gate) _store.Save(_data = Data with { Entries = [], Since = DateTimeOffset.Now });
        Changed?.Invoke();
    }

    /// <summary>Before NaRa ends. The next one has to know until when this one looked.</summary>
    public void Flush()
    {
        lock (_gate)
            if (_data is { Since: not null } data && data.LastScan != _saved)
            {
                _store.Save(data);
                _saved = data.LastScan;
            }
        _store.Flush();
    }

    private static string KeyOf(string name) => AppNames.Key(name).Base;

    private DiaryData Load()
    {
        if (_store.Load() is not { } data) return new DiaryData();
        _saved = data.LastScan;
        return data with
        {
            Folders = data.Folders ?? [],
            Reader = data.Reader ?? "",
            Entries = [.. (data.Entries ?? []).Where(e => IsText(e?.Name) && Enum.IsDefined(e!.Kind)).Take(DiaryRules.EntriesKept)
                .Select(e => e with { Name = Cut(e.Name, LongestName)!, Publisher = Cut(e.Publisher, LongestName), FromVersion = Cut(e.FromVersion, LongestVersion), ToVersion = Cut(e.ToVersion, LongestVersion) })
                .OrderByDescending(e => e.When)],
            Apps = [.. (data.Apps ?? []).Where(a => IsText(a?.Id) && IsText(a!.Name)).DistinctBy(a => a.Id).Take(MostKnown)],
            Startup = data.Startup is { } startup ? [.. startup.Where(s => IsText(s?.Key) && IsText(s!.Name)).DistinctBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Take(MostKnown)] : null,
        };
    }

    private static bool IsText(string? text) => !string.IsNullOrWhiteSpace(text);
    private static string? Cut(string? text, int length) => text?.Length > length ? text[..length] : text;
}
