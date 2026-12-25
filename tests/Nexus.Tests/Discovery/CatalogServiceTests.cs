using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Tests.Discovery;

public sealed class CatalogServiceTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly NexusPaths _paths;
    private readonly FakeSource _start = new(AppSources.StartMenu);
    private readonly FakeSource _store = new(AppSources.AppsFolder);

    // The merger checks whether targets exist, so the pretended apps need files.
    private readonly string _a, _b;

    public CatalogServiceTests()
    {
        _paths = new NexusPaths(_folder.Folder("data"));
        (_a, _b) = (_folder.File(@"A\a.exe"), _folder.File(@"B\b.exe"));
        _start.OnScan = (_, _) => [App("A", _a)];
        _store.OnScan = (_, _) => [Find.Packaged("Store app", "Store_123!App")];
    }

    public void Dispose() => _folder.Dispose();

    private AppCandidate App(string name, string exe) => new()
    {
        Source = AppSources.StartMenu, Name = name, TargetPath = exe, OriginPath = _folder.File(name + ".lnk"), Launch = new LaunchSpec(LaunchKind.ShellItem, _folder[name + ".lnk"]),
    };

    private CatalogService Service(TimeSpan? timeout = null) =>
        new(_paths, [_start, _store], new Categorizer(_ => BuiltInCategories.Other)) { SourceTimeout = timeout ?? TimeSpan.FromSeconds(30) };

    private static readonly ScanOptions Options = new();

    [Fact]
    public async Task Scan_reports_what_it_found_and_remembers_it()
    {
        var service = Service();
        Assert.False(service.LoadCache());
        var change = await service.RescanAsync(Options);
        Assert.Equal(["A", "Store app"], change.Catalog.Entries.Select(e => e.Name));
        Assert.Equal(2, change.Added.Count);
        Assert.Equal([1, 1], change.Reports.Select(r => r.Found));
        Assert.Same(change.Catalog, service.Current);

        var next = Service();
        Assert.True(next.LoadCache());
        Assert.True(CatalogDiff.Identical(service.Current.Entries, next.Current.Entries));
    }

    [Fact]
    public async Task Unchanged_sources_are_not_scanned_again_even_after_a_restart()
    {
        await Service().RescanAsync(Options);
        var service = Service();
        service.LoadCache();
        var change = await service.RescanAsync(Options);
        Assert.False(change.HasChanges);
        Assert.All(change.Reports, r => Assert.True(r.FromCache));
        Assert.Equal((1, 1), (_start.Scans, _store.Scans));

        change = await service.RescanAsync(Options with { Force = true });
        Assert.All(change.Reports, r => Assert.False(r.FromCache));
        Assert.Equal((2, 2), (_start.Scans, _store.Scans));
    }

    [Fact]
    public async Task Only_the_changed_source_is_scanned()
    {
        var service = Service();
        await service.RescanAsync(Options);
        _start.Fingerprint = "other";
        _start.OnScan = (_, _) => [App("A", _a), App("B", _b)];
        var change = await service.RescanAsync(Options);
        Assert.Equal("B", Assert.Single(change.Added).Name);
        Assert.Equal((2, 1), (_start.Scans, _store.Scans));
    }

    [Fact]
    public async Task Source_without_fingerprint_is_always_scanned()
    {
        _start.Fingerprint = null;
        var service = Service();
        await service.RescanAsync(Options);
        await service.RescanAsync(Options);
        Assert.Equal((2, 1), (_start.Scans, _store.Scans));
    }

    [Fact]
    public async Task Nothing_is_written_when_nothing_changed()
    {
        var service = Service();
        await service.RescanAsync(Options);
        var entries = service.Current.Entries;
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_paths.Catalog, old);
        File.SetLastWriteTimeUtc(_paths.ScanCache, old);

        await service.RescanAsync(Options);
        Assert.Equal(old, File.GetLastWriteTimeUtc(_paths.Catalog));
        Assert.Equal(old, File.GetLastWriteTimeUtc(_paths.ScanCache));
        Assert.Same(entries, service.Current.Entries);
    }

    [Fact]
    public async Task Failing_source_keeps_its_apps_and_says_why()
    {
        var service = Service();
        await service.RescanAsync(Options);
        _start.Fingerprint = "changed";
        _start.OnScan = (_, _) => throw new InvalidOperationException("shell says no");
        var change = await service.RescanAsync(Options);
        Assert.False(change.HasChanges);
        Assert.Equal("shell says no", change.Reports.Single(r => r.Source == AppSources.StartMenu).Error);

        // It is asked again although its state looks the same as when it failed.
        _start.OnScan = (_, _) => [App("A", _a)];
        await service.RescanAsync(Options);
        Assert.Equal(3, _start.Scans);
    }

    [Fact]
    public async Task Failing_source_without_history_does_not_make_known_apps_vanish()
    {
        await Service().RescanAsync(Options);
        File.Delete(_paths.ScanCache);
        _start.OnScan = (_, _) => throw new InvalidOperationException("no");
        var service = Service();
        service.LoadCache();
        var change = await service.RescanAsync(Options);
        Assert.Empty(change.Removed);
        Assert.Contains(change.Catalog.Entries, e => e.Name == "A");
    }

    [Fact]
    public async Task Hanging_source_does_not_hold_up_the_scan()
    {
        using var release = new ManualResetEventSlim();
        _start.OnScan = (_, _) => { release.Wait(TimeSpan.FromSeconds(20)); return []; }; // ignores its token, like a stuck shell extension
        var service = Service(TimeSpan.FromMilliseconds(100));
        var change = await service.RescanAsync(Options).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("timed out", change.Reports.Single(r => r.Source == AppSources.StartMenu).Error);
        Assert.Equal("Store app", Assert.Single(change.Catalog.Entries).Name);
        release.Set();
    }

    [Fact]
    public async Task Disabled_source_contributes_nothing()
    {
        var service = Service();
        await service.RescanAsync(Options);
        var change = await service.RescanAsync(Options with { Enabled = AppSources.All & ~AppSources.StartMenu });
        Assert.Equal("A", Assert.Single(change.Removed).Name);
        Assert.DoesNotContain(change.Reports, r => r.Source == AppSources.StartMenu);

        // Back on: the old result is still valid and the app gets its id back.
        var id = change.Removed[0].Id;
        change = await service.RescanAsync(Options);
        Assert.Equal(id, Assert.Single(change.Added).Id);
        Assert.Equal(1, _start.Scans);
    }

    [Fact]
    public async Task Requests_during_a_scan_share_one_more_scan()
    {
        using var entered = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        _start.Fingerprint = null;
        _start.OnScan = (_, _) => { entered.Release(); release.Wait(TimeSpan.FromSeconds(20)); return [App("A", _a)]; };
        var service = Service();
        var first = service.RescanAsync(Options);
        Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(service.IsScanning);

        var more = Enumerable.Range(0, 10).Select(i => service.RescanAsync(Options with { Force = i == 3 })).ToList();
        release.Set();
        await first;
        var results = await Task.WhenAll(more);
        Assert.Equal(2, _start.Scans);
        Assert.Single(results.Distinct());
        Assert.Equal(2, _store.Scans); // one of them asked for a full scan, so the shared one is
        Assert.False(service.IsScanning);
    }

    [Fact]
    public async Task Cancelling_leaves_the_catalog_as_it_was()
    {
        var service = Service();
        await service.RescanAsync(Options);
        var before = service.Current;
        using var cancel = new CancellationTokenSource();
        using var entered = new SemaphoreSlim(0);
        _start.Fingerprint = "changed";
        _start.OnScan = (_, ct) => { entered.Release(); ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)); ct.ThrowIfCancellationRequested(); return []; };
        var scan = service.RescanAsync(Options, cancel.Token);
        await entered.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
        Assert.Same(before, service.Current);

        _start.OnScan = (_, _) => [App("A", _a)];
        var change = await service.RescanAsync(Options);
        Assert.False(change.HasChanges);
        Assert.False(service.IsScanning);
    }

    [Fact]
    public async Task One_caller_leaving_does_not_spoil_it_for_the_other()
    {
        using var entered = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        _start.OnScan = (_, _) => { entered.Release(); release.Wait(TimeSpan.FromSeconds(20)); return [App("A", _a)]; };
        var service = Service();
        var first = service.RescanAsync(Options);
        await entered.WaitAsync(TimeSpan.FromSeconds(10));
        using var cancel = new CancellationTokenSource();
        var impatient = service.RescanAsync(Options, cancel.Token);
        var patient = service.RescanAsync(Options);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => impatient);
        release.Set();
        Assert.Equal(2, (await patient).Catalog.Entries.Count);
        await first;
    }

    [Fact]
    public async Task Events_come_from_the_background_and_bad_handlers_are_contained()
    {
        var service = Service();
        var caller = Environment.CurrentManagedThreadId;
        var states = new List<bool>();
        CatalogChange? seen = null;
        var inline = false;
        var returned = false;
        service.ScanStateChanged += (_, _) => { inline |= !returned && Environment.CurrentManagedThreadId == caller; states.Add(service.IsScanning); };
        service.Scanned += (_, _) => throw new InvalidOperationException("bad handler");
        service.Scanned += (_, change) => seen = change;
        var scan = service.RescanAsync(Options);
        returned = true;
        var result = await scan;
        Assert.False(inline);
        Assert.Same(result, seen);
        Assert.Equal([true, false], states);
    }

    [Fact]
    public async Task Damaged_caches_are_ignored()
    {
        await Service().RescanAsync(Options);
        File.WriteAllText(_paths.Catalog, "{ \"entries\": [ {");
        File.WriteAllText(_paths.ScanCache, "not json");
        var service = Service();
        Assert.False(service.LoadCache());
        Assert.Equal(2, (await service.RescanAsync(Options)).Added.Count);
    }

    [Fact]
    public void Two_sources_of_one_kind_are_a_mistake() =>
        Assert.Throws<ArgumentException>(() => new CatalogService(_paths, [_start, new FakeSource(AppSources.StartMenu)], new Categorizer(_ => "")));

    // ---- End to end: real shortcuts in a real folder -----------------------------------------------

    [Fact]
    public async Task Installing_renaming_updating_and_removing_an_app()
    {
        var menu = _folder.Folder("menu");
        var source = new ShortcutFolderSource(menu);
        var service = new CatalogService(_paths, [source], new Categorizer(_ => BuiltInCategories.Other));
        Assert.Empty((await service.RescanAsync(Options)).Catalog.Entries);

        // Install.
        var exe = _folder.File(@"Vendor\1.0.0\tool.exe");
        var link = _folder.Link(@"menu\أداة Tool", exe);
        var change = await service.RescanAsync(Options);
        var installed = Assert.Single(change.Added);
        Assert.Equal("أداة Tool", installed.Name);
        Assert.Equal(new LaunchSpec(LaunchKind.ShellItem, link), installed.Launch);
        Assert.Equal(exe, installed.TargetPath, ignoreCase: true);

        // Nothing happened: nothing is read or reported.
        change = await service.RescanAsync(Options);
        Assert.False(change.HasChanges);
        Assert.True(Assert.Single(change.Reports).FromCache);

        // The user renames the shortcut.
        File.Move(link, _folder[@"menu\Better name.lnk"]);
        change = await service.RescanAsync(Options);
        var renamed = Assert.Single(change.Updated);
        Assert.Empty(change.Added);
        Assert.Empty(change.Removed);
        Assert.Equal(("Better name", installed.Id, installed.FirstSeen), (renamed.Name, renamed.Id, renamed.FirstSeen));

        // An update moves the program and rewrites the shortcut.
        var newExe = _folder.File(@"Vendor\2.0.0\tool.exe");
        File.Delete(exe);
        _folder.Link(@"menu\Better name", newExe);
        File.SetLastWriteTimeUtc(_folder[@"menu\Better name.lnk"], DateTime.UtcNow.AddMinutes(1)); // same size, maybe same tick
        change = await service.RescanAsync(Options);
        Assert.Equal(installed.Id, Assert.Single(change.Updated).Id);

        // Another app arrives; the first keeps its id across a restart of NEXUS.
        _folder.Link(@"menu\Other", _folder.File(@"Other\other.exe"));
        service = new CatalogService(_paths, [source], new Categorizer(_ => BuiltInCategories.Other));
        Assert.True(service.LoadCache());
        change = await service.RescanAsync(Options);
        Assert.Equal("Other", Assert.Single(change.Added).Name);
        Assert.Contains(change.Catalog.Entries, e => e.Id == installed.Id);

        // Uninstall leaves a dead shortcut behind: gone on the next scan although no shortcut changed.
        File.Delete(newExe);
        change = await service.RescanAsync(Options);
        Assert.Equal(installed.Id, Assert.Single(change.Removed).Id);
        Assert.Equal("Other", Assert.Single(change.Catalog.Entries).Name);

        // Installed again: the catalog has forgotten the id, but the keys are the ones the library re-attaches user data by.
        var removed = change.Removed[0];
        _folder.File(@"Vendor\2.0.0\tool.exe");
        change = await service.RescanAsync(Options);
        Assert.Equal(removed.Keys, Assert.Single(change.Added).Keys);
    }

    [Fact]
    public async Task App_moves_to_its_desktop_shortcut_when_the_start_menu_one_disappears()
    {
        var exe = _folder.File(@"Vendor\tool.exe");
        _folder.Folder("menu");
        _folder.Folder("desktop");
        var link = _folder.Link(@"menu\Tool", exe);
        var other = _folder.Link(@"desktop\Tool", exe);
        var service = new CatalogService(_paths, [new ShortcutFolderSource(_folder["menu"]), new ShortcutFolderSource(_folder["desktop"], AppSources.Desktop)], new Categorizer(_ => ""));
        var before = Assert.Single((await service.RescanAsync(Options)).Catalog.Entries);
        Assert.Equal(link, before.Launch.Target);

        File.Delete(link);
        var after = Assert.Single((await service.RescanAsync(Options)).Updated);
        Assert.Equal((before.Id, other), (after.Id, after.Launch.Target));
    }

    [Fact]
    public async Task Shortcut_that_is_in_use_is_read_as_soon_as_possible()
    {
        var exe = _folder.File(@"Vendor\tool.exe");
        _folder.Folder("menu");
        var link = _folder.Link(@"menu\Tool", exe);
        var service = new CatalogService(_paths, [new ShortcutFolderSource(_folder["menu"])], new Categorizer(_ => ""));
        string id;
        using (Lock()) id = Assert.Single((await service.RescanAsync(Options)).Catalog.Entries).Id;

        var read = Assert.Single((await service.RescanAsync(Options)).Catalog.Entries); // although the file looks the same
        Assert.Equal(id, read.Id);
        Assert.Equal(exe, read.TargetPath, ignoreCase: true);

        using (Lock()) Assert.False((await service.RescanAsync(Options with { Force = true })).HasChanges);

        FileStream Lock() => new(link, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task Folder_that_cannot_be_reached_keeps_its_apps()
    {
        const string share = @"\\localhost\nexus-no-such-share", exe = share + @"\Tool\tool.exe";
        var source = new FakeSource(AppSources.ProgramFolders) { OnScan = (_, _) => [Find.InFolder("Tool", exe, share + @"\Tool")] };
        var service = new CatalogService(_paths, [source], new Categorizer(_ => ""));
        var options = Options with { ExtraFolders = [share, _folder.Path] };
        Assert.Single((await service.RescanAsync(options)).Catalog.Entries);

        IReadOnlyList<string> asked = [];
        source.OnScan = (o, _) =>
        {
            asked = o.ExtraFolders;
            return [];
        };
        Assert.Single((await service.RescanAsync(options with { Force = true })).Catalog.Entries);
        Assert.Equal([_folder.Path], asked); // looking into the other one could take longer than a source may
        Assert.Empty((await service.RescanAsync(options with { ExtraFolders = [_folder.Path] })).Catalog.Entries); // the user has given up on it
    }
}
