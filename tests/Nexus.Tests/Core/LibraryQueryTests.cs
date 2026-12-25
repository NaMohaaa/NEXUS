using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Tests.CoreServices;

public sealed class LibraryQueryTests
{
    [Theory]
    [InlineData(@"C:\Users\x\AppData\Local\Programs\NEXUS\NEXUS.exe", "NEXUS", true)]
    [InlineData(@"D:\Tools\nexus.exe", "NEXUS", true)]
    [InlineData(@"C:\Games\Nexus.exe", "Some Studio", false)]
    [InlineData(@"C:\Program Files\Nexus Mods\Vortex\Vortex.exe", "NEXUS", false)]
    [InlineData(null, "NEXUS", false)]
    public void Only_NEXUS_itself_is_left_out(string? target, string publisher, bool expected)
    {
        var entry = TestData.Entry("a", "Nexus") with { TargetPath = target, Publisher = publisher };
        Assert.Equal(expected, LibraryQuery.IsNexus(entry));
    }
}
