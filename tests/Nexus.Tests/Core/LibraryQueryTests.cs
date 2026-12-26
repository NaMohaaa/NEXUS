using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Tests.CoreServices;

public sealed class LibraryQueryTests
{
    [Theory]
    [InlineData(@"C:\Users\x\AppData\Local\Programs\NaRa\NaRa.exe", "NaMoha", true)]
    [InlineData(@"D:\Tools\nexus.exe", "namoha", true)]
    [InlineData(@"C:\Users\x\AppData\Local\Programs\NEXUS\NEXUS.exe", "NaMoha", true)]
    [InlineData(@"C:\Games\Nexus.exe", "Some Studio", false)]
    [InlineData(@"C:\Program Files\Nexus Mods\Vortex\Vortex.exe", "NaMoha", false)]
    [InlineData(null, "NaRa", false)]
    public void Only_NEXUS_itself_is_left_out(string? target, string publisher, bool expected)
    {
        var entry = TestData.Entry("a", "Nexus") with { TargetPath = target, Publisher = publisher };
        Assert.Equal(expected, LibraryQuery.IsNexus(entry));
    }
}
