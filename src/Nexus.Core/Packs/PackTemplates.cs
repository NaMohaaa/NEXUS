using Nexus.Core.Store;

namespace Nexus.Core.Packs;

/// <summary>Packs to start from, with apps from the shelf only. "Make it mine" turns one into a pack of the user.</summary>
public static class PackTemplates
{
    public static IReadOnlyList<Pack> Create() =>
    [
        New("everyday", L.T("Everyday"), L.T("What most people want on a new PC"), "\uE80F", "#22B8DB",
            "Google.Chrome", "9NKSQGP7F2NH", "VideoLAN.VLC", "Spotify.Spotify", "7zip.7zip", "Bitwarden.Bitwarden"),
        New("gaming", L.T("Gaming"), L.T("The big game stores, voice chat and streaming"), "\uE7FC", "#9A7BF5",
            "Valve.Steam", "EpicGames.EpicGamesLauncher", "ElectronicArts.EADesktop", "Discord.Discord", "OBSProject.OBSStudio"),
        New("school", L.T("School"), L.T("Write, learn and join your classes"), "\uE7BE", "#2FBF93",
            "TheDocumentFoundation.LibreOffice", "Adobe.Acrobat.Reader.64-bit", "Microsoft.Teams", "Zoom.Zoom", "Anki.Anki", "GeoGebra.Classic", "Notion.Notion"),
        New("creator", L.T("Creator"), L.T("Pictures, drawings, video and sound"), "\uE790", "#E86AA6",
            "Canva.Canva", "GIMP.GIMP.3", "KDE.Krita", "ByteDance.CapCut", "Audacity.Audacity", "BlenderFoundation.Blender", "OBSProject.OBSStudio"),
        New("developer", L.T("Developer"), L.T("Write code, keep its history and try it out"), "\uE943", "#5B8CFF",
            "Microsoft.VisualStudioCode", "Git.Git", "GitHub.GitHubDesktop", "Python.Python.3.15", "OpenJS.NodeJS.LTS", "Notepad++.Notepad++"),
    ];

    private static Pack New(string id, string name, string description, string glyph, string color, params ReadOnlySpan<string> apps)
    {
        var offers = new List<PackApp>(apps.Length);
        foreach (var app in apps)
            if (StoreShelf.Find(app) is { } offer) offers.Add(new(offer.Id, offer.Name));
        return new("ready_" + id, name, description, glyph, color, offers);
    }
}
