using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Packs;

namespace Nexus.Core.Storage;

/// <summary>A file that was read and checked. What the user agreed to is what is imported, even if the file changes meanwhile.</summary>
public sealed class ReviewedImport
{
    internal ReviewedImport(string path, ExportFile file, IReadOnlyList<ImportedCommand> commands) => (Path, File, Commands) = (path, file, commands);

    internal string Path { get; }
    internal ExportFile File { get; }
    /// <summary>What the user should see first: a file from someone else can make the tile of a well-known app start anything.</summary>
    public IReadOnlyList<ImportedCommand> Commands { get; }
}

/// <summary>Export, import and daily backups. All three use the same file format, so any backup can be imported.</summary>
public sealed class BackupService(NexusPaths paths, ISettingsService settings, ILibraryService library, TimeProvider? clock = null, PackLibrary? packs = null) : IBackupService
{
    private const int DailyBackupsKept = 14;
    private const int SafetyBackupsKept = 5;
    private const int SupportedSchema = 1;
    private const long LargestImport = 64 * 1024 * 1024;
    /// <summary>Far more than an export has. Each of them takes about a hundred bytes of memory, but only two in the file.</summary>
    private const int MostValues = 1_000_000;
    /// <summary>What is shown of each part of a command: so much of its beginning and of its end.</summary>
    private const int LongestStart = 200, LongestEnd = 100;

    private const string DailyPrefix = "nexus-";
    private const string SafetyPrefix = "nexus-before-import-";
    private const string DayFormat = "yyyy-MM-dd";
    private const string MomentFormat = "yyyy-MM-dd-HHmmss-fff";

    private static string NotAnExport => L.T("This file is not a NaRa export.");
    private static string Damaged => L.T("This NaRa export is damaged and cannot be imported. Nothing was changed.");
    private static string TooNew => L.T("This export was made by a newer version of NaRa. Update NaRa and try again.");

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();

    public void Export(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_gate) Write(path);
    }

    public void Import(ReviewedImport import)
    {
        ArgumentNullException.ThrowIfNull(import);
        var file = import.File;
        lock (_gate)
        {
            var backup = NewPath(SafetyPrefix, MomentFormat);
            Write(backup);
            Prune(SafetyPrefix, MomentFormat, SafetyBackupsKept, backup);

            // Library first: a listener of the settings may start a scan, which reads the manual apps.
            library.Replace(file.Library with { ArchivedShortcuts = MergeArchived(library.Data.ArchivedShortcuts, file.Library.ArchivedShortcuts) });
            settings.Update(current => file.Settings with
            {
                Placement = current.Placement,
                FlameSpot = current.FlameSpot,
                FirstRunDone = current.FirstRunDone || file.Settings.FirstRunDone,
                // The file may be older than this switch, or someone else's: it can never make NaRa go online again.
                UpdateCheck = current.UpdateCheck && file.Settings.UpdateCheck,
                LastUpdateCheck = current.LastUpdateCheck,
                AnnouncedUpdate = current.AnnouncedUpdate,
            });
            // An export from before there were packs says nothing about them.
            if (file.Packs is not null) packs?.Replace(file.Packs);
            library.Flush();
            settings.Flush();
            packs?.Flush();
        }
        Log.Info($"Imported {import.Path}");
    }

    public ReviewedImport Review(string path, IReadOnlyList<AppEntry> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = ReadExport(path);
        // Cleaned as it will be stored, or a sign that is cleaned away later could hide something from the review.
        file = file with { Settings = SettingsRules.Sanitize(file.Settings, settings.Current), Library = LibraryRules.Sanitize(file.Library) };
        return new ReviewedImport(path, file, Commands(file, entries));
    }

    private List<ImportedCommand> Commands(ExportFile import, IReadOnlyList<AppEntry> entries)
    {
        var here = library.Data;
        var moves = LibraryReconciler.FindMoves(import.Library, entries);
        var names = entries.DistinctBy(e => e.Id).ToDictionary(e => e.Id, e => e.Name);
        var found = new List<ImportedCommand>();

        foreach (var (theirId, app) in import.Library.Apps)
        {
            // By its keys, which are easy to guess, what the file says about an app nobody knows ends up at one that is here.
            var id = moves.GetValueOrDefault(theirId, theirId);
            var mine = here.Apps.GetValueOrDefault(id, AppUserData.Default);
            // The name in the file may be a lie.
            var name = OneLine(names.GetValueOrDefault(id) ?? app.LastKnownName ?? app.Name ?? id);
            if ((app.Target ?? app.Arguments ?? app.WorkingDirectory) is not null || app.AlwaysAdmin)
            {
                if ((app.Target, app.Arguments, app.WorkingDirectory, app.AlwaysAdmin) != (mine.Target, mine.Arguments, mine.WorkingDirectory, mine.AlwaysAdmin))
                    found.Add(new(id, name, Command(app.Target, app.Arguments, app.WorkingDirectory), app.AlwaysAdmin));
            }
            // Merely showing it signs in to that server, see IsOnServer.
            if (app.IconPath is { } icon && icon != mine.IconPath && MayBeOnServer(icon)) found.Add(new(id, name, Command(icon, null, null), false));
        }

        var manual = here.ManualApps.Select(m => (m.Target, m.Arguments, m.WorkingDirectory)).ToHashSet();
        foreach (var app in import.Library.ManualApps.Where(m => !manual.Contains((m.Target, m.Arguments, m.WorkingDirectory))))
            found.Add(new(null, OneLine(app.Name), Command(app.Target, app.Arguments, app.WorkingDirectory), false));

        foreach (var folder in import.Settings.ExtraFolders.Except(settings.Current.ExtraFolders, StringComparer.OrdinalIgnoreCase))
            found.Add(new(null, L.T("Folder to search"), Command(folder, null, null), false));
        return found;

        // Also after quotes are taken off and %variables% are filled in, as is done when the path is used: "%LOGONSERVER%.a.b\c" is on a server.
        static bool MayBeOnServer(string path) => path.AsSpan().TrimStart("\" \t").ToString() is var bare && (PathProbe.IsOnServer(bare) || bare is ['%' or '\\' or '/', ..]);

        // The sign in front keeps a command running from left to right, even if it begins with an Arabic word.
        static string Command(string? target, string? arguments, string? folder) =>
            (L.IsArabic ? "\u200E" : "") + string.Join(' ', new[] { target is null ? L.T("(its own program)") : Part(target), arguments is null ? null : Part(arguments), folder is null ? null : L.T("(in {0})", Part(folder)) }.OfType<string>());

        // Each part is shortened by itself, so that a long one cannot hide the next.
        static string Part(string text) => OneLine(text) is { Length: > 0 } line ? line : "□";

        // Whatever the file says, so that nothing in it can push the interesting part out of sight, pose as another line or, with a
        // sign that reverses the writing direction, read as something else.
        static string OneLine(string text)
        {
            var signs = Signs.OneLine(text).EnumerateRunes().ToArray();
            var hidden = signs.Length - LongestStart - LongestEnd;
            return hidden <= 0 ? string.Concat(signs) : $"{string.Concat(signs[..LongestStart])}… (+{hidden}) …{string.Concat(signs[^LongestEnd..])}";
        }
    }

    public void BackupIfDue()
    {
        try
        {
            lock (_gate)
            {
                var today = NewPath(DailyPrefix, DayFormat);
                if (File.Exists(today)) return;
                Write(today);
                Prune(DailyPrefix, DayFormat, DailyBackupsKept, today);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("The daily backup failed", ex);
        }
    }

    public IReadOnlyList<(string Path, DateTimeOffset When)> ListBackups()
    {
        return Find(DailyPrefix, DayFormat).Concat(Find(SafetyPrefix, MomentFormat))
            .Select(b => (b.Path, When: Moment(b.Path, b.Stamp)))
            .OrderByDescending(b => b.When).ThenByDescending(b => b.Path, StringComparer.Ordinal)
            .ToList();

        // The name of a daily backup only has the day; the file knows the time, unless it was copied around since.
        static DateTimeOffset Moment(string path, DateTime stamp)
        {
            var written = File.GetLastWriteTime(path);
            return stamp.TimeOfDay == TimeSpan.Zero && written.Date == stamp.Date ? written : stamp;
        }
    }

    private void Write(string path) =>
        JsonFile.Export(path, new ExportFile { ExportedAt = _clock.GetLocalNow(), Settings = settings.Current, Library = library.Data, Packs = packs?.Packs }, NexusJson.Default.ExportFile);

    /// <summary>Reads and checks everything; throws InvalidDataException with a text for the user when any part is unusable.</summary>
    private static ExportFile ReadExport(string path)
    {
        if (new FileInfo(path) is { Exists: true, Length: > LargestImport }) throw new InvalidDataException(NotAnExport);
        var bytes = File.ReadAllBytes(path).AsMemory();
        if (bytes.Span is [0xEF, 0xBB, 0xBF, ..]) bytes = bytes[3..];
        // Every value but the first follows one of these.
        if (bytes.Span.Count((byte)',') + bytes.Span.Count((byte)'[') + bytes.Span.Count((byte)'{') > MostValues) throw new InvalidDataException(NotAnExport);

        try
        {
            using (var doc = JsonDocument.Parse(bytes)) CheckEnvelope(doc.RootElement);
        }
        catch (JsonException ex)
        {
            // A cut-off export still starts like one, and "not an export" would send the user looking for another file.
            var looksLikeOne = bytes.Span[..Math.Min(bytes.Length, 256)].IndexOf("\"nexus-export\""u8) >= 0;
            throw new InvalidDataException(looksLikeOne ? Damaged : NotAnExport, ex);
        }

        ExportFile? file;
        try
        {
            // An export of an older version may lack what was added since.
            var root = JsonNode.Parse(bytes.Span)!.AsObject();
            JsonDefaults.Fill(root["settings"]!.AsObject(), new NexusSettings(), NexusJson.Default.NexusSettings);
            JsonDefaults.Fill(root["library"]!.AsObject(), new LibraryData(), NexusJson.Default.LibraryData);
            file = root.Deserialize(NexusJson.Default.ExportFile);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException(Damaged, ex);
        }
        if (file is null || !IsComplete(file)) throw new InvalidDataException(Damaged);
        return file;
    }

    private static void CheckEnvelope(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.String
            || format.GetString() != ExportFile.FormatName)
            throw new InvalidDataException(NotAnExport);

        CheckSchema(root, SupportedSchema);
        if (!root.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("library", out var library) || library.ValueKind != JsonValueKind.Object
            // Without this an export that lost its contents would import as "delete everything".
            || !library.TryGetProperty("apps", out var apps) || apps.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(Damaged);
        CheckSchema(settings, NexusSettings.CurrentSchema);
        CheckSchema(library, LibraryData.CurrentSchema);
    }

    private static void CheckSchema(JsonElement element, int newest)
    {
        if (!element.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number
            || !schema.TryGetInt32(out var number) || number < 1)
            throw new InvalidDataException(Damaged);
        if (number > newest) throw new InvalidDataException(TooNew);
    }

    /// <summary>
    /// Our own exports never contain null items or blank ids, so any of them means the file is broken. Harmless oddities such as
    /// a duplicate id, an unusable colour or a list an older version did not write yet are left to the services, which clean
    /// them up as they do on every start.
    /// </summary>
    private static bool IsComplete(ExportFile file)
    {
        var d = file.Library;
        return file.Settings.ExtraFolders is not null
            && All(d.Apps, a => !string.IsNullOrWhiteSpace(a.Key) && a.Value is { LaunchCount: >= 0 } user && Ids(user.Keys ?? []))
            && Ids(d.FavoriteOrder)
            && Ids(d.CustomOrder)
            && All(d.Collections, c => c is not null && Text(c.Id) && Text(c.Name) && Ids(c.AppIds ?? []))
            && All(d.CustomCategories, c => c is not null && Text(c.Id) && Text(c.Name))
            && All(d.ManualApps, m => m is not null && Text(m.Id) && Text(m.Name) && Text(m.Target))
            && All(d.ArchivedShortcuts, s => s is not null && Text(s.OriginalPath) && Text(s.ArchivedPath));

        static bool Text(string? s) => !string.IsNullOrWhiteSpace(s);
        static bool Ids(IReadOnlyList<string>? ids) => All(ids, Text);
        static bool All<T>(IEnumerable<T>? items, Func<T, bool> ok) => items is not null && items.All(ok);
    }

    /// <summary>
    /// The archive describes files on this PC. Taking over the list of another PC would strand the shortcuts that are archived here.
    /// </summary>
    private static List<ArchivedShortcut> MergeArchived(IReadOnlyList<ArchivedShortcut> here, IReadOnlyList<ArchivedShortcut> imported)
    {
        var known = here.Select(s => s.ArchivedPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. here, .. imported.Where(s => !known.Contains(s.ArchivedPath) && IsShortcut(s.ArchivedPath) && !PathProbe.IsOnServer(s.ArchivedPath) && File.Exists(s.ArchivedPath))];
    }

    /// <summary>Nothing else is ever archived. "Put back" moves these files, so a file from someone else must not be able to name a document.</summary>
    private static bool IsShortcut(string path) => Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".appref-ms";

    private string NewPath(string prefix, string format) => Path.Combine(paths.Backups, $"{prefix}{_clock.GetLocalNow().ToString(format, CultureInfo.InvariantCulture)}.json");

    /// <summary>Whatever its date is, the one just made stays: the others may be from a time when the clock was ahead.</summary>
    private void Prune(string prefix, string format, int keep, string newest)
    {
        foreach (var (path, _) in Find(prefix, format).Where(b => !b.Path.Equals(newest, StringComparison.OrdinalIgnoreCase)).OrderByDescending(b => b.Stamp).Skip(keep - 1))
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Could not delete old backup {path}", ex); }
        }
    }

    /// <summary>Only files whose whole name is ours, so nothing the user put in the folder is listed or deleted.</summary>
    private IEnumerable<(string Path, DateTime Stamp)> Find(string prefix, string format)
    {
        if (!Directory.Exists(paths.Backups)) yield break;
        foreach (var path in Directory.EnumerateFiles(paths.Backups, prefix + "*.json"))
        {
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path)[prefix.Length..], format,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp))
                yield return (path, stamp);
        }
    }
}
