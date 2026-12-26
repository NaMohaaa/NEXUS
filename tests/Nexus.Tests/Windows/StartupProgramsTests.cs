using Nexus.Windows.Integration;

namespace Nexus.Tests.WindowsModule;

public sealed class StartupProgramsTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\Chat\\chat.exe\" --minimized", @"C:\Program Files\Chat\chat.exe", "--minimized")]
    [InlineData(@"C:\Program Files\Chat\chat.exe /start", @"C:\Program Files\Chat\chat.exe", "/start")]
    [InlineData(@"C:\Chat\chat.exe", @"C:\Chat\chat.exe", null)]
    [InlineData("something else", null, null)]
    public void Takes_a_command_apart(string command, string? path, string? arguments)
    {
        var program = StartupPrograms.FromCommand("key", "Chat", command, allowed: false);
        Assert.Equal((path, arguments, false), (program.Path, program.Arguments, program.IsAllowed));
    }

    [Fact]
    public void Reads_what_this_PC_starts()
    {
        var programs = StartupPrograms.Read();
        Assert.NotNull(programs);
        Assert.All(programs, p => Assert.NotEqual("", p.Key));
        Assert.Equal(programs.Count, programs.DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Count());
    }
}
