using Nexus.Core.Categorization;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Tests.CoreServices;

public sealed class CategorizerTests
{
    private readonly RuleBasedCategorizer _categorizer = new();

    private string Categorize(string name, string? target = null, string? publisher = null, string? arguments = null, string? aumid = null,
        string? package = null, string? folder = null, string? description = null, EntryKind kind = EntryKind.App) => _categorizer.Categorize(new AppEntry
    {
        Id = "x", Name = name, Launch = new LaunchSpec(LaunchKind.ShellItem, target ?? @"C:\x.lnk"), TargetPath = target, Publisher = publisher,
        Arguments = arguments, Aumid = aumid, PackageFamilyName = package, InstallLocation = folder, Description = description, Kind = kind,
    });

    [Theory] // apps of Windows, whose names are in the language of Windows
    [InlineData("Microsoft.BingSports", "internet")]
    [InlineData("Microsoft.BingFinance", "internet")]
    [InlineData("Microsoft.Microsoft3DViewer", "creative")]
    [InlineData("Microsoft.Print3D", "creative")]
    [InlineData("Microsoft.RemoteDesktop", "utilities")]
    [InlineData("Microsoft.WindowsCalculator", "productivity")]
    public void Apps_of_Windows_are_known_without_their_name(string package, string category) =>
        Assert.Equal(category, Categorize("名前", aumid: package + "_8wekyb3d8bbwe!App", package: package + "_8wekyb3d8bbwe"));

    [Fact]
    public void The_rules_do_not_contradict_each_other() => Assert.Empty(new RuleTable(CategoryRules.All).Conflicts);

    [Fact]
    public void Every_rule_set_is_a_real_category() =>
        Assert.All(CategoryRules.All, r => Assert.Contains(BuiltInCategories.All, c => c.Id == r.Category));

    [Fact]
    public void What_the_scanner_knows_for_certain_is_not_second_guessed()
    {
        Assert.Equal("games", Categorize("Blender", kind: EntryKind.Game));
        Assert.Equal("system", Categorize("Notepad", kind: EntryKind.SystemTool));
    }

    [Theory]
    [InlineData("communication", "Discord", "WhatsApp", "Microsoft Teams", "Outlook", "Outlook (classic)", "Telegram Desktop", "Slack", "Zoom Workplace", "Skype for Business", "Signal", "Thunderbird")]
    [InlineData("internet", "Brave", "Google Chrome", "Firefox", "Mozilla Firefox (x64 ar)", "Comet", "Microsoft Edge", "Opera GX", "UrbanVPN", "qBittorrent 5.0", "Free Download Manager", "Tor Browser")]
    [InlineData("creative", "Blender 5.1", "DaVinci Resolve", "Canva", "Autodesk Fusion", "Shapr3D", "Bambu Studio", "OBS Studio", "Streamlabs Desktop", "Adobe Photoshop 2025", "GIMP 3.0", "Paint", "Microsoft Clipchamp", "CapCut", "FL Studio 2025", "TikTok LIVE Studio", "Video2X")]
    [InlineData("development", "Visual Studio Code", "Microsoft Visual Studio Code (User)", "Arduino IDE", "Node.js", "Python 3.14", "KiCad 10.0", "Git", "Git Bash", "Terminal", "Windows Terminal", "Docker Desktop", "IntelliJ IDEA 2025.1", "GitHub Desktop", "Inno Setup Compiler", "Ollama", "Notepad++ (64-bit x64)", "JLCONE", "Unity Hub", "uv")]
    [InlineData("media", "Spotify", "PotPlayer 64 bit", "iTunes", "SoundCloud - Music & Songs", "VLC media player", "Media Player", "Windows Media Player Legacy", "Netflix", "Photos", "TikTok", "Kodi", "MovieBoxPro.exe")]
    [InlineData("productivity", "Word", "Microsoft Word 2024 - en-us", "Excel", "PowerPoint", "OneNote", "ChatGPT", "Claude", "Notepad", "Calculator", "Adobe Acrobat Reader", "Notion", "Obsidian", "LibreOffice Writer", "Microsoft OneDrive", "Copilot", "Sticky Notes (new)")]
    [InlineData("hardware", "NVIDIA App", "Logitech G HUB", "NZXT CAM 4.76.9", "MSI Afterburner 4.6.6", "RGBFusion", "Realtek Audio Console", "FURY CTRL", "Razer Synapse", "HWiNFO64", "CPU-Z", "Elgato Stream Deck", "ASUS DriverHub", "vJoy Device List", "RivaTuner Statistics Server 7.3.7")]
    [InlineData("games", "Steam", "Battle.net", "Riot Client", "Epic Games Launcher", "Rockstar Games Launcher", "XBOX", "PCSX2", "GOG GALAXY", "Overwatch", "Call of Duty: Black Ops 6", "Dead by Daylight", "Minecraft Launcher", "EA app", "Ubisoft Connect", "Playnite")]
    [InlineData("utilities", "7-Zip File Manager", "7-Zip 25.01 (x64)", "WinRAR", "Revo Uninstaller 2.7.5", "SoundSwitch", "EarTrumpet", "PowerToys (Preview)", "Everything", "ShareX", "Snipping Tool", "Clock", "Phone Link", "Bitwarden", "Malwarebytes", "Cheat Engine 7.6", "TeamViewer")]
    [InlineData("system", "Settings", "Control Panel", "Task Manager", "Microsoft Store", "File Explorer", "Windows Security", "Microsoft Visual C++ 2013 Redistributable (x64) - 12.0.40664", "Get Help", "Registry Editor")]
    public void Well_known_apps_are_recognised_by_name_alone(string expected, params string[] names) =>
        Assert.All(names, name => Assert.Equal((name, expected), (name, Categorize(name))));

    [Theory]
    [InlineData("Call of Duty: Codename", "games")]
    [InlineData("Codename Eagle", "other")]
    [InlineData("Wordle Unlimited", "other")]
    [InlineData("Teamspirit", "other")]
    [InlineData("Excelsior", "other")]
    [InlineData("Discordant", "other")]
    [InlineData("The Steamer", "other")]
    [InlineData("Gitarren Trainer", "other")]
    [InlineData("Paintball Arena", "other")]
    public void Parts_of_words_do_not_count(string name, string expected) => Assert.Equal(expected, Categorize(name));

    [Theory]
    [InlineData("Claude Code", "development")]
    [InlineData("TikTok LIVE Studio", "creative")]
    [InlineData("Elgato Studio", "creative")]
    [InlineData("iCloud Passwords", "utilities")]
    [InlineData("Chrome Remote Desktop", "utilities")]
    [InlineData("GitHub Copilot", "development")]
    [InlineData("Roblox Studio", "development")]
    public void The_most_specific_rule_wins(string name, string expected) => Assert.Equal(expected, Categorize(name));

    [Fact]
    public void Program_package_folder_and_publisher_are_used_when_the_name_says_nothing()
    {
        Assert.Equal("development", Categorize("Calculator Tools 10.0", @"C:\Program Files\KiCad\10.0\bin\pcb_calculator.exe"));
        Assert.Equal("development", Categorize("Whatever", @"C:\Program Files\KiCad\10.0\bin\new-tool.exe"));
        Assert.Equal("creative", Categorize("Proxy Thing", @"C:\Program Files\Blackmagic Design\DaVinci Resolve\Helper.exe"));
        Assert.Equal("games", Categorize("Unheard Of", @"G:\SteamLibrary\steamapps\common\Unheard Of\run.exe"));
        Assert.Equal("games", Categorize("Unheard Of", folder: @"C:/Riot Games/Unheard Of"));
        Assert.Equal("games", Categorize("Unheard Of", publisher: "CAPCOM Co., Ltd."));
        Assert.Equal("hardware", Categorize("Control Utility", publisher: "Logitech, Inc."));
        Assert.Equal("productivity", Categorize("Untitled", aumid: "Anthropic.Claude.ArtifactApp.0001"));
        Assert.Equal("communication", Categorize("Contacts", aumid: "Microsoft.M365Companions_8wekyb3d8bbwe!People", package: "Microsoft.M365Companions_8wekyb3d8bbwe"));
        Assert.Equal("productivity", Categorize("Cal", aumid: "Microsoft.M365Companions_8wekyb3d8bbwe!Calendar", package: "Microsoft.M365Companions_8wekyb3d8bbwe"));
        Assert.Equal("system", Categorize("Some Console", @"C:\Windows\System32\something.exe"));
        Assert.Equal("system", Categorize("Some Console", aumid: @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\something.exe"));
        Assert.Equal("system", Categorize("Hilfe", @"C:\Windows\hh.exe"));
        Assert.Equal("media", Categorize("Tunes", description: "A tiny music player for your desktop"));
        Assert.Equal("other", Categorize("Zyx", @"D:\Zyx\zyx.exe", "Zyx GmbH", description: "Zyx"));
    }

    [Theory]
    [InlineData("431960", "Wallpaper Engine", "utilities")]
    [InlineData("365670", "Blender", "creative")]
    [InlineData("993090", "Lossless Scaling", "utilities")]
    [InlineData("629520", "Soundpad", "utilities")]
    [InlineData("250820", "SteamVR", "hardware")]
    [InlineData("381210", "Dead by Daylight", "games")]
    public void Software_from_Steam_is_not_a_game(string id, string name, string expected)
    {
        var app = GameManifests.Steam($$""" "AppState" { "appid" "{{id}}" "name" "{{name}}" "installdir" "{{name}}" "StateFlags" "4" } """)!;
        Assert.Equal(expected, Categorize(app.Name, app.LaunchUri, folder: @"G:\SteamLibrary\steamapps\common\" + app.InstallFolder, kind: app.Kind));
    }

    [Fact]
    public void Programs_that_only_start_something_else_are_ignored()
    {
        Assert.Equal("media", Categorize("Some music bot", @"C:\Windows\System32\conhost.exe", arguments: "--headless run.cmd"));
        Assert.Equal("other", Categorize("Zyx", @"C:\Program Files\BraveSoftware\Brave-Browser\Application\chrome_proxy.exe", arguments: "--profile-directory=Default --app-id=abc"));
        Assert.Equal("internet", Categorize("Zyx", @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe"));
        Assert.Equal("development", Categorize("Node.js command prompt", @"C:\Windows\System32\cmd.exe", arguments: "/k nodevars.bat"));
    }

    [Fact]
    public void User_names_in_paths_mean_nothing()
    {
        Assert.Equal("other", Categorize("Zyx", @"C:\Users\git\AppData\Local\Programs\Zyx\zyx.exe"));
        Assert.Equal("internet", Categorize("UrbanVPN", @"C:\WINDOWS\Installer\{7998CAE9-FE17-41C2-97D8-294C383653A3}\urbanvpnapp.exe"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("🚀")]
    [InlineData("---")]
    public void Empty_names_are_other(string name) => Assert.Equal("other", Categorize(name, target: "", publisher: "", folder: "", description: ""));

    [Fact]
    public void Works_from_many_threads()
    {
        var results = Enumerable.Range(0, 2000).AsParallel().Select(i => new RuleBasedCategorizer().Categorize(new AppEntry
        {
            Id = "x", Name = i % 2 == 0 ? "Discord" : "Steam", Launch = new LaunchSpec(LaunchKind.ShellItem, "x"),
        })).ToArray();
        Assert.Equal(1000, results.Count(r => r == "communication"));
        Assert.Equal(1000, results.Count(r => r == "games"));
    }
}
