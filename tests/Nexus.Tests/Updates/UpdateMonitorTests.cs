using Nexus.Core.Model;
using Nexus.Core.Storage;
using Nexus.Core.Updates;
using Nexus.Tests.CoreServices;

namespace Nexus.Tests.Updates;

public sealed class UpdateMonitorTests : IDisposable
{
    private sealed class Service : IUpdateService
    {
        public Func<UpdateInfo?> Answer { get; set; } = () => null;
        public UpdateInfo? Known { get; set; }
        public int Checks { get; private set; }
        public Version Current { get; } = new(1, 1, 0);
        public UpdateInfo? LoadKnown() => Known;
        public void ForgetKnown() => Known = null;
        public Task<UpdateInfo?> CheckAsync(CancellationToken ct = default) { Checks++; return Task.FromResult(Known = Answer()); }
        public Task DownloadAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FileStream> OpenSetupAsync(UpdateInfo update, CancellationToken ct = default) => throw new NotSupportedException();
        public bool HasNewerSetup() => false;
        public void RemoveOldFiles() { }
    }

    private static readonly UpdateInfo Update = FakeGitHub.Update();

    private readonly TestData _data = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 12, 25, 14, 5, 0, TimeSpan.Zero));
    private readonly Service _service = new();
    private readonly SettingsService _settings;
    private readonly UpdateMonitor _monitor;

    public UpdateMonitorTests()
    {
        _settings = new SettingsService(_data.Paths);
        _monitor = new UpdateMonitor(_service, _settings, _clock);
    }

    public void Dispose()
    {
        _settings.Dispose();
        _data.Dispose();
    }

    /// <summary>Lets the time pass the way the timer of the app sees it, and returns how often GitHub was asked meanwhile.</summary>
    private async Task<int> Pass(TimeSpan time)
    {
        var before = _service.Checks;
        for (var end = _clock.Now + time; _clock.Now < end;)
        {
            _clock.Now += UpdateMonitor.LookEvery;
            await _monitor.CheckIfDueAsync();
        }
        return _service.Checks - before;
    }

    [Fact]
    public async Task Asks_once_a_day()
    {
        Assert.False(await _monitor.CheckIfDueAsync());
        Assert.Equal(1, _service.Checks);
        Assert.Equal(_clock.Now, _settings.Current.LastUpdateCheck);
        Assert.Equal(0, await Pass(TimeSpan.FromHours(23.5)));
        Assert.Equal(1, await Pass(TimeSpan.FromHours(0.5)));
        Assert.Equal(7, await Pass(TimeSpan.FromDays(7)));

        // A restart does not count as a new day, and one look after a long sleep is enough.
        var again = new UpdateMonitor(_service, _settings, _clock);
        await again.CheckIfDueAsync();
        Assert.Equal(9, _service.Checks);
        _clock.Now += TimeSpan.FromDays(40);
        await again.CheckIfDueAsync();
        await again.CheckIfDueAsync();
        Assert.Equal(10, _service.Checks);
    }

    [Fact]
    public async Task Never_asks_by_itself_when_switched_off()
    {
        _settings.Update(s => s with { UpdateCheck = false });
        Assert.Equal(0, await Pass(TimeSpan.FromDays(3)));
        await _monitor.CheckNowAsync();
        Assert.Equal(1, _service.Checks);
    }

    [Fact]
    public async Task Switched_off_while_github_answers()
    {
        _service.Answer = () => { _settings.Update(s => s with { UpdateCheck = false }); return Update; };
        Assert.False(await _monitor.CheckIfDueAsync());
        Assert.Null(_monitor.Found);
        Assert.Null(_service.Known);
    }

    [Fact]
    public async Task Failures_are_silent_and_retried_with_growing_pauses()
    {
        _service.Answer = () => throw new UpdateException("No network");
        Assert.False(await _monitor.CheckIfDueAsync());
        Assert.Null(_monitor.Error);
        Assert.Null(_settings.Current.LastUpdateCheck);
        Assert.Equal(1, await Pass(TimeSpan.FromHours(1)));
        Assert.Equal(0, await Pass(TimeSpan.FromHours(1.5)));
        Assert.Equal(1, await Pass(TimeSpan.FromHours(0.5)));
        Assert.Equal(6, await Pass(TimeSpan.FromHours(24)));

        _service.Answer = () => Update;
        Assert.Equal(1, await Pass(TimeSpan.FromHours(6)));
        Assert.Equal(Update, _monitor.Found);
    }

    [Fact]
    public async Task A_wrong_clock_does_not_stop_the_checks()
    {
        _settings.Update(s => s with { LastUpdateCheck = _clock.Now.AddYears(5) });
        await _monitor.CheckIfDueAsync();
        Assert.Equal(1, _service.Checks);

        _service.Answer = () => throw new UpdateException("x");
        _clock.Now = _clock.Now.AddYears(3);
        await _monitor.CheckIfDueAsync();
        _clock.Now = _clock.Now.AddYears(-3).AddDays(2);
        await _monitor.CheckIfDueAsync();
        Assert.Equal(3, _service.Checks);
    }

    [Fact]
    public async Task A_check_by_the_user_says_what_went_wrong()
    {
        _service.Answer = () => throw new UpdateException("No network");
        await _monitor.CheckNowAsync();
        Assert.Equal("No network", _monitor.Status());
        _service.Answer = () => throw new InvalidOperationException("internal detail");
        await _monitor.CheckNowAsync();
        Assert.DoesNotContain("internal", _monitor.Status());
        _service.Answer = () => null;
        await _monitor.CheckNowAsync();
        Assert.Null(_monitor.Error);
    }

    [Fact]
    public async Task A_failed_check_keeps_the_update_that_was_found()
    {
        _service.Answer = () => Update;
        await _monitor.CheckNowAsync();
        _service.Answer = () => throw new UpdateException("x");
        _clock.Now += TimeSpan.FromDays(1);
        Assert.False(await _monitor.CheckIfDueAsync());
        Assert.Equal(Update, _monitor.Found);
    }

    [Fact]
    public async Task Each_version_is_announced_once()
    {
        Assert.Null(_monitor.TakeAnnouncement());
        _service.Answer = () => Update;
        Assert.True(await _monitor.CheckIfDueAsync());
        Assert.Equal(Update, _monitor.TakeAnnouncement());
        Assert.Null(_monitor.TakeAnnouncement());

        var again = new UpdateMonitor(_service, _settings, _clock);
        again.Restore();
        Assert.Equal(Update, again.Found);
        Assert.Null(again.TakeAnnouncement());

        _service.Answer = () => FakeGitHub.Update("1.3.0");
        await again.CheckNowAsync();
        Assert.Equal("1.3.0", again.TakeAnnouncement()?.Name);
    }

    [Fact]
    public async Task After_the_switch_was_off_the_next_check_does_not_wait_a_day()
    {
        _service.Answer = () => Update;
        await _monitor.CheckIfDueAsync();
        _monitor.Forget();
        Assert.True(await _monitor.CheckIfDueAsync());
        Assert.Equal(Update, _monitor.Found);
    }

    /// <summary>Otherwise "Check now" seems to do nothing while NEXUS happens to ask by itself.</summary>
    [Fact]
    public async Task An_automatic_check_is_visible_while_it_runs()
    {
        var seen = new List<string>();
        _monitor.Changed += () => seen.Add(_monitor.Status());
        await _monitor.CheckIfDueAsync();
        Assert.Equal(["Asking GitHub…", "Version 1.1.0 is the newest. Checked today, 14:05."], seen);
    }

    [Fact]
    public async Task Texts_for_the_settings_page()
    {
        var seen = new List<string>();
        _monitor.Changed += () => seen.Add(_monitor.Status());
        Assert.Equal("This is version 1.1.0.", _monitor.Status());
        await _monitor.CheckNowAsync();
        Assert.Equal(["Asking GitHub…", "Version 1.1.0 is the newest. Checked today, 14:05."], seen);
        _clock.Now += TimeSpan.FromHours(10);
        Assert.Equal("Version 1.1.0 is the newest. Checked yesterday, 14:05.", _monitor.Status());
        _clock.Now += TimeSpan.FromDays(3);
        Assert.Equal("Version 1.1.0 is the newest. Checked 25 December, 14:05.", _monitor.Status());
        _service.Answer = () => Update;
        await _monitor.CheckNowAsync();
        Assert.Equal("Version 1.2.0 is ready.", _monitor.Status());
        _monitor.Forget();
        Assert.Null(_monitor.Found);
        Assert.Null(_service.Known);
        Assert.Equal("This is version 1.1.0.", _monitor.Status()); // not "the newest"
    }

    // ---- Settings ----------------------------------------------------------------------------

    [Fact]
    public void Notes_are_told_apart_from_settings_and_cleaned()
    {
        var plain = new NexusSettings();
        Assert.True(plain.UpdateCheck);
        Assert.Equal(plain, (plain with { LastUpdateCheck = _clock.Now, AnnouncedUpdate = "1.2.0", Placement = new(1, 1, 500, 500, false, null, 96) }).WithoutNotes());
        Assert.NotEqual(plain, (plain with { UpdateCheck = false }).WithoutNotes());

        _settings.Update(s => s with { AnnouncedUpdate = "1.2.0" });
        Assert.Equal("1.2.0", _settings.Current.AnnouncedUpdate);
        _settings.Update(s => s with { AnnouncedUpdate = "nonsense" });
        Assert.Null(_settings.Current.AnnouncedUpdate);
    }

    [Fact]
    public void Settings_of_an_older_version_or_with_odd_notes_are_read()
    {
        File.WriteAllText(_data.Paths.Settings, "{\"schema\":1}");
        using (var old = new SettingsService(_data.Paths)) Assert.Equal((true, null, null), (old.Current.UpdateCheck, old.Current.LastUpdateCheck, old.Current.AnnouncedUpdate));
        File.WriteAllText(_data.Paths.Settings, "{\"schema\":1,\"updateCheck\":false,\"announcedUpdate\":\"١.٢.٠\"}");
        using var odd = new SettingsService(_data.Paths);
        Assert.False(odd.Current.UpdateCheck);
        Assert.Null(odd.Current.AnnouncedUpdate);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)] // an import never makes NEXUS go online again
    [InlineData(true, false, false)]
    public void Import_keeps_the_notes_of_this_pc(bool here, bool inFile, bool after)
    {
        using var library = new Nexus.Core.Library.LibraryService(_data.Paths);
        var backup = new BackupService(_data.Paths, _settings, library, _clock);
        var file = Path.Combine(_data.Folder, "export.json");
        _settings.Update(s => s with { UpdateCheck = inFile, LastUpdateCheck = _clock.Now.AddYears(1), AnnouncedUpdate = "9.0.0" });
        backup.Export(file);
        _settings.Update(s => s with { UpdateCheck = here, LastUpdateCheck = _clock.Now, AnnouncedUpdate = "1.2.0" });
        backup.Import(file);
        Assert.Equal((after, _clock.Now, "1.2.0"), (_settings.Current.UpdateCheck, _settings.Current.LastUpdateCheck!.Value, _settings.Current.AnnouncedUpdate));
    }
}
