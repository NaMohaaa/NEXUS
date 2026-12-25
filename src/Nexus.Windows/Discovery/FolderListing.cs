using System.IO.Enumeration;
using Nexus.Core.Discovery;

namespace Nexus.Windows.Discovery;

internal readonly record struct ListedFile(string Path, long Size, DateTime Written, DateTime Created);

/// <summary>Directory listings that come with size and times in one pass, and digests of them for fingerprints.</summary>
internal static class FolderListing
{
    /// <summary>Files with one of the extensions, sorted by path. An unreadable or missing folder is an empty one.</summary>
    public static List<ListedFile> Files(string? folder, bool recurse, params ReadOnlySpan<string> extensions)
    {
        if (folder is null || !Directory.Exists(folder)) return [];
        var wanted = extensions.ToArray();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            MaxRecursionDepth = 8,
            IgnoreInaccessible = true,
            AttributesToSkip = 0, // files hidden by the user or OneDrive's attributes must not make apps vanish
        };
        var files = new FileSystemEnumerable<ListedFile>(folder,
            static (ref e) => new ListedFile(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime, e.CreationTimeUtc.UtcDateTime), options)
        {
            ShouldIncludePredicate = (ref e) => !e.IsDirectory && HasExtension(e.FileName, wanted),
            ShouldRecursePredicate = static (ref e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,
        };
        var list = new List<ListedFile>(files);
        list.Sort(static (a, b) => string.CompareOrdinal(a.Path, b.Path));
        return list;
    }

    public static Digest Add(this Digest digest, string? folder, List<ListedFile> files)
    {
        digest.Add(folder).Add(files.Count);
        foreach (var file in files) digest.Add(file.Path).Add(file.Size).Add(file.Written);
        return digest;
    }

    private static bool HasExtension(ReadOnlySpan<char> name, string[] extensions)
    {
        foreach (var extension in extensions)
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
