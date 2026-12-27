using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Uninstalling;
using Windows.Management.Deployment;
using Nexus.Windows.Integration;

namespace Nexus.Windows.Uninstalling;

/// <summary>Measures the places of an app before its uninstaller runs, and again when all is over. Reads only.</summary>
public sealed class SpaceMeter
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly List<(string Path, long Bytes)> _before = [];
    private readonly bool _isStoreApp;

    private SpaceMeter(bool isStoreApp) => _isStoreApp = isStoreApp;

    /// <returns>Null when it took too long or not everything could be found. Never throws.</returns>
    public static Task<SpaceMeter?> StartAsync(ForceUninstaller uninstaller, UninstallPlan plan, CancellationToken ct) => Task.Run(async () =>
    {
        try
        {
            var places = plan.PackageFamily is { } family ? StorePlaces(family) : [.. (await uninstaller.LeftoversAsync(plan).ConfigureAwait(false)).Items.Where(i => !i.IsRegistry).Select(i => i.Path)];
            // A program that is not in one of them will take along more than was counted.
            if (!plan.IsHosted && (plan.Program ?? plan.Folder) is { } home && plan.PackageFamily is null && !places.Any(p => PathRules.SamePath(home, p) || PathRules.IsUnder(home, p))) return null;
            var meter = new SpaceMeter(plan.PackageFamily is not null);
            foreach (var place in places.Where(p => !places.Any(o => PathRules.IsUnder(p, o))).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Measure(place, ct) is not { } bytes) return null;
                meter._before.Add((place, bytes));
            }
            return meter._before.Count == 0 ? null : meter;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not measure {plan.Name}", ex);
            return null;
        }
    });

    /// <param name="removed">What NaRa removed itself, after the uninstaller.</param>
    public Task<Reclaimed?> FinishAsync(IReadOnlyList<RemovedItem> removed, CancellationToken ct = default) => Task.Run(async () =>
    {
        try
        {
            // Windows tidies up after a Store app when it has already said that it is done.
            for (var i = 0; _isStoreApp && i < 10 && _before.Exists(p => !Disk.IsGoneForGood(p.Path)); i++) await Task.Delay(200, ct).ConfigureAwait(false);
            var places = _before.ConvertAll(p => new MeasuredPlace(p.Path, p.Bytes, Disk.IsGoneForGood(p.Path) ? 0 : _isStoreApp ? null : Measure(p.Path, ct)));
            var binned = removed.Where(r => r is { Error: null, Item.IsRegistry: false }).Select(r => new BinnedItem(r.Item.Path, r.InBin is { } bin ? Measure(bin, ct) : null));
            return Reclaimed.From(places, [.. binned]);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) Log.Warn("Could not measure what was freed", ex);
            return null;
        }
    }, CancellationToken.None);

    private static long? Measure(string path, CancellationToken ct)
    {
        // Behind a link lies something that does not go with the app.
        if (!Path.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        var (bytes, complete) = FolderSize.Measure(path, Limit, ct);
        return complete ? bytes : null;
    }

    private static List<string> StorePlaces(string family)
    {
        var folders = new PackageManager().FindPackagesForUser("", family).Where(p => p is { IsFramework: false, IsResourcePackage: false }).Select(p => p.InstalledPath).Where(p => !string.IsNullOrEmpty(p)).ToList();
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family);
        if (folders.Count > 0 && Directory.Exists(data)) folders.Add(data);
        return folders;
    }
}
