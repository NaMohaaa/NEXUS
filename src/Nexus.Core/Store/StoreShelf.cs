namespace Nexus.Core.Store;

/// <summary>Color is that of the tile while there is no icon, with a white letter on it.</summary>
public sealed record StoreOffer(string Id, string Name, string Text, string Color)
{
    /// <summary>For an app that is only in the Microsoft Store: its page there. NaRa opens it and installs nothing itself.</summary>
    public string? StorePage { get; init; }
}

public sealed record StoreSection(string Name, IReadOnlyList<StoreOffer> Offers);

/// <summary>
/// What a new PC usually needs. Names of sections and texts are English here and go through L.T where they are shown; StoreShelfTests
/// finds what lacks a translation. Before an app is added: its entry in WinGet has a setup that runs without questions (not
/// "portable", no InstallLocationRequired), and no agreements.
/// </summary>
public static class StoreShelf
{
    public static IReadOnlyList<StoreSection> Sections { get; } =
    [
        new("The first things",
        [
            new("Google.Chrome", "Google Chrome", "Browser that syncs with your Google account", "#4285F4"),
            new("Mozilla.Firefox", "Firefox", "Independent browser that blocks trackers", "#E3560B"),
            new("Vivaldi.Vivaldi", "Vivaldi", "Browser you can arrange your own way", "#EF3939"),
            new("Bitwarden.Bitwarden", "Bitwarden", "Keeps all your passwords in one safe place", "#175DDC"),
            new("Google.GoogleDrive", "Google Drive", "Your Google Drive files in File Explorer", "#188038"),
        ]),
        new("Talk",
        [
            new("Discord.Discord", "Discord", "Talk, chat and share your screen", "#5865F2"),
            // Searching for it in WinGet only finds other makers' apps with its name.
            new("9NKSQGP7F2NH", "WhatsApp", "Your chats and calls, linked to your phone", "#128C7E") { StorePage = "ms-windows-store://pdp/?ProductId=9NKSQGP7F2NH" },
            new("Telegram.TelegramDesktop", "Telegram", "Messages, groups and channels", "#1E88C7"),
            new("Zoom.Zoom", "Zoom", "Video meetings and online classes", "#0B5CFF"),
            new("Microsoft.Teams", "Microsoft Teams", "Meetings and chat for school and work", "#5B5FC7"),
            new("OpenWhisperSystems.Signal", "Signal", "Private messages and calls", "#3A76F0"),
            new("SlackTechnologies.Slack", "Slack", "Chat for teams, sorted by topic", "#611F69"),
            new("Mozilla.Thunderbird", "Thunderbird", "All your email accounts in one place", "#0A73D9"),
        ]),
        new("Games",
        [
            new("Valve.Steam", "Steam", "The biggest store for PC games", "#1B4F72"),
            // WinGet calls it "Legacy": Epic's new launcher is still a preview and is not in WinGet.
            new("EpicGames.EpicGamesLauncher", "Epic Games Launcher", "Fortnite, and free games to collect", "#3A3A3A"),
            new("Mojang.MinecraftLauncher", "Minecraft Launcher", "Build and explore worlds made of blocks", "#4A8B2C"),
            new("ElectronicArts.EADesktop", "EA app", "EA games such as EA SPORTS FC and The Sims", "#E8383D"),
            new("Ubisoft.Connect", "Ubisoft Connect", "Ubisoft games such as Assassin's Creed", "#0070D1"),
            new("GOG.Galaxy", "GOG GALAXY", "New games and classics without copy locks", "#86328A"),
        ]),
        new("Music and video",
        [
            new("Spotify.Spotify", "Spotify", "Music and podcasts to stream", "#169C46"),
            new("VideoLAN.VLC", "VLC media player", "Plays almost any video or audio file", "#D96A00"),
            new("Apple.iTunes", "iTunes", "Your music, and backups of your iPhone", "#D83B7D"),
            new("OBSProject.OBSStudio", "OBS Studio", "Record your screen or stream live", "#464A54"),
            new("HandBrake.HandBrake", "HandBrake", "Makes videos smaller or converts them", "#C2410C"),
        ]),
        new("Work and study",
        [
            new("TheDocumentFoundation.LibreOffice", "LibreOffice", "Free documents, sheets and presentations", "#18A303"),
            new("Adobe.Acrobat.Reader.64-bit", "Adobe Acrobat Reader", "Read, sign and comment on PDF files", "#D7261E"),
            new("Notion.Notion", "Notion", "Notes, plans and tasks, alone or together", "#37352F"),
            new("Obsidian.Obsidian", "Obsidian", "Linked notes that stay on your PC", "#7C3AED"),
            new("Anki.Anki", "Anki", "Flashcards that help you remember", "#2F7FB8"),
            new("GeoGebra.Classic", "GeoGebra Classic", "Graphs, geometry and algebra for school", "#6557D2"),
            new("DigitalScholar.Zotero", "Zotero", "Collects your sources and cites them", "#CC2936"),
        ]),
        // Not "Create": that is the text of a button already, and Arabic has another word for it.
        new("Make and design",
        [
            new("Canva.Canva", "Canva", "Posters, posts and slides from templates", "#7D2AE8"),
            new("dotPDN.PaintDotNet", "paint.net", "Quick and simple photo editing", "#2B6CB0"),
            new("GIMP.GIMP.3", "GIMP", "Photo editing with every tool you need", "#6B5B4B"),
            new("KDE.Krita", "Krita", "Digital painting, comics and animation", "#C026A3"),
            new("Inkscape.Inkscape", "Inkscape", "Logos and drawings that scale to any size", "#404854"),
            new("BlenderFoundation.Blender", "Blender", "3D models, animation and effects", "#D9650B"),
            new("Audacity.Audacity", "Audacity", "Record and edit sound", "#3B4BC8"),
            new("ByteDance.CapCut", "CapCut", "Edit short videos with captions and effects", "#1F2430"),
        ]),
        new("Handy tools",
        [
            new("7zip.7zip", "7-Zip", "Opens ZIP, RAR and other compressed files", "#4B5563"),
            new("Microsoft.PowerToys", "PowerToys", "Extra tools for Windows, by Microsoft", "#0F6CBD"),
            new("voidtools.Everything", "Everything", "Finds any file by name as you type", "#E06A00"),
            new("ShareX.ShareX", "ShareX", "Screenshots and screen recordings", "#2A7DE1"),
            new("QL-Win.QuickLook", "QuickLook", "Preview a file by pressing the space bar", "#3F7CAC"),
            new("LocalSend.LocalSend", "LocalSend", "Send files to your phone over Wi-Fi", "#0D8A7F"),
            new("WinDirStat.WinDirStat", "WinDirStat", "Shows what fills up your drive", "#A16207"),
        ]),
        new("Build",
        [
            new("Microsoft.VisualStudioCode", "Visual Studio Code", "Write code in any language", "#0078D4"),
            new("Git.Git", "Git", "Keeps every version of your code", "#E04E2F"),
            new("GitHub.GitHubDesktop", "GitHub Desktop", "Use GitHub without typing commands", "#6E40C9"),
            new("Python.Python.3.15", "Python 3", "A good first programming language", "#3776AB"),
            new("OpenJS.NodeJS.LTS", "Node.js LTS", "Runs JavaScript outside the browser", "#3C873A"),
            new("Notepad++.Notepad++", "Notepad++", "Light editor for text and code", "#5A8F29"),
            new("ArduinoSA.IDE.stable", "Arduino IDE", "Program Arduino and ESP32 boards", "#00878F"),
        ]),
    ];

    private static readonly Dictionary<string, StoreOffer> ById = Sections.SelectMany(s => s.Offers).ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);

    public static StoreOffer? Find(string id) => ById.GetValueOrDefault(id);
}
