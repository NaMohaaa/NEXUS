namespace Nexus.Core.Updates;

/// <summary>Knows whether an update is waiting and when to ask again. Raises Changed on whichever thread did the work.</summary>
public sealed class UpdateMonitor(IUpdateService service, ISettingsService settings, TimeProvider? clock = null)
{
    /// <summary>Not during the start: that belongs to the user.</summary>
    public static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(3);
    /// <summary>How often to see whether a check is due. Short, because a timer of a day would lose count while the PC sleeps.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);
    private static readonly TimeSpan LongestPause = TimeSpan.FromHours(4);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _busy;
    private DateTimeOffset _failedAt;
    private TimeSpan _pause;

    public UpdateInfo? Found { get; private set; }
    public bool IsChecking => Volatile.Read(ref _busy) != 0;
    /// <summary>Why the last check that the user asked for failed. The automatic one fails silently.</summary>
    public string? Error { get; private set; }

    public event Action? Changed;

    /// <summary>Picks up what an earlier session found.</summary>
    public void Restore()
    {
        if (Found is not null || service.LoadKnown() is not { } known) return;
        Found = known;
        Changed?.Invoke();
    }

    /// <summary>With the time of the check: "1.1.0 is the newest" would not be true, and the next check should not wait a day.</summary>
    public void Forget()
    {
        service.ForgetKnown();
        Error = null;
        Found = null;
        settings.Update(s => s with { LastUpdateCheck = null });
        Changed?.Invoke();
    }

    /// <summary>Call it now and then. Asks GitHub if a day has passed, and says whether that found an update.</summary>
    public async Task<bool> CheckIfDueAsync(CancellationToken ct = default) => IsDue() && await CheckAsync(byUser: false, ct).ConfigureAwait(false);

    public Task CheckNowAsync(CancellationToken ct = default) => CheckAsync(byUser: true, ct);

    /// <summary>The update that has not been announced yet, once. After that every start of NaRa stays quiet about it.</summary>
    public UpdateInfo? TakeAnnouncement()
    {
        if (Found is not { } update || settings.Current.AnnouncedUpdate == update.Name) return null;
        settings.Update(s => s with { AnnouncedUpdate = update.Name });
        return update;
    }

    /// <summary>One line for the settings page.</summary>
    public string Status()
    {
        if (IsChecking) return L.T("Asking GitHub…");
        if (Error is not null) return Error;
        if (Found is not null) return L.T("Version {0} is ready.", Found.Name);
        var version = service.Current.ToString(3);
        if (settings.Current.LastUpdateCheck is not { } last) return L.T("This is version {0}.", version);
        var local = TimeZoneInfo.ConvertTime(last, _clock.LocalTimeZone);
        var today = _clock.GetLocalNow().Date;
        var time = local.ToString("HH:mm", L.Culture);
        if (local.Date == today) return L.T("Version {0} is the newest. Checked today, {1}.", version, time);
        if (local.Date == today.AddDays(-1)) return L.T("Version {0} is the newest. Checked yesterday, {1}.", version, time);
        return L.T("Version {0} is the newest. Checked {1}, {2}.", version, local.ToString("d MMMM", L.Culture), time);
    }

    private bool IsDue()
    {
        if (!settings.Current.UpdateCheck) return false;
        // The distance in either direction, so a clock that was wrong for a while cannot stop the checks for years.
        var now = _clock.GetUtcNow();
        return !(settings.Current.LastUpdateCheck is { } last && (now - last).Duration() < CheckEvery) && (now - _failedAt).Duration() >= _pause;
    }

    private async Task<bool> CheckAsync(bool byUser, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return false;
        try
        {
            if (byUser) Error = null;
            Changed?.Invoke();
            var update = await service.CheckAsync(ct).ConfigureAwait(false);
            // Switched off while GitHub was answering.
            if (!byUser && !settings.Current.UpdateCheck) { service.ForgetKnown(); return false; }
            Found = update;
            Error = null;
            _pause = TimeSpan.Zero;
            settings.Update(s => s with { LastUpdateCheck = _clock.GetLocalNow() });
            Log.Info($"Update check: {(Found is null ? "nothing newer" : Found.Name)}");
            return Found is not null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            // An hour, two, four: soon enough for a laptop that was offline, and never a burden for GitHub.
            _failedAt = _clock.GetUtcNow();
            _pause = _pause == TimeSpan.Zero ? TimeSpan.FromHours(1) : _pause * 2 < LongestPause ? _pause * 2 : LongestPause;
            if (byUser) Error = ex is UpdateException ? ex.Message : L.T("The check didn't work. Try again later.");
            Log.Warn($"Update check: {ex.Message}{(ex.InnerException is { } inner ? $" ({inner.GetType().Name}: {inner.Message})" : "")}");
            return false;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
            Changed?.Invoke();
        }
    }
}
