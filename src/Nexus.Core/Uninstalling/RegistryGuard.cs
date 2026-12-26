namespace Nexus.Core.Uninstalling;

/// <summary>The keys that may hold something of a single app. Injected, so tests use keys of their own.</summary>
public sealed record RegistryPlaces
{
    public IReadOnlyList<string> Uninstall { get; init; } = [];
    public IReadOnlyList<string> AppPaths { get; init; } = [];
    /// <summary>Run and RunOnce.</summary>
    public IReadOnlyList<string> Run { get; init; } = [];
    /// <summary>The user's "Software" key. The one of the PC is not looked at: it is shared by all accounts.</summary>
    public string Software { get; init; } = @"HKEY_CURRENT_USER\Software";
}

/// <summary>May this key or value ever be removed? Same idea as <see cref="PathGuard"/>.</summary>
public static class RegistryGuard
{
    private static readonly HashSet<string> NeverSoftware = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "Wow6432Node", "RegisteredApplications", "Clients", "ODBC", "Windows", "WindowsRuntime", "AppDataLow", "Netscape", "Khronos", "OpenSSH", OwnName.Now, OwnName.Before,
    };

    public static bool Allows(Leftover item, RegistryPlaces places) => item.Kind switch
    {
        LeftoverKind.UninstallRecord => item.ValueName is null && places.Uninstall.Any(k => IsChild(item.Path, k)),
        LeftoverKind.AppPath => item.ValueName is null && places.AppPaths.Any(k => IsChild(item.Path, k)),
        LeftoverKind.RunEntry => !string.IsNullOrWhiteSpace(item.ValueName) && !item.ValueName.Any(char.IsControl)
                                 && places.Run.Any(k => string.Equals(k, item.Path, StringComparison.OrdinalIgnoreCase)),
        LeftoverKind.SoftwareKey => item.ValueName is null && IsSoftwareKey(item.Path, places.Software),
        _ => false,
    };

    /// <summary>Software\Name or Software\Vendor\Name, neither of them a part of Windows.</summary>
    private static bool IsSoftwareKey(string path, string software)
    {
        if (!IsPlain(path) || !path.StartsWith(software + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = path[(software.Length + 1)..].Split('\\');
        return parts.Length is 1 or 2 && !parts.Any(p => p.Length == 0 || NeverSoftware.Contains(p));
    }

    private static bool IsChild(string path, string parent) =>
        IsPlain(path) && path.Length > parent.Length + 1 && path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(path[(parent.Length + 1)..]) && path.IndexOf('\\', parent.Length + 1) < 0;

    /// <summary>Key names go into .reg files line by line, where a line break or bracket would start something else.</summary>
    private static bool IsPlain(string path) => !path.Any(c => char.IsControl(c) || c is '[' or ']');
}
