using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Nexus.Core.Model;

namespace Nexus.Windows.Launching;

/// <summary>Creates shortcut files that behave like the ones Explorer makes. Call on an STA thread.</summary>
internal sealed class ShortcutWriter(string folder)
{
    private const int SHCNE_CREATE = 0x00000002;
    private const uint SHCNF_PATHW = 0x0005;
    private const int LongestName = 120;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <returns>Full path of the new shortcut.</returns>
    public string Create(AppEntry entry, string name, LaunchSpec spec)
    {
        var baseName = SafeName(name);
        var file = spec.Kind switch
        {
            LaunchKind.Uri => CreateUrl(baseName, entry, spec),
            LaunchKind.AppsFolder => CreateForItem(baseName, entry, spec),
            _ => CreateForFile(baseName, entry, spec),
        };
        LaunchInterop.SHChangeNotify(SHCNE_CREATE, SHCNF_PATHW, file, null);
        return file;
    }

    private string CreateForItem(string name, AppEntry entry, LaunchSpec spec)
    {
        if (!LaunchInterop.TryParse(AppLauncher.AppsFolder + AppLauncher.AppId(spec.Target), out var pidl)) throw new FileNotFoundException(null, spec.Target);
        try
        {
            var file = UniquePath(folder, name, ".lnk");
            ShellLinkFile.WriteToItem(file, pidl, spec.Arguments, entry.Description);
            return file;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    private string CreateForFile(string name, AppEntry entry, LaunchSpec spec)
    {
        var target = AppLauncher.CleanPath(spec.Target);
        var extension = Path.GetExtension(target).ToLowerInvariant();
        if (extension is ".lnk" or ".url" or ".appref-ms")
        {
            var changed = !string.IsNullOrWhiteSpace(spec.Arguments) || !string.IsNullOrWhiteSpace(spec.WorkingDirectory);
            var link = changed && extension == ".lnk" ? ShellLinkFile.TryRead(target) : null;
            if (link?.Path is not { } program || link.IsAdvertised) return CopyShortcut(target, name, extension);
            // A shortcut to a shortcut would ignore the new arguments, so point at the program itself.
            var linkFile = UniquePath(folder, name, ".lnk");
            ShellLinkFile.WriteToPath(linkFile, program,
                string.IsNullOrWhiteSpace(spec.Arguments) ? link.Arguments : spec.Arguments,
                string.IsNullOrWhiteSpace(spec.WorkingDirectory) ? link.WorkingDirectory : spec.WorkingDirectory,
                link.IconPath ?? entry.IconPath ?? program, link.IconPath is not null ? link.IconIndex : entry.IconIndex, entry.Description);
            return linkFile;
        }

        if (!File.Exists(target) && !Directory.Exists(target)) throw new FileNotFoundException(null, target);
        var file = UniquePath(folder, name, ".lnk");
        var hasIcon = !string.IsNullOrWhiteSpace(entry.IconPath) && File.Exists(entry.IconPath);
        ShellLinkFile.WriteToPath(file, target, spec.Arguments, spec.WorkingDirectory ?? Path.GetDirectoryName(target),
            hasIcon ? entry.IconPath : null, hasIcon ? entry.IconIndex : 0, entry.Description);
        return file;
    }

    /// <summary>
    /// Copying keeps everything a shortcut can carry and IShellLink would drop or resolve: the taskbar identity,
    /// "run as administrator", installer-managed (advertised) targets, window state.
    /// </summary>
    private string CopyShortcut(string source, string name, string extension)
    {
        var file = UniquePath(folder, name, extension);
        File.Copy(source, file, overwrite: false);
        File.SetAttributes(file, FileAttributes.Normal);
        return file;
    }

    private string CreateUrl(string name, AppEntry entry, LaunchSpec spec)
    {
        var file = UniquePath(folder, name, ".url");
        var text = new StringBuilder("[InternetShortcut]\r\n").Append("URL=").Append(spec.Target.Trim()).Append("\r\n");
        var icon = entry.IconPath ?? entry.TargetPath;
        if (!string.IsNullOrWhiteSpace(icon) && File.Exists(icon))
            text.Append("IconFile=").Append(icon).Append(CultureInfo.InvariantCulture, $"\r\nIconIndex={(entry.IconPath is null ? 0 : entry.IconIndex)}\r\n");
        // Windows reads these as an INI file: ANSI, or UTF-16 with a byte order mark. Only the latter can hold any path.
        using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        writer.Write(text.ToString());
        return file;
    }

    internal static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var text = new StringBuilder(name.Length);
        foreach (var c in name) text.Append(Array.IndexOf(invalid, c) >= 0 ? ' ' : c);
        var clean = string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > LongestName) clean = clean[..(char.IsHighSurrogate(clean[LongestName - 1]) ? LongestName - 1 : LongestName)];
        clean = clean.TrimEnd('.', ' ');
        if (clean.Length == 0) return "Shortcut";
        // "NUL.anything" is still the NUL device.
        return Reserved.Contains(clean.Split('.')[0]) ? "_" + clean : clean;
    }

    internal static string UniquePath(string folder, string name, string extension)
    {
        var path = Path.Combine(folder, name + extension);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{name} ({i}){extension}");
        return path;
    }
}
