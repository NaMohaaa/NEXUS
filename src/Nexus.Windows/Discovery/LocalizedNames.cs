namespace Nexus.Windows.Discovery;

/// <summary>
/// Display names Windows keeps in desktop.ini: "dfrgui.lnk" is shown as "Defragment and Optimize Drives",
/// in the user's language.
/// </summary>
internal sealed class LocalizedNames
{
    private readonly Dictionary<string, Dictionary<string, string>> _byFolder = new(StringComparer.OrdinalIgnoreCase);

    public string? For(string file)
    {
        var folder = Path.GetDirectoryName(file)!;
        if (!_byFolder.TryGetValue(folder, out var names)) _byFolder[folder] = names = Read(Path.Combine(folder, "desktop.ini"));
        return names.TryGetValue(Path.GetFileName(file), out var source) ? ShellInterop.LoadIndirect(source) : null;
    }

    private static Dictionary<string, string> Read(string ini)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(ini)) return names;
        var buffer = new char[32 * 1024];
        var length = ShellInterop.GetPrivateProfileSectionW("LocalizedFileNames", buffer, buffer.Length, ini);
        foreach (var line in new string(buffer, 0, length).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = line.IndexOf('=');
            if (equals > 0) names[line[..equals]] = line[(equals + 1)..];
        }
        return names;
    }
}
