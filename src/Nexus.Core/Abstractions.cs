using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Core;

// ---- Discovery -------------------------------------------------------------------------------

public sealed record ScanOptions
{
    public AppSources Enabled { get; init; } = AppSources.All;
    public IReadOnlyList<string> ExtraFolders { get; init; } = [];
    public IReadOnlyList<ManualApp> ManualApps { get; init; } = [];
    /// <summary>Where "Tidy desktop" keeps shortcuts; scanned as if it were the desktop.</summary>
    public string? ShortcutArchive { get; init; }
    /// <summary>Ignore fingerprints and cached results: the "Rescan now" button.</summary>
    public bool Force { get; init; }
}

/// <summary>One place applications can be registered. Stateless; called on its own STA background thread.</summary>
public interface IAppSource
{
    AppSources Kind { get; }

    /// <summary>Cheap digest of the source's current state. Equal to last time means Scan is skipped. Null means "always scan".</summary>
    string? GetFingerprint(ScanOptions options, CancellationToken ct);

    IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct);
}

/// <summary>Owns the catalog: loads the cache, runs scans off the UI thread, merges, diffs, saves.</summary>
public interface ICatalogService
{
    Catalog Current { get; }
    bool IsScanning { get; }
    /// <summary>Raised on a background thread after every finished scan, even when nothing changed.</summary>
    event EventHandler<CatalogChange>? Scanned;
    event EventHandler? ScanStateChanged;

    /// <summary>Synchronous and fast (one small JSON file); returns false when there is no usable cache.</summary>
    bool LoadCache();

    /// <summary>Concurrent calls coalesce: while a scan runs, at most one more is queued.</summary>
    Task<CatalogChange> RescanAsync(ScanOptions options, CancellationToken ct = default);
}

/// <summary>Turns OS notifications (folders, registry, packages) into debounced "something changed" events. Idle cost: zero CPU.</summary>
public interface IChangeWatcher : IDisposable
{
    event EventHandler<AppSources>? Changed;
    void Start(ScanOptions options);
    void Stop();
}

public interface ICategorizer
{
    /// <summary>Returns a built-in category id.</summary>
    string Categorize(AppEntry entry);
}

// ---- Search ----------------------------------------------------------------------------------

public sealed record SearchDocument(
    string Id,
    string Name,
    string? Publisher,
    string? Category,
    IReadOnlyList<string> Keywords,
    double Boost);

public readonly record struct TextRange(int Start, int Length);

public sealed record SearchHit(string Id, double Score, IReadOnlyList<TextRange> NameMatches);

public interface ISearchEngine
{
    /// <summary>Replaces the index atomically; safe while another thread searches.</summary>
    void Rebuild(IEnumerable<SearchDocument> documents);
    IReadOnlyList<SearchHit> Search(string query, int limit = 60);
}

// ---- User data -------------------------------------------------------------------------------

public interface ISettingsService
{
    NexusSettings Current { get; }
    event EventHandler<NexusSettings>? Changed;
    void Update(Func<NexusSettings, NexusSettings> change);
    void Flush();
}

/// <summary>All user decisions. Thread-safe; every mutation swaps Data, raises Changed once, and saves shortly after.</summary>
public interface ILibraryService
{
    LibraryData Data { get; }
    event EventHandler<LibraryData>? Changed;

    AppUserData Get(string appId);
    /// <summary>Re-attaches user data whose id vanished but whose identity keys match a current entry, and records names/keys of touched apps.</summary>
    void Reconcile(IReadOnlyList<AppEntry> entries);

    void SetFavorite(string appId, bool favorite);
    void SetFavoriteOrder(IReadOnlyList<string> appIds);
    void SetHidden(string appId, bool hidden);
    void SetRemoved(string appId, bool removed);
    void SetEdits(string appId, AppEdits edits);
    /// <summary>#RRGGBB, or null for the colour of the theme.</summary>
    void SetNameColor(IReadOnlyList<string> appIds, string? color);
    void SetCategory(IReadOnlyList<string> appIds, string? categoryId);
    void SetCustomOrder(IReadOnlyList<string> appIds);
    void RecordLaunch(string appId, DateTimeOffset when);
    void ClearHistory();

    AppCollection CreateCollection(string name, string? glyph = null, string? color = null);
    void UpdateCollection(string id, string name, string glyph, string color);
    void DeleteCollection(string id);
    void MoveCollection(string id, int newIndex);
    void AddToCollection(string id, IReadOnlyList<string> appIds);
    void RemoveFromCollection(string id, IReadOnlyList<string> appIds);
    void SetCollectionOrder(string id, IReadOnlyList<string> appIds);

    /// <summary>Built-in categories followed by the user's own.</summary>
    IReadOnlyList<CategoryInfo> Categories { get; }
    CategoryInfo CreateCategory(string name, string? glyph = null);
    void RenameCategory(string id, string name, string glyph);
    /// <summary>Apps in it fall back to their automatic category. Built-in categories cannot be deleted.</summary>
    void DeleteCategory(string id);

    ManualApp AddManual(string name, string target, string? arguments = null, string? workingDirectory = null);
    /// <summary>Changes it, or adds it back when it had been removed.</summary>
    void UpdateManual(ManualApp app);
    void RemoveManual(string id);

    void SetArchivedShortcuts(IReadOnlyList<ArchivedShortcut> shortcuts);

    void Replace(LibraryData data);
    void Flush();
}

/// <summary>Something an import would start, search or read that is not set up like that here.</summary>
/// <param name="AppId">The app whose tile it changes; null for what the import adds.</param>
/// <param name="Name">Of the app on this PC, or else what the file calls it: whoever made the file chose that name.</param>
public sealed record ImportedCommand(string? AppId, string Name, string Command, bool AsAdmin);

/// <summary>Single-file export/import of settings and library, plus automatic daily backups.</summary>
public interface IBackupService
{
    void Export(string path);
    /// <summary>Checks all of a file, and changes nothing. Throws InvalidDataException with a text for the user when any part is unusable.</summary>
    /// <param name="entries">The apps found on this PC: the id in the file may be an old one of theirs.</param>
    ReviewedImport Review(string path, IReadOnlyList<AppEntry> entries);
    /// <summary>Takes a backup first. If that fails there is no import, because there would be no way back.</summary>
    void Import(ReviewedImport import);
    void BackupIfDue();
    IReadOnlyList<(string Path, DateTimeOffset When)> ListBackups();
}

// ---- Windows ---------------------------------------------------------------------------------

public interface IIconService
{
    /// <summary>Path of the cached PNG or null. Fast enough for the UI thread.</summary>
    string? TryGetCached(AppEntry entry, string? customIcon = null);
    /// <summary>Extracts the icon on a background STA thread if needed. Null when the app has no usable icon.</summary>
    Task<string?> GetOrCreateAsync(AppEntry entry, string? customIcon = null, CancellationToken ct = default);
    /// <summary>Forget the cached icon, e.g. after the app was updated.</summary>
    void Invalidate(AppEntry entry);
    /// <summary>Deletes cached files that belong to no current entry.</summary>
    void Prune(IReadOnlyList<AppEntry> entries, IReadOnlyList<string> customIcons);
}

public interface IAppLauncher
{
    Task<LaunchResult> LaunchAsync(LaunchSpec spec, bool asAdmin = false);
    bool CanRunAsAdmin(AppEntry entry);
    bool CanOpenLocation(AppEntry entry);
    Task<LaunchResult> OpenLocationAsync(AppEntry entry);
    /// <summary>Creates "name.lnk" on the user's desktop (never overwrites; adds " (2)").</summary>
    Task<LaunchResult> CreateDesktopShortcutAsync(AppEntry entry, string name, LaunchSpec spec);
}
