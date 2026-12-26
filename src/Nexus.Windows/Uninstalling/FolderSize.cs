namespace Nexus.Windows.Uninstalling;

public static class FolderSize
{
    /// <summary>Links lead to something else, and what exists only in the cloud takes no room here.</summary>
    private const FileAttributes Elsewhere = FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x40000 /* recall on open */ | (FileAttributes)0x400000 /* recall on data access */;

    /// <summary>Adds up a file or folder. Gives up after a while and then says so, because some folders hold millions of files.</summary>
    public static (long Bytes, bool Complete) Measure(string path, TimeSpan limit, CancellationToken ct = default)
    {
        long bytes = 0;
        try
        {
            if (File.Exists(path)) return (new FileInfo(path).Length, true);
            var end = Environment.TickCount64 + (long)limit.TotalMilliseconds;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = Elsewhere };
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                if (ct.IsCancellationRequested || Environment.TickCount64 > end) return (bytes, false);
                bytes += file.Length;
            }
            return (bytes, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (bytes, false); }
    }
}
