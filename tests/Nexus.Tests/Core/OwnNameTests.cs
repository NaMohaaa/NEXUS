using Nexus.Core;

namespace Nexus.Tests.CoreServices;

public sealed class OwnNameTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Theory]
    [InlineData(@"C:\Programs\NaRa\NaRa.exe", true)]
    [InlineData("nexus.EXE", true)]
    [InlineData("NEXUS.dll", false)]
    [InlineData("NexusMods.exe", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Both_names_are_its_own(string? file, bool expected) => Assert.Equal(expected, OwnName.IsProgram(file));

    [Fact]
    public void A_foreign_Nexus_exe_is_not_its_own()
    {
        Assert.True(OwnName.IsOwnProgram(@"C:\not\there\NEXUS.exe"));
        // Microsoft made this one, whatever it is called.
        var foreign = In("Nexus.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), foreign);
        Assert.False(OwnName.IsOwnProgram(foreign));
        Assert.True(OwnName.IsProgram(foreign));
    }

    [Fact]
    public void A_new_user_gets_a_folder_with_the_new_name() => Assert.Equal(In("NaRa"), Find());

    [Fact]
    public void Whoever_used_NEXUS_keeps_that_folder()
    {
        Put("NEXUS");
        Assert.Equal(In("NEXUS"), Find());
        // An empty new folder changes nothing.
        Directory.CreateDirectory(In("NaRa"));
        Assert.Equal(In("NEXUS"), Find());
    }

    [Fact]
    public void The_new_folder_wins_once_it_is_in_use()
    {
        Put("NEXUS");
        Put("NaRa");
        Assert.Equal(In("NaRa"), Find());
    }

    [Fact]
    public void Another_program_called_Nexus_is_left_alone()
    {
        Directory.CreateDirectory(Path.Combine(In("NEXUS"), "logs"));
        foreach (var file in (string[])["settings.json", "library.json"]) File.WriteAllText(Path.Combine(In("NEXUS"), file), "{}");
        Assert.Equal(In("NaRa"), Find());
    }

    private string In(string name) => Path.Combine(_data.Folder, name);
    private string Find() => NexusPaths.OwnFolder(_data.Folder, 2, NexusPaths.DataMarks);

    private void Put(string name)
    {
        Directory.CreateDirectory(In(name));
        foreach (var file in (string[])["settings.json", "catalog.json", "scan-cache.json"]) File.WriteAllText(Path.Combine(In(name), file), "{}");
    }
}
