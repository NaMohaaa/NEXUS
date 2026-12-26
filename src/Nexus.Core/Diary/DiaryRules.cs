using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Core.Diary;

/// <summary>
/// Decides what of a scan goes into the diary. Rather nothing than something that is not true: an app is only new if everything
/// says that it was not there before, and only removed once its program is gone.
/// </summary>
public static class DiaryRules
{
    /// <summary>What changed has to look the same in a second scan after this time: setups come and go in several steps.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(50);
    /// <summary>Back within this time, an app was replaced and not removed.</summary>
    public static readonly TimeSpan Return = TimeSpan.FromHours(1);
    /// <summary>After such a pause the day that Windows knows says more than the moment NaRa looked.</summary>
    private static readonly TimeSpan LongPause = TimeSpan.FromHours(12);
    /// <summary>After such a pause nobody can say at what time something changed. NaRa looks every hour, unless told otherwise.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromHours(3);
    public const int YearsKept = 2;
    public const int EntriesKept = 3000;

    public static DiaryData Compare(DiaryData before, DiaryScan scan) => new Comparison(before, scan).Run();

    /// <summary>Something was noticed so recently that it still needs a second look.</summary>
    public static bool IsWaiting(DiaryData data)
    {
        return data.Apps.Any(a => IsRecent(a.New) || !a.IsRemoved && IsRecent(a.Missing)) || data.Startup?.Any(s => IsRecent(s.Changed)) == true;
        bool IsRecent(DateTimeOffset? noticed) => noticed > data.LastScan - Settle && noticed <= data.LastScan;
    }

    /// <summary>Apps and games that are on this PC, but not NaRa, Windows' own tools, links, or what the user only added to NaRa.</summary>
    internal static bool IsListed(AppEntry e) =>
        e.Kind is EntryKind.App or EntryKind.Game && (e.Sources & ~AppSources.Manual) != 0 && !LibraryQuery.IsNexus(e)
        && (e.IsPackaged || (e.TargetPath ?? e.InstallLocation ?? Listing(e)) is { } place && !PathRules.IsWindowsPath(place));

    /// <summary>
    /// The file or folder that disappears together with the app. A Store app has none, and Squirrel leaves its Update.exe behind;
    /// for those the lists of Windows have to do.
    /// </summary>
    internal static string? ProofOf(AppEntry e)
    {
        if (e.IsPackaged) return null;
        // Steam and Epic often leave files in the folder of a game, but never its manifest.
        if (Listing(e) is { } listing) return listing;
        if (e.TargetPath is not { } target) return e.InstallLocation;
        if (PathRules.FileName(target).Equals("update.exe", StringComparison.OrdinalIgnoreCase)) return null;
        // "RiotClientServices.exe --launch-product=valorant": that program stays, the folder of the game does not.
        return e.Arguments is not null && e.InstallLocation is { } folder && !PathRules.IsUnder(target, folder) ? folder : target;
    }

    private static string? Listing(AppEntry e) => e.OriginPaths.FirstOrDefault(p => PathRules.Extension(p) is ".acf" or ".item" or ".appref-ms");

    internal static DateTimeOffset DayOf(DateTimeOffset time) => new(time.LocalDateTime.Date);

    private sealed class Comparison(DiaryData data, DiaryScan scan)
    {
        private readonly DiaryData before = Past(data, scan.Now);
        private readonly DateTimeOffset _now = scan.Now;
        private readonly DateTimeOffset _since = data.Since ?? scan.Now;
        // The clock may have been set back.
        private readonly DateTimeOffset _lastScan = data.Since is not null && data.LastScan < scan.Now ? data.LastScan : scan.Now;
        private readonly bool _newReader = data.Reader != scan.Reader;
        private readonly List<DiaryEntry> _entries = [.. data.Entries];
        private readonly List<KnownApp> _apps = new(data.Apps.Count + 8);
        private readonly HashSet<(DiaryKind, string)> _told = [];
        private bool _changed;

        /// <summary>The last look, if it was so long ago that a change could have happened at any time since.</summary>
        private DateTimeOffset? Before => WasAway(Pause) ? _lastScan : null;

        private bool WasAway(TimeSpan time) => _now - _lastScan > time && !(scan.WatchingSince <= _lastScan);

        /// <summary>The clock was ahead and has been put right: what was noticed "later" than now would wait until then.</summary>
        private static DiaryData Past(DiaryData data, DateTimeOffset now)
        {
            bool IsAhead(DateTimeOffset? time) => time > now;
            if (!data.Apps.Any(a => IsAhead(a.New) || IsAhead(a.Missing) || IsAhead(a.Unlisted)) && data.Startup?.Any(s => IsAhead(s.Changed)) != true) return data;
            return data with
            {
                Apps = [.. data.Apps.Select(a => a with { New = IsAhead(a.New) ? now : a.New, Missing = IsAhead(a.Missing) ? now : a.Missing, Unlisted = IsAhead(a.Unlisted) ? now : a.Unlisted })],
                Startup = data.Startup is { } starts ? [.. starts.Select(s => IsAhead(s.Changed) ? s with { Changed = now } : s)] : null,
            };
        }

        public DiaryData Run()
        {
            CompareApps();
            var startup = scan.Startup is { } programs ? CompareStartup(before.Startup, programs) : before.Startup;
            var oldest = _now.AddYears(-YearsKept);
            return before with
            {
                Since = _since,
                LastScan = _now,
                // Switched off counts as never seen: what it finds after it was switched on again may be old. One that only failed does not.
                Sources = before.Sources & scan.Enabled | scan.Sources,
                Folders = before.Folders.SequenceEqual(scan.Folders) ? before.Folders : [.. scan.Folders],
                Reader = scan.Reader,
                Entries = _changed ? [.. _entries.Where(e => e.When >= oldest).OrderByDescending(e => e.When).Take(EntriesKept)] : before.Entries,
                Apps = _apps.SequenceEqual(before.Apps) ? before.Apps : _apps,
                Startup = startup is not null && before.Startup is not null && startup.SequenceEqual(before.Startup) ? before.Startup : startup,
            };
        }

        // ---- Apps --------------------------------------------------------------------------------

        private void CompareApps()
        {
            var found = scan.Apps.ToDictionary(e => e.Id, StringComparer.Ordinal);
            var gone = new List<KnownApp>();
            foreach (var known in before.Apps)
            {
                // What comes back after so long was installed again, even if NaRa was not running in between. So was what NaRa itself had removed.
                if (known.IsRemoved && (_now - known.Missing > Return || RemovalOf(known) is { ByNaRa: true })) continue;
                if (found.Remove(known.Id, out var entry)) AddSeen(known, entry);
                else gone.Add(known);
            }

            // Of several entries for one program, the plain one speaks for it: "DaVinci Resolve", not the tool that is the same file with "-pg".
            foreach (var entry in scan.Apps.OrderBy(e => e.Arguments is not null).ThenBy(e => (e.Sources & AppSources.Registry) == 0))
            {
                if (!found.ContainsKey(entry.Id) || !IsListed(entry)) continue;
                // Moved, renamed or replaced by a version with another name: "Blender 5.1" and "Blender 5.2".
                if ((gone.Find(k => HasSameFile(k, entry)) ?? gone.Find(k => HasSameName(k, entry))) is { } old)
                {
                    gone.Remove(old);
                    AddSeen(old, entry);
                }
                // Another way to start a program that is known.
                else if (ProofOf(entry) is { } proof && _apps.Exists(a => a.Proof is { } p && PathRules.SamePath(p, proof))) _apps.Add(Describe(entry));
                else if (WasHere(entry))
                {
                    _apps.Add(Describe(entry));
                    AddHistory(entry);
                }
                else
                {
                    var came = CameEarlier(Arrived(entry));
                    _apps.Add(Describe(entry) with { New = _now, Came = came, After = came is null ? Before : null });
                }
            }

            foreach (var known in gone)
                if (NotSeen(known) is { } kept) _apps.Add(kept);
        }

        private KnownApp Describe(AppEntry e) => new()
        {
            Id = e.Id,
            Name = e.Name,
            Publisher = e.Publisher,
            Version = e.Version,
            PackageFamily = e.PackageFamilyName,
            Sources = e.Sources,
            Proof = ProofOf(e),
            Disk = ProofOf(e) is { } proof ? scan.DiskOf(proof) : null,
        };

        private void AddSeen(KnownApp known, AppEntry entry)
        {
            if (IsListed(entry)) _apps.Add(Seen(known, entry));
            // Still there, but as something that is not listed.
            else if (known.New is null) _apps.Add(known with { Missing = null, After = null });
        }

        private KnownApp Seen(KnownApp known, AppEntry entry)
        {
            if (known.IsRemoved) Withdraw(known);
            var app = Describe(entry) with { New = known.New, Came = known.Came, After = known.New is null ? null : known.After };
            // In the middle of an update a program may have no version for a moment.
            if (AppVersions.Show(app.Version) is null) app = app with { Version = known.Version };

            // A setup may remove the entry in Windows' list first and write the new one last. Until then the program is judged by the old one.
            if (known.Sources.HasFlag(AppSources.Registry) && !app.Sources.HasFlag(AppSources.Registry) && _now - (known.Unlisted ?? _now) <= Return)
                app = app with { Version = known.Version, Sources = app.Sources | AppSources.Registry, Unlisted = known.Unlisted ?? _now };

            if (known.New is { } since)
            {
                if (_now - since < Settle) return app;
                Note(DiaryKind.Added, app, known.Came ?? since, dayOnly: known.Came is not null, after: known.After);
                return app with { New = null, Came = null, After = null };
            }
            if (HasNewVersion(known, app))
            {
                // A date from the day of the last scan may be the one of the version before.
                var day = WindowsDate(entry) is { } listed && DayOf(listed) > DayOf(_lastScan) ? CameEarlier(listed) : null;
                Note(DiaryKind.Updated, app, day ?? _now, dayOnly: day is not null, from: AppVersions.Show(known.Version), after: day is null ? Before : null);
            }
            return app;
        }

        /// <summary>Only numbers from the same place can be compared: Windows' list and the program itself often disagree.</summary>
        private bool HasNewVersion(KnownApp known, KnownApp app) =>
            !_newReader && AppVersions.Differ(known.Version, app.Version)
            && known.PackageFamily == app.PackageFamily && (known.Sources & AppSources.Registry) == (app.Sources & AppSources.Registry)
            && string.Equals(FileOf(known), FileOf(app), StringComparison.OrdinalIgnoreCase);

        private static string? FileOf(KnownApp app) => app.Proof is null ? null : PathRules.FileName(app.Proof);

        /// <returns>What to remember of an app that this scan did not find, or null to forget it.</returns>
        private KnownApp? NotSeen(KnownApp known)
        {
            if (known.IsRemoved) return _now - known.Missing > Return ? null : known;
            if (known.Proof is { } proof)
            {
                // Its shortcut is gone, its folder no longer searched or its drive away, but the program is still there.
                // So is a drive when another one has its letter now.
                if (scan.Paths.Check(proof) != PathState.Missing || known.Disk is { } disk && scan.DiskOf(proof) != disk) return known.New is null ? known with { Missing = null, After = null } : null;
            }
            else if ((known.Sources & ~scan.Sources) != 0) return known;
            // Came and went again during a setup.
            if (known.New is not null) return null;
            if (known.Missing is not { } since) return known with { Missing = _now, After = Before };
            if (_now - since < Settle) return known;
            Note(DiaryKind.Removed, known, since, after: known.After);
            return known with { IsRemoved = true };
        }

        private static bool HasSameFile(KnownApp known, AppEntry entry) =>
            known.PackageFamily == entry.PackageFamilyName
            && (known.PackageFamily is not null || known.Proof is { } a && ProofOf(entry) is { } b && PathRules.SamePath(a, b));

        private static bool HasSameName(KnownApp known, AppEntry entry) =>
            known.PackageFamily is null && !entry.IsPackaged && AppNames.Key(known.Name).Base == AppNames.Key(entry.Name).Base
            && (known.Publisher is null || entry.Publisher is null || Publishers.Same(known.Publisher, entry.Publisher));

        /// <summary>NaRa sees the app for the first time, but nothing says that it only just came.</summary>
        private bool WasHere(AppEntry entry)
        {
            // Found because NaRa looks in more places than before, or with other eyes. That includes the very first scan.
            var other = scan.Sources & ~before.Sources;
            if (!before.Folders.SequenceEqual(scan.Folders)) other |= AppSources.ProgramFolders;
            if (_newReader || (entry.Sources & other) != 0) return true;
            // It was removed since, so whatever its files say, it is back.
            if (_entries.Find(e => e.AppId == entry.Id && e.Kind is DiaryKind.Added or DiaryKind.Removed) is { Kind: DiaryKind.Removed }) return false;
            // Known to the catalog already, as something that is not listed. In the middle of a setup that means nothing yet.
            if (entry.FirstSeen < _lastScan - Return) return true;
            // A store lists a game once it is complete, and the file about it is as old as the beginning of the download.
            if (entry.Sources.HasFlag(AppSources.Games)) return false;
            // An old program for which somebody has just made a shortcut.
            return Arrived(entry) is { } came && DayOf(came) < DayOf(_lastScan).AddDays(-1);
        }

        private DateTimeOffset? Arrived(AppEntry entry)
        {
            var listed = WindowsDate(entry);
            if (entry.IsPackaged || ProofOf(entry) is not { } proof || scan.Paths.Check(proof) != PathState.Exists) return listed;
            // Nothing came to a place before the place was there.
            return new[] { listed, scan.CreatedAt(proof), PathRules.Folder(proof) is { } folder ? scan.CreatedAt(folder) : null }.Max();
        }

        /// <summary>The date in Windows' own lists. For other apps InstalledAt is that of a file or folder; setups write a day without a time.</summary>
        private static DateTimeOffset? WindowsDate(AppEntry entry) =>
            entry.IsPackaged || entry.Sources.HasFlag(AppSources.Registry) && entry.InstalledAt is { TimeOfDay.Ticks: 0 } ? entry.InstalledAt : null;

        /// <summary>The day, if NaRa was not looking at the time and Windows knows better. That can be today, but not at what time.</summary>
        private DateTimeOffset? CameEarlier(DateTimeOffset? came) =>
            WasAway(LongPause) && came is { } time && DayOf(time) >= DayOf(_lastScan) && DayOf(time) <= DayOf(_now) ? DayOf(time) : null;

        /// <summary>
        /// From the time before the diary, by the date Windows has. Many programs move it forward with every update, so all it says is
        /// "installed or updated". The date of something on the desktop only counts if it is the program itself.
        /// </summary>
        private void AddHistory(AppEntry entry)
        {
            if (entry.InstalledAt is not { } time || time >= _since || time < _now.AddYears(-YearsKept)) return;
            if ((entry.Sources & ~(AppSources.Desktop | AppSources.Manual)) == 0 && !entry.OriginPaths.Contains(entry.TargetPath, StringComparer.OrdinalIgnoreCase)) return;
            var day = DayOf(time);
            if (_entries.Exists(e => e.AppId == entry.Id && e.Day == day.Date)) return;
            Note(DiaryKind.Added, Describe(entry), day, dayOnly: true);
        }

        private void Note(DiaryKind kind, KnownApp app, DateTimeOffset when, bool dayOnly = false, string? from = null, DateTimeOffset? after = null)
        {
            // Two entries for one program come, change and go together.
            if (app.Proof is { } proof && !_told.Add((kind, proof.ToLowerInvariant()))) return;
            Note(new DiaryEntry
            {
                When = when,
                DayOnly = dayOnly,
                After = after,
                Kind = kind,
                AppId = app.Id,
                Name = app.Name,
                Publisher = app.Publisher,
                FromVersion = from,
                ToVersion = kind == DiaryKind.Removed ? null : AppVersions.Show(app.Version),
                ByNaRa = kind != DiaryKind.Updated && when >= _since && scan.IsOwnWork(app.Name, kind),
            });
        }

        private void Note(DiaryEntry entry)
        {
            _entries.Add(entry);
            _changed = true;
        }

        private void Withdraw(KnownApp known)
        {
            if (RemovalOf(known) is { } entry) _changed |= _entries.Remove(entry);
        }

        /// <summary>The newest one is the one that is meant: they are in order, and this is about the last hour.</summary>
        private DiaryEntry? RemovalOf(KnownApp known) => _entries.Find(e => e.Kind == DiaryKind.Removed && e.AppId == known.Id);

        // ---- Startup -----------------------------------------------------------------------------

        private List<KnownStart> CompareStartup(IReadOnlyList<KnownStart>? known, IReadOnlyList<StartupProgram> programs)
        {
            var found = programs.DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
            var starts = new List<KnownStart>(programs.Count);
            foreach (var start in known ?? [])
            {
                var program = found.Remove(start.Key, out var p) ? p : null;
                var next = Step(program is null ? start : Describe(program, start), program);
                // One that is gone stays until that is written down.
                if (program is not null || start.IsOn) starts.Add(next);
            }
            foreach (var program in programs)
                if (found.ContainsKey(program.Key))
                    starts.Add(known is null || _newReader ? Describe(program, null) with { IsOn = Runs(program) } : Step(Describe(program, null), program));

            if (known is not null) NoteStartup(known, starts);
            return starts;
        }

        private bool Runs(StartupProgram program) => program.IsAllowed && (program.Path is null || scan.Paths.Check(program.Path) != PathState.Missing);

        private KnownStart Step(KnownStart start, StartupProgram? program)
        {
            var on = program is not null && Runs(program);
            if (on == start.IsOn) return start with { Changed = null, After = null };
            // An update takes the app away for a moment, and this with it.
            if (!on && AppOf(start) is { Missing: not null, IsRemoved: false }) return start;
            if (start.Changed is not { } since) return start with { Changed = _now, After = Before };
            return _now - since < Settle ? start : start with { IsOn = on, Changed = null, After = null };
        }

        /// <summary>By program: one that has a second entry, or changes the name of its entry, starts as before.</summary>
        private void NoteStartup(IReadOnlyList<KnownStart> old, List<KnownStart> starts)
        {
            var told = new List<KnownStart>();
            foreach (var start in starts)
            {
                if (old.FirstOrDefault(o => HasSameKey(o, start)) is not { } was || was.IsOn == start.IsOn || told.Exists(t => IsSame(t, start))) continue;
                told.Add(start);
                if (old.Any(o => o.IsOn && IsSame(o, start)) == starts.Exists(s => s.IsOn && IsSame(s, start))) continue;
                var app = AppOf(start);
                // That a removed app no longer starts goes without saying.
                if (!start.IsOn && start.AppId is not null && app is null or { IsRemoved: true }) continue;
                Note(new DiaryEntry
                {
                    When = was.Changed ?? _now,
                    After = was.After,
                    Kind = start.IsOn ? DiaryKind.StartsWithWindows : DiaryKind.NoLongerStarts,
                    AppId = app?.Id,
                    Name = app?.Name ?? start.Name,
                    Publisher = app?.Publisher,
                });
            }
        }

        private KnownApp? AppOf(KnownStart start) => start.AppId is { } id ? _apps.Find(a => a.Id == id) : null;

        private static bool HasSameKey(KnownStart a, KnownStart b) => a.Key.Equals(b.Key, StringComparison.OrdinalIgnoreCase);

        private static bool IsSame(KnownStart a, KnownStart b) =>
            HasSameKey(a, b) || a.AppId is not null && a.AppId == b.AppId
            || a.Path is not null && b.Path is not null && PathRules.SamePath(a.Path, b.Path);

        private KnownStart Describe(StartupProgram program, KnownStart? known)
        {
            // Looked up again until it is found: the entry may be there before NaRa has seen the app.
            if (known is not null && known.Path == program.Path && AppOf(known) is not null) return known;
            var entry = FindApp(program);
            var app = entry is null ? null : _apps.Find(a => a.Id == entry.Id);
            return new KnownStart
            {
                Key = program.Key,
                Name = entry?.Name ?? known?.Name ?? (program.Path is null ? null : scan.Describe(program.Path)) ?? program.Name,
                AppId = app?.Id ?? known?.AppId,
                Path = program.Path,
                IsOn = known?.IsOn ?? false,
                Changed = known?.Changed,
                After = known?.After,
            };
        }

        private AppEntry? FindApp(StartupProgram program)
        {
            // A shortcut in the Startup folder carries the name of its app.
            if (program.Path is not { } path)
            {
                var name = AppNames.Key(program.Name).Base;
                return scan.Apps.FirstOrDefault(e => !e.IsHelper && AppNames.Key(e.Name).Base == name);
            }
            if (PathRules.IsWindowsPath(path)) return null;
            var keys = IdentityKeys.ExeKeys(path, program.Arguments).Append(IdentityKeys.ExeKeys(path, null).First()).ToHashSet(StringComparer.Ordinal);
            return scan.Apps.FirstOrDefault(e => !e.IsHelper && e.Keys.Any(keys.Contains))
                ?? scan.Apps.Where(e => !e.IsHelper && e.InstallLocation is { } folder && PathRules.InstallRootOfFolder(folder) is not null && PathRules.IsUnder(path, folder))
                    .OrderByDescending(e => e.InstallLocation!.Length).ThenBy(e => e.Name.Length).FirstOrDefault();
        }
    }
}
