using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Tests.Discovery;

public class EntryClassifierTests
{
    [Theory]
    // Uninstallers
    [InlineData("Uninstall Contoso", @"C:\Program Files\Contoso\unins000.exe", null, EntryKind.Uninstaller)]
    [InlineData("Uninstall", @"C:\Program Files\Thing\uninst.exe", null, EntryKind.Uninstaller)]
    [InlineData("Remove Thing", @"C:\Program Files\Thing\unins001.exe", null, EntryKind.Uninstaller)]
    [InlineData("Uninstall Node.js", @"C:\Windows\System32\msiexec.exe", "/x {8E3EF5A2-585E-453B-B16C-B46E05A62DAC}", EntryKind.Uninstaller)]
    [InlineData("Discord entfernen", @"C:\Users\me\AppData\Local\Discord\Update.exe", "--uninstall", EntryKind.Uninstaller)]
    // Products with "uninstall" or "install" in the name
    [InlineData("Revo Uninstaller", @"C:\Program Files\VS Revo Group\Revo Uninstaller\RevoUnin.exe", null, EntryKind.App)]
    [InlineData("Uninstall Tool", @"C:\Program Files\Uninstall Tool\UninstallTool.exe", null, EntryKind.App)]
    [InlineData("Bulk Crap Uninstaller", @"C:\Program Files\BCUninstaller\BCUninstaller.exe", null, EntryKind.App)]
    [InlineData("Inno Setup Compiler", @"C:\Program Files\Inno Setup 6\Compil32.exe", null, EntryKind.App)]
    [InlineData("InstallForge", @"C:\Program Files\InstallForge\InstallForge.exe", null, EntryKind.App)]
    [InlineData("Python install manager", null, null, EntryKind.App)]
    // Documents and links
    [InlineData("7-Zip Help", @"C:\Program Files\7-Zip\7-zip.chm", null, EntryKind.Document)]
    [InlineData("ReadMe", @"C:\Program Files\Thing\readme.pdf", null, EntryKind.Document)]
    [InlineData("Lua documentation", @"C:\Windows\System32\notepad.exe", @"C:\Program Files\Cheat Engine\celua.txt", EntryKind.Document)]
    [InlineData("Homepage", "https://example.com/", null, EntryKind.WebLink)]
    [InlineData("Website", @"C:\Program Files\Thing\thing.url", null, EntryKind.WebLink)]
    [InlineData("Online help", @"C:\Program Files\Google\Chrome\Application\chrome.exe", "https://example.com", EntryKind.WebLink)]
    // Helpers
    [InlineData("Check For Updates", @"C:\Program Files\Java\bin\javacpl.exe", "-tab update", EntryKind.Helper)]
    [InlineData("About Java", @"C:\Program Files\Java\bin\javacpl.exe", "-tab about", EntryKind.Helper)]
    [InlineData("Telemetry Log for Office", @"C:\Program Files\Microsoft Office\root\Office16\msoev.exe", null, EntryKind.Helper)]
    [InlineData("Reset settings", @"C:\Program Files\Cheat Engine\ceregreset.exe", null, EntryKind.Helper)]
    [InlineData("Unload kernel module", @"C:\Program Files\Cheat Engine\Kernelmoduleunloader.exe", null, EntryKind.Helper)]
    [InlineData("Install Additional Tools for Node.js", @"C:\Windows\System32\cmd.exe", @"/d /c ""C:\Program Files\nodejs\install_tools.bat""", EntryKind.Helper)]
    [InlineData("Crash Reporter", @"C:\Program Files\Thing\crash.exe", null, EntryKind.Helper)]
    [InlineData("Thing Repair Tool", @"C:\Program Files\Thing\repair.exe", null, EntryKind.Helper)]
    // Windows' own tools
    [InlineData("Services", @"C:\Windows\System32\services.msc", null, EntryKind.SystemTool)]
    [InlineData("Registry Editor", @"C:\Windows\regedit.exe", null, EntryKind.SystemTool)]
    [InlineData("Character Map", @"C:\Windows\System32\charmap.exe", null, EntryKind.SystemTool)]
    [InlineData("Control Panel", "::{26EE0668-A00A-44D7-9371-BEB064C98683}", null, EntryKind.SystemTool)]
    [InlineData("Run", "::{2559A1F3-21D7-11D4-BDAF-00C04F60B9F0}", null, EntryKind.SystemTool)]
    [InlineData("Windows PowerShell (x86)", @"C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe", null, EntryKind.SystemTool)]
    // Windows programs people use
    [InlineData("Notepad", @"C:\Windows\System32\notepad.exe", null, EntryKind.App)]
    [InlineData("Paint", @"C:\Windows\System32\mspaint.exe", null, EntryKind.App)]
    [InlineData("Command Prompt", @"C:\Windows\System32\cmd.exe", null, EntryKind.App)]
    [InlineData("Windows PowerShell", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", null, EntryKind.App)]
    [InlineData("Task Manager", @"C:\Windows\System32\taskmgr.exe", "/7", EntryKind.App)]
    [InlineData("Node.js command prompt", @"C:\Windows\System32\cmd.exe", @"/k ""C:\Program Files\nodejs\nodevars.bat""", EntryKind.App)]
    // Games
    [InlineData("Dead Space", "steam://rungameid/1693980", null, EntryKind.Game)]
    [InlineData("Call of Duty", "battlenet://game/auks", null, EntryKind.Game)]
    [InlineData("Overwatch", @"G:\Battle.net\Overwatch\Overwatch Launcher.exe", "--productcode=pro", EntryKind.Game)]
    [InlineData("VALORANT", @"C:\Riot Games\Riot Client\RiotClientServices.exe", "--launch-product=valorant --launch-patchline=live", EntryKind.Game)]
    [InlineData("Riot Client", @"C:\Riot Games\Riot Client\RiotClientServices.exe", null, EntryKind.App)]
    [InlineData("Epic Games Launcher", @"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe", null, EntryKind.App)]
    // Ordinary apps with suspicious words
    [InlineData("DaVinci Control Panels", @"C:\Program Files (x86)\Blackmagic Design\DaVinci Control Panels\Setup Utility\DaVinci Control Panels Setup.exe", null, EntryKind.App)]
    [InlineData("Help & Manual", @"C:\Program Files\EC Software\helpman.exe", null, EntryKind.App)]
    [InlineData("My Script", @"C:\Users\me\Desktop\My Script.bat", null, EntryKind.App)]
    public void Classifies(string name, string? target, string? arguments, EntryKind expected) =>
        Assert.Equal(expected, EntryClassifier.Classify(new ClassifierInput(name, target, arguments)).Kind);

    [Theory]
    [InlineData("Settings", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel", EntryKind.App)]
    [InlineData("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", EntryKind.App)]
    [InlineData("Windows Security", "Microsoft.SecHealthUI_8wekyb3d8bbwe!SecHealthUI", EntryKind.SystemTool)]
    [InlineData("Get Help", "Microsoft.GetHelp_8wekyb3d8bbwe!App", EntryKind.App)]
    public void Classifies_packages(string name, string aumid, EntryKind expected) =>
        Assert.Equal(expected, EntryClassifier.Classify(new ClassifierInput(name, Aumid: aumid)).Kind);

    [Fact]
    public void File_explorer_is_an_app_although_it_is_a_shell_object() =>
        Assert.Equal(EntryKind.App, EntryClassifier.Classify(new ClassifierInput("File Explorer", "::{52205FD8-5DFB-447D-801A-D0B52F2E83E1}", Aumid: "Microsoft.Windows.Explorer")).Kind);

    [Theory]
    // What Inno Setup calls the shortcut in its own translations, for a program whose name gives nothing away
    [InlineData("إزالة تثبيت Foto")]
    [InlineData("Деинсталиране на Foto")]
    [InlineData("Desinstal·la Foto")]
    [InlineData("Odinstalovat aplikaci Foto")]
    [InlineData("Afinstaller (fjern) Foto")]
    [InlineData("Désinstaller Foto")]
    [InlineData("Disinstalla Foto")]
    [InlineData("Foto をアンインストールする")]
    [InlineData("Dezinstalacja aplikacji Foto")]
    [InlineData("Деинсталлировать Foto")]
    [InlineData("Odinštalovať aplikáciu Foto")]
    [InlineData("Desinstalar Foto")]
    [InlineData("Avinstallera Foto")]
    [InlineData("ถอนการติดตั้ง Foto")]
    [InlineData("Foto uygulamasını kaldır")]
    [InlineData("Видалити Foto")]
    // Others
    [InlineData("Uninstall-Foto")]
    [InlineData("Foto deinstallieren")]
    [InlineData("Odinstaluj Foto")]
    [InlineData("卸载Foto")]
    [InlineData("Foto 卸载")]
    [InlineData("解除安裝 Foto")]
    [InlineData("Foto アンインストール")]
    [InlineData("프로그램 제거")]
    [InlineData("Gỡ cài đặt Foto")]
    [InlineData("حذف نصب Foto")]
    public void Uninstallers_are_known_in_other_languages(string name) =>
        Assert.Equal(EntryKind.Uninstaller, EntryClassifier.Classify(new ClassifierInput(name, @"C:\Program Files\Foto\fmclean.exe")).Kind);

    [Theory]
    [InlineData("Foto entfernen", @"C:\Program Files\Foto\setup.exe", EntryKind.Uninstaller)]
    [InlineData("Verwijder Foto", @"C:\Program Files\Foto\remove.exe", EntryKind.Uninstaller)]
    [InlineData("Foto 제거", null, EntryKind.Uninstaller)]
    [InlineData("Hintergrund entfernen", @"C:\Program Files\Freisteller\freisteller.exe", EntryKind.App)]
    [InlineData("배경 제거", @"C:\Program Files\Cutout\cutout.exe", EntryKind.App)]
    [InlineData("Remove Background", "Studio.RemoveBackground_abc!App", EntryKind.App)]
    public void A_word_for_remove_needs_a_program_that_agrees(string name, string? target, EntryKind kind) =>
        Assert.Equal(kind, EntryClassifier.Classify(target?.Contains('!') == true ? new ClassifierInput(name, Aumid: target) : new ClassifierInput(name, target)).Kind);

    [Theory]
    [InlineData(@"C:\Program Files\Foto\Desinstalar.exe", null, EntryKind.Uninstaller)]
    [InlineData(@"C:\Program Files\Foto\Deinstallation.exe", null, EntryKind.Uninstaller)]
    [InlineData(@"C:\Program Files\Foto\卸载Foto.exe", null, EntryKind.Uninstaller)]
    [InlineData(@"C:\Program Files\Foto\FotoUninst.exe", null, EntryKind.Uninstaller)]
    [InlineData(@"C:\Program Files\Foto\Foto.exe", "/uninst", EntryKind.Uninstaller)]
    [InlineData(@"C:\Program Files\Foto\Foto.exe", "-removeonly", EntryKind.Uninstaller)]
    [InlineData(@"C:\Program Files (x86)\InstallShield Installation Information\{1}\setup.exe", null, EntryKind.Helper)]
    [InlineData(@"C:\ProgramData\Package Cache\{1}\FotoBundle.exe", "/modify", EntryKind.Helper)]
    [InlineData(@"C:\Program Files\Foto\Foto.exe", null, EntryKind.App)]
    public void Uninstallers_are_known_by_file_and_arguments(string target, string? arguments, EntryKind kind) =>
        Assert.Equal(kind, EntryClassifier.Classify(new ClassifierInput("名前", target, arguments)).Kind);

    [Theory]
    [InlineData("IObit Uninstaller", @"C:\Program Files (x86)\IObit\IObit Uninstaller\IObitUninstaler.exe")]
    [InlineData("Geek Uninstaller", @"D:\Tools\geek.exe")]
    [InlineData("Ashampoo UnInstaller", @"C:\Program Files\Ashampoo\UI12.exe")]
    [InlineData("HiBit Uninstaller", @"C:\Program Files (x86)\HiBit Uninstaller\HiBitUninstaller.exe")]
    [InlineData("Revo деинсталлятор", @"C:\Program Files\Revo\RevoUnin.exe")]
    [InlineData("卸载大师", @"C:\Program Files\XieZai\master.exe")]
    [InlineData("Eliminator", @"C:\Program Files\Eliminator\eliminator.exe")]
    [InlineData("Remover Pro", @"C:\Program Files\Remover Pro\remover.exe")]
    [InlineData("Total Uninstall", @"C:\Program Files\Total Uninstall\Tu.exe")]
    public void Products_that_uninstall_other_programs_are_apps(string name, string target) =>
        Assert.Equal(EntryKind.App, EntryClassifier.Classify(new ClassifierInput(name, target)).Kind);

    [Theory]
    [InlineData("Nach Updates suchen")]
    [InlineData("Rechercher les mises à jour")]
    [InlineData("Buscar actualizaciones")]
    [InlineData("Проверить обновления")]
    [InlineData("检查更新")]
    public void Update_checks_are_helpers_in_other_languages(string name) =>
        Assert.Equal(EntryKind.Helper, EntryClassifier.Classify(new ClassifierInput(name, @"C:\Program Files\Foto\foto.exe")).Kind);

    [Fact]
    public void Folder_is_not_an_app() =>
        Assert.Equal(EntryKind.Document, EntryClassifier.Classify(new ClassifierInput("Samples", @"C:\Program Files\Thing\Samples", TargetIsFolder: true)).Kind);

    [Fact]
    public void Every_helper_says_why()
    {
        foreach (var input in new[] { new ClassifierInput("Uninstall X", @"C:\X\unins000.exe"), new ClassifierInput("Site", "https://x"), new ClassifierInput("Manual", @"C:\X\x.pdf"), new ClassifierInput("Check for updates", @"C:\X\x.exe") })
            Assert.False(string.IsNullOrEmpty(EntryClassifier.Classify(input).Reason));
    }
}

public class AppNamesTests
{
    [Theory]
    [InlineData("steam - Shortcut", "steam")]
    [InlineData("Spotify - اختصار", "Spotify")]
    [InlineData("Foto — ярлык", "Foto")]
    [InlineData("Foto — skrót (2)", "Foto")]
    [InlineData("Foto – zástupce", "Foto")]
    [InlineData("Foto - 바로 가기", "Foto")]
    [InlineData("Foto - 捷徑", "Foto")]
    [InlineData("Foto - קיצור דרך", "Foto")]
    [InlineData("Shortcut to Thing", "Thing")]
    [InlineData("Some Tool V1.3.exe", "Some Tool V1.3")]
    [InlineData("Node.js", "Node.js")]
    [InlineData("  Two   spaces ", "Two spaces")]
    public void Strips_what_the_shell_added(string raw, string expected) => Assert.Equal(expected, AppNames.StripDecorations(raw));

    [Theory]
    [InlineData("7-Zip 25.01 (x64)", "7-Zip")]
    [InlineData("WinRAR 7.13 (64-bit)", "WinRAR")]
    [InlineData("Mozilla Firefox (x64 ar)", "Mozilla Firefox")]
    [InlineData("SoundSwitch 7.3.3.0", "SoundSwitch")]
    [InlineData("Some Remote version 1.2.0", "Some Remote")]
    [InlineData("Microsoft Visual Studio Code (User)", "Microsoft Visual Studio Code")]
    [InlineData("Foto, версия 1.2", "Foto")]
    [InlineData("Foto versión 1.2.3", "Foto")]
    [InlineData("Foto (wersja 1.2)", "Foto")]
    [InlineData("Foto, verzió: 1.2", "Foto")]
    [InlineData("Foto バージョン 1.2", "Foto")]
    [InlineData("Foto الإصدار 1.2", "Foto")]
    [InlineData("Foto 1.2.3 sürümü", "Foto")]
    [InlineData("Foto 1.2 (64 位)", "Foto")]
    [InlineData("Dead Space 2", "Dead Space 2")]
    [InlineData("Windows 7 Games", "Windows 7 Games")]
    [InlineData("3DMark", "3DMark")]
    [InlineData("Half-Life 2", "Half-Life 2")]
    public void Registry_names_lose_versions(string raw, string expected) => Assert.Equal(expected, AppNames.Clean(raw, allVersions: true));

    [Theory]
    [InlineData("Blender 5.1", "Blender 5.1")]
    [InlineData("KiCad 10.0", "KiCad 10.0")]
    [InlineData("PotPlayer 64 bit", "PotPlayer")]
    [InlineData("Movie Box 8.7.0", "Movie Box")]
    public void Vendor_names_keep_the_short_version(string raw, string expected) => Assert.Equal(expected, AppNames.Clean(raw));

    [Fact]
    public void Key_separates_version_and_architecture()
    {
        Assert.Equal(new NameKey("7zip", "25.01", "x64"), AppNames.Key("7-Zip 25.01 (x64)"));
        Assert.Equal(new NameKey("blender", "5.1", null), AppNames.Key("Blender 5.1"));
        Assert.Equal(AppNames.Key("NVIDIA® App™").Base, AppNames.Key("NVIDIA App").Base);
        Assert.NotEqual(AppNames.Key("Notepad++").Base, AppNames.Key("Notepad").Base);
        Assert.NotEqual("", AppNames.Key("الآلة الحاسبة").Base);
    }

    [Theory]
    [InlineData("5.0", "5.1", true)]
    [InlineData("10.0", "10.0.1", false)]
    [InlineData("5", null, false)]
    public void Knows_when_versions_differ(string a, string? b, bool conflict) => Assert.Equal(conflict, AppNames.VersionsConflict(a, b));

    [Fact]
    public void Recognises_initials()
    {
        Assert.True(AppNames.IsAcronym("RTSS", "RivaTuner Statistics Server"));
        Assert.True(AppNames.IsAcronym("fdm", "Free Download Manager"));
        Assert.False(AppNames.IsAcronym("abc", "Free Download Manager"));
    }
}

public class PathRulesTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe", @"c:\program files\mozilla firefox")]
    [InlineData(@"C:\PCSX2\pcsx2-qt.exe", @"c:\pcsx2")]
    [InlineData(@"G:\SteamLibrary\steamapps\common\ELDEN RING\Game\eldenring.exe", @"g:\steamlibrary\steamapps\common\elden ring")]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\Contoso\Contoso.exe", @"c:\users\me\appdata\local\programs\contoso")]
    [InlineData(@"C:\Users\me\AppData\Local\Discord\app-1.0\Discord.exe", @"c:\users\me\appdata\local\discord")]
    [InlineData(@"C:\Users\me\AppData\Roaming\Spotify\Spotify.exe", @"c:\users\me\appdata\roaming\spotify")]
    [InlineData(@"C:\Users\me\Desktop\tool.exe", null)]
    [InlineData(@"C:\tool.exe", null)]
    public void Finds_the_install_folder(string file, string? expected) => Assert.Equal(expected, PathRules.InstallRoot(file));

    [Theory]
    [InlineData(@"C:\Program Files\Blackmagic Design\DaVinci Resolve\Resolve.exe", @"c:\program files\blackmagic design\davinci resolve")]
    [InlineData(@"C:\Program Files\obs-studio\bin\64bit\obs64.exe", @"c:\program files\obs-studio")]
    [InlineData(@"C:\Program Files\KiCad\10.0\bin\kicad.exe", @"c:\program files\kicad")]
    public void Finds_the_product_folder(string file, string expected) => Assert.Equal(expected, PathRules.ProductFolder(file));

    [Fact]
    public void Normalises_paths()
    {
        Assert.Equal(@"c:\riot games\client\x.exe", PathRules.Normalize("\"C:/Riot Games//Client/./sub/../x.exe\""));
        Assert.Equal(@"\\server\share\a", PathRules.Normalize(@"\\Server\share\\a\"));
        Assert.Equal(@"c:\", PathRules.Normalize(@"C:\"));
    }

    [Fact]
    public void Knows_what_is_inside_what()
    {
        Assert.True(PathRules.IsUnder(@"C:\App\x.exe", @"c:\app\"));
        Assert.False(PathRules.IsUnder(@"C:\Application\x.exe", @"C:\App"));
        Assert.True(PathRules.IsUnder(@"D:\x.exe", @"D:\"));
        Assert.True(PathRules.IsWindowsPath(@"C:\WINDOWS\system32\cmd.exe"));
        Assert.False(PathRules.IsWindowsPath(@"C:\WindowsApps\x.exe"));
    }

    [Theory]
    [InlineData(@"C:\X\app-1.0.9001\x.exe", true)]
    [InlineData(@"C:\X\6a0c9611291d45bb9226980209917c3d\x.exe", true)]
    [InlineData(@"C:\X\bin\x.exe", false)]
    public void Spots_paths_that_change_with_updates(string path, bool versioned) => Assert.Equal(versioned, PathRules.IsVersioned(path));
}

public class IdentityKeysTests
{
    [Fact]
    public void Shortcut_yields_file_and_link_keys() =>
        Assert.Equal([@"exe:c:\x\x.exe|", @"lnk:c:\start\x.lnk"], IdentityKeys.For(Find.StartMenu("X", @"C:\X\X.exe")));

    [Fact]
    public void Steam_game_has_the_same_key_however_it_is_started()
    {
        Assert.Contains("steam:381210", IdentityKeys.For(Find.Desktop("a", "steam://rungameid/381210")));
        Assert.Contains("steam:381210", IdentityKeys.For(Find.Desktop("a", "steam://run/381210")));
        Assert.Contains("steam:381210", IdentityKeys.For(Find.Desktop("a", @"C:\Steam\steam.exe", "-silent -applaunch 381210")));
    }

    [Theory]
    [InlineData("--source-shortcut-location=start-menu", "")]
    [InlineData("--profile-directory=Default --app-id=abc", "--app-id=abc")]
    [InlineData("--profile-directory=\"Profile 2\"", "--profile-directory=profile 2")]
    [InlineData("/prefetch:1", "")]
    [InlineData("  /k  \"C:\\A B\\x.bat\" ", @"/k c:\a b\x.bat")]
    [InlineData(null, "")]
    public void Keeps_only_arguments_that_matter(string? arguments, string expected) => Assert.Equal(expected, IdentityKeys.MeaningfulArguments(arguments));

    [Fact]
    public void Every_kind_of_finding_has_a_key()
    {
        Assert.Contains("manual:7", IdentityKeys.For(Find.Manual("m", @"C:\m.exe", "7")));
        Assert.Contains("aumid:a_b!c", IdentityKeys.For(Find.Packaged("p", "A_b!C")));
        Assert.Contains("uri:battlenet://game/auks", IdentityKeys.For(Find.Desktop("Call of Duty", "battlenet://game/auks")));
        Assert.NotEmpty(IdentityKeys.For(new AppCandidate { Source = AppSources.AppsFolder, Name = "odd", Launch = new LaunchSpec(LaunchKind.AppsFolder, "Microsoft.AutoGenerated.{1}") }));
    }
}

public class ExeRulesTests
{
    private static ExeFacts Exe(string path, bool gui = true, bool icon = true, string? product = null, string? description = null, string? company = "Vendor", long size = 1000) =>
        new() { Path = path, IsGui = gui, HasIcon = icon, ProductName = product, FileDescription = description, CompanyName = company, Size = size };

    private static ExeFacts? Best(string folder, params ExeFacts[] programs) =>
        Best(folder, ExeRules.ProgramFilesThreshold, false, programs);

    private static ExeFacts? Best(string folder, double threshold, bool needNameMatch, params ExeFacts[] programs) =>
        ExeRules.PickBest(programs.Select(p => new ProgramFile(p.Path, p.Size, [folder])), path => programs.Single(p => p.Path == path), threshold, needNameMatch);

    [Fact]
    public void Picks_the_main_program_among_its_helpers()
    {
        const string f = @"C:\Program Files\NZXT CAM\";
        var best = Best("NZXT CAM", Exe(f + "NZXT CAM.exe", product: "NZXT CAM"), Exe(f + "Uninstall NZXT CAM.exe", product: "NZXT CAM"), Exe(f + "cam_helper.exe", product: "NZXT CAM"),
            Exe(f + "service.exe", product: "NZXT CAM service"), Exe(f + "nzxt-cli.exe", gui: false, product: "NZXT CAM"), Exe(f + "updater.exe"), Exe(f + "crashpad_handler.exe"));
        Assert.Equal("NZXT CAM.exe", PathRules.FileName(best!.Path));
    }

    [Fact]
    public void Finds_a_program_named_with_initials() =>
        Assert.NotNull(Best("RivaTuner Statistics Server", Exe(@"C:\Program Files (x86)\RivaTuner Statistics Server\RTSS.exe", product: "RivaTuner Statistics Server")));

    [Theory]
    [InlineData("unins000.exe")]
    [InlineData("setup.exe")]
    [InlineData("vc_redist.x64.exe")]
    [InlineData("AMDSoftwareCompatibilityTool.exe")]
    [InlineData("crashpad_handler.exe")]
    [InlineData("OneDriveStandaloneUpdater.exe")]
    [InlineData("7z.exe")]
    [InlineData("gitk.exe")]
    [InlineData("chromedriver.exe")]
    public void Knows_files_that_are_never_the_app(string file) => Assert.True(ExeRules.IsNeverAnApp(file));

    [Theory]
    [InlineData("Discord.exe")]
    [InlineData("7zFM.exe")]
    [InlineData("obs64.exe")]
    [InlineData("Streamlabs OBS.exe")]
    [InlineData("SoundSwitch.exe")]
    [InlineData("Postman.exe")]
    [InlineData("TeamViewer.exe")]
    [InlineData("GIMP-3.exe")]
    public void Does_not_condemn_real_apps(string file) => Assert.False(ExeRules.IsNeverAnApp(file));

    [Fact]
    public void Stray_programs_in_app_data_are_ignored()
    {
        var stray = Exe(@"C:\Users\me\AppData\Local\QxzkWVbn\setup64.exe", product: "Something", company: null);
        Assert.Null(Best("QxzkWVbn", ExeRules.AppDataThreshold, true, stray));
        var named = Exe(@"C:\Users\me\AppData\Local\QxzkWVbn\payload.exe");
        Assert.Null(Best("QxzkWVbn", ExeRules.AppDataThreshold, true, named));
    }

    [Fact]
    public void Opens_no_more_files_than_needed()
    {
        const string f = @"C:\Program Files\Tool\";
        var opened = new List<string>();
        var best = ExeRules.PickBest([new(f + "extra.exe", 9, ["Tool"]), new(f + "Tool.exe", 5, ["Tool"]), new(f + "other.exe", 7, ["Tool"]), new(f + "unins000.exe", 7, ["Tool"])],
            path => { opened.Add(path); return Exe(path, product: "Tool", description: "Tool"); }, ExeRules.ProgramFilesThreshold);
        Assert.Equal(f + "Tool.exe", best!.Path);
        Assert.Equal([f + "Tool.exe"], opened);
    }

    [Fact]
    public void Picking_agrees_with_scoring_every_file()
    {
        string[] stems = ["Tool", "ToolBox", "Tool64", "main", "other", "Big Tool", "tl"];
        string?[] texts = [null, "Tool", "Tool Suite", "Unrelated"];
        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var programs = stems.Select(s => Exe($@"C:\X\{s}.exe", gui: random.Next(4) > 0, icon: random.Next(3) > 0, product: texts[random.Next(4)], description: texts[random.Next(4)], size: random.Next(5))).ToArray();
            random.Shuffle(programs);
            var highest = programs.Max(p => ExeRules.Score(p, ["Tool"]));
            var expected = highest >= ExeRules.ProgramFilesThreshold ? highest : null;
            Assert.Equal(expected, Best("Tool", programs) is { } best ? ExeRules.Score(best, ["Tool"]) : null);
        }
    }

    [Theory]
    [InlineData("excel.exe", "Microsoft Office", "Microsoft Excel", "Microsoft Office", "Microsoft Excel")]
    [InlineData("RTSS.exe", "RivaTuner Statistics Server", null, "RivaTuner Statistics Server", "RivaTuner Statistics Server")]
    [InlineData("app.exe", "Electron", "Electron", "My Tool", "My Tool")]
    [InlineData("obs64.exe", "OBS Studio", "OBS Studio", "obs-studio", "OBS Studio")]
    public void Chooses_a_presentable_name(string file, string? product, string? description, string folder, string expected) =>
        Assert.Equal(expected, ExeRules.DisplayName(Exe(@"C:\X\" + file, product: product, description: description), folder));
}

public class PublishersTests
{
    [Theory]
    [InlineData("Valve Corporation", "Valve Corporation")]
    [InlineData("CN=Someone, O=Org", null)]
    [InlineData("ms-resource:PublisherDisplayName", null)]
    [InlineData(@"BraveSoftware\Brave-Browser", null)]
    [InlineData("  ", null)]
    [InlineData("\"Quoted\"", "Quoted")]
    public void Cleans(string raw, string? expected) => Assert.Equal(expected, Publishers.Clean(raw));

    [Fact]
    public void Compares_by_company()
    {
        Assert.True(Publishers.Same("Mozilla", "Mozilla Corporation"));
        Assert.False(Publishers.Same("Mozilla", "Google LLC"));
        Assert.False(Publishers.Same(null, "Google LLC"));
    }
}

public class CatalogDiffTests
{
    private static AppEntry Entry(string id, string name = "A") => new() { Id = id, Name = name, Launch = new LaunchSpec(LaunchKind.ShellItem, @"C:\a.lnk"), Keys = ["exe:a"], OriginPaths = ["x"] };

    [Fact]
    public void Reports_added_removed_and_updated()
    {
        var difference = CatalogDiff.Compare([Entry("1"), Entry("2"), Entry("3")], [Entry("2"), Entry("3", "renamed"), Entry("4")]);
        Assert.Equal("4", Assert.Single(difference.Added).Id);
        Assert.Equal("1", Assert.Single(difference.Removed).Id);
        Assert.Equal("renamed", Assert.Single(difference.Updated).Name);
    }

    [Fact]
    public void Bookkeeping_is_not_an_update_but_is_worth_saving()
    {
        var (a, b) = (Entry("1"), Entry("1") with { Keys = ["exe:a", "lnk:b"], Sources = AppSources.Desktop });
        Assert.Empty(CatalogDiff.Compare([a], [b]).Updated);
        Assert.False(CatalogDiff.Identical([a], [b]));
        Assert.True(CatalogDiff.Identical([a], [Entry("1")])); // equal lists that are different objects
    }

    [Fact]
    public void New_version_or_launch_route_is_an_update()
    {
        Assert.Single(CatalogDiff.Compare([Entry("1")], [Entry("1") with { Version = "2" }]).Updated);
        Assert.Single(CatalogDiff.Compare([Entry("1")], [Entry("1") with { Launch = new LaunchSpec(LaunchKind.ShellItem, @"C:\b.lnk") }]).Updated);
    }
}

public class GameManifestTests
{
    private const string Acf = """
        "AppState"
        {
            "appid"  "381210"
            "name"   "Dead by Daylight"
            "StateFlags"  "4"
            "installdir"  "Dead by Daylight"
            "UserConfig" { "language" "english" }
        }
        """;

    [Fact]
    public void Reads_an_installed_steam_game()
    {
        var game = GameManifests.Steam(Acf)!;
        Assert.Equal(("381210", "Dead by Daylight", "Dead by Daylight", "steam://rungameid/381210", EntryKind.Game), (game.Id, game.Name, game.InstallFolder, game.LaunchUri, game.Kind));
    }

    [Theory]
    [InlineData("\"StateFlags\"  \"4\"", "\"StateFlags\"  \"1026\"")] // still downloading
    [InlineData("Dead by Daylight", "Steamworks Common Redistributables")]
    [InlineData("Dead by Daylight", "Proton 9.0 (Beta)")]
    [InlineData("Dead by Daylight", "Proton Experimental")]
    [InlineData("Dead by Daylight", "SILENT HILL 2 Soundtrack")]
    [InlineData("Dead by Daylight", "Counter-Strike Global Offensive - Dedicated Server")]
    [InlineData("Dead by Daylight", "Steam Linux Runtime 3.0 (sniper)")]
    [InlineData("\"name\"", "\"nom\"")]
    public void Skips_what_cannot_be_played(string replace, string with) => Assert.Null(GameManifests.Steam(Acf.Replace(replace, with)));

    [Fact]
    public void Updating_game_is_still_installed() => Assert.NotNull(GameManifests.Steam(Acf.Replace("\"4\"", "\"1030\"")));

    [Fact]
    public void Software_on_steam_is_an_app_not_a_game() => Assert.Equal(EntryKind.App, GameManifests.Steam(Acf.Replace("381210", "431960"))!.Kind);

    [Theory]
    [InlineData("")]
    [InlineData("\"AppState\" {")]
    [InlineData("}}}\"")]
    [InlineData("\0\0\0\0")]
    public void Damaged_manifest_is_skipped(string text) => Assert.Null(GameManifests.Steam(text));

    [Fact]
    public void Reads_library_folders_of_both_layouts()
    {
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"G:\SteamLibrary"], GameManifests.SteamLibraries("""
            "libraryfolders" { "0" { "path" "C:\\Program Files (x86)\\Steam" "apps" { "228980" "1" } } "1" { "path" "G:\\SteamLibrary" } }
            """));
        Assert.Equal([@"D:\Games\Steam"], GameManifests.SteamLibraries("""
            "LibraryFolders" { "TimeNextStatsReport" "123" "1" "D:\\Games\\Steam" }
            """));
    }

    private const string Item = """
        { "AppName": "Eel", "DisplayName": "Kena", "InstallLocation": "D:/Epic/Kena", "LaunchExecutable": "Kena/Kena.exe", "CatalogNamespace": "ns", "CatalogItemId": "cat",
          "MainGameAppName": "Eel", "bIsIncompleteInstall": false, "AppCategories": ["public", "games", "applications"] }
        """;

    [Fact]
    public void Reads_an_installed_epic_game()
    {
        var game = GameManifests.Epic(Item)!;
        Assert.Equal(("Kena", @"D:\Epic\Kena", @"Kena\Kena.exe", EntryKind.Game), (game.Name, game.InstallFolder, game.Executable, game.Kind));
        Assert.Equal("com.epicgames.launcher://apps/ns%3Acat%3AEel?action=launch&silent=true", game.LaunchUri);
    }

    [Theory]
    [InlineData("false", "true")]
    [InlineData("\"MainGameAppName\": \"Eel\"", "\"MainGameAppName\": \"Other\"")]
    [InlineData("\"games\"", "\"addons\"")]
    [InlineData("{ \"AppName\"", "\"AppName\"")]
    public void Skips_epic_add_ons_and_unfinished_installs(string replace, string with) => Assert.Null(GameManifests.Epic(Item.Replace(replace, with)));
}
