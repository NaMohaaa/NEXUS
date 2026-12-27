using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;

namespace Nexus.Tests.CoreServices;

/// <summary>A PC that exists only in memory: a set of paths, where a folder exists when something is in it.</summary>
internal sealed class FakePc : IPcView
{
    public readonly HashSet<string> Paths = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Real = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Long = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<string> Links = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders that cannot be listed.</summary>
    public readonly HashSet<string> Closed = new(StringComparer.OrdinalIgnoreCase);
    public string FixedDrives { get; set; } = "CD";

    public bool Exists(string path) => Paths.Any(p => PathRules.SamePath(p, path) || PathRules.IsUnder(p, path));
    public bool IsFile(string path) => Paths.Contains(path) && !Paths.Any(p => PathRules.IsUnder(p, path));
    public bool IsOnFixedDrive(string path) => FixedDrives.Contains(char.ToUpperInvariant(path[0]));
    public string LongPath(string path) => Long.FirstOrDefault(l => path.StartsWith(l.Key, StringComparison.OrdinalIgnoreCase)) is { Key: { } key, Value: var value } ? value + path[key.Length..] : path;
    public string? RealPath(string path) => Real.TryGetValue(path, out var real) ? real : path;
    public bool HasLink(string path) => Links.Any(l => PathRules.SamePath(l, path) || PathRules.IsUnder(path, l));
    public IReadOnlyList<string>? Folders(string path) => Closed.Contains(path) ? null : Children(Paths, path, foldersOnly: true);
    public IReadOnlyList<string> SubKeys(string key) => Children(Keys, key, foldersOnly: false);

    private static List<string> Children(IEnumerable<string> all, string parent, bool foldersOnly) =>
        [.. all.Where(p => p.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase)).Select(p => (Path: p, Cut: p.IndexOf('\\', parent.Length + 1)))
            .Where(p => p.Cut > 0 || !foldersOnly).Select(p => p.Cut > 0 ? p.Path[..p.Cut] : p.Path).Distinct(StringComparer.OrdinalIgnoreCase)];
}

internal static class UninstallWorld
{
    public const string Me = @"C:\Users\me", Local = Me + @"\AppData\Local", Roaming = Me + @"\AppData\Roaming", Files = @"C:\Program Files", Files86 = @"C:\Program Files (x86)";
    public const string Machine = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion", User = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion";

    public static readonly ProtectedPlaces Places = new()
    {
        ProgramRoots = [Files, Files86, Local + @"\Programs"],
        DataRoots = [Roaming, Local, Me + @"\AppData\LocalLow", @"C:\ProgramData"],
        Shared = [Files + @"\Common Files", @"D:\Games", @"D:\SteamLibrary\steamapps", @"D:\SteamLibrary\steamapps\common"],
        Sealed = [@"C:\Windows", Local + @"\Microsoft", Roaming + @"\Microsoft", Local + @"\Packages", Local + @"\Temp", Local + @"\NaRa", Local + @"\Programs\NaRa", Me + @"\Documents\NaRa"],
        Personal = [Me + @"\Desktop", Me + @"\Documents", Me + @"\OneDrive", @"D:\My Pictures"],
        Users = @"C:\Users", Profile = Me, AppData = Me + @"\AppData",
    };

    public static readonly RegistryPlaces Registry = new()
    {
        Uninstall = [Machine + @"\Uninstall", User + @"\Uninstall"],
        AppPaths = [Machine + @"\App Paths", User + @"\App Paths"],
        Run = [Machine + @"\Run", User + @"\Run"],
    };
}

public sealed class PathGuardTests
{
    private readonly FakePc _pc = new();

    [Theory]
    [InlineData(null), InlineData(""), InlineData("   "), InlineData("App"), InlineData(@"..\App"), InlineData(@"\App"), InlineData("C:"), InlineData("C:App")]
    [InlineData(@"\\server\share\App"), InlineData(@"\\?\UNC\server\share\App"), InlineData(@"\\.\C:\App"), InlineData(@"%ProgramFiles%\App"), InlineData(@"C:\%name%\App")]
    [InlineData(@"C:\Program Files\App\.."), InlineData(@"C:\Program Files\App\..\.."), InlineData(@"C:\Program Files\App\."), InlineData(@"C:\Program Files\App."), InlineData(@"C:\Program Files\App ")]
    [InlineData(@"C:\Program Files.\App"), InlineData(@"C:\Program Files \App"), InlineData(@"C:\Program Files\App:stream"), InlineData(@"C:\Program Files\*"), InlineData(@"C:\Program Files\App?")]
    [InlineData("C:\\Program Files\\App\nX"), InlineData("C:\\Program Files\\App\0"), InlineData(@"C:\Program Files\CON"), InlineData(@"C:\Program Files\nul.txt"), InlineData(@"C:\Program Files\a|b"), InlineData("C:\\a\"b\\c")]
    public void Unclear_paths_are_never_accepted(string? path)
    {
        Assert.Null(PathGuard.Canonical(path));
        Assert.NotNull(PathGuard.Refuse(path, UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseInstallFolder(path, UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseGoneFolder(path, UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseProgramFile(path, UninstallWorld.Places, _pc));
    }

    [Theory]
    [InlineData(@"c:/Program Files//App/", @"C:\Program Files\App"), InlineData(@"\\?\C:\Program Files\App", @"C:\Program Files\App"), InlineData(@"C:\100% real\App", @"C:\100% real\App")]
    public void One_folder_has_one_spelling(string path, string plain) => Assert.Equal(plain, PathGuard.Canonical(path));

    [Theory]
    [InlineData(@"C:\"), InlineData(@"D:\")]
    [InlineData(@"C:\Windows"), InlineData(@"c:\WINDOWS\System32"), InlineData(@"C:\Windows\Temp\App"), InlineData(@"D:\Windows\App"), InlineData(@"C:\Windows.old\App"), InlineData(@"C:\Recovery\App"), InlineData(@"C:\$Recycle.Bin\App"), InlineData(@"D:\System Volume Information\App")]
    [InlineData(@"C:\Program Files"), InlineData(@"C:\Program Files (x86)"), InlineData(@"C:\PROGRAM FILES"), InlineData(@"C:\Program Files\Common Files"), InlineData(@"C:\Program Files\Common Files\App"), InlineData(@"C:\Program Files\WindowsApps"), InlineData(@"C:\Program Files\WindowsApps\App_1.0")]
    [InlineData(@"C:\Program Files\Windows Defender"), InlineData(@"C:\Program Files\Windows NT\Accessories"), InlineData(@"C:\Program Files\Internet Explorer"), InlineData(@"C:\Program Files\dotnet"), InlineData(@"C:\Program Files (x86)\InstallShield Installation Information\{1}"), InlineData(@"D:\WindowsApps\App")]
    [InlineData(@"C:\ProgramData"), InlineData(@"C:\ProgramData\Package Cache\{1}"), InlineData(@"C:\ProgramData\Package Cache")]
    [InlineData(@"C:\Users"), InlineData(@"C:\Users\me"), InlineData(@"C:\Users\me\AppData"), InlineData(@"C:\Users\me\AppData\Local"), InlineData(@"C:\Users\me\AppData\Roaming"), InlineData(@"C:\Users\me\AppData\LocalLow"), InlineData(@"C:\Users\me\AppData\Local\Programs")]
    [InlineData(@"C:\Users\me\AppData\Local\Microsoft"), InlineData(@"C:\Users\me\AppData\Local\Microsoft\App"), InlineData(@"C:\Users\me\AppData\Roaming\Microsoft\Windows"), InlineData(@"C:\Users\me\AppData\Local\Packages\App"), InlineData(@"C:\Users\me\AppData\Local\Temp\App")]
    [InlineData(@"C:\Users\other\AppData\Local\App"), InlineData(@"C:\Users\Public\App"), InlineData(@"C:\Users\me\App"), InlineData(@"C:\Users\me\source\App")]
    [InlineData(@"C:\Users\me\Documents"), InlineData(@"C:\Users\me\Documents\App"), InlineData(@"C:\Users\me\Desktop\App"), InlineData(@"C:\Users\me\OneDrive\Tools\App"), InlineData(@"D:\My Pictures\App"), InlineData(@"D:\My Pictures")]
    [InlineData(@"C:\Users\me\AppData\Local\NaRa"), InlineData(@"C:\Users\me\AppData\Local\Programs\NaRa"), InlineData(@"C:\Users\me\AppData\Local\Programs\NaRa\sub")]
    [InlineData(@"D:\Games"), InlineData(@"D:\SteamLibrary"), InlineData(@"D:\SteamLibrary\steamapps"), InlineData(@"D:\SteamLibrary\steamapps\common"), InlineData(@"C:\Other\steamapps\common"), InlineData(@"C:\Other\steamapps")]
    [InlineData(@"D:\App"), InlineData(@"C:\PCSX2"), InlineData(@"E:\Stick\App"), InlineData(@"Z:\Net\App")]
    public void Protected_folders_are_never_offered(string path)
    {
        Assert.NotNull(PathGuard.RefuseInstallFolder(path, UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseGoneFolder(path, UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseDataFolder(path, [AppNames.Fold(PathRules.FileName(path))], [], UninstallWorld.Places, _pc));
    }

    [Theory]
    [InlineData(@"C:\Program Files\App"), InlineData(@"C:\Program Files (x86)\Maker\App"), InlineData(@"C:\Users\me\AppData\Local\Programs\App"), InlineData(@"C:\Users\me\AppData\Local\App"), InlineData(@"D:\Games\App"), InlineData(@"D:\SteamLibrary\steamapps\common\App"), InlineData(@"C:\Program Files\تطبيق")]
    public void Folders_of_apps_are_fine(string path) => Assert.Null(PathGuard.RefuseInstallFolder(path, UninstallWorld.Places, _pc));

    [Fact]
    public void Links_and_other_drives_in_disguise_are_refused()
    {
        _pc.Links.Add(@"C:\Program Files\Link");
        _pc.Real[@"C:\Program Files\Moved"] = @"D:\My Pictures";
        _pc.Long[@"C:\PROGRA~1"] = @"C:\Program Files";
        Assert.Equal(PathGuard.Link, PathGuard.RefuseInstallFolder(@"C:\Program Files\Link", UninstallWorld.Places, _pc));
        Assert.Equal(PathGuard.Link, PathGuard.RefuseInstallFolder(@"C:\Program Files\Link\App", UninstallWorld.Places, _pc));
        Assert.Equal(PathGuard.Link, PathGuard.RefuseInstallFolder(@"C:\Program Files\Moved", UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseInstallFolder(@"C:\PROGRA~1\App", UninstallWorld.Places, _pc));
        Assert.Equal(PathGuard.Drive, PathGuard.RefuseInstallFolder(@"E:\Stick\App", UninstallWorld.Places, _pc));
    }

    [Fact]
    public void Data_folders_need_the_app_s_own_name_right_below_a_data_root()
    {
        Assert.Null(Check(UninstallWorld.Roaming + @"\Super App"));
        Assert.Null(Check(UninstallWorld.Local + @"\Maker\SuperApp"));
        Assert.NotNull(Check(UninstallWorld.Local + @"\Other"));
        Assert.NotNull(Check(UninstallWorld.Local + @"\Maker"));
        Assert.NotNull(Check(UninstallWorld.Local + @"\Someone\SuperApp"));
        Assert.NotNull(Check(UninstallWorld.Local + @"\Maker\Deep\SuperApp"));
        Assert.NotNull(Check(@"C:\Program Files\SuperApp"));

        string? Check(string path) => PathGuard.RefuseDataFolder(path, ["superapp"], ["maker"], UninstallWorld.Places, _pc);
    }

    [Fact]
    public void A_program_file_may_be_personal_but_not_part_of_windows()
    {
        Assert.NotNull(PathGuard.RefuseProgramFile(@"C:\Users\me\Desktop\tool.exe", UninstallWorld.Places, _pc));
        _pc.Paths.UnionWith([@"C:\Users\me\Desktop\tool.exe", @"C:\Windows\notepad.exe", @"C:\Users\other\Desktop\tool.exe"]);
        Assert.Null(PathGuard.RefuseProgramFile(@"C:\Users\me\Desktop\tool.exe", UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.Refuse(@"C:\Users\me\Desktop\tool.exe", UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseProgramFile(@"C:\Windows\notepad.exe", UninstallWorld.Places, _pc));
        Assert.NotNull(PathGuard.RefuseProgramFile(@"C:\Users\other\Desktop\tool.exe", UninstallWorld.Places, _pc));
    }
}

public sealed class RegistryGuardTests
{
    private const string Uninstall = UninstallWorld.User + @"\Uninstall", Run = UninstallWorld.User + @"\Run";

    [Theory]
    [InlineData(LeftoverKind.UninstallRecord, Uninstall + @"\App", null), InlineData(LeftoverKind.UninstallRecord, UninstallWorld.Machine + @"\Uninstall\{1}", null)]
    [InlineData(LeftoverKind.AppPath, UninstallWorld.Machine + @"\App Paths\app.exe", null), InlineData(LeftoverKind.RunEntry, Run, "App")]
    [InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\App", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\Maker\App", null)]
    public void Keys_of_one_app_are_fine(LeftoverKind kind, string path, string? value) => Assert.True(RegistryGuard.Allows(new Leftover(kind, path, value), UninstallWorld.Registry));

    [Theory]
    [InlineData(LeftoverKind.UninstallRecord, Uninstall, null), InlineData(LeftoverKind.UninstallRecord, Uninstall + @"\", null), InlineData(LeftoverKind.UninstallRecord, Uninstall + @"\ ", null), InlineData(LeftoverKind.UninstallRecord, Uninstall + @"\App\Sub", null)]
    [InlineData(LeftoverKind.UninstallRecord, Uninstall + "\\App]\r\n[-HKEY_CURRENT_USER\\Software", null), InlineData(LeftoverKind.UninstallRecord, Uninstall + @"\A[pp]", null), InlineData(LeftoverKind.UninstallRecord, UninstallWorld.User + @"\UninstallX\App", null)]
    [InlineData(LeftoverKind.UninstallRecord, Uninstall + @"\App", "Value"), InlineData(LeftoverKind.UninstallRecord, @"HKEY_LOCAL_MACHINE\SYSTEM\App", null)]
    [InlineData(LeftoverKind.AppPath, UninstallWorld.Machine + @"\App Paths", null), InlineData(LeftoverKind.AppPath, Uninstall + @"\App", null)]
    [InlineData(LeftoverKind.RunEntry, Run, null), InlineData(LeftoverKind.RunEntry, Run, ""), InlineData(LeftoverKind.RunEntry, Run, " "), InlineData(LeftoverKind.RunEntry, Run + @"\App", "App"), InlineData(LeftoverKind.RunEntry, Run, "a\nb"), InlineData(LeftoverKind.RunEntry, Uninstall, "App")]
    [InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\Microsoft", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\microsoft\App", null)]
    [InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\Classes\App", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\App\Policies", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\A\B\C", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_LOCAL_MACHINE\SOFTWARE\App", null)]
    [InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\NaRa", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Environment", null), InlineData(LeftoverKind.SoftwareKey, @"HKEY_CURRENT_USER\Software\\App", null)]
    [InlineData(LeftoverKind.InstallFolder, Uninstall + @"\App", null)]
    public void Everything_else_is_not(LeftoverKind kind, string path, string? value) => Assert.False(RegistryGuard.Allows(new Leftover(kind, path, value), UninstallWorld.Registry));

    [Fact]
    public void Reg_files_cannot_be_led_astray_by_names()
    {
        var text = RegFile.Removal([new(LeftoverKind.UninstallRecord, Uninstall + @"\App"), new(LeftoverKind.RunEntry, Run, "a\"b\\c")]);
        Assert.Equal($"Windows Registry Editor Version 5.00\r\n\r\n[-{Uninstall}\\App]\r\n\r\n[{Run}]\r\n\"a\\\"b\\\\c\"=-\r\n", text);
        Assert.EndsWith("\"App\"=\"\\\"C:\\\\a.exe\\\" /x\"\r\n", RegFile.Value(Run, "App", "\"C:\\a.exe\" /x", expandable: false), StringComparison.Ordinal);
        Assert.EndsWith("\"App\"=hex(2):25,00,00,00\r\n", RegFile.Value(Run, "App", "%", expandable: true), StringComparison.Ordinal);
        Assert.EndsWith("\"App\"=hex(1):61,00,0a,00,00,00\r\n", RegFile.Value(Run, "App", "a\n", expandable: false), StringComparison.Ordinal);
    }
}

public sealed class UninstallCommandTests
{
    private const string System32 = @"C:\Windows\system32";
    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase) { @"C:\Program Files\My App\un inst.exe", @"C:\App\u.exe", @"C:\Windows\system32\msiexec.exe", @"C:\Windows\system32\rundll32.exe", @"C:\Program.exe" };

    [Theory]
    [InlineData("\"C:\\Program Files\\My App\\un inst.exe\" /S", @"C:\Program Files\My App\un inst.exe", "/S"), InlineData(@"C:\Program Files\My App\un inst.exe /S _?=C:\x.exe", @"C:\Program Files\My App\un inst.exe", @"/S _?=C:\x.exe")]
    [InlineData(@"C:\App\u.exe", @"C:\App\u.exe", null), InlineData("  \"C:/App/u.exe\"  ", @"C:\App\u.exe", null), InlineData("rundll32 a.dll,Remove", @"C:\Windows\system32\rundll32.exe", "a.dll,Remove")]
    [InlineData("MsiExec.exe /I{01234567-89ab-CDEF-0123-456789abcdef}", @"C:\Windows\system32\msiexec.exe", "/X{01234567-89ab-CDEF-0123-456789abcdef}")]
    [InlineData("\"C:\\Windows\\system32\\msiexec.exe\" /x {01234567-89AB-CDEF-0123-456789ABCDEF} A=1", @"C:\Windows\system32\msiexec.exe", "/x {01234567-89AB-CDEF-0123-456789ABCDEF} A=1")]
    public void Commands_are_split_into_program_and_arguments(string text, string program, string? arguments) =>
        Assert.Equal(new UninstallCommand(program, arguments), UninstallCommand.Parse(text, System32, Files.Contains));

    [Theory]
    [InlineData(null), InlineData(""), InlineData(@"C:\Gone\u.exe /S"), InlineData("\"C:\\App\\u.exe"), InlineData("u.exe"), InlineData(@"..\u.exe"), InlineData(@"\\server\u.exe"), InlineData("msiexec.exe /I setup.msi"), InlineData("MsiExec.exe"), InlineData("C:\\App\\u.exe\n/x"), InlineData("steam://uninstall/1 & calc")]
    [InlineData("file:///C:/Downloads/tool.exe"), InlineData("https://example.com/uninstall"), InlineData("unknown://uninstall/1")] // only launchers are known to uninstall something
    public void What_cannot_be_started_safely_is_no_uninstaller(string? text) => Assert.Null(UninstallCommand.Parse(text, System32, Files.Contains));

    [Fact]
    public void Endless_commands_are_none()
    {
        var text = "\"C:\\App\\u.exe\" " + new string('x', 40_000);
        Assert.Null(UninstallCommand.Parse(text, System32, Files.Contains));
        Assert.Null(UninstallCommand.ProgramOf(text));
    }

    [Fact]
    public void Addresses_stay_as_they_are() => Assert.Equal(new UninstallCommand("steam://uninstall/440", IsAddress: true), UninstallCommand.Parse("steam://uninstall/440", System32, Files.Contains));

    [Fact]
    public void Unattended_runs_use_the_quiet_command()
    {
        var record = new UninstallRecord { Key = "k", QuietUninstallString = @"C:\App\u.exe /quiet" };
        var visible = new UninstallCommand(@"C:\App\u.exe");
        Assert.Equal("/quiet", UninstallCommand.Quiet(record, visible, System32, Files.Contains).Arguments);
        // Windows Installer has to be able to ask for permission, so its window stays.
        Assert.Equal("/X{1} /passive /norestart", UninstallCommand.Quiet(record, new UninstallCommand(System32 + @"\msiexec.exe", "/X{1}"), System32, Files.Contains).Arguments);
        const string product = "{01234567-89AB-CDEF-0123-456789ABCDEF}";
        Assert.Equal($"/X{product} /passive /norestart", UninstallCommand.Quiet(record with { QuietUninstallString = $"msiexec /x {product} /qn" }, visible, System32, Files.Contains).Arguments);
    }

    [Theory]
    [InlineData(null), InlineData(@"C:\Gone\u.exe /S"), InlineData("steam://uninstall/1")]
    public void Without_a_quiet_command_the_visible_one_runs(string? quiet)
    {
        var visible = new UninstallCommand(@"C:\App\u.exe", "/ask");
        Assert.Equal(visible, UninstallCommand.Quiet(new UninstallRecord { Key = "k", QuietUninstallString = quiet }, visible, System32, Files.Contains));
    }

    [Fact]
    public void Inno_Setup_is_told_not_to_restart_the_PC()
    {
        var record = new UninstallRecord { Key = @"HKEY_LOCAL_MACHINE\Uninstall\App_is1", QuietUninstallString = @"C:\App\u.exe /VERYSILENT" };
        Assert.Equal("/VERYSILENT /NORESTART", UninstallCommand.Quiet(record, new UninstallCommand(@"C:\App\u.exe"), System32, Files.Contains).Arguments);
        Assert.Equal("/SILENT /norestart", UninstallCommand.Quiet(record with { QuietUninstallString = @"C:\App\u.exe /SILENT /norestart" }, new UninstallCommand(@"C:\App\u.exe"), System32, Files.Contains).Arguments);
    }

    [Theory]
    [InlineData("App"), InlineData("Player"), InlineData("Microsoft"), InlineData("Google"), InlineData("2024"), InlineData("bin"), InlineData("NVIDIA Corporation"), InlineData("OneDrive")]
    public void Common_words_are_not_an_app_s_own_name(string name) => Assert.Empty(OwnNames.For(name));

    [Fact]
    public void Own_names_and_makers_are_compared_without_ornament()
    {
        Assert.Contains("superapp", OwnNames.For("Super-App 2.1 (x64)"));
        Assert.Contains("discord", OwnNames.VendorNames("Discord Inc."));
    }
}
