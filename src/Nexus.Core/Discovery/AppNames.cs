using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexus.Core.Discovery;

/// <summary>A name reduced to what identifies the product, with version and architecture kept apart.</summary>
public readonly record struct NameKey(string Base, string? Version, string? Architecture);

/// <summary>Cleaning display names and comparing them.</summary>
public static partial class AppNames
{
    /// <summary>Nothing is called like that, and the patterns below would need minutes for a program that calls itself 30,000 dashes.</summary>
    private const int LongestName = 2000;

    /// <summary>Removes what the shell added: " - Shortcut" in the language Windows had at the time, and file extensions.</summary>
    public static string StripDecorations(string raw)
    {
        if (raw.Length > LongestName) return raw.Trim();
        var name = Whitespace().Replace(raw, " ").Trim();
        name = ShortcutSuffix().Replace(name, "");
        name = ShortcutPrefix().Replace(name, "");
        name = ExecutableSuffix().Replace(name, "").Trim();
        return name.Length == 0 ? raw.Trim() : name;
    }

    /// <summary>
    /// Name for display. Architecture tags and full version numbers ("8.7.0") go. "Blender 5.1" keeps its short
    /// version because the vendor chose it, unless <paramref name="allVersions"/> asks for the bare product name
    /// (registry names such as "7-Zip 25.01 (x64)").
    /// </summary>
    public static string Clean(string raw, bool allVersions = false)
    {
        var name = StripDecorations(raw);
        if (name.Length > LongestName) return name;
        for (var pass = 0; pass < 4; pass++)
        {
            var next = LanguageSuffix().Replace(name, "");
            next = ArchitectureSuffix().Replace(next, "");
            next = (allVersions ? AnyVersionSuffix() : LongVersionSuffix()).Replace(next, "");
            next = next.TrimEnd(' ', '-', '_', ',', '·', '–');
            if (next == name || next.Length < 2) break;
            name = next;
        }
        return name;
    }

    public static NameKey Key(string name)
    {
        var plain = StripDecorations(name);
        if (plain.Length > LongestName) return new NameKey(Fold(plain), null, null);
        var bare = Clean(plain, allVersions: true);
        var tail = plain.Length > bare.Length && plain.StartsWith(bare, StringComparison.Ordinal) ? plain[bare.Length..] : "";
        var architecture = ArchitectureTag().Match(tail) is { Success: true } a ? NormalizeArchitecture(a.Value) : null;
        var withoutArchitecture = ArchitectureTag().Replace(tail, " ");
        var version = VersionNumber().Match(withoutArchitecture) is { Success: true } v ? v.Value : null;
        return new NameKey(Fold(bare), version, architecture);
    }

    /// <summary>Letters and digits of any script in lower case, plus the signs that tell "Notepad++" from "Notepad".</summary>
    public static string Fold(string name)
    {
        var text = name.Normalize(NormalizationForm.FormKC);
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c) || c is '+' or '#') result.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) result.Append(c);
        }
        // FormKC turns ™ into "tm"; drop it where it came from the sign, not from a word.
        return name.Contains('™') || name.Contains('℠') ? Fold(name.Replace("™", "").Replace("℠", "")) : result.ToString();
    }

    /// <summary>"10.0" and "10.0.1" describe the same install at different precision; "5.0" and "5.1" do not.</summary>
    public static bool VersionsConflict(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var x = a.Split('.');
        var y = b.Split('.');
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            if (x[i].TrimStart('0') != y[i].TrimStart('0')) return true;
        return false;
    }

    /// <summary>True for "RivaTuner Statistics Server" and "RTSS": the short name is built from the word starts of the long one.</summary>
    public static bool IsAcronym(string shortName, string longName)
    {
        if (shortName.Length < 2 || shortName.Contains(' ')) return false;
        var initials = new StringBuilder();
        var previous = ' ';
        foreach (var c in longName)
        {
            if (char.IsLetterOrDigit(c) && (!char.IsLetterOrDigit(previous) || char.IsUpper(c) && char.IsLower(previous))) initials.Append(c);
            previous = c;
        }
        return initials.Length >= 2 && string.Equals(initials.ToString(), shortName, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeArchitecture(string tag)
    {
        var text = tag.ToLowerInvariant();
        if (text.Contains("arm")) return "arm64";
        return text.Contains("64") ? "x64" : "x86";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\s+[-–—]\s+(?:shortcut|اختصار|verknüpfung|raccourci|acceso directo|collegamento|atalho|snelkoppeling|genväg|skrót|ярлык|kısayol|ярлик|пряк път|快捷方式|捷徑|ショートカット|바로 가기|zástupce|odkaz|parancsikon|genvej|snarvei|pikakuvake|συντόμευση|comandă rapidă|prečac|קיצור דרך|میانبر|ทางลัด|lối tắt)(?:\s*\(\d+\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShortcutSuffix();

    [GeneratedRegex(@"^shortcut to\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShortcutPrefix();

    [GeneratedRegex(@"\.(?:exe|lnk|url|bat|cmd|appref-ms)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExecutableSuffix();

    private const string Architecture = @"x86_64|x86-64|amd64|arm64|x64|x86|win64|win32|(?:64|32)[\s-]?(?:bits?|бит|разрядная|位元?|ビット|비트)";

    [GeneratedRegex(@"(?<=\S)(?:\s*[\(\[]\s*(?:(?:" + Architecture + @")(?:\s+[a-z]{2}(?:-[a-z]{2,4})?)?|(?:current\s+)?user|machine)\s*[\)\]]|[\s\-_]+(?:" + Architecture + @"))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchitectureSuffix();

    [GeneratedRegex(@"\b(?:" + Architecture + @")\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchitectureTag();

    [GeneratedRegex(@"\s+-\s+[a-z]{2}-[a-z]{2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageSuffix();

    // Installers register "Foo, версия 1.2" and "Foo バージョン 1.2" where English ones write "Foo version 1.2".
    private const string VersionWord = "version|ver\\.?|versión|versão|versione|versie|versio|versió|versjon|verzió:?|verze|verzia|wersja|različica|versiunea|версия|версія|έκδοση|الإصدار|نسخه|גרסה|גירסה|版本|バージョン|버전|เวอร์ชั่?น|phiên bản";

    // "version 6.7.3", "v1.2", "25.01", "(2.0)", "version 7": a lone integer without "version" is part of the name ("Dead Space 2").
    [GeneratedRegex(@"(?<=\S)[\s\-_]+\(?(?:(?:" + VersionWord + @"|v\.?)?\s*\d+(?:\.\d+)+[a-z]?|(?:" + VersionWord + @")\s*\d+)(?:[\s\-]*(?:alpha|beta|rc|preview|build)[\s\-.]*\d*)?(?: sürümü)?\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyVersionSuffix();

    [GeneratedRegex(@"(?<=\S)[\s\-_]+\(?(?:" + VersionWord + @"|v\.?)?\s*\d+(?:\.\d+){2,}[a-z]?(?: sürümü)?\)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LongVersionSuffix();

    [GeneratedRegex(@"\d+(?:\.\d+)*", RegexOptions.CultureInvariant)]
    private static partial Regex VersionNumber();
}
