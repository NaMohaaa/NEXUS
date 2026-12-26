namespace Nexus.Core.Updates;

/// <summary>A newer version that can be installed. Everything in it was checked by <see cref="ReleaseFeed"/>.</summary>
/// <param name="Notes">What changed, as plain text.</param>
/// <param name="Sha256">Lower-case hex, as GitHub computed it when the file was published.</param>
public sealed record UpdateInfo(Version Version, string Notes, string FileName, Uri Address, long Size, string Sha256)
{
    public string Name => Version.ToString(3);
}

/// <summary>Its message is written for the user.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>What is known about the update no longer matches what GitHub has, so trying the same again is pointless.</summary>
    public bool IsOutdated { get; init; }
}

/// <summary>Asks for new versions and fetches them. Nothing is downloaded or started unless the caller says so.</summary>
public interface IUpdateService
{
    /// <summary>The version that runs, three parts.</summary>
    Version Current { get; }

    /// <summary>What an earlier check found, without going online. Null when that is not newer than this version.</summary>
    UpdateInfo? LoadKnown();

    void ForgetKnown();

    /// <summary>Null when there is nothing newer. Throws <see cref="UpdateException"/>.</summary>
    Task<UpdateInfo?> CheckAsync(CancellationToken ct = default);

    /// <summary>Fetches and checks the setup, or reuses one that is already there. GitHub has to confirm what comes from LoadKnown. Progress runs from 0 to 1. Throws <see cref="UpdateException"/>.</summary>
    Task DownloadAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default);

    /// <summary>Checks the downloaded setup once more. Until the result is closed, nobody can change or replace the file.</summary>
    Task<FileStream> OpenSetupAsync(UpdateInfo update, CancellationToken ct = default);

    /// <summary>True when a finished download is newer than this version: after an update that means it did not work.</summary>
    bool HasNewerSetup();

    /// <summary>Deletes what earlier updates left behind.</summary>
    void RemoveOldFiles();
}
