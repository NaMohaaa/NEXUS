using Nexus.Core;
using Nexus.Core.Diary;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Windows.Integration;

namespace Nexus.App.Services;

/// <summary>Shows every scan to the diary, together with what else it needs to know of the PC.</summary>
public static class DiaryKeeper
{
    /// <summary>On the thread of the scan. A problem with the diary must not get in the way of the apps themselves.</summary>
    /// <returns>Whether something changed that another scan has to confirm.</returns>
    public static bool Record(AppHost host, CatalogChange change)
    {
        try
        {
            var settings = host.Settings.Current;
            var answered = AppSources.None;
            foreach (var report in change.Reports)
                // There are always Store apps, so an empty list of them is a failure too.
                if (report.Error is null && (report.Found > 0 || report.Source != AppSources.AppsFolder)) answered |= report.Source;
            return host.Diary.Record(new DiaryScan
            {
                Now = DateTimeOffset.Now,
                Apps = change.Catalog.Entries,
                Enabled = settings.Sources | AppSources.Manual,
                Sources = answered,
                Folders = settings.ExtraFolders,
                Reader = host.Updates.Version,
                Startup = StartupPrograms.Read(),
                Paths = new PathProbe(),
                CreatedAt = CreatedAt,
                DiskOf = new DiskNames().Of,
                WatchingSince = host.WatchingSince,
                Describe = StartupPrograms.Describe,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Keeping the diary", ex);
            return false;
        }
    }

    /// <summary>Works for folders too.</summary>
    private static DateTimeOffset? CreatedAt(string path)
    {
        try { return File.GetCreationTimeUtc(path) is { Year: > 1990 } time ? new DateTimeOffset(time) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }
}
