using System.Buffers.Binary;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Windows.Discovery;

namespace Nexus.Tests.Discovery;

public sealed class ShortcutTests : IDisposable
{
    private readonly TestFolder _folder = new();
    public void Dispose() => _folder.Dispose();

    [Fact]
    public void Reads_everything_from_a_link_with_non_latin_names()
    {
        var exe = _folder.File(@"برنامج 日本語\تشغيل.exe");
        var link = _folder.Link("اختصار بالعربية 🎮", exe, l =>
        {
            l.SetArguments("--mode \"وضع خاص\" -x");
            l.SetWorkingDirectory(_folder.Path);
            l.SetDescription("وصف");
            l.SetIconLocation(exe, 3);
        });
        var info = Sta.Get(() => ShellLinkReader.Read(link))!;
        Assert.Equal(exe, info.Target, ignoreCase: true);
        Assert.Equal("--mode \"وضع خاص\" -x", info.Arguments);
        Assert.Equal(_folder.Path, info.WorkingDirectory);
        Assert.Equal("وصف", info.Description);
        Assert.Equal((exe, 3), (info.IconPath, info.IconIndex));
        Assert.Null(info.Uri);
        Assert.False(info.Advertised);
    }

    [Fact]
    public void Missing_target_is_still_reported()
    {
        var exe = _folder.File("gone.exe");
        var link = _folder.Link("gone", exe);
        File.Delete(exe);
        Assert.Equal(exe, Sta.Get(() => ShellLinkReader.Read(link))!.Target, ignoreCase: true);
    }

    [Fact]
    public void Expands_variables_in_targets()
    {
        var link = _folder.Link("cmd", @"%SystemRoot%\System32\cmd.exe");
        Assert.Equal(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\cmd.exe"), Sta.Get(() => ShellLinkReader.Read(link))!.Target, ignoreCase: true);
    }

    [Fact]
    public void Damaged_link_is_null_not_an_exception()
    {
        Assert.Null(Sta.Get(() => ShellLinkReader.Read(_folder.File("broken.lnk", "this is no shortcut"))));
        Assert.Null(Sta.Get(() => ShellLinkReader.Read(_folder["missing.lnk"])));
    }

    [Theory]
    [InlineData("[InternetShortcut]\nURL=steam://rungameid/381210\nIconFile=C:\\Steam\\a.ico\nIconIndex=2", "steam://rungameid/381210", @"C:\Steam\a.ico", 2)]
    [InlineData("[{000214A0-0000-0000-C000-000000000046}]\r\nProp3=19,2\r\n[internetshortcut]\r\nurl = https://example.com/?a=b\r\n", "https://example.com/?a=b", null, 0)]
    public void Reads_url_files(string text, string url, string? icon, int index) => Assert.Equal(new UrlFile(url, icon, index), UrlFile.Read(_folder.File("a.url", text)));

    [Theory]
    [InlineData("")]
    [InlineData("[Other]\nURL=https://example.com")]
    [InlineData("[InternetShortcut]\nURL=")]
    public void Url_file_without_url_is_null(string text) => Assert.Null(UrlFile.Read(_folder.File("a.url", text)));

    [Fact]
    public void Files_become_candidates()
    {
        var exe = _folder.File(@"App\tool.exe");
        _folder.Link(@"Tool", exe);
        _folder.File("Dead by Daylight.url", "[InternetShortcut]\nURL=steam://rungameid/381210");
        _folder.File("Site.url", "[InternetShortcut]\nURL=https://example.com");
        _folder.File("My Script.bat", "@echo off");
        _folder.File("notes.txt");
        _folder.File("Setup_1.2.exe");
        _folder.File("broken.lnk", "?");
        var found = Sta.Get(() => new ShortcutFolderSource(_folder.Path).Scan(new ScanOptions(), default)).Where(c => !c.OriginPath!.Contains(@"\App\")).ToDictionary(c => c.Name, c => c.Kind);
        Assert.Equal(new Dictionary<string, EntryKind>
        {
            ["Tool"] = EntryKind.App, ["Dead by Daylight"] = EntryKind.Game, ["Site"] = EntryKind.WebLink, ["My Script"] = EntryKind.App, ["Setup_1.2"] = EntryKind.Helper,
        }, found);
    }

    [Theory]
    [InlineData(@"\\192.0.2.77\share\tool.exe", EntryKind.App)]
    [InlineData(@"\\192.0.2.78\photos", EntryKind.Document)]
    public void Shortcut_to_a_server_that_is_off_is_read_without_asking_it(string target, EntryKind kind)
    {
        var link = _folder.LinkToServer("Server", target);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = Candidate(link);
        Assert.Equal((target, kind), (found?.TargetPath, found?.Kind));
        Assert.True(clock.ElapsedMilliseconds < 5000, $"{clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Shortcut_that_is_only_in_the_cloud_is_not_opened()
    {
        var link = _folder.Link("Cloud", _folder.File("target.exe"));
        File.SetAttributes(link, FileAttributes.Offline);
        var found = Candidate(link)!;
        Assert.True(found.IsUnread);
        Assert.Null(found.TargetPath);
        Assert.Equal(("Cloud", link), (found.Name, found.Launch!.Target));
    }

    private static AppCandidate? Candidate(string file) =>
        Sta.Get(() => ShortcutCandidates.Read(Assert.Single(FolderListing.Files(Path.GetDirectoryName(file), recurse: false, ".lnk")), AppSources.Desktop));

    [Fact]
    public void Folder_that_cannot_be_opened_does_not_hide_the_others()
    {
        var program = _folder.File(@"Vendor\Product\app.exe");
        // Archives made on other systems leave such names; without the prefix Windows looks for "Data" instead.
        var odd = @"\\?\" + _folder[@"Vendor\Data."];
        Directory.CreateDirectory(odd);
        try { Assert.Equal(program, Assert.Single(ExeFolderScanner.List(_folder["Vendor"], default)).Path); }
        finally { Directory.Delete(odd); }
    }

    [Fact]
    public void Manual_apps_follow_shortcuts_and_urls()
    {
        var exe = _folder.File("tool.exe");
        var link = _folder.Link("Tool", exe, l => l.SetArguments("-a"));
        var options = new ScanOptions
        {
            ManualApps = [new ManualApp { Id = "1", Name = "By link", Target = link }, new ManualApp { Id = "2", Name = "Game", Target = "steam://rungameid/5" }, new ManualApp { Id = "3", Name = "Uninstall me not", Target = exe, Arguments = "-b" }],
        };
        var source = new ManualSource();
        var found = Sta.Get(() => source.Scan(options, default));
        Assert.Equal(["manual:1", "manual:2", "manual:3"], found.Select(c => c.OriginPath));
        Assert.Equal((exe.ToLowerInvariant(), "-a", LaunchKind.ShellItem, link), (found[0].TargetPath!.ToLowerInvariant(), found[0].Arguments, found[0].Launch!.Kind, found[0].Launch!.Target));
        Assert.Equal((LaunchKind.Uri, EntryKind.Game), (found[1].Launch!.Kind, found[1].Kind));
        Assert.Equal(("-b", EntryKind.App), (found[2].Launch!.Arguments, found[2].Kind));

        var before = source.GetFingerprint(options, default);
        Assert.Equal(before, source.GetFingerprint(options, default));
        Assert.NotEqual(before, source.GetFingerprint(options with { ManualApps = [] }, default));
    }

    [Fact]
    public void Registry_values_are_taken_apart()
    {
        Assert.Equal((@"C:\App\app.exe", 0), RegistrySource.IconFile("\"C:\\App\\app.exe\",0"));
        Assert.Equal((@"C:\App\app.exe", -101), RegistrySource.IconFile(@"C:\App\app.exe,-101"));
        Assert.Equal((@"C:\App\app.ico", 0), RegistrySource.IconFile("C:/App/app.ico"));
        Assert.Equal((null, 0), RegistrySource.IconFile("  "));
        Assert.Equal(@"C:\Program Files\X\unins000.exe", RegistrySource.ProgramOf("\"C:\\Program Files\\X\\unins000.exe\" /SILENT"));
        Assert.Equal(@"C:\Program Files\X\unins000.exe", RegistrySource.ProgramOf(@"C:\Program Files\X\unins000.exe /SILENT"));
        Assert.Null(RegistrySource.ProgramOf("MsiExec.exe /X{1}"));
        Assert.Equal(new DateTime(2026, 7, 31), RegistrySource.Date("20260731")!.Value.Date);
        Assert.Null(RegistrySource.Date("31/07/2026"));
    }

    [Fact]
    public void Program_that_removes_the_app_is_not_offered_as_the_app()
    {
        var exe = _folder["fmclean.exe"];
        File.Copy(Path.Combine(Environment.SystemDirectory, "charmap.exe"), exe);
        RegistrySource.Record Record(string? uninstall) => new() { KeyPath = "x", Name = "Foto", IconPath = exe, UninstallCommand = uninstall };
        var source = new RegistrySource();

        Assert.NotNull(source.ToCandidate(Record($"\"{exe}\" /uninstall"), default).Launch); // the app itself removes itself
        var remover = source.ToCandidate(Record($"\"{exe}\""), default);
        Assert.Null(remover.Launch);
        Assert.True(remover.EnrichOnly);
        Assert.Equal(IdentityKeys.ExeKeys(exe, null).First(), remover.UninstallKey);

        Assert.Equal(IdentityKeys.ExeKeys(@"C:\X\clean.exe", "/a b").First(), RegistrySource.UninstallKey(@"C:\X\clean.exe /a b"));
        Assert.Null(RegistrySource.UninstallKey(@"C:\Qt\MaintenanceTool.exe"));
        Assert.Null(RegistrySource.UninstallKey("MsiExec.exe /X{1}"));
        Assert.Null(RegistrySource.UninstallKey(null));
    }

    [Fact]
    public void Url_file_in_the_code_page_of_the_pc_keeps_the_user_name()
    {
        const string text = "[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile=C:\\Users\\Jürgen\\a.ico\r\nIconIndex=2\r\n";
        var ansi = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(0)!;
        if (ansi.GetString(ansi.GetBytes(text)) != text) return; // a PC whose code page has no ü cannot have written this file
        foreach (var encoding in new[] { ansi, System.Text.Encoding.UTF8, System.Text.Encoding.Unicode })
        {
            var file = _folder["u.url"];
            File.WriteAllText(file, text, encoding);
            Assert.Equal(new UrlFile("https://example.com/", @"C:\Users\Jürgen\a.ico", 2), UrlFile.Read(file));
        }
    }

    // ---- Programs ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(2, true, true)]
    [InlineData(3, true, false)]
    [InlineData(2, false, true)]
    public void Reads_subsystem_and_icon_from_the_header(ushort subsystem, bool icon, bool is64)
    {
        var file = _folder["x.exe"];
        File.WriteAllBytes(file, Program(subsystem, icon, is64));
        Assert.Equal((subsystem == 2, icon), ExeInspector.ReadHeader(file));
        Assert.Equal(icon, ExeInspector.Inspect(file)!.HasIcon);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MZ")]
    [InlineData("this is text, and it is long enough to fill the sixty-four bytes of a DOS header")]
    public void Files_that_are_no_programs_are_null(string text) => Assert.Null(ExeInspector.Inspect(_folder.File("x.exe", text)));

    [Fact]
    public void Extra_folder_lists_portable_apps_and_one_program_per_sub_folder()
    {
        void Exe(string name, bool icon = true) => File.WriteAllBytes(_folder.File(name), Program(2, icon, is64: true));
        Exe("Portable One.exe");
        Exe("setup.exe");
        Exe(@"Big Tool\Big Tool.exe");
        Exe(@"Big Tool\helper.exe");
        Exe(@"Big Tool\unins000.exe");
        Exe(@"Deep\bin\x64\Deep.exe");
        _folder.File("Run me.bat");
        _folder.File("readme.txt");

        var source = new ProgramFoldersSource();
        var options = new ScanOptions { ExtraFolders = [_folder.Path] };
        var found = Sta.Get(() => source.Scan(options, default)).Where(c => c.OriginPath!.StartsWith(_folder.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(["Big Tool", "Deep", "Portable One", "Run me"], found.Select(c => c.Name).Order());

        var before = source.GetFingerprint(options, default);
        Assert.Equal(before, source.GetFingerprint(options, default));
        Exe(@"New\New.exe");
        Assert.NotEqual(before, source.GetFingerprint(options, default));
    }

    /// <summary>The smallest file with a DOS header, PE header, one section and a resource directory.</summary>
    private static byte[] Program(ushort subsystem, bool icon, bool is64)
    {
        var bytes = new byte[1024];
        void U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)value);
        void U32(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), (uint)value);
        U16(0, 0x5A4D);
        U32(60, 64);
        U32(64, 0x4550);
        var coff = 68;
        U16(coff, is64 ? 0x8664 : 0x14C);
        U16(coff + 2, 1); // one section
        var optionalSize = is64 ? 240 : 224;
        U16(coff + 16, optionalSize);
        var optional = coff + 20;
        U16(optional, is64 ? 0x20B : 0x10B);
        U16(optional + 68, subsystem);
        U32(optional + (is64 ? 112 : 96) + 16, 0x1000); // resource directory
        U32(optional + (is64 ? 112 : 96) + 20, 0x100);
        var section = optional + optionalSize;
        U32(section + 8, 0x100);
        U32(section + 12, 0x1000);
        U32(section + 16, 0x200);
        U32(section + 20, 512);
        U16(512 + 14, 2); // two resource types by id
        U32(512 + 16, 3);
        U32(512 + 24, icon ? 14 : 16);
        return bytes;
    }
}
