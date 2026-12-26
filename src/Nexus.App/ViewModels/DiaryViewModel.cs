using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Diary;
using Nexus.Core.Discovery;

namespace Nexus.App.ViewModels;

/// <summary>The heading over the changes of one day.</summary>
public sealed class DiaryDay(string name)
{
    public string Name => name;
}

/// <summary>One line of the diary. Only the lines that are on screen are asked for anything.</summary>
public sealed class DiaryRow(AppHost host, DiaryEntry entry, DateTimeOffset? since)
{
    private AppItem? _app;
    private bool _isLookedUp;

    /// <summary>The app, if it is still there. A removed one is only looked for by its id: another version may have the same name.</summary>
    public AppItem? App
    {
        get
        {
            if (_isLookedUp) return _app;
            _isLookedUp = true;
            return _app = (entry.AppId is { } id ? host.Apps.Find(id) : null) ?? (entry.Kind == DiaryKind.Removed ? null : host.Apps.FindByName(entry.Name));
        }
    }

    public string Name => entry.Name;
    public string Letter => AppItem.FirstLetter(entry.Name);
    /// <summary>What happened while NaRa was closed only has a limit: "after 20 December".</summary>
    public string Time => entry.DayOnly ? "" : entry.After is not { } after ? entry.When.LocalDateTime.ToString("t")
        : L.T("after {0}", after.LocalDateTime.Date == entry.Day ? after.LocalDateTime.ToString("t") : after.LocalDateTime.ToString("d MMMM", L.Culture));
    public string FullName => string.Join(L.T(", "), new[] { Name, What, Time }.Where(t => t.Length > 0));

    public string Glyph => entry.Kind switch
    {
        DiaryKind.Added => "\uE710",
        DiaryKind.Updated => "\uE895",
        DiaryKind.Removed => "\uE74D",
        _ => "\uE7E8",
    };

    public string What => entry.Kind switch
    {
        // Windows moves its date forward when an app is updated, so of the time before the diary nobody can say which it was.
        DiaryKind.Added when entry.DayOnly && entry.When < since => L.T("Installed or updated"),
        DiaryKind.Added => WithVersion(entry.ByNaRa ? L.T("Installed with NaRa") : L.T("New on this PC")),
        DiaryKind.Updated => entry is { FromVersion: { } from, ToVersion: { } to } ? L.T("Updated from {0} to {1}", from, to) : WithVersion(L.T("Updated")),
        DiaryKind.Removed => entry.ByNaRa ? L.T("Removed with NaRa") : L.T("Removed from this PC"),
        DiaryKind.StartsWithWindows => L.T("Now starts with Windows"),
        _ => L.T("No longer starts with Windows"),
    };

    public bool CanGetAgain => entry.Kind == DiaryKind.Removed;
    public string GetAgainName => L.T("Get {0} again", Name);
    /// <summary>What to look for in "Get apps", where names have no versions.</summary>
    public string Query => AppNames.Clean(entry.Name, allVersions: true);

    private string WithVersion(string what) => entry.ToVersion is { } version ? L.T("{0} · {1}", what, L.T("Version {0}", version)) : what;
}

/// <summary>The page "PC diary". Holds lines only while the page is on screen.</summary>
public sealed partial class DiaryViewModel(AppHost host) : Observable
{
    private DiaryTopic _topic;
    private DiarySpan _span;
    private string _text = "";
    private List<object> _lines = [];
    private bool _isOpen, _hasEntries, _isEmpty;
    private string _count = "", _since = "", _emptyTitle = "", _emptyText = "";

    /// <summary>Days and what happened on them, in one flat list, so that only what is on screen costs anything.</summary>
    public List<object> Lines { get => _lines; private set => Set(ref _lines, value); }
    public string Count { get => _count; private set => Set(ref _count, value); }
    public string Since { get => _since; private set => Set(ref _since, value); }
    public bool HasEntries { get => _hasEntries; private set => Set(ref _hasEntries, value); }
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }
    public string EmptyTitle { get => _emptyTitle; private set => Set(ref _emptyTitle, value); }
    public string EmptyText { get => _emptyText; private set => Set(ref _emptyText, value); }

    public void Open() { _isOpen = true; Show(); }
    public void Close() { _isOpen = false; Lines = []; }
    public void Refresh() { if (_isOpen) Show(); }
    public void Search(string text) { _text = text.Trim(); Refresh(); }
    public void Choose(DiaryTopic topic) { _topic = topic; Refresh(); }
    public void Choose(DiarySpan span) { _span = span; Refresh(); }

    private void Show()
    {
        var data = host.Diary.Data;
        var today = DateTime.Today;
        var entries = DiaryQuery.Select(data.Entries, _topic, _span, _text, today);
        var lines = new List<object>(entries.Count + 32);
        DateTime? day = null;
        foreach (var entry in entries)
        {
            if (day != entry.Day) lines.Add(new DiaryDay(NameOf((day = entry.Day).Value, today)));
            lines.Add(new DiaryRow(host, entry, data.Since));
        }
        Lines = lines;
        Count = L.N(entries.Count, "{0} change", "{0} changes");
        Since = data.Since is { } since
            ? L.T("NaRa has kept this diary since {0}. Anything older is what Windows remembers.", since.LocalDateTime.ToString("d MMMM yyyy", L.Culture))
            : "";
        HasEntries = data.Entries.Count > 0;
        IsEmpty = entries.Count == 0;
        (EmptyTitle, EmptyText) = !HasEntries ? (L.T("Nothing has changed yet"), L.T("When an app is added, updated or removed, you will find it here."))
            : _text.Length > 0 ? (L.T("Nothing found for “{0}”", _text), L.T("Try part of the name, or a longer time."))
            : (L.T("No changes here"), L.T("Nothing like this happened in the time you chose."));
    }

    private static string NameOf(DateTime day, DateTime today) =>
        day == today ? L.T("Today")
        : day == today.AddDays(-1) ? L.T("Yesterday")
        : L.T("{0}, {1}", day.ToString("dddd", L.Culture), day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", L.Culture));
}
