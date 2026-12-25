using System.Text;
using Nexus.Core.Model;
using Nexus.Windows.Launching;

namespace Nexus.Tests.WindowsModule;

public sealed class AppLauncherTests : IDisposable
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    private readonly TempFolder _temp = new();
    private readonly AppLauncher _launcher;

    public AppLauncherTests() => _launcher = new AppLauncher(_temp.Folder("desktop")) { WindowState = 0 };

    public void Dispose() => _temp.Dispose();

    private static AppEntry Entry(LaunchSpec launch, string? target = null) => new() { Id = "t", Name = "Test app", Launch = launch, TargetPath = target };

    private static async Task<string> ReadWhenDone(string file)
    {
        // "done" is written last, so the file is complete once it is there.
        var text = "";
        Assert.True(await Wait.For(() =>
        {
            try
            {
                // File.ReadAllText would lock out the program that is still writing.
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                text = new StreamReader(stream).ReadToEnd();
                return text.Contains("done");
            }
            catch (IOException) { return false; }
        }), $"{file} was not written; got: {text}");
        return text;
    }

    [Fact]
    public async Task Starts_a_program_with_arguments_in_its_own_folder()
    {
        var output = _temp.File("out.txt");
        var result = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, Cmd, $"/c cd > \"{output}\" & echo done >> \"{output}\""));
        Assert.True(result.Ok, result.Error);
        Assert.Contains(Environment.SystemDirectory, await ReadWhenDone(output), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Starts_a_batch_file_in_the_requested_folder()
    {
        var elsewhere = _temp.Folder("work here");
        var script = _temp.Write("run me.bat", "@echo %~1> result.txt\r\n@echo done>> result.txt\r\n");
        var result = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, $"\"{script}\"", "\"hello world\"", elsewhere));
        Assert.True(result.Ok, result.Error);
        Assert.StartsWith("hello world", await ReadWhenDone(Path.Combine(elsewhere, "result.txt")));
    }

    [Fact]
    public async Task A_missing_start_folder_falls_back_to_the_folder_of_the_program()
    {
        var script = _temp.Write("here.bat", "@echo done> here.txt\r\n");
        var result = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, script, null, @"C:\No such folder\at all"));
        Assert.True(result.Ok, result.Error);
        await ReadWhenDone(_temp.File("here.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Variables_meant_for_NEXUS_do_not_leak(bool throughShortcut)
    {
        const string nexus = "NEXUS_LEAK_PROBE", dotnet = "DOTNET_LEAK_PROBE", other = "UNRELATED_PROBE";
        Environment.SetEnvironmentVariable(nexus, "1");
        Environment.SetEnvironmentVariable(dotnet, "1");
        Environment.SetEnvironmentVariable(other, "1");
        try
        {
            var output = _temp.File("env.txt");
            var script = _temp.Write("env.bat", "@set > env.txt\r\n@echo done>> env.txt\r\n");
            var target = script;
            if (throughShortcut)
            {
                target = _temp.File("env.lnk");
                await StaThread.Run("test", () => { ShellLinkFile.WriteToPath(target, script, null, _temp.Path, null, 0, null); return 0; });
            }
            var result = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, target));
            Assert.True(result.Ok, result.Error);
            var text = await ReadWhenDone(output);
            Assert.DoesNotContain(nexus + "=1", text);
            Assert.DoesNotContain(dotnet, text);
            // NEXUS itself keeps them.
            Assert.Equal("1", Environment.GetEnvironmentVariable(dotnet));
            Assert.Contains(other + "=1", text);
        }
        finally
        {
            Environment.SetEnvironmentVariable(nexus, null);
            Environment.SetEnvironmentVariable(dotnet, null);
            Environment.SetEnvironmentVariable(other, null);
        }
    }

    [Fact]
    public async Task Items_without_a_path_start_the_same_way()
    {
        // Stands in for an item of the Apps folder, which is started through its ID list as well.
        Environment.SetEnvironmentVariable("DOTNET_ITEM_PROBE", "1");
        try
        {
            var script = _temp.Write("item.bat", "@set > item.txt\r\n@echo arg=%~1 done>> item.txt\r\n");
            var error = await StaThread.Run("test", () =>
            {
                Assert.True(LaunchInterop.TryParse(script, out var pidl));
                try { return ShellExecutor.Execute(null, pidl, "\"a b\"", _temp.Path, asAdmin: false); }
                finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pidl); }
            });
            Assert.Equal(0, error);
            var text = await ReadWhenDone(_temp.File("item.txt"));
            Assert.Contains("arg=a b done", text);
            Assert.DoesNotContain("DOTNET_ITEM_PROBE", text);
        }
        finally { Environment.SetEnvironmentVariable("DOTNET_ITEM_PROBE", null); }
    }

    [Fact]
    public void Variables_the_user_configured_in_Windows_are_put_back()
    {
        var current = new Dictionary<string, string?> { ["DOTNET_ROOT"] = "nexus", ["NEXUS_DATA"] = "x", ["DOTNET_SAME"] = "same", ["PATH"] = "p" };
        var overrides = ChildEnvironment.Overrides(current, name => name switch { "DOTNET_ROOT" => @"C:\dotnet", "DOTNET_SAME" => "same", _ => null });
        Assert.Equal([new("DOTNET_ROOT", @"C:\dotnet"), new("NEXUS_DATA", null)], overrides.OrderBy(p => p.Key));
    }

    [Fact]
    public async Task Programs_get_the_environment_as_it_is_now()
    {
        // As if PATH had been changed by an installer, and the other variable set by someone, after NEXUS started.
        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", @"C:\Outdated");
        Environment.SetEnvironmentVariable("UNRELATED_PROBE_2", "1");
        try
        {
            var script = _temp.Write("path.bat", "@set > path.txt\r\n@echo done>> path.txt\r\n");
            var result = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, script));
            Assert.True(result.Ok, result.Error);
            var text = await ReadWhenDone(_temp.File("path.txt"));
            Assert.DoesNotContain(@"C:\Outdated", text);
            Assert.Contains(Environment.SystemDirectory, text.Split('\n').Single(l => l.StartsWith("PATH=", StringComparison.OrdinalIgnoreCase)), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("UNRELATED_PROBE_2=1", text);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            Environment.SetEnvironmentVariable("UNRELATED_PROBE_2", null);
        }
    }

    [Fact]
    public async Task Missing_programs_are_named()
    {
        var gone = _temp.File("gone.exe");
        var direct = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, gone));
        Assert.False(direct.Ok);
        Assert.Equal($"The program this entry points to no longer exists: {gone}", direct.Error);

        // A shortcut that still exists but whose program is gone names the program, not the shortcut.
        var link = _temp.File("gone.lnk");
        await StaThread.Run("test", () => { ShellLinkFile.WriteToPath(link, gone, null, null, null, 0, null); return 0; });
        var through = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, link));
        Assert.False(through.Ok);
        Assert.Equal($"The program this entry points to no longer exists: {gone}", through.Error);
    }

    [Fact]
    public async Task Files_that_are_not_programs_fail_with_a_sentence()
    {
        var fake = _temp.Write("fake.exe", "this is not a program");
        var broken = await _launcher.LaunchAsync(new(LaunchKind.ShellItem, fake));
        Assert.False(broken.Ok);
        Assert.Matches("^fake\\.exe (is damaged|was made for a different kind of PC)", broken.Error);

    }

    [Fact]
    public async Task An_app_that_left_the_Apps_folder_is_reported()
    {
        var desktop = await _launcher.LaunchAsync(new(LaunchKind.AppsFolder, "Nexus.Tests.NoSuchApp.42"));
        var packaged = await _launcher.LaunchAsync(new(LaunchKind.AppsFolder, "Nexus.NoSuchApp_8wekyb3d8bbwe!App"));
        Assert.All([desktop, packaged], r => Assert.StartsWith("This app is no longer installed", r.Error));
    }

    [Theory]
    [InlineData("not a uri")]
    [InlineData("C:\\Windows")]
    [InlineData("steam:")]
    [InlineData("1abc://x")]
    [InlineData("steam://run\r\nid")]
    public async Task Rejects_text_that_is_no_uri(string text)
    {
        var result = await _launcher.LaunchAsync(new(LaunchKind.Uri, text));
        Assert.False(result.Ok);
        Assert.Contains("is not an address", result.Error);
    }

    [Fact]
    public async Task Typed_Apps_folder_addresses_mean_the_app()
    {
        var result = await _launcher.LaunchAsync(new(LaunchKind.Uri, @"shell:AppsFolder\Nexus.NoSuchApp_8wekyb3d8bbwe!App"));
        Assert.StartsWith("This app is no longer installed", result.Error);
    }

    [Fact]
    public void Overlapping_launches_give_every_variable_back()
    {
        const string a = "DOTNET_GAP_A", b = "DOTNET_GAP_B";
        Environment.SetEnvironmentVariable(a, "1");
        Environment.SetEnvironmentVariable(b, "2");
        var first = WithheldVariables.Take([a]);
        var second = WithheldVariables.Take([a, b]);
        Assert.Null(Environment.GetEnvironmentVariable(a));
        first!.Dispose();
        first.Dispose();
        Assert.Null(Environment.GetEnvironmentVariable(b));
        second!.Dispose();
        Assert.Equal("1", Environment.GetEnvironmentVariable(a));
        Assert.Equal("2", Environment.GetEnvironmentVariable(b));
        Environment.SetEnvironmentVariable(a, null);
        Environment.SetEnvironmentVariable(b, null);
        Assert.Null(WithheldVariables.Take([]));
    }

    [Fact, Trait("Category", "Machine")]
    public async Task Creates_a_shortcut_to_a_Store_app()
    {
        const string id = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
        var entry = Entry(new(LaunchKind.AppsFolder, id));
        Assert.True((await _launcher.CreateDesktopShortcutAsync(entry, "Settings", entry.Launch)).Ok);
        var link = await StaThread.Run("test", () => ShellLinkFile.TryRead(_temp.File(@"desktop\Settings.lnk")));
        Assert.Equal(id, link!.TargetName);
    }

    [Fact]
    public async Task A_protocol_without_a_program_is_explained_instead_of_opening_the_Store()
    {
        var result = await _launcher.LaunchAsync(new(LaunchKind.Uri, "nexus-no-such-scheme://x"));
        Assert.False(result.Ok);
        Assert.StartsWith("No installed app handles nexus-no-such-scheme: links", result.Error);
    }

    [Theory]
    [InlineData(1223)]
    [InlineData(unchecked((int)0x800704C7))]
    [InlineData(unchecked((int)0x80270000))]
    public void Saying_no_to_UAC_is_not_an_error(int code) => Assert.Same(LaunchResult.UserCancelled, LaunchErrors.From(code, "x"));

    [Theory]
    [InlineData(5, "Windows blocked app.exe")]
    [InlineData(unchecked((int)0x80070005), "Windows blocked app.exe")]
    [InlineData(225, "Windows blocked app.exe")]
    [InlineData(1260, "Windows blocked app.exe")]
    [InlineData(740, "app.exe needs administrator rights")]
    [InlineData(1155, "No installed app can open app.exe")]
    [InlineData(99999, "app.exe did not start")]
    [InlineData(unchecked((int)0x8badf00d), "app.exe did not start")]
    public void Errors_read_like_sentences(int code, string start) => Assert.StartsWith(start, LaunchErrors.From(code, @"C:\x\app.exe").Error);

    [Fact]
    public async Task Knows_what_can_be_elevated()
    {
        bool Can(LaunchSpec launch, string? target = null) => _launcher.CanRunAsAdmin(Entry(launch, target));
        Assert.True(Can(new(LaunchKind.ShellItem, @"C:\a\b.exe")));
        Assert.True(Can(new(LaunchKind.ShellItem, @"C:\a\b.CMD")));
        Assert.True(Can(new(LaunchKind.ShellItem, @"C:\a\b.lnk"), @"C:\a\b.exe"));
        Assert.True(Can(new(LaunchKind.AppsFolder, "Some.Desktop.App"), @"C:\a\b.exe"));
        Assert.True(Can(new(LaunchKind.AppsFolder, @"{6D809377-6AF0-444B-8957-A3773F02200E}\7-Zip\7zFM.exe")));
        Assert.False(Can(new(LaunchKind.AppsFolder, "Some.Desktop.App")));
        Assert.False(Can(new(LaunchKind.Uri, "steam://run/1"), @"C:\a\b.exe"));
        Assert.False(Can(new(LaunchKind.ShellItem, @"C:\a\b.url")));
        Assert.False(Can(new(LaunchKind.ShellItem, @"C:\a\b.pdf")));

        var toExe = _temp.File("exe.lnk");
        var toText = _temp.File("text.lnk");
        await StaThread.Run("test", () =>
        {
            ShellLinkFile.WriteToPath(toExe, Cmd, null, null, null, 0, null);
            ShellLinkFile.WriteToPath(toText, _temp.Write("a.txt"), null, null, null, 0, null);
            return 0;
        });
        Assert.True(Can(new(LaunchKind.ShellItem, toExe)));
        Assert.False(Can(new(LaunchKind.ShellItem, toText)));
    }

    [Theory]
    [InlineData("""<Application Id="App" Executable="a.exe" EntryPoint="Windows.FullTrustApplication" />""", true)]
    [InlineData("""<Application Id="App" Executable="a.exe" uap10:RuntimeBehavior="packagedClassicApp" uap10:TrustLevel="mediumIL" />""", true)]
    [InlineData("""<Application Id="App" Executable="a.exe" uap10:RuntimeBehavior="packagedClassicApp" uap10:TrustLevel="appContainer" />""", false)]
    [InlineData("""<Application Id="App" Executable="a.exe" EntryPoint="Contoso.App" />""", false)]
    [InlineData("""<Application Id="Other" Executable="a.exe" EntryPoint="Windows.FullTrustApplication" />""", false)]
    public void Reads_the_trust_level_of_a_package(string application, bool expected)
    {
        var manifest = $"""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10">
              <Applications><Application Id="First" EntryPoint="x" />{application}</Applications>
            </Package>
            """;
        Assert.Equal(expected, PackagedApps.ReadFullTrust(new MemoryStream(Encoding.UTF8.GetBytes(manifest)), "App"));
    }

    [Theory]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", true)]
    [InlineData("windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", true)]
    [InlineData("308046B0AF4A39CB;PrivateBrowsingAUMID", false)]
    [InlineData("Brave._crx_abcdefghijklmnopabcdefghi", false)]
    [InlineData(@"{6D809377-6AF0-444B-8957-A3773F02200E}\7-Zip\7zFM.exe", false)]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe", false)]
    [InlineData(null, false)]
    public void Tells_packaged_ids_from_others(string? id, bool packaged) => Assert.Equal(packaged, PackagedApps.IsPackagedAumid(id));

    [Fact]
    public void Location_prefers_the_program_then_the_shortcut_then_the_folder()
    {
        var exe = _temp.Write("app.exe");
        var link = _temp.Write("app.lnk");
        var folder = _temp.Folder("install");
        var entry = Entry(new(LaunchKind.ShellItem, link), exe) with { InstallLocation = folder, OriginPaths = [@"HKLM\Software\X", link] };
        Assert.Equal(exe, AppLauncher.FindLocation(entry));
        Assert.Equal(link, AppLauncher.FindLocation(entry with { TargetPath = _temp.File("gone.exe") }));
        var game = Entry(new(LaunchKind.Uri, "steam://rungameid/1")) with { InstallLocation = folder };
        Assert.Equal(folder, AppLauncher.FindLocation(game));
        Assert.True(_launcher.CanOpenLocation(game));
        Assert.False(_launcher.CanOpenLocation(game with { InstallLocation = null, OriginPaths = [@"HKLM\Software\X"] }));
    }

    [Fact]
    public async Task Creates_a_shortcut_to_a_program_without_ever_overwriting()
    {
        var entry = Entry(new(LaunchKind.ShellItem, Cmd), Cmd);
        var spec = new LaunchSpec(LaunchKind.ShellItem, Cmd, "/c exit", _temp.Path);
        Assert.True((await _launcher.CreateDesktopShortcutAsync(entry, "My: app?", spec)).Ok);
        Assert.True((await _launcher.CreateDesktopShortcutAsync(entry, "My: app?", spec)).Ok);
        var files = Directory.GetFiles(_temp.File("desktop")).Select(Path.GetFileName).Order();
        Assert.Equal(["My app (2).lnk", "My app.lnk"], files);

        var link = await StaThread.Run("test", () => ShellLinkFile.TryRead(_temp.File(@"desktop\My app.lnk")));
        Assert.Equal(Cmd, link!.Path, ignoreCase: true);
        Assert.Equal("/c exit", link.Arguments);
        Assert.Equal(_temp.Path, link.WorkingDirectory);
    }

    [Fact]
    public async Task A_shortcut_made_from_a_shortcut_is_a_copy_or_carries_the_new_arguments()
    {
        var original = _temp.File("original.lnk");
        await StaThread.Run("test", () => { ShellLinkFile.WriteToPath(original, Cmd, "/c exit 3", _temp.Path, Cmd, 0, "hello"); return 0; });
        var entry = Entry(new(LaunchKind.ShellItem, original), Cmd);

        Assert.True((await _launcher.CreateDesktopShortcutAsync(entry, "Copy", entry.Launch)).Ok);
        Assert.Equal(await File.ReadAllBytesAsync(original), await File.ReadAllBytesAsync(_temp.File(@"desktop\Copy.lnk")));

        Assert.True((await _launcher.CreateDesktopShortcutAsync(entry, "Changed", entry.Launch with { Arguments = "/k" })).Ok);
        var link = await StaThread.Run("test", () => ShellLinkFile.TryRead(_temp.File(@"desktop\Changed.lnk")));
        Assert.Equal("/k", link!.Arguments);
        Assert.Equal(Cmd, link.Path, ignoreCase: true);
        Assert.Equal(_temp.Path, link.WorkingDirectory);
    }

    [Fact]
    public async Task A_shortcut_to_an_address_is_a_url_file()
    {
        var icon = _temp.Write("أيقونة.ico");
        var entry = Entry(new(LaunchKind.Uri, "steam://rungameid/381210")) with { IconPath = icon };
        Assert.True((await _launcher.CreateDesktopShortcutAsync(entry, "Dead by Daylight", entry.Launch)).Ok);
        var text = await File.ReadAllTextAsync(_temp.File(@"desktop\Dead by Daylight.url"));
        Assert.Contains("URL=steam://rungameid/381210", text);
        Assert.Contains($"IconFile={icon}", text);
    }

    [Fact]
    public async Task A_shortcut_to_something_gone_fails_and_creates_nothing()
    {
        var gone = _temp.File("gone.exe");
        var result = await _launcher.CreateDesktopShortcutAsync(Entry(new(LaunchKind.ShellItem, gone)), "Gone", new(LaunchKind.ShellItem, gone));
        Assert.False(result.Ok);
        Assert.Contains(gone, result.Error);
        Assert.Empty(Directory.GetFiles(_temp.File("desktop")));
    }

    [Theory]
    [InlineData("Plain", "Plain")]
    [InlineData("A/B\\C:D*E?F\"G<H>I|J", "A B C D E F G H I J")]
    [InlineData("  dots... ", "dots")]
    [InlineData("nul", "_nul")]
    [InlineData("COM1.app", "_COM1.app")]
    [InlineData("???", "Shortcut")]
    [InlineData("فوتوشوب", "فوتوشوب")]
    public void Names_become_valid_file_names(string name, string expected) => Assert.Equal(expected, ShortcutWriter.SafeName(name));

    [Fact]
    public void Long_names_are_cut_without_splitting_a_character()
    {
        var name = ShortcutWriter.SafeName(new string('a', 119) + "🎮🎮");
        Assert.Equal(new string('a', 119), name);
    }
}
