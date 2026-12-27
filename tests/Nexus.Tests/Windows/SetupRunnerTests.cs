using Nexus.Core.Updates;
using Nexus.Windows.Integration;

namespace Nexus.Tests.WindowsModule;

public sealed class SetupRunnerTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void The_setup_is_told_where_this_copy_is()
    {
        var start = SetupRunner.StartInfo(@"C:\Data\NaRa-Setup-1.2.0.exe", @"C:\My Programs\NaRa\");
        Assert.Equal(["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1", @"/DIR=C:\My Programs\NaRa"], start.ArgumentList);
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void Settings_of_the_runtime_are_not_passed_on()
    {
        const string name = "MICROSOFT_WINDOWSAPPRUNTIME_NEXUS_TEST";
        Environment.SetEnvironmentVariable(name, "x");
        try { Assert.False(SetupRunner.StartInfo("x.exe", @"C:\x").Environment.ContainsKey(name)); }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [Fact]
    public void Only_a_copy_with_an_uninstaller_was_installed()
    {
        Assert.False(SetupRunner.IsInstalled(_folder.Path));
        _folder.Write("unins000.exe");
        Assert.True(SetupRunner.IsInstalled(_folder.Path));
    }

    /// <summary>With a harmless program of Windows in place of the setup: it does not know the arguments and ends with an error.</summary>
    [Fact]
    public async Task A_file_that_is_locked_against_changes_can_still_be_started()
    {
        var copy = _folder.File("NaRa-Setup-1.2.0.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), copy);
        await using var locked = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.NotEqual(0, await SetupRunner.RunAsync(locked, _folder.Path).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    /// <summary>Whoever can write to the folder could lead it somewhere else between the check and the start.</summary>
    [Fact]
    public async Task The_checked_file_is_started_wherever_the_folder_leads()
    {
        string real = _folder.Folder("real"), evil = _folder.Folder("evil"), link = _folder.File("Updates");
        File.WriteAllText(Path.Combine(real, "setup.exe"), "checked");
        File.WriteAllText(Path.Combine(evil, "setup.exe"), "evil");
        LeadTo(real);
        await using var setup = new FileStream(Path.Combine(link, "setup.exe"), FileMode.Open, FileAccess.Read, FileShare.Read);
        Directory.Delete(link);
        LeadTo(evil);
        Assert.Equal("evil", File.ReadAllText(setup.Name));
        Assert.Equal("checked", File.ReadAllText(Disk.RealPath(setup.SafeFileHandle)!));
        Directory.Delete(link);

        void LeadTo(string folder)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, folder]) { CreateNoWindow = true })!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);
        }
    }

    [Fact]
    public void What_is_on_a_drive_that_is_not_there_is_not_gone()
    {
        Assert.False(Disk.IsGoneForGood(_folder.Path));
        Assert.True(Disk.IsGoneForGood(_folder.File("nothing.exe")));
        var free = Enumerable.Range('D', 23).Select(c => (char)c + ":\\").Except(DriveInfo.GetDrives().Select(d => d.Name)).Last();
        Assert.False(Disk.IsGoneForGood(free + @"Apps\app.exe"));
        Assert.False(Disk.IsGoneForGood(@"\\server.invalid\apps\app.exe"));
    }

    [Fact]
    public async Task What_windows_does_not_start_is_an_error_for_the_user()
    {
        await using var broken = new FileStream(_folder.Write("NaRa-Setup-1.2.0.exe", "not a program"), FileMode.Open, FileAccess.Read, FileShare.Read);
        await Assert.ThrowsAsync<UpdateException>(() => SetupRunner.RunAsync(broken, _folder.Path));
    }
}
