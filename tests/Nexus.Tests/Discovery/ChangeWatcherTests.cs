using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Discovery;

namespace Nexus.Tests.Discovery;

public sealed class ChangeWatcherTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private readonly TestFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    // ---- Debouncing ----------------------------------------------------------------------------------

    [Fact]
    public async Task Burst_becomes_one_event_with_all_sources()
    {
        var events = new Events();
        // Long enough that a busy PC does not pause for as long between two signals: that would rightly be two events.
        var quiet = TimeSpan.FromSeconds(1.5);
        using var debouncer = new Debouncer(quiet, TimeSpan.FromSeconds(30), events.Add);
        for (var i = 0; i < 20; i++)
        {
            debouncer.Signal(i % 2 == 0 ? AppSources.StartMenu : AppSources.Registry);
            await Task.Delay(5);
        }
        Assert.Equal(AppSources.StartMenu | AppSources.Registry, await events.Next(Patience));
        await Task.Delay(quiet + TimeSpan.FromSeconds(0.5));
        Assert.Equal(1, events.Count);
    }

    [Fact]
    public async Task Endless_changes_are_reported_in_between()
    {
        var events = new Events();
        using var debouncer = new Debouncer(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(300), events.Add);
        using var stop = new CancellationTokenSource();
        var noise = Task.Run(async () => { while (!stop.IsCancellationRequested) { debouncer.Signal(AppSources.Desktop); await Task.Delay(20); } });
        await events.Next(Patience); // would never come if only silence counted
        await events.Next(Patience);
        stop.Cancel();
        await noise;
    }

    [Fact]
    public async Task Reset_and_dispose_swallow_what_is_pending()
    {
        var events = new Events();
        using (var debouncer = new Debouncer(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1), events.Add))
        {
            debouncer.Signal(AppSources.Desktop);
            debouncer.Reset();
            await Task.Delay(200);
            debouncer.Signal(AppSources.Desktop);
        }
        await Task.Delay(200);
        Assert.Equal(0, events.Count);
    }

    // ---- Folders -------------------------------------------------------------------------------------

    [Fact]
    public async Task Shortcut_created_renamed_and_deleted_is_noticed()
    {
        var events = new Events();
        using var watch = new FolderWatch(_folder.Path, recurse: true, AppSources.StartMenu, events.Add);
        _folder.File(@"sub\App.lnk");
        Assert.Equal(AppSources.StartMenu, await events.Next(Patience));
        await events.Settle();
        File.Move(_folder[@"sub\App.lnk"], _folder[@"sub\Renamed.lnk"]);
        await events.Next(Patience);
        await events.Settle();
        File.Delete(_folder[@"sub\Renamed.lnk"]);
        await events.Next(Patience);
    }

    [Fact]
    public async Task Changed_content_of_other_files_is_ignored()
    {
        var ini = _folder.File("desktop.ini");
        var events = new Events();
        using var watch = new FolderWatch(_folder.Path, recurse: false, AppSources.Desktop, events.Add);
        File.AppendAllText(ini, "more");
        await Task.Delay(300);
        Assert.Equal(0, events.Count);
    }

    [Fact]
    public async Task Program_folders_only_report_folders()
    {
        var events = new Events();
        using var watch = new FolderWatch(_folder.Path, recurse: false, AppSources.ProgramFolders, events.Add, foldersOnly: true);
        _folder.File("file.exe");
        await Task.Delay(300);
        Assert.Equal(0, events.Count);
        _folder.Folder("New app");
        await events.Next(Patience);
    }

    [Fact]
    public async Task Folder_that_appears_later_is_picked_up()
    {
        var events = new Events();
        using var watch = new FolderWatch(_folder[@"later\deeper"], recurse: false, AppSources.Desktop, events.Add);
        _folder.Folder(@"later\deeper");
        await events.Next(Patience);
        await events.Settle();
        _folder.File(@"later\deeper\a.lnk");
        await events.Next(Patience);
    }

    [Fact]
    public async Task Deleted_and_recreated_folder_keeps_being_watched()
    {
        var target = _folder.Folder("shaky");
        var events = new Events();
        using var watch = new FolderWatch(target, recurse: false, AppSources.Desktop, events.Add);
        Directory.Delete(target);
        await events.Next(Patience);
        await events.Settle();
        Directory.CreateDirectory(target);
        await events.Next(Patience);
        await events.Settle();
        _folder.File(@"shaky\a.lnk");
        await events.Next(Patience);
    }

    [Fact]
    public void Folder_on_a_server_that_is_off_does_not_hold_up_the_caller()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        new FolderWatch(@"\\192.0.2.79\share\apps", recurse: false, AppSources.ProgramFolders, _ => { }).Dispose();
        Assert.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
    }

    // ---- Registry ------------------------------------------------------------------------------------

    [Fact]
    public async Task Registry_changes_are_noticed_again_and_again()
    {
        var name = @"Software\NEXUS-Test-" + Guid.NewGuid().ToString("N");
        using var writer = Registry.CurrentUser.CreateSubKey(name);
        try
        {
            var events = new Events();
            using (new RegistryWatch(Registry.CurrentUser.OpenSubKey(name)!, () => events.Add(AppSources.Registry)))
            {
                for (var i = 0; i < 3; i++)
                {
                    using (var app = writer.CreateSubKey("App" + i)) app.SetValue("DisplayName", "x");
                    await events.Next(Patience);
                    await events.Settle();
                }
                writer.DeleteSubKeyTree("App1");
                await events.Next(Patience);
                await events.Settle();
            }
            var count = events.Count;
            writer.SetValue("after", 1);
            await Task.Delay(300);
            Assert.Equal(count, events.Count);
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name, throwOnMissingSubKey: false); }
    }

    // ---- The whole thing -----------------------------------------------------------------------------

    [Fact]
    [Trait("Category", "Machine")]
    public async Task Saving_a_document_on_the_desktop_is_no_reason_to_scan()
    {
        var events = new Events();
        using var watcher = new ChangeWatcher(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(5));
        watcher.Changed += (_, sources) => { if (sources.HasFlag(AppSources.Desktop)) events.Add(sources); };
        watcher.Start(new ScanOptions { ShortcutArchive = _folder.Path }); // watched like the desktop
        File.Delete(_folder.File("~$letter.docx"));
        File.Move(_folder.File("letter.tmp"), _folder["letter.docx"]);
        await Task.Delay(400);
        Assert.Equal(0, events.Count);

        File.Move(_folder.File("tool.exe.crdownload"), _folder["tool.exe"]);
        await events.Next(Patience);
        await events.Settle();
        File.Move(_folder["tool.exe"], _folder["tool.old"]);
        await events.Next(Patience);
    }

    [Fact]
    [Trait("Category", "Machine")]
    public async Task Watches_the_folders_of_its_options_until_stopped()
    {
        var events = new Events();
        using var watcher = new ChangeWatcher(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(5));
        watcher.Changed += (_, _) => throw new InvalidOperationException("bad handler");
        watcher.Changed += (_, sources) => { if (sources.HasFlag(AppSources.ProgramFolders)) events.Add(sources); };
        var (first, second) = (_folder.Folder("first"), _folder.Folder("second"));
        watcher.Start(new ScanOptions { ExtraFolders = [first] });
        _folder.File(@"first\a.exe");
        await events.Next(Patience);

        watcher.Start(new ScanOptions { ExtraFolders = [second] });
        _folder.File(@"second\b.exe");
        await events.Next(Patience);

        watcher.Stop();
        await events.Settle();
        var count = events.Count;
        _folder.File(@"second\c.exe");
        await Task.Delay(400);
        Assert.Equal(count, events.Count);
        watcher.Dispose();
        watcher.Dispose();
    }

    private sealed class Events
    {
        private readonly System.Threading.Channels.Channel<AppSources> _channel = System.Threading.Channels.Channel.CreateUnbounded<AppSources>();
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Add(AppSources sources)
        {
            Interlocked.Increment(ref _count);
            _channel.Writer.TryWrite(sources);
        }

        public Task<AppSources> Next(TimeSpan patience) => _channel.Reader.ReadAsync().AsTask().WaitAsync(patience);

        /// <summary>One action can cause several notifications; wait until they have all arrived and forget them.</summary>
        public async Task Settle()
        {
            await Task.Delay(150);
            while (_channel.Reader.TryRead(out _)) { }
        }
    }
}
