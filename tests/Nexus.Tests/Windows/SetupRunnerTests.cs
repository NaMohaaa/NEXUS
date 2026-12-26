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
        var start = SetupRunner.StartInfo(@"C:\Data\NEXUS-Setup-1.2.0.exe", @"C:\My Programs\NEXUS\");
        Assert.Equal(["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1", @"/DIR=C:\My Programs\NEXUS"], start.ArgumentList);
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
        var copy = _folder.File("NEXUS-Setup-1.2.0.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), copy);
        await using var locked = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.NotEqual(0, await SetupRunner.RunAsync(locked, _folder.Path).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task What_windows_does_not_start_is_an_error_for_the_user()
    {
        await using var broken = new FileStream(_folder.Write("NEXUS-Setup-1.2.0.exe", "not a program"), FileMode.Open, FileAccess.Read, FileShare.Read);
        await Assert.ThrowsAsync<UpdateException>(() => SetupRunner.RunAsync(broken, _folder.Path));
    }
}
