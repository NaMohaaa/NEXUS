using System.Globalization;
using Nexus.Core.Localization;
using Nexus.Core.Model;

namespace Nexus.Core;

/// <summary>
/// The language of the interface. The English text in the code is the key, so the code stays readable and a text without a
/// translation still says something. Arabic.json holds the translations; TranslationTests finds what is missing there.
/// Log messages are written in English.
/// </summary>
public static class L
{
    public static bool IsArabic { get; private set; }

    /// <summary>For dates that people read. ar-AE counts in the Gregorian calendar, unlike ar-SA.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.InvariantCulture;

    /// <summary>Once, before the first text is shown. Windows built in one language do not change to another.</summary>
    public static void Use(UiLanguage language)
    {
        IsArabic = Resolve(language) == UiLanguage.Arabic;
        Culture = IsArabic ? CultureInfo.GetCultureInfo("ar-AE") : CultureInfo.InvariantCulture;
    }

    /// <summary>What a choice comes down to on this PC: English or Arabic.</summary>
    public static UiLanguage Resolve(UiLanguage language) =>
        language != UiLanguage.System ? language : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? UiLanguage.Arabic : UiLanguage.English;

    public static string T(string text) => IsArabic ? Arabic.Text(text) : text;

    /// <summary>With {0}, {1} … for the values.</summary>
    public static string T(string text, params ReadOnlySpan<object?> values) =>
        IsArabic ? Arabic.Fill(Arabic.Text(text), values) : string.Format(CultureInfo.InvariantCulture, text, values);

    /// <summary>
    /// A text about a number of things, which is always {0}: N(3, "{0} app", "{0} apps"). Arabic has more forms than two and finds
    /// them under the second text.
    /// </summary>
    public static string N(int count, string one, string many, params ReadOnlySpan<object?> more)
    {
        object?[] values = [count, .. more];
        return IsArabic ? Arabic.Fill(Arabic.Count(many, count), values) : string.Format(CultureInfo.InvariantCulture, count == 1 ? one : many, values);
    }
}
