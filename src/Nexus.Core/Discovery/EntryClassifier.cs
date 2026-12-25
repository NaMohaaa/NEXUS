using System.Text.RegularExpressions;
using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Core.Discovery;

public readonly record struct Classification(EntryKind Kind, string? Reason);

/// <summary>What is known about an entry before it is classified. Target is a path or a URI.</summary>
public readonly record struct ClassifierInput(
    string Name,
    string? Target = null,
    string? Arguments = null,
    string? Aumid = null,
    bool TargetIsFolder = false);

/// <summary>
/// Decides whether something in the Start menu is an app or one of the things around it: uninstallers, manuals,
/// web links, maintenance helpers, Windows' own tools. Names decide only where the target does not.
/// </summary>
public static partial class EntryClassifier
{
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.Ordinal)
    {
        ".chm", ".hlp", ".pdf", ".txt", ".htm", ".html", ".mht", ".rtf", ".md", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".csv",
        ".log", ".ini", ".cfg", ".xml", ".json", ".nfo", ".wri", ".epub", ".ps", ".xps", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".mp4", ".mp3", ".wav",
        ".zip", ".rar", ".7z", ".iso",
    };

    // Programs in the Windows folder that people open for their own sake.
    private static readonly HashSet<string> EverydayWindowsPrograms = new(StringComparer.Ordinal)
    {
        "notepad.exe", "calc.exe", "mspaint.exe", "snippingtool.exe", "explorer.exe", "taskmgr.exe", "cmd.exe", "powershell.exe", "wt.exe",
    };

    // Windows programs that run something else, so what they are given decides.
    private static readonly HashSet<string> Hosts = new(StringComparer.Ordinal)
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "conhost.exe", "explorer.exe", "notepad.exe",
        "hh.exe", "write.exe", "wordpad.exe", "msiexec.exe",
    };

    private static readonly string[] SystemPackages =
    [
        "microsoftwindows.client.", "microsoft.sechealthui", "microsoft.windows.controlpanel", "microsoft.windows.administrativetools",
        "microsoft.windows.shell.rundialog",
    ];

    private static readonly string[] GameProtocols =
    [
        "steam://rungameid/", "steam://run/", "steam://launch/", "battlenet://", "com.epicgames.launcher://apps/", "uplay://launch/", "origin2://game/",
        "origin://launchgame/", "link2ea://launchgame/", "goggalaxy://opengameview/", "amazon-games://play/",
    ];

    public static Classification Classify(in ClassifierInput input)
    {
        var name = AppNames.StripDecorations(input.Name);
        var target = string.IsNullOrWhiteSpace(input.Target) ? null : input.Target.Trim();
        var arguments = input.Arguments ?? "";

        if (target is not null && ResolvedApp.LooksLikeUri(target)) return ClassifyUri(target);
        if (input.TargetIsFolder) return new(EntryKind.Document, "Folder");

        var path = target is null ? null : PathRules.Normalize(target);
        var file = path is null ? "" : PathRules.FileName(path);
        var extension = PathRules.Extension(file);

        if (extension == ".url") return new(EntryKind.WebLink, "Web link");
        if (DocumentExtensions.Contains(extension)) return new(EntryKind.Document, "Document");
        if (IsUninstaller(name, file, arguments, input.Aumid)) return new(EntryKind.Uninstaller, "Uninstaller");
        // InstallShield and WiX keep their setup programs there; what changes or removes the product is started from it.
        if (path is not null && InstallerStore().IsMatch(path)) return new(EntryKind.Helper, "Setup or repair");

        var inWindows = path is not null && PathRules.IsWindowsPath(path);
        if (inWindows && Hosts.Contains(file) && ClassifyHosted(name, file, arguments) is { } hosted) return hosted;
        if (WebArgument().IsMatch(arguments) && IsBrowser(file)) return new(EntryKind.WebLink, "Web link");

        if (HelperReason(name, file) is { } reason) return new(EntryKind.Helper, reason);
        if (path is null && input.Aumid is null)
        {
            if (DocumentName().IsMatch(name)) return new(EntryKind.Document, "Document");
            if (WebName().IsMatch(name)) return new(EntryKind.WebLink, "Web link");
        }
        if (IsSystemTool(path, file, extension, input.Aumid, inWindows)) return new(EntryKind.SystemTool, "Windows tool");

        return new(IsGame(path, arguments) ? EntryKind.Game : EntryKind.App, null);
    }

    /// <summary>File names installers give to their removal program. "RevoUnin.exe" and "UninstallTool.exe" are products.</summary>
    public static bool IsUninstallerFile(string fileName) =>
        UninstallerFile().IsMatch(fileName) && !fileName.Equals("uninstalltool.exe", StringComparison.OrdinalIgnoreCase);

    private static Classification ClassifyUri(string uri)
    {
        if (Starts("http://") || Starts("https://") || Starts("mailto:") || Starts("ftp://")) return new(EntryKind.WebLink, "Web link");
        if (Starts("file:")) return new(EntryKind.Document, "Document");
        if (Starts("ms-settings:") || Starts("shell:")) return new(EntryKind.SystemTool, "Windows tool");
        return new(Array.Exists(GameProtocols, Starts) ? EntryKind.Game : EntryKind.App, null);

        bool Starts(string prefix) => uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUninstaller(string name, string file, string arguments, string? aumid)
    {
        if (IsUninstallerFile(file) || UninstallArgument().IsMatch(arguments)) return true;
        if (file == "msiexec.exe" && MsiRemoval().IsMatch(arguments)) return true;
        // "Revo Uninstaller" ends in another word, and "Uninstall Tool" and "Total Uninstall" are products; "Uninstall Foo" is not.
        if (UninstallName().IsMatch(name)) return name.ToLowerInvariant() is not ("uninstall tool" or "total uninstall");
        // "Foo entfernen" is how German installers name it, but "Hintergrund entfernen" edits photos: the program has to agree.
        return RemoveName().IsMatch(name) && (file.Length == 0 ? aumid is null : ExeRules.IsInstaller(file) || RemoveFile().IsMatch(file));
    }

    /// <summary>A Windows program started with something to run or show. Null when it is just the program itself.</summary>
    private static Classification? ClassifyHosted(string name, string file, string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return null;
        if (file == "msiexec.exe") return new(EntryKind.Helper, "Setup or repair");
        if (WebArgument().IsMatch(arguments)) return new(EntryKind.WebLink, "Web link");
        if (file is "notepad.exe" or "hh.exe" or "write.exe" or "wordpad.exe") return new(EntryKind.Document, "Document");
        if (HelperReason(name, file) is { } reason) return new(EntryKind.Helper, reason);
        if (file == "explorer.exe")
            return arguments.Contains("shell:appsfolder", StringComparison.OrdinalIgnoreCase) ? new(EntryKind.App, null) : new(EntryKind.Document, "Folder");

        // "cmd /k nodevars.bat" is the vendor's own command prompt; "rundll32 shell32.dll,…" is part of Windows.
        var foreignPath = QuotedOrPlainPath().Matches(arguments).Any(m => !PathRules.IsWindowsPath(m.Value.Trim('"')));
        return foreignPath ? new Classification(EntryKind.App, null) : null;
    }

    private static string? HelperReason(string name, string file)
    {
        if (CrashReporter().IsMatch(name) || CrashFile().IsMatch(file)) return "Crash reporter";
        if (UpdateCheck().IsMatch(name)) return "Update check";
        if (Diagnostics().IsMatch(name)) return "Diagnostics";
        if (ResetOrRepair().IsMatch(name)) return "Reset or repair";
        if (DriverHelper().IsMatch(name)) return "Driver helper";
        if (ExtraInstall().IsMatch(name)) return "Extra components";
        if (AboutBox().IsMatch(name)) return "About box";
        // Both must say so: "DaVinci Control Panels" starts "… Setup.exe", and "Inno Setup Compiler" is a product.
        if (SetupWord().IsMatch(name) && ExeRules.IsInstaller(file)) return "Installer";
        return null;
    }

    private static bool IsSystemTool(string? path, string file, string extension, string? aumid, bool inWindows)
    {
        if (extension is ".msc" or ".cpl") return true;
        if (aumid is not null && Array.Exists(SystemPackages, p => aumid.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return true;
        if (path is not null && path.StartsWith("::{", StringComparison.Ordinal))
            return !string.Equals(aumid, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase);
        // The 32-bit copies of cmd and PowerShell are there for compatibility, not for daily use.
        return inWindows && (!EverydayWindowsPrograms.Contains(file) || path!.Contains(@"\syswow64\", StringComparison.Ordinal));
    }

    private static bool IsGame(string? path, string arguments)
    {
        if (GameArgument().IsMatch(arguments)) return true;
        if (path is null) return false;
        return path.Contains(@"\steamapps\common\", StringComparison.Ordinal)
            || path.Contains(@"\xboxgames\", StringComparison.Ordinal)
            || path.Contains(@"\gog galaxy\games\", StringComparison.Ordinal)
            // The Epic folder also holds the launcher itself and Unreal Engine ("UE_5.6").
            || path.Contains(@"\epic games\", StringComparison.Ordinal)
               && !path.Contains(@"\epic games\launcher\", StringComparison.Ordinal) && !path.Contains(@"\epic games\ue_", StringComparison.Ordinal);
    }

    private static bool IsBrowser(string file) =>
        file is "chrome.exe" or "msedge.exe" or "firefox.exe" or "brave.exe" or "opera.exe" or "vivaldi.exe" or "iexplore.exe";

    [GeneratedRegex(@"^(?:unins\d{0,3}|uninst|uninstall(?:er)?|uninstal|uninstall[ _\-].*|.+[ _\-]uninstall|uninstall\w+|.+uninst|unwise(?:32)?|au_|(?:deinstal|desinstal|désinstal|disinstal|dezinstal|odinstal|avinstal|afinstal|деинстал|удалить|卸载|卸載|アンインストール|제거).*)\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UninstallerFile();

    [GeneratedRegex(@"(?:^|\s)(?:--?|/)(?:uninst(?:all)?|removeonly)(?:\s|=|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UninstallArgument();

    [GeneratedRegex(@"(?:^|\s)[/-](?:x|uninstall)\s*""?\{", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MsiRemoval();

    // Vendors translate the name of the shortcut, so this has the word installers use in each of the larger languages. The noun
    // counts only at the beginning, because at the end it names a product. Chinese and Japanese put no space around the word.
    private const string UninstallWord = """
        un-?install(?:ation)?|deinstall(?:ieren|ation)?|désinstall(?:er|ation)|desinstal(?:ar|ación|ação|·la|·lar|lar)|disinstall(?:a|à|are|azione)
        |de[zs]instal(?:are|ează|acja|uj)|odinstal(?:uj|ować|ovat|ace)|odinštal(?:ovať|ácia)|deinstaliraj|afinstall(?:er|ation)|avinstall(?:er|era|ation|ering)
        |деинсталл(?:ировать|яция)|деинсталиране|удалить|видалити|деінсталювати|απεγκατάσταση|gỡ[ ]cài[ ]đặt|copot[ ]pemasangan|hapus[ ]instalan|अनइंस्टॉल
        |(?:إلغاء|إزالة)[ ](?:ال)?تثبيت|(?:حذف|لغو)[ ]نصب|הסר(?:ת)?[ ]ה?התקנ\w*|언인스톨|(?:프로그램|설치)[ ]?제거
        """;

    [GeneratedRegex("^(?:" + UninstallWord + """
        |un-?installer|deinstaller|désinstalleur|desinstalador|disinstallatore)(?:[\s\-]|$)|[\s\-](?:
        """ + UninstallWord + """
        |卸载|卸載|(?:uygulamasını|programını|yazılımını)[ ]kaldır)$
        |^(?:卸载|卸載|解除安裝)(?!工具|大师|软件|軟體|助手|程序管理)|^アンインストール|アンインストール(?:する)?$|ถอนการติดตั้ง
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex UninstallName();

    // Words that just mean "remove".
    [GeneratedRegex(@"^(?:remove|verwijder|verwijderen|poista|odstrani|odstranit|odstrániť|usuń|ukloni|fjern|ta bort|supprimer|eliminar|remover|rimuovi|إزالة|حذف|הסר|הסרת|eltávolítás|eltávolítása|移除|gỡ bỏ)(?:\s|$)|\s(?:entfernen|kaldır|제거|삭제|eltávolítása)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemoveName();

    [GeneratedRegex(@"^(?:remove(?!r)|delete|unin)|(?:remove|unin)\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RemoveFile();

    [GeneratedRegex(@"\\(?:installshield installation information|package cache)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstallerStore();

    // An app window ("--app=https://…") is not a link; a bare URL argument is.
    [GeneratedRegex(@"(?:^|\s)""?https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebArgument();

    [GeneratedRegex(@"""[a-z]:\\[^""]+""|(?<![\w""])[a-z]:\\[^\s""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotedOrPlainPath();

    [GeneratedRegex(@"\b(?:crash|error|bug|dump)[ -]?(?:report(?:s|er|ing)?|handler|sender|collector)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CrashReporter();

    [GeneratedRegex(@"crashpad|crash[ _\-]?(?:report|handler|sender)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CrashFile();

    [GeneratedRegex(@"\b(?:check|look|search) for (?:\w+ )?updates?\b|^updates?$|^updater$|^(?:auto|software) ?updater$"
        + @"|\bnach (?:\w+ )?(?:updates?|aktualisierungen) suchen$|^(?:rechercher|vérifier) (?:les |des )?mises à jour|^(?:buscar|comprobar) (?:si hay )?actualizaciones|^(?:procurar|verificar) (?:se há )?atualizações"
        + @"|^(?:cerca|controlla|verifica) (?:gli )?aggiornamenti|^(?:zoeken naar|controleren op) updates|^sprawdź (?:dostępność )?aktualizacj|^(?:проверить|проверка) (?:наличи[ея] )?обновлени|^перевірити (?:наявність )?оновлен"
        + @"|^güncel(?:leme|leştirme)leri (?:denetle|kontrol et)|^التحقق من (?:وجود )?(?:ال)?تحديثات|^(?:检查|檢查)更新|^(?:更新|アップデート)[をの]確認|^업데이트 확인", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UpdateCheck();

    [GeneratedRegex(@"^telemetry (?:log|dashboard)\b|\bdiagnostic (?:report|log)s?\b|^collect logs?\b|\blog collector$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Diagnostics();

    [GeneratedRegex(@"\breset (?:all )?(?:\w+ )?(?:settings|preferences|configuration)\b|^(?:repair|modify)(?:\s|$)|^change or remove\b|\brepair tool$|^restore defaults?\b|\bsafe mode\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResetOrRepair();

    [GeneratedRegex(@"\bkernel module\b|^(?:un)?load .*\bdriver$|^(?:un)?register\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DriverHelper();

    [GeneratedRegex(@"^install (?:additional|optional|extra|missing)\b|^install\b.*\b(?:drivers?|tools|service|plug-?ins?|runtimes?|redistributables?|components?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraInstall();

    [GeneratedRegex(@"^about\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AboutBox();

    [GeneratedRegex(@"(?:^|[\W_])(?:setup|installer)(?:$|[\W_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupWord();

    [GeneratedRegex(@"^read ?me\b|^release notes\b|^licen[cs]e(?: agreement)?$|\b(?:documentation|manual|user'?s? guide|reference guide|release notes)$|^what'?s new\b|^what is new\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocumentName();

    [GeneratedRegex(@"\b(?:website|web site|home ?page|on the web|online (?:help|support|documentation))$|^visit\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebName();

    [GeneratedRegex(@"(?:^|\s)(?:--productcode=|--launch-product=|-applaunch\s+\d|/command=runGame\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GameArgument();
}
