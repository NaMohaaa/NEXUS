using System.Collections.Concurrent;

namespace Nexus.Windows.Discovery;

/// <summary>
/// Real locations of the shell folders. They are asked for by id because users move them:
/// a desktop may live in OneDrive under a localised name.
/// </summary>
internal static class KnownFolders
{
    public static readonly Guid AppsFolderId = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");

    private static readonly ConcurrentDictionary<Guid, string?> ByGuid = new();

    public static string? Desktop => Fresh("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    public static string? PublicDesktop => Fresh("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25");
    /// <summary>The user's and the machine's Start Menu. Most shortcuts are in its "Programs", but Windows lists those beside it too.</summary>
    public static IEnumerable<string> StartMenus =>
        new[] { Fresh("625B53C3-AB48-4EC1-BA1F-A1EF4146FC19"), Fresh("A4115719-D62E-491D-AA7C-E74B8BE3B067") }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
    public static string? Startup => Fresh("B97D20BB-F46A-4C97-BA10-5E3608430854");
    public static string? CommonStartup => Fresh("82A5EA35-D9CD-47C5-9629-E15D2F714E6E");

    public static string? ProgramFiles => Cached("6D809377-6AF0-444b-8957-A3773F02200E");
    public static string? ProgramFilesX86 => Cached("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E");
    public static string? UserProgramFiles => System.IO.Path.Combine(LocalAppData, "Programs");
    public static string LocalAppData => Cached("F1B32785-6FBA-4FCF-9D55-7B8E7F157091")!;
    public static string RoamingAppData => Cached("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D")!;
    public static string? ProgramData => Cached("62AB5D82-FDC1-4DC3-A9DD-070D1D495D97");
    public static string Windows => Cached("F38BF404-1D43-42F2-9305-67DE0B28FC23")!;

    public static string? Path(Guid id) => ByGuid.GetOrAdd(id, Query);

    /// <summary>
    /// "{6D809377-…}\obs-studio\bin\64bit\obs64.exe" to a full path. Null when the text is not of that form.
    /// </summary>
    public static string? ExpandGuidPrefix(string text)
    {
        if (text.Length < 40 || text[0] != '{' || text[37] != '}' || text[38] != '\\') return null;
        return Guid.TryParse(text.AsSpan(0, 38), out var id) && Path(id) is { } root
            ? System.IO.Path.Combine(root, text[39..])
            : null;
    }

    private static string? Cached(string id) => Path(new Guid(id));

    // Shortcut folders can be redirected while NEXUS runs (OneDrive backup being switched on), so these are never cached.
    private static string? Fresh(string id) => Query(new Guid(id));

    private static string? Query(Guid id)
    {
        const uint dontVerify = 0x4000; // answer even when the folder is on a drive that is away
        ShellInterop.SHGetKnownFolderPath(id, dontVerify, 0, out var path);
        var text = ShellInterop.TakeString(path);
        return string.IsNullOrEmpty(text) ? null : text.TrimEnd('\\');
    }
}
