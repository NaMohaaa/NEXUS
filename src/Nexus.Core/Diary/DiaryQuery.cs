using Nexus.Core.Search;

namespace Nexus.Core.Diary;

public enum DiaryTopic { All, Added, Updated, Removed, Startup }

public enum DiarySpan { Any, Today, ThreeDays, Week, Month }

/// <summary>What the page shows of the diary.</summary>
public static class DiaryQuery
{
    /// <summary>The entries that fit, newest day first. Those of which only the day is known come last in it.</summary>
    public static List<DiaryEntry> Select(IReadOnlyList<DiaryEntry> entries, DiaryTopic topic, DiarySpan span, string text, DateTime today)
    {
        var first = FirstDay(span, today);
        var wanted = FoldedText.Of(text).Text;
        return [.. entries.Where(e => IsAbout(e, topic) && e.Day >= first && (wanted.Length == 0 || FoldedText.Of(e.Name).Text.Contains(wanted, StringComparison.Ordinal)))
            .OrderByDescending(e => e.Day).ThenBy(e => e.DayOnly).ThenByDescending(e => e.When)];
    }

    /// <summary>"Since three days" begins on the day three days ago: whoever says that is not counting hours.</summary>
    internal static DateTime FirstDay(DiarySpan span, DateTime today) => span switch
    {
        DiarySpan.Today => today,
        DiarySpan.ThreeDays => today.AddDays(-3),
        DiarySpan.Week => today.AddDays(-7),
        DiarySpan.Month => today.AddMonths(-1),
        _ => DateTime.MinValue,
    };

    private static bool IsAbout(DiaryEntry entry, DiaryTopic topic) => topic switch
    {
        DiaryTopic.Added => entry.Kind == DiaryKind.Added,
        DiaryTopic.Updated => entry.Kind == DiaryKind.Updated,
        DiaryTopic.Removed => entry.Kind == DiaryKind.Removed,
        DiaryTopic.Startup => entry.Kind is DiaryKind.StartsWithWindows or DiaryKind.NoLongerStarts,
        _ => true,
    };
}
