using System.Diagnostics;
using Microsoft.Win32;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Nexus.Tests.Discovery;
using Nexus.Windows.Uninstalling;

namespace Nexus.Tests.WindowsModule;

/// <summary>The real thing, in a PC made of one temporary folder and one key of its own below HKEY_CURRENT_USER\Software.</summary>
public sealed class ForceUninstallerTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly string _root, _key = $"NexusTests-{Guid.NewGuid():N}";
    private readonly List<string> _binned = [];
    private readonly UninstallPlaces _places;
    private readonly ForceUninstaller _uninstaller;
    private readonly string _exe, _app, _record, _run;
    private readonly AppEntry _entry;

    public ForceUninstallerTests()
    {
        _root = new PcView().LongPath(_folder.Path); // build machines hand out "RUNNER~1"
        var key = @"HKEY_CURRENT_USER\Software\" + _key;
        _places = new UninstallPlaces
        {
            Folders = new ProtectedPlaces { ProgramRoots = [Dir("Program Files")], DataRoots = [Dir("Roaming")], Sealed = [Dir("Backups")], Personal = [Dir("Documents")] },
            Registry = new RegistryPlaces { Uninstall = [key + @"\Uninstall"], AppPaths = [key + @"\App Paths"], Run = [key + @"\Run"], Software = key + @"\Software" },
            ShortcutFolders = [Dir("Start Menu")],
            BackupFolder = Path.Combine(_root, "Backups"),
        };
        _uninstaller = new ForceUninstaller(_places, _ => throw new InvalidOperationException("Tests never ask for administrator rights."));

        _app = Path.Combine(_root, "Program Files", "Super App");
        _exe = Path.Combine(_app, "super.exe");
        _folder.File(@"Program Files\Super App\super.exe");
        _folder.File(@"Roaming\Super App\settings.json");
        _folder.File(@"Documents\thesis.txt");
        _folder.Link(@"Start Menu\Super App", _exe);
        _record = key + @"\Uninstall\SuperApp";
        _run = key + @"\Run";
        Set(@"Uninstall\SuperApp", "DisplayName", "Super App");
        Set(@"Uninstall\SuperApp", "InstallLocation", _app);
        Set(@"Uninstall\SuperApp", "UninstallString", $"\"{_app}\\gone.exe\"");
        Set("Run", "Super", $"\"{_exe}\" --hidden");
        Set("Run", "Other", "\"C:\\Other\\other.exe\"");
        Set(@"Software\Super App", "Theme", "dark");
        _entry = new AppEntry { Id = "super", Name = "Super App", Launch = new LaunchSpec(LaunchKind.ShellItem, _exe), TargetPath = _exe, Sources = AppSources.StartMenu, OriginPaths = [Path.Combine(_root, "Start Menu", "Super App.lnk")] };
    }

    private string Dir(string name) { _folder.Folder(name); return Path.Combine(_root, name); }

    private void Set(string path, string name, string value) { using var key = Registry.CurrentUser.CreateSubKey($@"Software\{_key}\{path}"); key.SetValue(name, value); }

    private object? Get(string path, string name) { using var key = Registry.CurrentUser.OpenSubKey($@"Software\{_key}\{path}"); return key?.GetValue(name); }

    private async Task<RemovalReport> RemoveAsync(UninstallPlan plan, IReadOnlyList<Leftover> chosen)
    {
        var report = await _uninstaller.RemoveAsync(plan, chosen, attended: false);
        _binned.AddRange(report.Items.Select(i => i.InBin).OfType<string>());
        return report;
    }

    [Fact]
    public async Task Ticked_things_go_to_the_bin_and_the_rest_stays()
    {
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        Assert.Null(plan.Command);
        var left = await _uninstaller.LeftoversAsync(plan);
        Assert.Equal([LeftoverKind.InstallFolder, LeftoverKind.Shortcut, LeftoverKind.UninstallRecord, LeftoverKind.RunEntry], left.Items.Where(i => i.Ticked).Select(i => i.Kind));
        Assert.Equal([LeftoverKind.DataFolder, LeftoverKind.SoftwareKey], left.Items.Where(i => !i.Ticked).Select(i => i.Kind));

        var report = await RemoveAsync(plan, [.. left.Items.Where(i => i.Ticked)]);

        Assert.All(report.Items, i => Assert.Null(i.Error));
        Assert.False(Directory.Exists(_app));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "Start Menu")));
        Assert.True(File.Exists(Path.Combine(_root, "Roaming", "Super App", "settings.json")));
        Assert.True(File.Exists(Path.Combine(_root, "Documents", "thesis.txt")));
        Assert.Null(Get(@"Uninstall\SuperApp", "DisplayName"));
        Assert.Null(Get("Run", "Super"));
        Assert.NotNull(Get("Run", "Other"));
        Assert.Equal("dark", Get(@"Software\Super App", "Theme"));

        // In the Recycle Bin, not gone.
        var bin = report.Items.First(i => i.Item.Kind == LeftoverKind.InstallFolder).InBin;
        Assert.Contains("$Recycle.Bin", bin, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(bin!, "super.exe")));

        // And the backup puts the registry back.
        Assert.StartsWith(Path.Combine(_root, "Backups", "Super App "), report.BackupFolder, StringComparison.Ordinal);
        foreach (var file in Directory.GetFiles(report.BackupFolder!)) Import(file);
        Assert.Equal("Super App", Get(@"Uninstall\SuperApp", "DisplayName"));
        Assert.Equal($"\"{_exe}\" --hidden", Get("Run", "Super"));
    }

    [Fact]
    public async Task What_changed_since_the_list_was_made_is_left_alone()
    {
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        var left = await _uninstaller.LeftoversAsync(plan);
        // Another program moves in while the dialog is open.
        _folder.File(@"Program Files\Super App\Guest\guest.exe");
        Set(@"Uninstall\Guest", "DisplayName", "Guest");
        Set(@"Uninstall\Guest", "InstallLocation", Path.Combine(_app, "Guest"));

        var report = await RemoveAsync(plan, [.. left.Items.Where(i => i.Kind is LeftoverKind.InstallFolder or LeftoverKind.UninstallRecord)]);

        Assert.All(report.Items, i => Assert.NotNull(i.Error));
        Assert.True(File.Exists(_exe));
        Assert.NotNull(Get(@"Uninstall\SuperApp", "DisplayName"));
        Assert.Null(report.BackupFolder);
    }

    [Fact]
    public async Task Things_that_were_never_offered_are_refused()
    {
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        var report = await RemoveAsync(plan, [new(LeftoverKind.InstallFolder, Path.Combine(_root, "Documents")), new(LeftoverKind.DataFolder, Path.Combine(_root, "Roaming")), new(LeftoverKind.RunEntry, _run, "Other"), new(LeftoverKind.Shortcut, Path.Combine(_root, "Documents", "thesis.txt"))]);
        Assert.All(report.Items, i => Assert.NotNull(i.Error));
        Assert.True(File.Exists(Path.Combine(_root, "Documents", "thesis.txt")));
        Assert.NotNull(Get("Run", "Other"));
    }

    [Fact]
    public async Task A_junction_is_never_followed()
    {
        Directory.Move(_app, Path.Combine(_root, "Documents", "Elsewhere"));
        await Command("cmd.exe", $"/c mklink /J \"{_app}\" \"{Path.Combine(_root, "Documents", "Elsewhere")}\"");
        Assert.True(File.Exists(_exe));
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        Assert.DoesNotContain((await _uninstaller.LeftoversAsync(plan)).Items, i => i.Kind == LeftoverKind.InstallFolder);
        Assert.Single((await RemoveAsync(plan, [new(LeftoverKind.InstallFolder, _app)])).Items, i => i.Error is not null);
        Assert.True(File.Exists(Path.Combine(_root, "Documents", "Elsewhere", "super.exe")));
        Directory.Delete(_app); // only the link
    }

    [Fact]
    public async Task A_file_in_use_keeps_the_folder_and_its_record()
    {
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        var left = await _uninstaller.LeftoversAsync(plan);
        using (new FileStream(_exe, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var report = await RemoveAsync(plan, [.. left.Items.Where(i => i.Kind is LeftoverKind.InstallFolder or LeftoverKind.UninstallRecord)]);
            Assert.All(report.Items, i => Assert.NotNull(i.Error));
        }
        Assert.True(File.Exists(_exe));
        Assert.NotNull(Get(@"Uninstall\SuperApp", "DisplayName"));
    }

    [Fact]
    public async Task Entries_stay_with_a_folder_that_could_not_be_removed()
    {
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        var left = await _uninstaller.LeftoversAsync(plan);
        using (new FileStream(_exe, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.All((await RemoveAsync(plan, [.. left.Items.Where(i => i.Kind is LeftoverKind.InstallFolder or LeftoverKind.RunEntry)])).Items, i => Assert.NotNull(i.Error));
        Assert.NotNull(Get("Run", "Super"));
    }

    [Fact]
    public void What_cannot_be_told_counts_as_there()
    {
        var pc = new PcView();
        Assert.True(pc.Exists(_exe));
        Assert.False(pc.Exists(Path.Combine(_app, "gone.exe")));
        Assert.False(pc.Exists(Path.Combine(_app, "gone", "gone.exe")));
        Assert.True(pc.Exists(Path.Combine(_app, new string('x', 300)))); // Windows answers neither yes nor no
    }

    [Fact]
    public void Everything_is_checked_again_when_Windows_is_about_to_remove_it()
    {
        // Between handing it over and removing it lies the question for administrator rights, and with it any amount of time.
        string first = _folder.File(@"Program Files\one.txt"), second = _folder.File(@"Program Files\two.txt");
        var asked = 0;
        RecycleResult? result = null;
        var thread = new Thread(() => result = Recycler.Recycle([first, second], path => path.EndsWith("one.txt", StringComparison.Ordinal) && ++asked > 1 ? "it changed" : null, 0, attended: false));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        _binned.AddRange(result!.Removed.Values.OfType<string>());
        Assert.True(File.Exists(first));
        Assert.Equal("it changed", result.Failed[first]);
        Assert.False(File.Exists(second));
    }

    [Fact]
    public async Task A_link_inside_the_folder_goes_without_what_it_leads_to()
    {
        await Command("cmd.exe", $"/c mklink /J \"{Path.Combine(_app, "linked")}\" \"{Path.Combine(_root, "Documents")}\"");
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        var report = await RemoveAsync(plan, [new(LeftoverKind.InstallFolder, _app)]);
        Assert.Null(Assert.Single(report.Items).Error);
        Assert.False(Directory.Exists(_app));
        Assert.True(File.Exists(Path.Combine(_root, "Documents", "thesis.txt")));
        Directory.Delete(Path.Combine(report.Items[0].InBin!, "linked")); // only the link, before the bin is cleaned
    }

    [Fact]
    public async Task Programs_in_the_folder_are_found_and_closed()
    {
        var program = Path.Combine(_app, "worker.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), program);
        using var inside = Process.Start(new ProcessStartInfo(program, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        using var outside = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            Leftover[] chosen = [new(LeftoverKind.InstallFolder, _app)];
            Assert.Equal((inside.Id, "worker"), Assert.Single(await _uninstaller.RunningAsync(chosen)) is var found ? (found.Id, found.Name) : default);
            Assert.Empty(await _uninstaller.CloseAsync(chosen, TimeSpan.FromMilliseconds(300)));
            Assert.True(inside.HasExited);
            Assert.False(outside.HasExited);
        }
        finally
        {
            if (!inside.HasExited) inside.Kill();
            outside.Kill();
        }
    }

    [Fact]
    public void Entries_of_the_whole_pc_are_removed_in_one_import()
    {
        string? text = null;
        var remover = new RegistryRemover(_places.Registry, file => { text = File.ReadAllText(file); Import(file); return true; }) { NeedsAdmin = _ => true };
        Leftover[] items = [new(LeftoverKind.UninstallRecord, _record), new(LeftoverKind.RunEntry, _run, "Super")];
        var result = remover.Remove(items, Path.Combine(_root, "Backups", "one"));
        Assert.All(items, i => Assert.Null(result[i]));
        Assert.Contains($"[-{_record}]", text, StringComparison.Ordinal);
        Assert.Null(Get(@"Uninstall\SuperApp", "DisplayName"));
        Assert.NotNull(Get("Run", "Other"));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_root, "Backups", "one")).Length);
    }

    [Fact]
    public void Refused_rights_leave_the_entries_where_they_are()
    {
        var remover = new RegistryRemover(_places.Registry, _ => false) { NeedsAdmin = _ => true };
        Leftover item = new(LeftoverKind.UninstallRecord, _record);
        Assert.Equal("administrator rights were not given", remover.Remove([item], Path.Combine(_root, "Backups", "two"))[item]);
        Assert.NotNull(Get(@"Uninstall\SuperApp", "DisplayName"));
    }

    [Fact]
    public void Without_a_backup_nothing_is_removed()
    {
        _folder.File(@"Backups\blocked"); // a file where the folder should go
        Leftover item = new(LeftoverKind.UninstallRecord, _record);
        Assert.Equal("it could not be saved first", new RegistryRemover(_places.Registry, _ => true).Remove([item], Path.Combine(_root, "Backups", "blocked"))[item]);
        Assert.NotNull(Get(@"Uninstall\SuperApp", "DisplayName"));
    }

    [Fact]
    public void Sizes_are_added_up_and_can_be_cut_short()
    {
        _folder.File(@"Program Files\Super App\more\data.bin", new string('x', 1000));
        Assert.Equal((1001, true), FolderSize.Measure(_app, TimeSpan.FromSeconds(10)));
        Assert.False(FolderSize.Measure(_app, TimeSpan.FromSeconds(-1)).Complete);
    }

    [Fact]
    public async Task What_it_took_up_is_measured_before_and_after()
    {
        _folder.File(@"Program Files\Super App\data.bin", new string('x', 5000));
        _folder.File(@"Program Files\Super App\more.bin", new string('x', 3000));
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        var meter = await SpaceMeter.StartAsync(_uninstaller, plan, default);
        File.Delete(Path.Combine(_app, "data.bin")); // its own uninstaller
        var left = await _uninstaller.LeftoversAsync(plan);
        var shortcut = new FileInfo(left.Items.First(i => i.Kind == LeftoverKind.Shortcut).Path).Length;
        var report = await RemoveAsync(plan, [.. left.Items.Where(i => i.Ticked)]);

        Assert.Equal(new Reclaimed(8001 + shortcut, 3001 + shortcut), await meter!.FinishAsync(report.Items));
    }

    [Fact]
    public async Task What_is_not_measured_in_time_stays_unknown()
    {
        var plan = await _uninstaller.PlanAsync(_entry, "Super App", [_entry]);
        Assert.Null(await SpaceMeter.StartAsync(_uninstaller, plan, new CancellationToken(canceled: true)));
        // The program lies where NaRa does not look.
        Assert.Null(await SpaceMeter.StartAsync(_uninstaller, plan with { Folder = null, FolderNote = "it belongs to Windows" }, default));
    }

    [Fact]
    public void Files_that_are_only_in_the_cloud_take_no_room()
    {
        _folder.File(@"Program Files\Super App\cloud.bin", new string('x', 1000));
        File.SetAttributes(Path.Combine(_app, "cloud.bin"), FileAttributes.Offline);
        Assert.Equal((1, true), FolderSize.Measure(_app, TimeSpan.FromSeconds(10)));
    }

    private static void Import(string file) => Command("reg.exe", $"import \"{file}\" /reg:64").GetAwaiter().GetResult();

    private static async Task Command(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { CreateNoWindow = true, UseShellExecute = false })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\" + _key, throwOnMissingSubKey: false);
        // Take back out of the Recycle Bin exactly what these tests put there: the item, and Windows' note about it.
        foreach (var item in _binned.Where(b => Path.GetFileName(b).StartsWith("$R", StringComparison.OrdinalIgnoreCase)))
        {
            if (Directory.Exists(item)) Directory.Delete(item, recursive: true);
            else File.Delete(item);
            File.Delete(Path.Combine(Path.GetDirectoryName(item)!, "$I" + Path.GetFileName(item)[2..]));
        }
        _folder.Dispose();
    }
}
