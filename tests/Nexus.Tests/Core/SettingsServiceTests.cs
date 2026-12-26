using System.Text.Json;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Tests.CoreServices;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly TestData _data = new();
    private string File_ => _data.Paths.Settings;

    public void Dispose() => _data.Dispose();

    [Fact]
    public void Starts_with_defaults_and_writes_nothing_by_itself()
    {
        using (var service = new SettingsService(_data.Paths)) Assert.Equal(new NexusSettings(), service.Current);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public void Changes_survive_a_restart()
    {
        using (var service = new SettingsService(_data.Paths))
            service.Update(s => s with { Theme = ThemeMode.Light, ExtraFolders = [@"D:\Tools"], Placement = new(1, 2, 800, 600, true, "M1", 144) });

        using var again = new SettingsService(_data.Paths);
        Assert.Equal(ThemeMode.Light, again.Current.Theme);
        Assert.Equal([@"D:\Tools"], again.Current.ExtraFolders);
        Assert.Equal(new WindowPlacement(1, 2, 800, 600, true, "M1", 144), again.Current.Placement);
    }

    [Fact]
    public void Saves_on_its_own_a_moment_after_the_last_change()
    {
        using var service = new SettingsService(_data.Paths);
        for (var i = 1; i <= 20; i++) service.Update(s => s with { RescanMinutes = i });
        Assert.False(File.Exists(File_)); // debounced, so not written synchronously
        Assert.True(TestData.Eventually(() => File.Exists(File_)));
        service.Flush();
        Assert.Equal(20, JsonFile.Load(File_, NexusJson.Default.NexusSettings)!.RescanMinutes);
    }

    [Fact]
    public void Constant_changes_cannot_postpone_saving_forever()
    {
        using var service = new SettingsService(_data.Paths);
        var i = 0;
        Assert.True(TestData.Eventually(() =>
        {
            service.Update(s => s with { RescanMinutes = 1 + i++ % 1000 });
            Thread.Sleep(20);
            return File.Exists(File_);
        }));
    }

    [Fact]
    public void Hidden_parts_are_kept_and_a_broken_list_does_no_harm()
    {
        using var service = new SettingsService(_data.Paths);
        var changes = 0;
        service.Changed += (_, _) => changes++;
        service.Update(s => s with { HiddenParts = [ShownParts.Row("Recent"), ShownParts.Category("games")] });
        service.Update(s => s with { HiddenParts = ["row:recent", "category:games"] });
        Assert.Equal(1, changes);
        Assert.False(service.Current.Shows(ShownParts.Row("recent")));
        Assert.False(service.Current.Shows("CATEGORY:GAMES"));
        Assert.True(service.Current.Shows(ShownParts.Collections));

        service.Flush();
        using var again = new SettingsService(_data.Paths);
        Assert.Equal(["row:recent", "category:games"], again.Current.HiddenParts);
        again.Update(s => s with { HiddenParts = ["", null!, "row:recent", "ROW:recent", new string('x', 5000)] });
        Assert.Equal(["row:recent"], again.Current.HiddenParts);
    }

    [Fact]
    public void Changed_is_raised_once_on_the_calling_thread_and_not_for_equal_settings()
    {
        using var service = new SettingsService(_data.Paths);
        var calls = new List<(int Thread, NexusSettings Settings)>();
        service.Changed += (_, s) => calls.Add((Environment.CurrentManagedThreadId, s));

        service.Update(s => s with { ExtraFolders = ["A", "B"] });
        service.Update(s => s with { ExtraFolders = new List<string> { "A", "B" } }); // equal content, other list
        service.Update(s => s);

        var call = Assert.Single(calls);
        Assert.Equal(Environment.CurrentManagedThreadId, call.Thread);
        Assert.Same(service.Current, call.Settings);
    }

    [Fact]
    public void A_listener_may_update_again_and_nobody_ends_up_with_old_settings()
    {
        using var service = new SettingsService(_data.Paths);
        service.Changed += (_, s) => { if (s.RescanMinutes == 5) service.Update(x => x with { RescanMinutes = 6 }); };
        var last = 0;
        service.Changed += (_, s) => last = s.RescanMinutes;
        service.Update(s => s with { RescanMinutes = 5 });
        Assert.Equal(6, last);
    }

    [Fact]
    public void A_failing_listener_does_not_stop_the_others_or_the_caller()
    {
        using var service = new SettingsService(_data.Paths);
        var reached = false;
        service.Changed += (_, _) => throw new InvalidOperationException("boom");
        service.Changed += (_, _) => reached = true;
        service.Update(s => s with { HideAfterLaunch = true });
        Assert.True(reached);
    }

    [Fact]
    public async Task Parallel_updates_lose_nothing()
    {
        using var service = new SettingsService(_data.Paths);
        service.Update(s => s with { RescanMinutes = 0 });
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++) service.Update(s => s with { RescanMinutes = s.RescanMinutes + 1 });
        })));
        Assert.Equal(1600, service.Current.RescanMinutes);
        service.Flush();
        using var again = new SettingsService(_data.Paths);
        Assert.Equal(1600, again.Current.RescanMinutes);
    }

    [Fact]
    public void Unusable_values_become_defaults_and_the_rest_is_kept()
    {
        File.WriteAllText(File_, """
            {
              "schema": 1, "theme": 42, "backdrop": -1, "sort": "MostUsed", "accent": "reddish", "hotkey": "Shift+K", "rescanMinutes": -5,
              "sources": 1048579, "extraFolders": null, "hideAfterLaunch": true,
              "placement": { "x": 0, "y": 0, "width": 0, "height": 10, "maximized": false, "dpi": 96 }
            }
            """);
        using var service = new SettingsService(_data.Paths);
        var s = service.Current;
        var defaults = new NexusSettings();
        Assert.Equal(defaults.Theme, s.Theme);
        Assert.Equal(defaults.Backdrop, s.Backdrop);
        Assert.Equal(SortMode.MostUsed, s.Sort);
        Assert.Equal(defaults.Accent, s.Accent);
        Assert.Equal(defaults.Hotkey, s.Hotkey);
        Assert.Equal(defaults.RescanMinutes, s.RescanMinutes);
        Assert.Equal(AppSources.AppsFolder | AppSources.StartMenu, s.Sources);
        Assert.Empty(s.ExtraFolders);
        Assert.Null(s.Placement);
        Assert.True(s.HideAfterLaunch);
    }

    [Fact]
    public void A_value_of_the_wrong_type_or_an_unknown_name_costs_only_itself()
    {
        File.WriteAllText(File_, """{ "schema": 1, "theme": "Neon", "rescanMinutes": "often", "extraFolders": ["C:\\A", 7], "accent": "#a1b2c3", "closeToTray": false }""");
        using var service = new SettingsService(_data.Paths);
        Assert.Equal(new NexusSettings().Theme, service.Current.Theme);
        Assert.Equal(60, service.Current.RescanMinutes);
        Assert.Equal([@"C:\A"], service.Current.ExtraFolders);
        Assert.Equal("#A1B2C3", service.Current.Accent);
        Assert.False(service.Current.CloseToTray);
        Assert.True(File.Exists(File_ + ".damaged"));
    }

    [Theory]
    [InlineData("SYSTEM", "system")]
    [InlineData(" #00ff7a ", "#00FF7A")]
    [InlineData("#12345", "#5B8CFF")]
    [InlineData("#GGGGGG", "#5B8CFF")]
    [InlineData("", "#5B8CFF")]
    public void Accent_is_normalised(string given, string expected)
    {
        using var service = new SettingsService(_data.Paths);
        service.Update(s => s with { Accent = given });
        Assert.Equal(expected, service.Current.Accent);
    }

    [Theory]
    [InlineData(" #00ff7a ", "#00FF7A")]
    [InlineData("red", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Label_colors_are_a_color_or_left_to_the_theme(string? given, string? expected)
    {
        using var service = new SettingsService(_data.Paths);
        service.Update(s => s with { SidebarColor = given, HeadingColor = given });
        Assert.Equal((expected, expected), (service.Current.SidebarColor, service.Current.HeadingColor));
    }

    [Fact]
    public void A_bad_update_keeps_the_previous_value_rather_than_the_default()
    {
        using var service = new SettingsService(_data.Paths);
        service.Update(s => s with { Hotkey = "ctrl+shift+k" });
        Assert.Equal("Ctrl+Shift+K", service.Current.Hotkey);
        service.Update(s => s with { Hotkey = "K", Theme = (ThemeMode)77 });
        Assert.Equal("Ctrl+Shift+K", service.Current.Hotkey);
    }

    [Theory]
    [InlineData("""{ "schema": 1, "theme": "Li""")]
    [InlineData("")]
    [InlineData("\0\0\0\0\0\0\0\0")]
    [InlineData("[1, 2]")]
    public void A_truncated_file_is_restored_from_the_backup(string damaged)
    {
        using (var service = new SettingsService(_data.Paths))
        {
            service.Update(s => s with { Theme = ThemeMode.Light });
            service.Flush();
            service.Update(s => s with { Theme = ThemeMode.System });
        }
        File.WriteAllText(File_, damaged);
        using var again = new SettingsService(_data.Paths);
        Assert.Equal(ThemeMode.Light, again.Current.Theme);
        Assert.Equal(damaged, File.ReadAllText(File_ + ".damaged"));
    }

    [Fact]
    public void A_file_of_a_newer_version_is_kept_and_understood_as_far_as_possible()
    {
        const string newer = """{ "schema": 7, "theme": "Light", "holograms": { "on": true } }""";
        File.WriteAllText(File_, newer);
        using (var service = new SettingsService(_data.Paths))
        {
            Assert.Equal(ThemeMode.Light, service.Current.Theme);
            Assert.Equal(1, service.Current.Schema);
            service.Update(s => s with { Theme = ThemeMode.Dark });
        }
        Assert.Equal(newer, File.ReadAllText(File_ + ".v7"));
        using var doc = JsonDocument.Parse(File.ReadAllText(File_));
        Assert.Equal(1, doc.RootElement.GetProperty("schema").GetInt32());
    }

    [Fact]
    public void Settings_added_since_the_file_was_written_get_their_default()
    {
        File.WriteAllText(File_, """{ "schema": 1, "theme": "Light" }""");
        using (var service = new SettingsService(_data.Paths))
            Assert.Equal(new NexusSettings { Theme = ThemeMode.Light }, service.Current with { ExtraFolders = new NexusSettings().ExtraFolders });
        Assert.False(File.Exists(File_ + ".damaged"));

        // The same for the backup copy.
        File.Move(File_, File_ + ".bak");
        using (var service = new SettingsService(_data.Paths)) Assert.True(service.Current.CloseToTray);
    }

    [Fact]
    public void A_file_without_a_schema_is_kept_too()
    {
        File.WriteAllText(File_, """{ "theme": "Light" }""");
        using var service = new SettingsService(_data.Paths);
        Assert.Equal(ThemeMode.Light, service.Current.Theme);
        Assert.True(File.Exists(File_ + ".vunknown"));
    }

    [Fact]
    public void A_byte_order_mark_is_not_damage()
    {
        File.WriteAllText(File_, """{ "schema": 1, "theme": "Light" }""", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        using var service = new SettingsService(_data.Paths);
        Assert.Equal(ThemeMode.Light, service.Current.Theme);
        Assert.False(File.Exists(File_ + ".damaged"));
    }

    [Fact]
    public void A_failed_save_is_retried_with_the_next_change()
    {
        using var service = new SettingsService(_data.Paths);
        service.Update(s => s with { RescanMinutes = 1 });
        service.Flush();
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            service.Update(s => s with { RescanMinutes = 2 });
            service.Flush(); // must not throw
        }
        Assert.Equal(1, JsonFile.Load(File_, NexusJson.Default.NexusSettings)!.RescanMinutes);
        service.Update(s => s with { HideAfterLaunch = true });
        service.Flush();
        var saved = JsonFile.Load(File_, NexusJson.Default.NexusSettings)!;
        Assert.Equal((2, true), (saved.RescanMinutes, saved.HideAfterLaunch));
    }

    [Fact]
    public void A_file_that_cannot_be_read_at_start_is_set_aside_before_it_is_replaced()
    {
        const string precious = """{ "schema": 1, "theme": "Light", "accent": "#010203" }""";
        File.WriteAllText(File_, precious);
        SettingsService service;
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None)) service = new SettingsService(_data.Paths);
        service.Update(s => s with { HideAfterLaunch = true });
        service.Dispose();
        Assert.Equal(precious, File.ReadAllText(File_ + ".unread"));
    }

    [Fact]
    public void A_change_after_dispose_is_still_saved()
    {
        var service = new SettingsService(_data.Paths);
        service.Dispose();
        service.Update(s => s with { RescanMinutes = 33 });
        Assert.Equal(33, JsonFile.Load(File_, NexusJson.Default.NexusSettings)!.RescanMinutes);
        service.Dispose();
    }
}
