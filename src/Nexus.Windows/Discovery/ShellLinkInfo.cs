namespace Nexus.Windows.Discovery;

/// <summary>What a .lnk file says, with environment variables expanded. Nothing here was checked for existence.</summary>
public sealed record ShellLinkInfo
{
    public required string Path { get; init; }
    /// <summary>Full path of the target file or folder; null for shell objects and packaged apps.</summary>
    public string? Target { get; init; }
    /// <summary>Set instead of <see cref="Target"/> when the shortcut opens a URL.</summary>
    public string? Uri { get; init; }
    /// <summary>Parsing name of a target that is a shell object, e.g. "::{26EE0668-…}".</summary>
    public string? ShellTarget { get; init; }
    public string? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? Description { get; init; }
    public string? IconPath { get; init; }
    public int IconIndex { get; init; }
    public string? Aumid { get; init; }
    /// <summary>A Windows Installer ("advertised") shortcut whose target came from the MSI database.</summary>
    public bool Advertised { get; init; }
}
