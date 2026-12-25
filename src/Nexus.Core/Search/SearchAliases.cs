using Nexus.Core.Model;

namespace Nexus.Core.Search;

/// <summary>What people type for well-known apps besides their names: what the app does, short forms and Arabic spellings.</summary>
public static class SearchAliases
{
    // Program file without ".exe", package name, or whole app name; then the words.
    private static readonly (string App, string[] Words)[] Known =
    [
        ("chrome", ["browser", "كروم", "قوقل", "جوجل", "متصفح"]),
        ("msedge", ["browser", "ايدج", "متصفح"]),
        ("firefox", ["browser", "فايرفوكس", "فيرفوكس", "متصفح"]),
        ("brave", ["browser", "بريف", "متصفح"]),
        ("opera", ["browser", "اوبرا", "متصفح"]),
        ("comet", ["browser", "perplexity", "متصفح"]),
        ("outlook", ["mail", "email", "اوتلوك", "بريد", "ايميل"]),
        ("Microsoft.OutlookForWindows", ["mail", "email", "اوتلوك", "بريد", "ايميل"]),
        ("winword", ["ms word", "وورد"]),
        ("excel", ["ms excel", "spreadsheet", "اكسل"]),
        ("powerpnt", ["ms powerpoint", "ppt", "presentation", "slides", "بوربوينت"]),
        ("MSTeams", ["ms teams", "تيمز"]),
        ("whatsapp", ["واتساب", "واتس اب", "وتساب"]),
        ("5319275A.WhatsAppDesktop", ["واتساب", "واتس اب", "وتساب"]),
        ("discord", ["دسكورد", "ديسكورد"]),
        ("spotify", ["music", "سبوتيفاي", "موسيقى"]),
        ("steam", ["ستيم"]),
        ("telegram", ["تيليجرام", "تلجرام", "تليقرام"]),
        ("BytedancePte.Ltd.TikTok", ["تيك توك"]),
        ("vlc", ["video player", "مشغل فيديو"]),
        ("potplayermini64", ["video player", "بوت بلاير", "مشغل فيديو"]),
        ("winrar", ["unzip", "extract", "archive", "وينرار", "فك الضغط"]),
        ("7zfm", ["unzip", "extract", "archive", "rar", "فك الضغط"]),
        ("Microsoft.ScreenSketch", ["screenshot", "screen capture", "لقطة شاشة", "تصوير الشاشة"]),
        ("Microsoft.WindowsAlarms", ["alarm", "timer", "stopwatch", "الساعة", "منبه", "مؤقت"]),
        ("Microsoft.WindowsCalculator", ["حاسبة", "الالة الحاسبة"]),
        ("Microsoft.WindowsCamera", ["webcam", "كاميرا"]),
        ("Microsoft.WindowsNotepad", ["text editor", "مفكرة", "المفكرة"]),
        ("Microsoft.Paint", ["رسام", "الرسام"]),
        ("Microsoft.OneDrive.Photos", ["pictures", "gallery", "صور", "الصور"]),
        ("Microsoft.Windows.Photos", ["pictures", "gallery", "صور", "الصور"]),
        ("Microsoft.WindowsStore", ["متجر", "المتجر"]),
        ("Microsoft.BingWeather", ["الطقس"]),
        ("windows.immersivecontrolpanel", ["options", "preferences", "wifi", "bluetooth", "اعدادات", "الاعدادات", "ضبط"]),
        ("file explorer", ["this pc", "my computer", "folders", "documents", "downloads", "ملفات", "الكمبيوتر", "مستكشف الملفات"]),
        ("control panel", ["لوحة التحكم"]),
        // The same two under the id Windows gives them, because their names are in the language of Windows.
        ("Microsoft.Windows.Explorer", ["file explorer", "this pc", "my computer", "folders", "documents", "downloads", "ملفات", "الكمبيوتر", "مستكشف الملفات"]),
        ("Microsoft.Windows.ControlPanel", ["control panel", "لوحة التحكم"]),
        ("taskmgr", ["مدير المهام"]),
    ];

    public static IReadOnlyList<string> For(AppEntry entry)
    {
        var program = entry.TargetPath is { } path ? Path.GetFileNameWithoutExtension(path) : null;
        // A web app runs inside a browser without being one.
        if (entry.Arguments?.Contains("--app", StringComparison.OrdinalIgnoreCase) == true) program = null;
        foreach (var (app, words) in Known)
            if (string.Equals(app, program, StringComparison.OrdinalIgnoreCase) || string.Equals(app, entry.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(app, entry.Aumid, StringComparison.OrdinalIgnoreCase) || entry.PackageFamilyName?.StartsWith(app + "_", StringComparison.OrdinalIgnoreCase) == true)
                return words;
        return [];
    }
}
