using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Management.Deployment;
using Nexus.Core;
using Nexus.Core.Store;
using WinRT;
using WingetManager = Microsoft.Management.Deployment.PackageManager;

namespace Nexus.Windows.Store;

/// <summary>
/// The Windows Package Manager. It runs in a process of its own, which Windows starts when NaRa asks for it, and knows how to get and
/// install each app: the address comes from Microsoft's public list, the file from the maker, and a file with another SHA-256 is refused.
/// Lists from it have no working enumerator across the process border, so they are read by index.
/// </summary>
public sealed class WingetStore : IAppStore
{
    private const int MostResults = 40;
    private const int ClassNotRegistered = unchecked((int)0x80040154), ServerUnavailable = unchecked((int)0x800706BA), CallFailed = unchecked((int)0x800706BE), Disconnected = unchecked((int)0x80010108), NoInterface = unchecked((int)0x80004002), ByPolicy = unchecked((int)0x8A15003A);

    /// <summary>How long a question may take.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);
    /// <summary>On a new PC, WinGet downloads its list while connecting, and not every line is fast.</summary>
    private static readonly TimeSpan FirstPatience = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Pulse = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _opening = new(1, 1);
    private readonly ConcurrentDictionary<string, CatalogPackage> _packages = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What is installed is read when connecting, and never again on the same connection.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(50);

    private WingetManager? _manager;
    private PackageCatalog? _catalog;
    private long _connectedAt;

    public async Task<StoreState> OpenAsync(CancellationToken ct = default)
    {
        await _opening.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_catalog is not null && Environment.TickCount64 - _connectedAt < Fresh.TotalMilliseconds) return StoreState.Ready;
            var state = await Task.Run(ConnectAsync, ct).ConfigureAwait(false);
            // Also when nobody waits for the answer any more: the next question would suffer from it.
            if (state == StoreState.Offline) await Task.Run(LetGo).ConfigureAwait(false);
            return state;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("WinGet", ex);
            (_catalog, _manager) = (null, null);
            return ex.HResult switch { ClassNotRegistered => StoreState.Missing, NoInterface => StoreState.Outdated, ByPolicy => StoreState.Blocked, _ => StoreState.Offline };
        }
        finally { _opening.Release(); }
    }

    /// <summary>
    /// The process of WinGet remembers what it could not reach for as long as anybody holds on to it, also when the internet is back.
    /// Without anybody it ends, and the next question gets a new one.
    /// </summary>
    private void LetGo()
    {
        (_catalog, _manager) = (null, null);
        _packages.Clear();
        // What was asked holds on to the answers, so one round is not enough.
        for (var i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    private async Task<StoreState> ConnectAsync()
    {
        _manager = Create<WingetManager>("C53A4F16-787E-42A4-B304-29EFFB4BF597");
        // Came with WinGet 1.5, like everything about details and terms. Older ones answer searches as well, but nothing could be installed.
        Options().AcceptPackageAgreements = false;
        var started = Environment.TickCount64;
        var connected = await ConnectAsync(_manager, CompositeSearchBehavior.RemotePackagesFromAllCatalogs).ConfigureAwait(false);
        _packages.Clear();
        _catalog = connected.Status == ConnectResultStatus.Ok ? connected.PackageCatalog : null;
        _connectedAt = Environment.TickCount64;
        if (_connectedAt - started > 5000) Log.Info($"WinGet took {(_connectedAt - started) / 1000} s to connect");
        if (_catalog is null) Log.Warn($"WinGet did not connect: {connected.Status}, 0x{connected.ExtendedErrorCode?.HResult:X8}");
        return connected.Status switch
        {
            ConnectResultStatus.Ok => StoreState.Ready,
            // The terms of Microsoft's list. The one used here has none; should that change, they have to be shown before.
            ConnectResultStatus.SourceAgreementsNotAccepted => StoreState.Blocked,
            _ => StoreState.Offline,
        };
    }

    /// <summary>The public list together with what is installed, so that every app also says whether it is already here.</summary>
    private static async Task<ConnectResult> ConnectAsync(WingetManager manager, CompositeSearchBehavior behavior)
    {
        var both = Create<CreateCompositePackageCatalogOptions>("526534B8-7E46-47C8-8416-B1685C327D37");
        both.Catalogs.Add(manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog));
        both.CompositeSearchBehavior = behavior;
        var connecting = manager.CreateCompositePackageCatalog(both).ConnectAsync();
        return await WaitAsync(connecting, connecting.AsTask(), FirstPatience).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<StoreApp>> FindAsync(IReadOnlyList<string> ids, CancellationToken ct = default) => AskAsync<IReadOnlyList<StoreApp>>(async catalog =>
    {
        var found = new Dictionary<string, StoreApp>(StringComparer.OrdinalIgnoreCase);
        var options = Create<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A");
        foreach (var id in ids) options.Selectors.Add(Filter(PackageMatchField.Id, PackageFieldMatchOption.EqualsCaseInsensitive, id));
        foreach (var app in await ReadAsync(catalog, options, ct).ConfigureAwait(false)) found[app.Id] = app;
        return [.. ids.Where(found.ContainsKey).Select(id => found[id])];
    }, ct);

    public Task<IReadOnlyList<StoreApp>> SearchAsync(string text, CancellationToken ct = default) => AskAsync<IReadOnlyList<StoreApp>>(async catalog =>
    {
        text = text.Trim();
        // WinGet sorts by id, and its list is cut off somewhere. So names are asked for first, and everything else fills up.
        var found = new List<CatalogPackage>();
        foreach (var field in (PackageMatchField[])[PackageMatchField.Name, PackageMatchField.CatalogDefault])
        {
            var options = Create<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A");
            options.Selectors.Add(Filter(field, PackageFieldMatchOption.ContainsCaseInsensitive, text));
            options.ResultLimit = 100;
            found.AddRange(await MatchAsync(catalog, options, ct).ConfigureAwait(false));
        }
        return StoreRanking.Order(found.Select(Describe), text, MostResults);
    }, ct);

    public Task<IReadOnlyList<StoreApp>> InstalledAsync(CancellationToken ct = default) => AskAsync<IReadOnlyList<StoreApp>>(async catalog =>
    {
        if (_manager is not { } manager) throw new IOException("WinGet has no connection.");
        var connected = await ConnectAsync(manager, CompositeSearchBehavior.LocalCatalogs).ConfigureAwait(false);
        if (connected.Status != ConnectResultStatus.Ok) throw new IOException($"WinGet did not connect: {connected.Status}");
        var here = await FindPackagesAsync(connected.PackageCatalog, Create<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A")).ConfigureAwait(false);
        var found = new List<StoreApp>();
        // From this side it misses some that it does recognize from the other one, such as Discord. So the names of the rest are looked up there.
        var rest = Create<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A");
        var count = here.Count;
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var package = here[i].CatalogPackage;
            // Without a counterpart in the public list the id is made from the place in the registry, "ARP\Machine\…", or from the package, "MSIX\…".
            if (!package.Id.Contains('\\')) found.Add(Describe(package));
            else if (package.Id.StartsWith("ARP", StringComparison.Ordinal) && Clean(package.Name) is { } name) rest.Selectors.Add(Filter(PackageMatchField.Name, PackageFieldMatchOption.EqualsCaseInsensitive, name));
        }
        if (rest.Selectors.Count > 0) found.AddRange((await ReadAsync(catalog, rest, ct).ConfigureAwait(false)).Where(a => a.Installed is not null));
        return [.. found.DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }, ct);

    public Task<StoreDetails?> GetDetailsAsync(string id, CancellationToken ct = default) => AskAsync<StoreDetails?>(async catalog =>
    {
        if (await PackageAsync(catalog, id, ct).ConfigureAwait(false) is not { DefaultInstallVersion: { } version } package) return null;
        ct.ThrowIfCancellationRequested();
        var about = version.GetCatalogPackageMetadata();
        var installer = version.GetApplicableInstaller(Options());
        if (installer is null) return null;
        return new StoreDetails(package.Id, package.Name, Clean(version.Publisher) ?? package.Id.Split('.')[0], version.Version)
        {
            Description = Clean(about.ShortDescription), Website = Clean(about.PackageUrl) ?? Clean(about.PublisherUrl), License = Clean(about.License), LicenseUrl = Clean(about.LicenseUrl), Terms = Terms(about),
            NeedsAdmin = installer.ElevationRequirement is ElevationRequirement.ElevationRequired or ElevationRequirement.ElevatesSelf || installer.Scope == PackageInstallerScope.System,
        };
    }, ct);

    public async Task<StoreResult> InstallAsync(string id, IReadOnlyList<StoreTerms> accepted, IProgress<StoreProgress> progress, CancellationToken ct = default)
    {
        try
        {
            if (await OpenAsync(ct).ConfigureAwait(false) != StoreState.Ready || _catalog is not { } catalog || _manager is not { } manager) return new(StoreErrors.Unreachable);
            return await Task.Run(async () =>
            {
                if (await PackageAsync(catalog, id, ct).ConfigureAwait(false) is not { DefaultInstallVersion: { } version } package) return new StoreResult(StoreErrors.Gone);
                if (!Terms(version.GetCatalogPackageMetadata()).SequenceEqual(accepted)) return new StoreResult(StoreErrors.Terms);
                var options = Options();
                options.AcceptPackageAgreements = accepted.Count > 0;
                Log.Info($"Installing {id} {version.Version}");
                var work = manager.InstallPackageAsync(package, options);
                work.Progress = (_, p) => progress.Report(Translate(p));
                using var stop = ct.Register(() => { try { work.Cancel(); } catch (Exception ex) { Log.Warn($"Cancelling {id}", ex); } });
                var result = await WaitAsync(work, work.AsTask(), Timeout.InfiniteTimeSpan).ConfigureAwait(false);
                _catalog = null;
                Log.Info($"Installing {id}: {result.Status}, installer {result.InstallerErrorCode}, 0x{result.ExtendedErrorCode?.HResult ?? 0:X8}");
                var (error, installer) = (result.ExtendedErrorCode?.HResult ?? 0, result.InstallerErrorCode);
                var restart = result.RebootRequired || StoreErrors.IsRestart(error, installer);
                return result.Status == InstallResultStatus.Ok || restart ? new StoreResult { NeedsRestart = restart } : new StoreResult(StoreErrors.Explain(result.Status.ToString(), error, installer));
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return new StoreResult { Cancelled = true }; }
        catch (Exception ex)
        {
            Log.Error($"Installing {id}", ex);
            Forget(ex);
            return ct.IsCancellationRequested ? new StoreResult { Cancelled = true } : new StoreResult(StoreErrors.Explain("", ex.HResult, 0));
        }
    }

    public async Task<bool> TrySetUpAsync()
    {
        try
        {
            var packages = new global::Windows.Management.Deployment.PackageManager();
            var result = await packages.RegisterPackageByFamilyNameAsync("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", null, global::Windows.Management.Deployment.DeploymentOptions.None, null, null);
            Log.Info($"Setting up WinGet: {(result.IsRegistered ? "done" : result.ErrorText)}");
            return result.IsRegistered;
        }
        catch (Exception ex)
        {
            Log.Warn("Setting up WinGet", ex);
            return false;
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------

    /// <summary>Runs in the background. When the process of WinGet has ended meanwhile, which it does when idle, everything is asked again once.</summary>
    private async Task<T> AskAsync<T>(Func<PackageCatalog, Task<T>> ask, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (await OpenAsync(ct).ConfigureAwait(false) != StoreState.Ready || _catalog is not { } catalog) throw new IOException("WinGet has no connection.");
            try { return await Task.Run(() => ask(catalog), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException && Forget(ex) && attempt == 0) { Log.Warn("WinGet", ex); }
        }
    }

    /// <summary>
    /// When the process of WinGet ends in the middle of its work, nobody says so and the task never completes. So it is asked
    /// now and then how it is, which fails with the errors that <see cref="Forget"/> knows once the process is gone.
    /// </summary>
    private static async Task<T> WaitAsync<T>(global::Windows.Foundation.IAsyncInfo work, Task<T> task, TimeSpan limit)
    {
        var started = Environment.TickCount64;
        while (await Task.WhenAny(task, Task.Delay(Pulse)).ConfigureAwait(false) != task)
        {
            _ = work.Status;
            if (limit != Timeout.InfiniteTimeSpan && Environment.TickCount64 - started > limit.TotalMilliseconds) throw new TimeoutException("WinGet did not answer.");
        }
        return await task.ConfigureAwait(false);
    }

    private bool Forget(Exception ex)
    {
        if (ex.HResult is not (ServerUnavailable or CallFailed or Disconnected)) return false;
        (_catalog, _manager) = (null, null);
        _packages.Clear();
        return true;
    }

    private async Task<IReadOnlyList<StoreApp>> ReadAsync(PackageCatalog catalog, FindPackagesOptions options, CancellationToken ct)
    {
        return [.. (await MatchAsync(catalog, options, ct).ConfigureAwait(false)).Select(Describe)];
    }

    private async Task<IReadOnlyList<MatchResult>> FindPackagesAsync(PackageCatalog catalog, FindPackagesOptions options)
    {
        var finding = catalog.FindPackagesAsync(options);
        var result = await WaitAsync(finding, finding.AsTask(), Patience).ConfigureAwait(false);
        if (result.Status == FindPackagesResultStatus.Ok) return result.Matches;
        _catalog = null;
        throw new IOException($"WinGet could not search: {result.Status}");
    }

    private async Task<List<CatalogPackage>> MatchAsync(PackageCatalog catalog, FindPackagesOptions options, CancellationToken ct)
    {
        var matches = await FindPackagesAsync(catalog, options).ConfigureAwait(false);
        var count = matches.Count;
        var packages = new List<CatalogPackage>(count);
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var package = matches[i].CatalogPackage;
            _packages[package.Id] = package;
            packages.Add(package);
        }
        return packages;
    }

    /// <summary>Not the version that would be installed: WinGet downloads a file per app to know it, which takes up to a second each.</summary>
    private static StoreApp Describe(CatalogPackage package) => new(package.Id, package.Name) { Installed = package.InstalledVersion?.Version };

    private async Task<CatalogPackage?> PackageAsync(PackageCatalog catalog, string id, CancellationToken ct)
    {
        if (_packages.TryGetValue(id, out var known)) return known;
        var options = Create<FindPackagesOptions>("572DED96-9C60-4526-8F92-EE7D91D38C1A");
        options.Selectors.Add(Filter(PackageMatchField.Id, PackageFieldMatchOption.EqualsCaseInsensitive, id));
        return (await MatchAsync(catalog, options, ct).ConfigureAwait(false)).FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    private static PackageMatchFilter Filter(PackageMatchField field, PackageFieldMatchOption option, string value)
    {
        var filter = Create<PackageMatchFilter>("D02C9DAF-99DC-429C-B503-4E504E4AB000");
        (filter.Field, filter.Option, filter.Value) = (field, option, value);
        return filter;
    }

    /// <summary>The setup of the app shows its progress at most; it asks nothing, because nobody expects its window.</summary>
    private static InstallOptions Options()
    {
        var options = Create<InstallOptions>("1095F097-EB96-453B-B4E6-1613637F3B14");
        options.PackageInstallMode = PackageInstallMode.Silent;
        options.PackageInstallScope = PackageInstallScope.Any;
        return options;
    }

    private static StoreProgress Translate(InstallProgress p) => p.State switch
    {
        PackageInstallProgressState.Queued => new(StorePhase.Waiting),
        PackageInstallProgressState.Downloading => new(StorePhase.Downloading, p.BytesRequired > 0 ? Math.Round(Math.Clamp((double)p.BytesDownloaded / p.BytesRequired, 0, 1), 2) : null),
        PackageInstallProgressState.Installing => new(StorePhase.Installing),
        _ => new(StorePhase.Finishing),
    };

    private static List<StoreTerms> Terms(CatalogPackageMetadata about)
    {
        var terms = new List<StoreTerms>();
        for (var i = 0; i < about.Agreements.Count; i++) terms.Add(new StoreTerms(Clean(about.Agreements[i].Label), Clean(about.Agreements[i].Text), Clean(about.Agreements[i].Url)));
        return terms;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static T Create<T>(string id)
    {
        Guid classId = new(id), inspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
        // A process with administrator rights is only given the WinGet of the user if it says that this is all right.
        const uint local = 0x4, allowUser = 0x4000000;
        var result = CoCreateInstance(in classId, 0, Environment.IsPrivilegedProcess ? local | allowUser : local, in inspectable, out var pointer);
        Marshal.ThrowExceptionForHR(result);
        try { return MarshalInspectable<T>.FromAbi(pointer); }
        finally { Marshal.Release(pointer); }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint result);
}
