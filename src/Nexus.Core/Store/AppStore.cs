namespace Nexus.Core.Store;

/// <summary>Can apps be downloaded on this PC? NaRa has no downloads of its own: the Windows Package Manager (WinGet) does the work.</summary>
public enum StoreState
{
    Ready,
    /// <summary>WinGet is not there, or not yet: Windows sets it up some time after the first sign-in.</summary>
    Missing,
    /// <summary>It is there, but from before it could install what NaRa asks for. The Microsoft Store has a newer one.</summary>
    Outdated,
    /// <summary>An administrator has switched it off.</summary>
    Blocked,
    /// <summary>It is there, but its list of apps could not be reached.</summary>
    Offline,
}

/// <summary>An app that can be downloaded. Id is the one of WinGet, for example "Discord.Discord".</summary>
public sealed record StoreApp(string Id, string Name)
{
    /// <summary>The version on this PC, or null if it is not installed.</summary>
    public string? Installed { get; init; }
}

/// <summary>What people should know before they say yes. Takes about a second per app, so it is only read when needed.</summary>
public sealed record StoreDetails(string Id, string Name, string Publisher, string Version)
{
    public string? Description { get; init; }
    public string? Website { get; init; }
    public string? License { get; init; }
    public string? LicenseUrl { get; init; }
    /// <summary>Windows is going to ask for permission.</summary>
    public bool NeedsAdmin { get; init; }
    /// <summary>Terms the publisher wants to be accepted explicitly. InstallAsync refuses unless exactly these were shown.</summary>
    public IReadOnlyList<StoreTerms> Terms { get; init; } = [];
}

public sealed record StoreTerms(string? Title, string? Text, string? Url);

public enum StorePhase { Waiting, Downloading, Installing, Finishing }

/// <summary>Share is 0 to 1 while downloading, and null while nobody knows how long it takes.</summary>
public sealed record StoreProgress(StorePhase Phase, double? Share = null);

/// <summary>Error is a sentence for the user, already translated; null means it worked.</summary>
public sealed record StoreResult(string? Error = null)
{
    public bool Ok => Error is null && !Cancelled;
    public bool Cancelled { get; init; }
    public bool NeedsRestart { get; init; }
}

/// <summary>Questions throw when there is no answer, so that nobody takes it for "there is no such app".</summary>
public interface IAppStore
{
    /// <summary>Connects. Goes online, so only once somebody opens the page. Safe to call again after a failure.</summary>
    Task<StoreState> OpenAsync(CancellationToken ct = default);

    /// <summary>These apps, with what is installed of them. Ids that no longer exist are left out. The order is the one of the ids.</summary>
    Task<IReadOnlyList<StoreApp>> FindAsync(IReadOnlyList<string> ids, CancellationToken ct = default);

    /// <summary>Best matches first.</summary>
    Task<IReadOnlyList<StoreApp>> SearchAsync(string text, CancellationToken ct = default);

    /// <summary>What is installed on this PC and can be had from WinGet as well, by name. Takes some seconds.</summary>
    Task<IReadOnlyList<StoreApp>> InstalledAsync(CancellationToken ct = default);

    /// <summary>Null if the app is gone or has nothing for this PC.</summary>
    Task<StoreDetails?> GetDetailsAsync(string id, CancellationToken ct = default);

    /// <summary>Only after the user said yes to exactly this app. Never throws; progress arrives on any thread.</summary>
    /// <param name="accepted">The terms the user has seen. The list may have changed since, and then the installation stops.</param>
    Task<StoreResult> InstallAsync(string id, IReadOnlyList<StoreTerms> accepted, IProgress<StoreProgress> progress, CancellationToken ct = default);

    /// <summary>Asks Windows to set WinGet up for this user, which is all it needs on a new PC. False: it has to come from the Microsoft Store.</summary>
    Task<bool> TrySetUpAsync();
}
