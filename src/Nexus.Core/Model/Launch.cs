namespace Nexus.Core.Model;

public enum LaunchKind
{
    /// <summary>Any file the shell can open: .lnk, .exe, .bat, .url … Target is a full path.</summary>
    ShellItem,

    /// <summary>An item of shell:AppsFolder. Target is its AppUserModelID / parsing name.</summary>
    AppsFolder,

    /// <summary>A protocol such as steam://rungameid/381210. Target is the URI.</summary>
    Uri,
}

/// <summary>Everything needed to start an application.</summary>
public sealed record LaunchSpec(LaunchKind Kind, string Target, string? Arguments = null, string? WorkingDirectory = null);

public sealed record LaunchResult(bool Ok, string? Error = null, bool Cancelled = false)
{
    public static readonly LaunchResult Success = new(true);

    /// <summary>The user said no to a UAC prompt. Not an error worth reporting.</summary>
    public static readonly LaunchResult UserCancelled = new(false, null, true);

    public static LaunchResult Fail(string error) => new(false, error);
}
