using Nexus.Core;

namespace Nexus.Tests.CoreServices;

public sealed class LogTests : IDisposable
{
    private readonly TestData _data = new();
    public void Dispose() => _data.Dispose();

    [Fact]
    public void An_error_that_repeats_for_weeks_does_not_fill_the_disk()
    {
        var file = Path.Combine(_data.Folder, "nexus.log");
        var line = new string('x', 64 * 1024);
        for (var i = 0; i < 40; i++) Log.Append(file, line);
        var logs = Directory.GetFiles(_data.Folder, "nexus*.log");
        Assert.Equal(["nexus.log", "nexus.old.log"], logs.Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.All(logs, f => Assert.InRange(new FileInfo(f).Length, 1, 640 * 1024));
    }
}
