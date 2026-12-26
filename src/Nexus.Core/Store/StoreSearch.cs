using Nexus.Core.Localization;
using Nexus.Core.Search;

namespace Nexus.Core.Store;

/// <summary>
/// Searches the shelf by what its apps do, in English and Arabic. WinGet only knows names and tags in Latin letters: "browser" finds
/// neither Chrome nor Firefox there, and an Arabic word finds nothing.
/// </summary>
public static class StoreSearch
{
    /// <summary>What people type in Arabic, and in English besides the name and the text on the card.</summary>
    public static IReadOnlyDictionary<string, string> Words { get; } = new Dictionary<string, string>
    {
        ["Google.Chrome"] = "كروم|قوقل|جوجل|متصفح", ["Mozilla.Firefox"] = "فايرفوكس|فيرفوكس|متصفح", ["Vivaldi.Vivaldi"] = "فيفالدي|متصفح",
        ["Bitwarden.Bitwarden"] = "password manager|كلمات المرور|كلمة السر", ["Google.GoogleDrive"] = "cloud|قوقل درايف|جوجل درايف",
        ["Discord.Discord"] = "دسكورد|ديسكورد", ["9NKSQGP7F2NH"] = "واتساب|واتس اب|وتساب", ["Telegram.TelegramDesktop"] = "تيليجرام|تلجرام|تليقرام|تيليغرام",
        ["Zoom.Zoom"] = "زوم", ["Microsoft.Teams"] = "ms teams|تيمز", ["OpenWhisperSystems.Signal"] = "سيجنال|سيغنال", ["SlackTechnologies.Slack"] = "سلاك",
        ["Mozilla.Thunderbird"] = "mail|بريد|ايميل", ["Valve.Steam"] = "ستيم|العاب", ["EpicGames.EpicGamesLauncher"] = "فورتنايت|ايبك|ابيك|العاب",
        ["Mojang.MinecraftLauncher"] = "ماينكرافت|ماين كرافت", ["ElectronicArts.EADesktop"] = "fifa|فيفا", ["Ubisoft.Connect"] = "uplay|يوبيسوفت",
        ["Spotify.Spotify"] = "سبوتيفاي|موسيقى|اغاني", ["VideoLAN.VLC"] = "video player|مشغل فيديو", ["Apple.iTunes"] = "ايتونز|ايفون",
        ["OBSProject.OBSStudio"] = "screen recorder|streaming|تصوير الشاشة|بث", ["HandBrake.HandBrake"] = "video converter|تحويل فيديو",
        ["TheDocumentFoundation.LibreOffice"] = "office|word|excel|powerpoint|وورد|اكسل|بوربوينت|اوفيس", ["Adobe.Acrobat.Reader.64-bit"] = "pdf reader|ادوبي|بي دي اف",
        ["Notion.Notion"] = "نوشن|ملاحظات", ["Obsidian.Obsidian"] = "notes|ملاحظات", ["Canva.Canva"] = "كانفا|تصميم", ["dotPDN.PaintDotNet"] = "رسام|تعديل صور",
        ["GIMP.GIMP.3"] = "photoshop|فوتوشوب|تعديل صور", ["KDE.Krita"] = "drawing|رسم", ["Inkscape.Inkscape"] = "illustrator|vector|شعار",
        ["BlenderFoundation.Blender"] = "بلندر", ["Audacity.Audacity"] = "audio editor|تسجيل صوت", ["ByteDance.CapCut"] = "video editor|كاب كات|كابكات|مونتاج",
        ["7zip.7zip"] = "winrar|unzip|extract|وينرار|فك الضغط", ["ShareX.ShareX"] = "screenshot|لقطة شاشة|تصوير الشاشة", ["Microsoft.VisualStudioCode"] = "vscode|برمجة",
        ["Python.Python.3.15"] = "بايثون|برمجة", ["ArduinoSA.IDE.stable"] = "اردوينو",
    };

    private static readonly SearchEngine Shelf = Index();

    /// <summary>The ids of the offers that fit, best first.</summary>
    public static IReadOnlyList<string> OnShelf(string text) => [.. Shelf.Search(text, 12).Select(h => h.Id)];

    /// <summary>What to ask WinGet for: names there are in Latin letters, so Arabic letters mean the wrong keyboard layout.</summary>
    public static string ForWinget(string text) => KeyboardLayout.HasArabic(text) && KeyboardLayout.ToLatin(text) is [var latin, ..] ? latin : text;

    private static SearchEngine Index()
    {
        var engine = new SearchEngine();
        engine.Rebuild(StoreShelf.Sections.SelectMany(s => s.Offers.Select(o =>
            new SearchDocument(o.Id, o.Name, null, s.Name, [o.Text, Arabic.Text(o.Text), Arabic.Text(s.Name), .. Words.GetValueOrDefault(o.Id)?.Split('|') ?? []], 0))));
        return engine;
    }
}
