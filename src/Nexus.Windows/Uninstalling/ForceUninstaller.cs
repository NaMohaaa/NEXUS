using System.Globalization;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Integration;
using Nexus.Windows.Launching;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace Nexus.Windows.Uninstalling;

/// <param name="Error">Why it is still there, as the end of a sentence; null when it is gone.</param>
/// <param name="InBin">Where a file or folder is in the Recycle Bin, if Windows said so.</param>
public sealed record RemovedItem(Leftover Item, string? Error, string? InBin = null);

/// <param name="BackupFolder">Where the registry entries were saved; null when there were none.</param>
/// <param name="Mentions">Services and tasks that still point into the removed folder.</param>
public sealed record RemovalReport(IReadOnlyList<RemovedItem> Items, string? BackupFolder, IReadOnlyList<string> Mentions);

/// <summary>
/// "Burn it (force uninstall)": reads what belongs to an app, runs its own uninstaller, and removes what is left and was chosen.
/// The rules are in <see cref="UninstallPlanner"/>; this class only does what they allow. Every call runs off the caller's thread.
/// </summary>
public sealed class ForceUninstaller
{
    private readonly UninstallPlaces _places;
    private readonly PcReader _reader;
    private readonly RegistryRemover _registry;
    private readonly IPcView _pc;
    private readonly UninstallPlanner _planner;

    public ForceUninstaller(NexusPaths paths) : this(UninstallPlaces.OfThisPc(paths)) { }

    internal ForceUninstaller(UninstallPlaces places, Func<string, bool>? importElevated = null, IPcView? pc = null)
    {
        _places = places;
        _reader = new PcReader(places);
        _registry = new RegistryRemover(places.Registry, importElevated);
        _pc = pc ?? new PcView();
        _planner = new UninstallPlanner(places.Folders, places.Registry, _pc, Environment.SystemDirectory);
    }

    /// <summary>Reads only.</summary>
    public Task<UninstallPlan> PlanAsync(AppEntry entry, string name, IReadOnlyList<AppEntry> all) => StaThread.Run("NaRa uninstall", () => _planner.Plan(entry, name, _reader.Read(all)));

    /// <summary>Reads only: several apps from one reading of the PC, in the same order.</summary>
    public Task<List<UninstallPlan>> PlanAsync(IReadOnlyList<(AppEntry Entry, string Name)> which, IReadOnlyList<AppEntry> all) => StaThread.Run("NaRa uninstall", () =>
    {
        var facts = _reader.Read(all);
        return which.Select(w => _planner.Plan(w.Entry, w.Name, facts)).ToList();
    });

    /// <summary>Reads only: what would be offered if the app were removed now.</summary>
    public Task<LeftoverList> LeftoversAsync(UninstallPlan plan) => StaThread.Run("NaRa uninstall", () => _planner.Leftovers(plan, _reader.Read([])));

    /// <summary>Plans and leftovers of many apps from one reading of the PC.</summary>
    public Task<List<(UninstallPlan Plan, LeftoverList Left)>> PreviewAsync(IReadOnlyList<AppEntry> which, IReadOnlyList<AppEntry> all) => StaThread.Run("NaRa uninstall", () =>
    {
        var facts = _reader.Read(all);
        return which.Select(e => _planner.Plan(e, e.Name, facts)).Select(p => (p, _planner.Leftovers(p, facts))).ToList();
    });

    // ---- The app's own uninstaller ---------------------------------------------------------------

    /// <summary>Starts it the way Windows would. Returns as soon as it runs: many hand over to a copy of themselves, so its end says nothing.</summary>
    public Task<LaunchResult> StartUninstallerAsync(UninstallPlan plan, bool quiet = false) => StaThread.Run("NaRa uninstall", () =>
    {
        if (plan.Command is not { } command) return LaunchResult.Fail(L.T("{0} has no working uninstaller.", plan.Name));
        if (quiet) command = Quiet(plan) ?? command;
        if (command.IsAddress && !AppLauncher.HasHandler(command.Target[..command.Target.IndexOf(':')])) return LaunchResult.Fail(L.T("The program that installed {0} is no longer there.", plan.Name));
        Log.Info($"Uninstalling {plan.Name}: {command.Target} {command.Arguments}");
        var error = ShellExecutor.Execute(command.Target, 0, command.Arguments, command.IsAddress ? null : Path.GetDirectoryName(command.Target), asAdmin: false);
        return error == 0 ? LaunchResult.Success : LaunchErrors.From(error, command.Target);
    });

    /// <summary>Whether its uninstaller can do its work without asking anything. Null when it can't.</summary>
    private UninstallCommand? Quiet(UninstallPlan plan) =>
        plan is { Command: { } visible, Records: [var record, ..] } && UninstallCommand.Quiet(record, visible, Environment.SystemDirectory, _pc.Exists) is var quiet && quiet != visible ? quiet : null;

    public bool RunsByItself(UninstallPlan plan) => Quiet(plan) is not null;

    /// <summary>Two uninstallers of Windows Installer at once do not work, and one that runs by itself would not say so.</summary>
    public static Task WaitForWindowsInstallerAsync(CancellationToken ct) => WindowsInstaller.WaitAsync(TimeSpan.FromMinutes(2), ct);

    public Task<bool> IsStillInstalledAsync(UninstallPlan plan) => Task.Run(() => _planner.IsStillInstalled(plan, _reader.Records()));

    /// <summary>Removes a Store app for the current user, as the Start menu does. Null on success, else what to tell the user.</summary>
    public static async Task<string?> RemoveStoreAppAsync(UninstallPlan plan)
    {
        if (plan.PackageFamily is not { } family || UninstallPlanner.IsWindowsPackage(family)) return L.T("This app is a part of Windows.");
        try
        {
            var manager = new PackageManager();
            var packages = manager.FindPackagesForUser("", family).Where(p => p is { IsFramework: false, IsResourcePackage: false }).ToList();
            if (packages.Count == 0) return L.T("{0} is no longer installed.", plan.Name);
            if (packages.Exists(p => p.SignatureKind == PackageSignatureKind.System)) return L.T("{0} is a part of Windows and can't be uninstalled.", plan.Name);
            foreach (var package in packages)
            {
                var result = await manager.RemovePackageAsync(package.Id.FullName).AsTask().ConfigureAwait(false);
                if (result.ExtendedErrorCode is not { } error) continue;
                Log.Warn($"Could not remove {package.Id.FullName}: {result.ErrorText}", error);
                return L.T("Windows could not uninstall {0}. Close it and try again, or uninstall it in Windows Settings under Apps.", plan.Name);
            }
            Log.Info($"Removed the Store app {family}");
            return null;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not remove {family}", ex);
            return L.T("Windows could not uninstall {0}. Try it in Windows Settings under Apps.", plan.Name);
        }
    }

    // ---- Leftovers -------------------------------------------------------------------------------

    /// <summary>Programs that run from what is about to be removed.</summary>
    public Task<List<RunningProgram>> RunningAsync(IReadOnlyList<Leftover> chosen) => Task.Run(() => Homes(chosen).SelectMany(RunningPrograms.In).DistinctBy(p => p.Id).ToList());

    /// <summary>Asks them to close, waits, and ends those that do not. Returns what still runs.</summary>
    public async Task<List<RunningProgram>> CloseAsync(IReadOnlyList<Leftover> chosen, TimeSpan? patience = null)
    {
        var left = new List<RunningProgram>();
        foreach (var home in Homes(chosen)) left.AddRange(await RunningPrograms.CloseAsync(home, patience ?? TimeSpan.FromSeconds(8)).ConfigureAwait(false));
        return left;
    }

    private static IEnumerable<string> Homes(IReadOnlyList<Leftover> chosen) => chosen.Where(i => i.Kind is LeftoverKind.InstallFolder or LeftoverKind.ProgramFile).Select(i => i.Path);

    /// <summary>Files and folders go to the Recycle Bin, registry entries are saved and then deleted. Nothing goes that the rules do not allow at that moment.</summary>
    /// <param name="attended">Whether someone is there to answer Windows' questions.</param>
    public Task<RemovalReport> RemoveAsync(UninstallPlan plan, IReadOnlyList<Leftover> chosen, nint owner = 0, bool attended = true) => StaThread.Run("NaRa uninstall", () =>
    {
        // The list the user saw may be minutes old, so it is made again and only what is still on it can go.
        var allowed = _planner.Leftovers(plan, _reader.Read([])).Items;
        var done = new Dictionary<Leftover, RemovedItem>();
        foreach (var item in chosen)
            if (!allowed.Any(a => a.SameThing(item))) done[item] = new RemovedItem(item, IsGone(item) ? null : "it changed in the meantime, so NaRa left it alone");

        var files = chosen.Where(i => !i.IsRegistry && !done.ContainsKey(i)).ToList();
        var recycled = Recycler.Recycle([.. files.Select(f => f.Path)], path => files.Find(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } file ? Check(file, plan) : PathGuard.Unclear, owner, attended);
        foreach (var file in files)
            done[file] = new RemovedItem(file, recycled.Failed.TryGetValue(file.Path, out var why) ? why : Disk.IsGoneForGood(file.Path) ? null : "Windows did not allow it", recycled.Removed.GetValueOrDefault(file.Path));

        var entries = chosen.Where(i => i.IsRegistry && !done.ContainsKey(i)).ToList();
        // The folder or the only file stayed, so the program still needs its entries, and Windows the record to uninstall it another day.
        if (done.Values.Any(d => d is { Item.Kind: LeftoverKind.InstallFolder or LeftoverKind.ProgramFile, Error: not null }))
            foreach (var record in entries.Where(e => e.Kind != LeftoverKind.SoftwareKey).ToList())
            {
                done[record] = new RemovedItem(record, "it is kept because the program's folder is still there");
                entries.Remove(record);
            }
        var backup = entries.Count == 0 ? null : NewBackupFolder(plan.Name);
        if (backup is not null)
            foreach (var (item, error) in _registry.Remove(entries, backup)) done[item] = new RemovedItem(item, error);

        foreach (var item in done.Values) Log.Info($"Uninstall {plan.Name}: {item.Item.Kind} {item.Item.Path} {item.Item.ValueName} {(item.Error is null ? "removed" : "kept: " + item.Error)}");
        var home = done.Values.FirstOrDefault(d => d is { Item.Kind: LeftoverKind.InstallFolder, Error: null })?.Item.Path;
        // The reasons are English up to here, for the log.
        return new RemovalReport([.. chosen.Select(i => done[i] is { Error: { } error } kept ? kept with { Error = L.T(error) } : done[i])], HasSaved(backup, done.Values) ? backup : null, home is null ? [] : Mentions.Of(home));
    });

    /// <summary>Something was saved if an entry could go. Without that there may be an empty folder, which nobody needs.</summary>
    private static bool HasSaved(string? backup, IEnumerable<RemovedItem> done)
    {
        if (backup is null || !Directory.Exists(backup)) return false;
        if (done.Any(d => d is { Item.IsRegistry: true, Error: null })) return true;
        try { Directory.Delete(backup); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // something is in it
        return false;
    }

    private string? Check(Leftover item, UninstallPlan plan)
    {
        if (item.Kind != LeftoverKind.Shortcut) return _planner.RefuseNow(item, plan);
        var folder = Path.GetDirectoryName(item.Path)!;
        var known = _places.ShortcutFolders.Any(f => Core.Discovery.PathRules.IsUnder(item.Path, f)) || _places.FlatShortcutFolders.Any(f => Core.Discovery.PathRules.SamePath(f, folder));
        return known && PcReader.Shortcut(item.Path) is not null ? null : PathGuard.Unclear;
    }

    private static bool IsGone(Leftover item) => item.IsRegistry ? !RegistryRemover.Exists(item) : Disk.IsGoneForGood(item.Path);

    private string NewBackupFolder(string app)
    {
        var name = $"{RegistryRemover.FileName(app)} {DateTime.Now.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)}";
        var folder = Path.Combine(_places.BackupFolder, name);
        for (var i = 2; Path.Exists(folder); i++) folder = Path.Combine(_places.BackupFolder, $"{name} ({i})");
        return folder;
    }
}
