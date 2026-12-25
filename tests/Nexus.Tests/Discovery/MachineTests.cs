using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Windows.Discovery;

namespace Nexus.Tests.Discovery;

/// <summary>Reads the PC the tests run on. Expects only what every Windows 11 installation has.</summary>
[Trait("Category", "Machine")]
public sealed class MachineTests : IDisposable
{
    private readonly TestFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Every_source_reads_this_pc()
    {
        var sources = WindowsDiscovery.CreateSources();
        Assert.Equal(AppSources.All, sources.Aggregate(AppSources.None, (all, s) => all | s.Kind));
        foreach (var source in sources)
        {
            var found = Sta.Get(() => source.Scan(new ScanOptions(), default));
            Assert.All(found, c =>
            {
                Assert.Equal(source.Kind, c.Source);
                Assert.False(string.IsNullOrWhiteSpace(c.Name));
                Assert.True(c.EnrichOnly || c.Launch is not null, c.Name);
                Assert.False(c.Publisher?.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase) == true || c.Publisher?.StartsWith("CN=", StringComparison.Ordinal) == true, c.Publisher);
            });
        }
    }

    [Fact]
    public void Shell_lists_windows_own_apps()
    {
        var found = Sta.Get(() => new AppsFolderSource().Scan(new ScanOptions(), default));
        var settings = found.Single(c => c.Aumid?.StartsWith("windows.immersivecontrolpanel_", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Equal((LaunchKind.AppsFolder, settings.Aumid, EntryKind.App), (settings.Launch!.Kind, settings.Launch.Target, settings.Kind));
        Assert.NotNull(settings.PackageFamilyName);
        Assert.NotNull(settings.Version);
        Assert.NotNull(settings.Publisher);
    }

    [Fact]
    public void Knows_windowed_from_console_programs()
    {
        var system = Environment.SystemDirectory;
        var notepad = ExeInspector.Inspect(Path.Combine(system, "notepad.exe"))!;
        Assert.True(notepad is { IsGui: true, HasIcon: true, CompanyName: "Microsoft Corporation" });
        Assert.False(ExeInspector.Inspect(Path.Combine(system, "ipconfig.exe"))!.IsGui);
    }

    [Fact]
    public async Task Second_scan_of_an_unchanged_pc_is_answered_from_the_cache()
    {
        var paths = new NexusPaths(_folder.Folder("data"));
        var service = new CatalogService(paths, WindowsDiscovery.CreateSources(), new Categorizer(_ => BuiltInCategories.Other));
        var first = await service.RescanAsync(new ScanOptions());
        Assert.All(first.Reports, r => Assert.Null(r.Error));
        Assert.True(first.Catalog.Entries.Count > 20, $"{first.Catalog.Entries.Count} entries");
        Assert.Equal(first.Catalog.Entries.Count, first.Catalog.Entries.Select(e => e.Id).Distinct().Count());
        Assert.DoesNotContain(first.Catalog.Entries, e => !e.IsHelper && EntryClassifier.IsUninstallerFile(PathRules.FileName(e.TargetPath ?? "")));

        // Apps may update themselves between the scans, so only the sources that cannot have changed are checked.
        var second = await service.RescanAsync(new ScanOptions());
        Assert.True(second.Reports.Count(r => r.FromCache) >= 5, string.Join(", ", second.Reports));
        Assert.Empty(second.Removed);
    }
}
