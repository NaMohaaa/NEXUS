using Microsoft.Win32;
using Nexus.Windows.Integration;

namespace Nexus.Tests.WindowsModule;

public sealed class StartupManagerTests : IDisposable
{
    private const string Parent = @"Software\NEXUS-Tests";
    private readonly string _root = $@"{Parent}\{Guid.NewGuid():N}";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(Parent);
        if (parent is { SubKeyCount: 0 }) Registry.CurrentUser.DeleteSubKey(Parent, throwOnMissingSubKey: false);
    }

    private object? Value(string key)
    {
        using var opened = Registry.CurrentUser.OpenSubKey($@"{_root}\{key}");
        return opened?.GetValue("NEXUS");
    }

    private void Block(byte first)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{_root}\Explorer\StartupApproved\Run");
        key.SetValue("NEXUS", new byte[] { first, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, RegistryValueKind.Binary);
        key.SetValue("Other", new byte[] { 3 }, RegistryValueKind.Binary);
    }

    [Fact]
    public void Switches_on_and_off()
    {
        Assert.Equal(StartupState.Off, StartupManager.GetState(_root));
        Assert.True(StartupManager.SetEnabled(true, @"C:\Program Files\NEXUS\NEXUS.exe", "--minimized", _root));
        Assert.Equal("\"C:\\Program Files\\NEXUS\\NEXUS.exe\" --minimized", Value("Run"));
        Assert.Equal(StartupState.On, StartupManager.GetState(_root));
        Assert.True(StartupManager.SetEnabled(true, @"D:\NEXUS.exe", "", _root));
        Assert.Equal("\"D:\\NEXUS.exe\"", Value("Run"));
        Assert.True(StartupManager.SetEnabled(false, "", "", _root));
        Assert.Null(Value("Run"));
        Assert.Equal(StartupState.Off, StartupManager.GetState(_root));
        Assert.True(StartupManager.SetEnabled(false, "", "", _root));
    }

    [Theory]
    [InlineData(2, StartupState.On)]
    [InlineData(6, StartupState.On)]
    [InlineData(3, StartupState.BlockedInWindows)]
    [InlineData(7, StartupState.BlockedInWindows)]
    public void Respects_Task_Manager_until_switched_on_again(byte flag, StartupState expected)
    {
        StartupManager.SetEnabled(true, @"C:\NEXUS.exe", "", _root);
        Block(flag);
        Assert.Equal(expected, StartupManager.GetState(_root));
        Assert.True(StartupManager.SetEnabled(true, @"C:\NEXUS.exe", "", _root));
        Assert.Equal(StartupState.On, StartupManager.GetState(_root));
        using var approved = Registry.CurrentUser.OpenSubKey($@"{_root}\Explorer\StartupApproved\Run");
        Assert.NotNull(approved!.GetValue("Other"));
    }
}
