using System.Text.RegularExpressions;
using Nexus.Core.Model;
using Nexus.Windows.Integration;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Tests.WindowsModule;

public sealed class WindowIntegrationTests : IDisposable
{
    private readonly UiThread _ui = new();

    public void Dispose() => _ui.Dispose();

    [Fact]
    public async Task Bursts_of_system_changes_arrive_as_one_event()
    {
        int settings = 0, displays = 0;
        var window = _ui.Run(() => new MessageWindow());
        window.SettingChanged += () => settings++;
        window.DisplayChanged += () => displays++;
        for (var i = 0; i < 5; i++)
        {
            UiThread.SendMessageW(window.Handle, WM_SETTINGCHANGE, 0, 0);
            UiThread.SendMessageW(window.Handle, WM_DISPLAYCHANGE, 32, 0);
        }
        Assert.True(await Wait.For(() => settings > 0 && displays > 0));
        await Task.Delay(400);
        // A real change on this PC during the test could add one; five would mean no merging.
        Assert.InRange(settings, 1, 2);
        Assert.InRange(displays, 1, 2);
        _ui.Run(window.Dispose);
        Assert.Equal(0, window.Handle);
    }

    [Fact]
    public void Session_end_is_announced_once_and_only_when_it_happens()
    {
        var endings = 0;
        var window = _ui.Run(() => new MessageWindow());
        window.SessionEnding += () => { endings++; throw new InvalidOperationException("handlers may fail"); };
        Assert.Equal(1, UiThread.SendMessageW(window.Handle, WM_QUERYENDSESSION, 0, 0));
        UiThread.SendMessageW(window.Handle, WM_ENDSESSION, 0, 0);
        Assert.Equal(0, endings);
        UiThread.SendMessageW(window.Handle, WM_ENDSESSION, 1, 0);
        UiThread.SendMessageW(window.Handle, WM_ENDSESSION, 1, 0);
        Assert.Equal(1, endings);
        _ui.Run(window.Dispose);
    }

    [Fact]
    public void When_only_this_program_has_to_end_it_quits_and_still_hears_of_a_real_sign_out()
    {
        int endings = 0, requests = 0;
        var window = _ui.Run(() => new MessageWindow());
        window.SessionEnding += () => endings++;
        window.CloseRequested += () => requests++;
        UiThread.SendMessageW(window.Handle, WM_ENDSESSION, 1, 1);
        Assert.Equal((1, 1), (endings, requests));
        UiThread.SendMessageW(window.Handle, WM_ENDSESSION, 1, 0);
        Assert.Equal((2, 1), (endings, requests));
        _ui.Run(window.Dispose);
    }

    [Fact]
    public void A_close_request_does_not_destroy_the_window()
    {
        var requests = 0;
        var window = _ui.Run(() => new MessageWindow());
        window.CloseRequested += () => requests++;
        UiThread.SendMessageW(window.Handle, WM_CLOSE, 0, 0);
        Assert.Equal(1, requests);
        Assert.True(IsWindow(window.Handle));
        _ui.Run(window.Dispose);
    }

    [Fact, Trait("Category", "Machine")]
    public void A_refused_hotkey_leaves_the_previous_one_active()
    {
        HotkeyGesture.TryParse("Ctrl+Alt+Shift+F23", out var first);
        HotkeyGesture.TryParse("Ctrl+Alt+Shift+F22", out var second);
        _ui.Run(() =>
        {
            using var window = new MessageWindow();
            using var otherWindow = new MessageWindow();
            using var hotkey = new GlobalHotkey(window);
            using var other = new GlobalHotkey(otherWindow);
            var pressed = 0;
            hotkey.Pressed += () => pressed++;

            Assert.True(GlobalHotkey.IsAvailable(first));
            Assert.True(hotkey.TrySet(first, out var error), error);
            Assert.Null(error);
            Assert.True(hotkey.TrySet(first, out _));
            Assert.False(RegisterHotKey(0, 1, (uint)first.Modifiers, (uint)first.VirtualKey));

            Assert.True(other.TrySet(second, out _));
            Assert.False(hotkey.TrySet(second, out error));
            Assert.Equal("Ctrl+Alt+Shift+F22 is already used by another app. Pick a different shortcut.", error);
            Assert.Equal(first, hotkey.Current);
            Assert.False(RegisterHotKey(0, 1, (uint)first.Modifiers, (uint)first.VirtualKey));

            Assert.False(hotkey.TrySet(new HotkeyGesture(HotkeyModifiers.Shift, 'K'), out error));
            Assert.NotNull(error);

            // Ids start above 0x4E00; only the one in use counts.
            for (var id = 0x4E00; id < 0x4F00; id++) UiThread.SendMessageW(window.Handle, WM_HOTKEY, id, 0);
            Assert.Equal(1, pressed);

            Assert.True(hotkey.TrySet(null, out _));
            Assert.True(RegisterHotKey(0, 1, (uint)first.Modifiers, (uint)first.VirtualKey));
            Assert.False(GlobalHotkey.IsAvailable(first));
            UnregisterHotKey(0, 1);
            Assert.True(GlobalHotkey.IsAvailable(first));
        });
    }

    [Fact]
    public void The_desktop_window_stays_at_the_bottom_and_follows_a_raised_desktop()
    {
        _ui.Run(() =>
        {
            // Visible for Windows, but without any size on the screen.
            nint Create() => CreateWindowExW(WS_EX_TOOLWINDOW, "Static", null, WS_POPUP | WS_VISIBLE, -5000, -5000, 0, 0, 0, 0, 0, 0);
            const uint keep = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
            nint desktop = Create(), app = Create(), ours = Create();
            bool Above(nint upper, nint lower)
            {
                for (var w = GetWindow(lower, GW_HWNDPREV); w != 0; w = GetWindow(w, GW_HWNDPREV))
                    if (w == upper) return true;
                return false;
            }
            try
            {
                SetWindowPos(desktop, HWND_BOTTOM, 0, 0, 0, 0, keep);
                using (var bottom = new BottomMostWindow(ours, () => desktop))
                {
                    Assert.True(Above(app, ours));
                    SetWindowPos(ours, HWND_TOP, 0, 0, 0, 0, keep);
                    Assert.True(Above(app, ours), "Stays below when something asks it to come up");

                    // "Show desktop": the desktop comes up over every window.
                    SetWindowPos(desktop, HWND_BOTTOM, 0, 0, 0, 0, keep);
                    SetWindowPos(desktop, HWND_TOP, 0, 0, 0, 0, keep);
                    Assert.True(Above(desktop, ours));
                    bottom.PlaceAboveDesktop();
                    Assert.True(Above(ours, desktop) && Above(desktop, app));
                    SetWindowPos(ours, 0, -5010, -5010, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                    Assert.True(Above(ours, desktop), "Moving it does not send it behind the desktop");

                    // And back.
                    SetWindowPos(desktop, HWND_BOTTOM, 0, 0, 0, 0, keep);
                    SetWindowPos(app, HWND_TOP, 0, 0, 0, 0, keep);
                    bottom.PlaceAboveDesktop();
                    Assert.True(Above(app, ours));

                    // Raised over the taskbar: another topmost window in between is no reason to go down again.
                    SetWindowPos(desktop, HWND_TOPMOST, 0, 0, 0, 0, keep);
                    bottom.PlaceAboveDesktop();
                    Assert.True(Above(ours, desktop));
                    bottom.PlaceAboveDesktop();
                    Assert.True(Above(ours, desktop), "Stays up at the second look");
                    SetWindowPos(desktop, HWND_NOTOPMOST, 0, 0, 0, 0, keep);
                    SetWindowPos(desktop, HWND_BOTTOM, 0, 0, 0, 0, keep);
                    SetWindowPos(app, HWND_TOP, 0, 0, 0, 0, keep);
                    bottom.PlaceAboveDesktop();
                    Assert.True(Above(app, ours), "Down again with the desktop");

                    UiThread.SendMessageW(ours, WM_SYSCOMMAND, 0xF020, 0);
                    Assert.False(IsIconic(ours));
                }
                SetWindowPos(ours, HWND_TOP, 0, 0, 0, 0, keep);
                Assert.True(Above(ours, app), "Normal again after Dispose");
            }
            finally { foreach (var w in new[] { ours, app, desktop }) DestroyWindow(w); }
        });
    }

    [Fact, Trait("Category", "Machine")]
    public void A_window_position_survives_a_round_trip()
    {
        _ui.Run(() =>
        {
            using var window = new MessageWindow();
            WindowPlacementHelper.CenterOnCursorMonitor(window.Handle, 640, 400, 0.3);
            var saved = WindowPlacementHelper.Capture(window.Handle);
            Assert.NotNull(saved);
            Assert.False(saved.Maximized);
            Assert.True(saved.Width > 0 && saved.Monitor!.StartsWith(@"\\.\DISPLAY", StringComparison.Ordinal));
            SetWindowPos(window.Handle, 0, 5, 5, 50, 50, SWP_NOZORDER | SWP_NOACTIVATE);
            WindowPlacementHelper.Apply(window.Handle, saved, 100, 100);
            Assert.Equal(saved, WindowPlacementHelper.Capture(window.Handle));
            Assert.False(IsWindowVisible(window.Handle));
        });
        Assert.Null(WindowPlacementHelper.Capture(0));
    }

    [Fact, Trait("Category", "Machine")]
    public void A_hidden_window_whose_monitor_is_gone_comes_back_on_screen()
    {
        _ui.Run(() =>
        {
            var window = CreateWindowExW(0, "Static", null, WS_POPUP, 120, 140, 640, 400, 0, 0, 0, 0);
            try
            {
                Assert.True(WindowPlacementHelper.IsOnScreen(window));
                var saved = WindowPlacementHelper.Capture(window)! with { X = 30000, Y = 30000, Monitor = @"\\.\GONE" };
                SetWindowPos(window, 0, saved.X, saved.Y, saved.Width, saved.Height, SWP_NOZORDER | SWP_NOACTIVATE);
                Assert.False(WindowPlacementHelper.IsOnScreen(window));
                WindowPlacementHelper.Apply(window, saved, 640, 400);
                Assert.True(WindowPlacementHelper.IsOnScreen(window));
            }
            finally { DestroyWindow(window); }
        });
    }

    [Fact, Trait("Category", "Machine")]
    public void A_minimised_window_still_tells_its_position()
    {
        _ui.Run(() =>
        {
            var window = CreateWindowExW(0, "Static", null, WS_POPUP, 120, 140, 640, 400, 0, 0, 0, 0);
            try
            {
                var open = WindowPlacementHelper.Capture(window);
                // Cloaked, so that nothing appears on the screen or in the taskbar.
                const uint cloak = 13;
                const int minimisedWithoutActivating = 7;
                Assert.Equal(0, DwmSetWindowAttribute(window, cloak, 1, sizeof(int)));
                ShowWindow(window, minimisedWithoutActivating);
                Assert.True(IsIconic(window));
                Assert.NotNull(open);
                Assert.Equal(open, WindowPlacementHelper.Capture(window));
            }
            finally { DestroyWindow(window); }
        });
    }

    [Fact, Trait("Category", "Machine")]
    public void Reads_the_state_of_the_desktop_without_changing_it()
    {
        var visible = DesktopIcons.AreVisible();
        Assert.True(DesktopIcons.SetVisible(visible));
        Assert.Equal(visible, DesktopIcons.AreVisible());
    }

    [Fact, Trait("Category", "Machine")]
    public void Reads_the_appearance_and_trims_memory()
    {
        Assert.Matches(new Regex("^#[0-9A-F]{6}$"), SystemAppearance.AccentHex());
        _ = SystemAppearance.AppsUseDarkTheme();
        // The same two answers from another part of Windows.
        Assert.Equal(new global::Windows.UI.ViewManagement.AccessibilitySettings().HighContrast, SystemAppearance.IsHighContrast());
        Assert.Equal(new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled, SystemAppearance.AnimationsEnabled());
        MemoryTrimmer.Trim();
    }
}
