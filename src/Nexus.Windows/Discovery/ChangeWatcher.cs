using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Windows.ApplicationModel;

namespace Nexus.Windows.Discovery;

/// <summary>
/// Waits for the notifications Windows sends when shortcuts, program folders, uninstall entries or packages change, and
/// reports them once things have calmed down. Between changes it uses no CPU and starts no timers.
/// </summary>
public sealed class ChangeWatcher : IChangeWatcher
{
    private readonly Lock _gate = new();
    private readonly Debouncer _debouncer;
    private readonly List<IDisposable> _watches = [];
    private bool _disposed;

    public ChangeWatcher() : this(TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(20)) { }

    /// <param name="quiet">How long nothing must have changed before <see cref="Changed"/> is raised.</param>
    /// <param name="limit">The longest a steady stream of changes can hold it back.</param>
    internal ChangeWatcher(TimeSpan quiet, TimeSpan limit) => _debouncer = new Debouncer(quiet, limit, sources =>
    {
        foreach (var handler in Changed?.GetInvocationList() ?? [])
            try { ((EventHandler<AppSources>)handler)(this, sources); }
            catch (Exception ex) { Log.Warn("A Changed handler failed", ex); }
    });

    public event EventHandler<AppSources>? Changed;

    /// <summary>Starts watching, or switches to the folders of the new options.</summary>
    public void Start(ScanOptions options)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopWatches();

            const AppSources startMenu = AppSources.StartMenu | AppSources.AppsFolder; // the shell builds its app list from these files
            foreach (var folder in KnownFolders.StartMenus) Watch(new FolderWatch(folder, recurse: true, startMenu, _debouncer.Signal));
            foreach (var folder in Folders(KnownFolders.Desktop, KnownFolders.PublicDesktop, options.ShortcutArchive))
                Watch(new FolderWatch(folder, recurse: false, AppSources.Desktop, _debouncer.Signal, filesOnly: true));
            foreach (var folder in Folders([.. options.ExtraFolders])) Watch(new FolderWatch(folder, recurse: false, AppSources.ProgramFolders, _debouncer.Signal));
            // Only folders coming and going: what installed programs write inside their own folder is none of our business.
            foreach (var folder in Folders(KnownFolders.ProgramFiles, KnownFolders.ProgramFilesX86, KnownFolders.UserProgramFiles))
                Watch(new FolderWatch(folder, recurse: false, AppSources.ProgramFolders, _debouncer.Signal, foldersOnly: true));

            foreach (var (hive, path) in UninstallKeys.All)
                if (RegistryWatch.TryCreate(hive, path, () => _debouncer.Signal(AppSources.Registry | AppSources.ProgramFolders | AppSources.Games)) is { } registry) Watch(registry);
            if (PackageWatch.TryCreate(() => _debouncer.Signal(AppSources.AppsFolder)) is { } packages) Watch(packages);
        }

        void Watch(IDisposable watch) => _watches.Add(watch);
    }

    public void Stop()
    {
        lock (_gate) StopWatches();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            StopWatches();
        }
        _debouncer.Dispose();
    }

    private void StopWatches()
    {
        foreach (var watch in _watches) watch.Dispose();
        _watches.Clear();
        _debouncer.Reset();
    }

    private static IEnumerable<string> Folders(params string?[] folders) => folders.OfType<string>().Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Collects signals and passes them on when none has come for a while, or when the first has waited long enough.</summary>
internal sealed class Debouncer : IDisposable
{
    private readonly TimeSpan _quiet;
    private readonly TimeSpan _limit;
    private readonly Action<AppSources> _fire;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private AppSources _pending;
    private long _first;
    private bool _disposed;

    public Debouncer(TimeSpan quiet, TimeSpan limit, Action<AppSources> fire)
    {
        (_quiet, _limit, _fire) = (quiet, limit, fire);
        _timer = new Timer(_ => Fire());
    }

    public void Signal(AppSources sources)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_pending == AppSources.None) _first = Environment.TickCount64;
            _pending |= sources;
            var left = _limit - TimeSpan.FromMilliseconds(Environment.TickCount64 - _first);
            _timer.Change(left < _quiet ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : _quiet, Timeout.InfiniteTimeSpan);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _pending = AppSources.None;
            if (!_disposed) _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private void Fire()
    {
        AppSources sources;
        lock (_gate)
        {
            if (_disposed || _pending == AppSources.None) return; // reset while the timer was already on its way
            sources = _pending;
            _pending = AppSources.None;
        }
        _fire(sources);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer.Dispose();
        }
    }
}

/// <summary>
/// Watches one folder, and re-creates the watcher when its buffer overflowed or the folder went away. While the folder does
/// not exist its nearest existing parent is watched for it to appear.
/// </summary>
internal sealed class FolderWatch : IDisposable
{
    private readonly string _folder;
    private readonly bool _recurse;
    private readonly bool _foldersOnly;
    private readonly bool _filesOnly;
    private readonly bool _mayBlock;
    private readonly AppSources _sources;
    private readonly Action<AppSources> _signal;
    private readonly Lock _gate = new();
    private FileSystemWatcher? _watcher;
    private bool _waitingForFolder;
    private volatile bool _disposed;

    public FolderWatch(string folder, bool recurse, AppSources sources, Action<AppSources> signal, bool foldersOnly = false, bool filesOnly = false)
    {
        (_folder, _recurse, _sources, _signal, _foldersOnly, _filesOnly) = (folder.TrimEnd('\\'), recurse, sources, signal, foldersOnly, filesOnly);
        // The UI thread starts and stops watching, and a server that is off takes 20 seconds and more to say so.
        _mayBlock = new PathProbe().Check(_folder) == PathState.Away;
        Run(Create);
    }

    private void Run(Action action)
    {
        if (_mayBlock) Task.Run(Locked);
        else Locked();

        void Locked()
        {
            lock (_gate) action();
        }
    }

    private void Create()
    {
        while (true)
        {
            _watcher?.Dispose();
            _watcher = null;
            if (_disposed) return;

            _waitingForFolder = !Directory.Exists(_folder);
            var place = _waitingForFolder ? NearestParent(_folder) : _folder;
            if (place is null || !Watch(place)) return; // drive not connected: a later scan covers its return

            // The folder may have been created between looking and watching; that event would never come.
            if (!_waitingForFolder || !Directory.Exists(_folder) && NearestParent(_folder) == place) return;
        }
    }

    private bool Watch(string place)
    {
        try
        {
            var watcher = new FileSystemWatcher(place)
            {
                IncludeSubdirectories = _recurse && !_waitingForFolder,
                InternalBufferSize = 32 * 1024,
                NotifyFilter = _waitingForFolder || _foldersOnly
                    ? NotifyFilters.DirectoryName
                    : NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += OnChange;
            watcher.Deleted += OnChange;
            watcher.Renamed += OnChange;
            watcher.Changed += OnChange;
            watcher.Error += OnError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Cannot watch {place}", ex);
            return false;
        }
    }

    private void OnChange(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        if (!_waitingForFolder)
        {
            // desktop.ini and documents change without any shortcut changing. A new or renamed name may also be a folder's.
            if ((_filesOnly || e.ChangeType == WatcherChangeTypes.Changed) && !IsLaunchable(e.Name) && !IsLaunchable((e as RenamedEventArgs)?.OldName)) return;
            _signal(_sources);
            return;
        }
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _watcher)) return;
            Create(); // the folder itself, or a parent one step closer to it
            if (!_waitingForFolder) _signal(_sources);
        }
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        // Events were lost, so something changed for certain. The folder may also have been deleted or its drive removed.
        Log.Warn($"Watching {_folder} was interrupted", e.GetException());
        _signal(_sources);
        lock (_gate)
            if (ReferenceEquals(sender, _watcher)) Create();
    }

    private static bool IsLaunchable(string? name) =>
        name is not null && Array.Exists(ShortcutCandidates.LaunchableExtensions, x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    private static string? NearestParent(string folder)
    {
        for (var parent = Path.GetDirectoryName(folder); parent is not null; parent = Path.GetDirectoryName(parent))
            if (Directory.Exists(parent)) return parent;
        return null;
    }

    public void Dispose()
    {
        _disposed = true;
        Run(() =>
        {
            _watcher?.Dispose();
            _watcher = null;
        });
    }
}

/// <summary>One-shot registry notifications, armed again after each change. A thread-pool wait costs nothing while idle.</summary>
internal sealed partial class RegistryWatch : IDisposable
{
    private const uint NameChanged = 1, ValueChanged = 4, ThreadAgnostic = 0x10000000;

    private readonly RegistryKey _key;
    private readonly Action _signal;
    private readonly AutoResetEvent _changed = new(false);
    private readonly RegisteredWaitHandle _wait;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>Null when the key does not exist or may not be read.</summary>
    public static RegistryWatch? TryCreate(RegistryHive hive, string path, Action signal)
    {
        try
        {
            return UninstallKeys.Open(hive, path) is { } key ? new RegistryWatch(key, signal) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn($"Cannot watch {hive}\\{path}", ex);
            return null;
        }
    }

    internal RegistryWatch(RegistryKey key, Action signal)
    {
        (_key, _signal) = (key, signal);
        Arm();
        _wait = ThreadPool.RegisterWaitForSingleObject(_changed, (_, _) => OnChanged(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private void Arm()
    {
        // Thread-agnostic: a plain request would end together with whatever pool thread happened to make it.
        var error = RegNotifyChangeKeyValue(_key.Handle, true, NameChanged | ValueChanged | ThreadAgnostic, _changed.SafeWaitHandle, true);
        if (error != 0) Log.Warn($"Watching {_key.Name} failed with error {error}");
    }

    private void OnChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Arm(); // before telling anyone, so a change during the scan is not missed
        }
        _signal();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _wait.Unregister(null);
        _key.Dispose(); // ends the pending request, which sets the event once more
        _changed.Dispose();
    }

    [System.Runtime.InteropServices.LibraryImport("advapi32.dll")]
    private static partial int RegNotifyChangeKeyValue(Microsoft.Win32.SafeHandles.SafeRegistryHandle key,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool subtree, uint filter,
        Microsoft.Win32.SafeHandles.SafeWaitHandle changed,
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool asynchronous);
}

/// <summary>Store apps being installed, updated or removed.</summary>
internal sealed class PackageWatch : IDisposable
{
    private readonly PackageCatalog _catalog;
    private readonly Action _signal;

    public static PackageWatch? TryCreate(Action signal)
    {
        try { return new PackageWatch(PackageCatalog.OpenForCurrentUser(), signal); }
        catch (Exception ex)
        {
            Log.Warn("Cannot watch Store apps", ex);
            return null;
        }
    }

    private PackageWatch(PackageCatalog catalog, Action signal)
    {
        (_catalog, _signal) = (catalog, signal);
        _catalog.PackageInstalling += OnInstalling;
        _catalog.PackageUninstalling += OnUninstalling;
        _catalog.PackageUpdating += OnUpdating;
        _catalog.PackageStatusChanged += OnStatusChanged;
    }

    // These also report every percent of progress.
    private void OnInstalling(PackageCatalog sender, PackageInstallingEventArgs e) { if (e.IsComplete) _signal(); }
    private void OnUninstalling(PackageCatalog sender, PackageUninstallingEventArgs e) { if (e.IsComplete) _signal(); }
    private void OnUpdating(PackageCatalog sender, PackageUpdatingEventArgs e) { if (e.IsComplete) _signal(); }
    private void OnStatusChanged(PackageCatalog sender, PackageStatusChangedEventArgs e) => _signal();

    public void Dispose()
    {
        _catalog.PackageInstalling -= OnInstalling;
        _catalog.PackageUninstalling -= OnUninstalling;
        _catalog.PackageUpdating -= OnUpdating;
        _catalog.PackageStatusChanged -= OnStatusChanged;
    }
}
