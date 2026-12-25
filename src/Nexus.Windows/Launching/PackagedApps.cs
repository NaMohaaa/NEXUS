using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Xml;
using Nexus.Core;

namespace Nexus.Windows.Launching;

/// <summary>Facts about MSIX/UWP apps that the shell does not hand out cheaply.</summary>
internal static partial class PackagedApps
{
    private static readonly ConcurrentDictionary<string, bool> FullTrust = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"Name_13charpublisher!AppId". Desktop programs in the Apps folder use free-form ids instead.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9.\-]{3,50}_[0-9a-hjkmnp-tv-z]{13}![^\s!\\/]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackagedId();

    public static bool IsPackagedAumid(string? id) => id is not null && PackagedId().IsMatch(id);

    public static string FamilyOf(string aumid) => aumid[..aumid.IndexOf('!')];

    /// <summary>Install folder of the package registered for the current user, or null.</summary>
    public static string? FindFolder(string familyName)
    {
        foreach (var fullName in FullNames(familyName))
            if (PathOf(fullName) is { } folder && File.Exists(Path.Combine(folder, "AppxManifest.xml"))) return folder;
        return null;
    }

    /// <summary>
    /// True when the app runs as a normal desktop process (medium integrity) instead of in an app container.
    /// Only those can be elevated, and only for those does Windows itself show "Run as administrator".
    /// </summary>
    public static bool IsFullTrust(string aumid, string? installFolder)
    {
        if (FullTrust.TryGetValue(aumid, out var known)) return known;
        var folder = installFolder is not null && File.Exists(Path.Combine(installFolder, "AppxManifest.xml")) ? installFolder : FindFolder(FamilyOf(aumid));
        if (folder is null) return false;
        try
        {
            using var stream = new FileStream(Path.Combine(folder, "AppxManifest.xml"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return FullTrust[aumid] = ReadFullTrust(stream, aumid[(aumid.IndexOf('!') + 1)..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            Log.Warn($"Could not read the manifest of {aumid}", ex);
            return false;
        }
    }

    internal static bool ReadFullTrust(Stream manifest, string appId)
    {
        using var reader = XmlReader.Create(manifest, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Prohibit });
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "Application") continue;
            if (!string.Equals(reader.GetAttribute("Id"), appId, StringComparison.OrdinalIgnoreCase)) continue;
            string? entryPoint = null, trust = null;
            while (reader.MoveToNextAttribute())
            {
                if (reader.LocalName == "EntryPoint") entryPoint = reader.Value;
                else if (reader.LocalName == "TrustLevel") trust = reader.Value;
            }
            if (trust is not null) return trust.Equals("mediumIL", StringComparison.OrdinalIgnoreCase);
            return "Windows.FullTrustApplication".Equals(entryPoint, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static unsafe List<string> FullNames(string familyName)
    {
        uint count = 0, length = 0;
        const int insufficientBuffer = 122;
        if (LaunchInterop.GetPackagesByPackageFamily(familyName, ref count, null, ref length, null) != insufficientBuffer || count == 0) return [];
        var names = new char*[count];
        var buffer = new char[length];
        var result = new List<string>((int)count);
        fixed (char** namesPointer = names)
        fixed (char* bufferPointer = buffer)
        {
            if (LaunchInterop.GetPackagesByPackageFamily(familyName, ref count, namesPointer, ref length, bufferPointer) != 0) return [];
            for (var i = 0; i < count; i++) result.Add(new string(namesPointer[i]));
        }
        return result;
    }

    private static unsafe string? PathOf(string fullName)
    {
        uint length = 0;
        LaunchInterop.GetPackagePathByFullName(fullName, ref length, null);
        if (length == 0) return null;
        var buffer = new char[length];
        fixed (char* pointer = buffer)
            return LaunchInterop.GetPackagePathByFullName(fullName, ref length, pointer) == 0 ? new string(pointer) : null;
    }
}
