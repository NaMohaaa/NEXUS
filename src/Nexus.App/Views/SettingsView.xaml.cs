using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Controls;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;
using ClickMode = Nexus.Core.Model.ClickMode;
using Nexus.Windows.Integration;
using Windows.System;
using Windows.UI.Core;

namespace Nexus.App.Views;

public sealed partial class SettingsView : UserControl
{
    private static readonly int[] Intervals = [15, 60, 360, 0];

    private readonly AppHost _host;
    private bool _loading;
    private bool _recording;
    private NexusSettings? _shown;

    public SettingsView(AppHost host)
    {
        _host = host;
        _loading = true;
        InitializeComponent();
        BuildSwatches(AccentRow, L.T("accent color"), (L.T("Windows accent"), "system"), s => s.Accent, (s, c) => s with { Accent = c });
        BuildSwatches(SidebarColorRow, L.T("sidebar color"), (L.T("Default"), ""), s => s.SidebarColor ?? "", (s, c) => s with { SidebarColor = c });
        BuildSwatches(HeadingColorRow, L.T("heading color"), (L.T("Default"), ""), s => s.HeadingColor ?? "", (s, c) => s with { HeadingColor = c });
        LanguageBox.ItemsSource = new[] { L.T("As in Windows"), "English", "العربية" };
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        AboutText.Text = L.T("NaRa {0} · Goes online only for its updates, for Get apps and for Packs", version?.ToString(3));
        DataRow.Description = host.Paths.Root;
        // Here, because the markup compiler stumbles over an apostrophe inside a text.
        HeadingRow.Description = L.T("Page and section titles. To color a single app's name, right-click the app.");
        IconsRow.Description = L.T("The same switch as View, Show desktop icons in the desktop's own menu. It hides everything there, files included, and deletes nothing.");
        IntervalRow.Description = L.T("A safety net for changes Windows doesn't announce.");
        if (!Theme.HasMica) BackdropRow.Description = L.T("Mica needs Windows 11, so it looks like Solid on this PC. Acrylic blurs what is behind the window. Solid is plain.");
        _host.Settings.Changed += OnSettingsChanged;
        _host.Library.Changed += OnLibraryChanged;
        _host.HotkeyStateChanged += OnHotkeyStateChanged;
        _host.Apps.PropertyChanged += OnAppsChanged;
    }

    /// <summary>The page is not needed any more. Without this, whoever it listens to would keep all of it in memory.</summary>
    public void Release()
    {
        _host.Settings.Changed -= OnSettingsChanged;
        _host.Library.Changed -= OnLibraryChanged;
        _host.HotkeyStateChanged -= OnHotkeyStateChanged;
        _host.Apps.PropertyChanged -= OnAppsChanged;
        Updates.Release();
    }

    private void OnSettingsChanged(object? sender, NexusSettings settings) => _host.OnUi(() => { if (settings.WithoutNotes() != _shown) Load(); });
    private void OnLibraryChanged(object? sender, LibraryData data) => _host.OnUi(() => { if (IsVisible) { LoadRemoved(); LoadTidy(); } });
    private void OnHotkeyStateChanged() { if (!_recording) LoadHotkey(); }
    private void OnAppsChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName is nameof(LibraryViewModel.Status) && IsVisible) LoadScan(); }

    /// <summary>The page is listening for a new global shortcut, so every key belongs to it.</summary>
    public bool IsRecording => _recording;
    private bool IsVisible => Visibility == Visibility.Visible;

    public void OnShown() => Load();

    private void Load()
    {
        if (!IsVisible && IsLoaded) return;
        _loading = true;
        var s = _host.Settings.Current;
        _shown = s.WithoutNotes();
        LanguageBox.SelectedIndex = (int)s.Language;
        LoadLanguage(s);
        ThemeBox.SelectedIndex = (int)s.Theme;
        BackdropBox.SelectedIndex = (int)s.Backdrop;
        ScaleBox.SelectedIndex = (int)s.IconScale;
        ClickBox.SelectedIndex = (int)s.GridClick;
        HotkeyActionBox.SelectedIndex = (int)s.HotkeyAction;
        DesktopModeBox.SelectedIndex = (int)s.DesktopMode;
        var interval = Array.IndexOf(Intervals, s.RescanMinutes);
        IntervalBox.SelectedIndex = interval < 0 ? 1 : interval;
        AnimationsSwitch.IsOn = s.Animations;
        FlameSwitch.IsOn = s.FlameFollowsPc;
        DesktopFlameSwitch.IsOn = s.FlameOnDesktop;
        DesktopFlameSwitch.IsEnabled = s.DesktopMode != DesktopMode.Replace;
        DesktopFlameRow.Description = DesktopFlameSwitch.IsEnabled ? L.T("A small flame behind your windows. Drag it where you like, or click it to open NaRa.") : L.T("Not while NaRa is your desktop.");
        HotkeySwitch.IsOn = s.HotkeyEnabled;
        HideAfterSwitch.IsOn = s.HideAfterLaunch;
        MinimizedSwitch.IsOn = s.StartMinimized;
        CloseSwitch.IsOn = s.CloseToTray;
        MinimizeSwitch.IsOn = s.MinimizeToTray;
        WatchSwitch.IsOn = s.WatchForChanges;
        NotifySwitch.IsOn = s.NotifyNewApps;
        ToolsSwitch.IsOn = s.ShowSystemTools;
        HelpersSwitch.IsOn = s.ShowHelpers;
        IconsSwitch.IsOn = DesktopIcons.AreVisible();

        var startup = StartupManager.GetState();
        StartupSwitch.IsOn = startup == StartupState.On;
        StartupRow.Description = startup == StartupState.BlockedInWindows ? L.T("Turned off in Task Manager. Switching it on here allows it again.") : "";

        var helpers = _host.Catalog.Current.Entries.Count(e => e.IsHelper);
        HelpersRow.Description = helpers == 0 ? "" : L.N(helpers, "{0} were found and set aside.", "{0} were found and set aside.");
        SyncSwatches(AccentRow, s.Accent);
        SyncSwatches(SidebarColorRow, s.SidebarColor ?? "");
        SyncSwatches(HeadingColorRow, s.HeadingColor ?? "");
        LoadHotkey();
        LoadScan();
        LoadTidy();
        LoadSources();
        LoadFolders();
        LoadRemoved();
        LoadBackup();
        Updates.Load();
        _loading = false;
    }

    private void Update(Func<NexusSettings, NexusSettings> change)
    {
        if (!_loading) _host.Settings.Update(change);
    }

    // ---- Simple rows -------------------------------------------------------------------------

    private void OnChooseParts(object sender, RoutedEventArgs e) => _ = SidebarDialog.ShowAsync(_host, XamlRoot);

    private void OnLanguage(object sender, SelectionChangedEventArgs e) => Update(s => s with { Language = (UiLanguage)LanguageBox.SelectedIndex });

    private void LoadLanguage(NexusSettings s)
    {
        var waits = L.Resolve(s.Language) == UiLanguage.Arabic != L.IsArabic;
        LanguageRow.Description = waits ? L.T("NaRa changes the language when it restarts.") : "";
        LanguageButton.Visibility = waits ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRestart(object sender, RoutedEventArgs e) => _host.Restart();

    private void OnTheme(object sender, SelectionChangedEventArgs e) => Update(s => s with { Theme = (ThemeMode)ThemeBox.SelectedIndex });
    private void OnBackdrop(object sender, SelectionChangedEventArgs e) => Update(s => s with { Backdrop = (BackdropMode)BackdropBox.SelectedIndex });
    private void OnScale(object sender, SelectionChangedEventArgs e) => Update(s => s with { IconScale = (IconScale)ScaleBox.SelectedIndex });
    private void OnClickMode(object sender, SelectionChangedEventArgs e) => Update(s => s with { GridClick = (ClickMode)ClickBox.SelectedIndex });
    private void OnHotkeyAction(object sender, SelectionChangedEventArgs e) => Update(s => s with { HotkeyAction = (HotkeyAction)HotkeyActionBox.SelectedIndex });
    private void OnInterval(object sender, SelectionChangedEventArgs e) => Update(s => s with { RescanMinutes = Intervals[IntervalBox.SelectedIndex] });

    private void OnToggled(object sender, RoutedEventArgs e) => Update(s => s with
    {
        Animations = AnimationsSwitch.IsOn,
        FlameFollowsPc = FlameSwitch.IsOn,
        FlameOnDesktop = DesktopFlameSwitch.IsOn,
        HotkeyEnabled = HotkeySwitch.IsOn,
        HideAfterLaunch = HideAfterSwitch.IsOn,
        StartMinimized = MinimizedSwitch.IsOn,
        CloseToTray = CloseSwitch.IsOn,
        MinimizeToTray = MinimizeSwitch.IsOn,
        WatchForChanges = WatchSwitch.IsOn,
        NotifyNewApps = NotifySwitch.IsOn,
        ShowSystemTools = ToolsSwitch.IsOn,
        ShowHelpers = HelpersSwitch.IsOn,
    });

    private void OnStartup(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        StartupSetting.Apply(_host, StartupSwitch.IsOn);
        Load();
    }

    // ---- Colors ------------------------------------------------------------------------------

    /// <summary>In a narrow window the colours take a second line, so that the words beside them keep their place.</summary>
    private void OnSized(object sender, SizeChangedEventArgs e) =>
        AccentRow.MaxWidth = SidebarColorRow.MaxWidth = HeadingColorRow.MaxWidth = Math.Max(158, (e.NewSize.Width - 160) * 0.65);

    /// <param name="what">For screen readers: three rows have the same colours.</param>
    /// <param name="own">The choice that is no fixed colour, and how it is stored.</param>
    private void BuildSwatches(WrapRow row, string what, (string Name, string Value) own, Func<NexusSettings, string> get, Func<NexusSettings, string, NexusSettings> set)
    {
        if (own.Value == "system") AddSwatch(L.T("Fire purple"), Theme.FirePurple, Theme.ParseHex(Theme.FirePurple, default));
        foreach (var (name, hex) in Theme.Presets) AddSwatch(L.T(name), hex, Theme.ParseHex(hex, default));
        AddSwatch(own.Name, own.Value, own.Value == "system" ? Theme.ParseHex(SystemAppearance.AccentHex(), default) : null);

        var picker = ColorDialog.Picker();
        var apply = new Button { Content = L.T("Use this color"), Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 10, 0, 0) };
        var flyout = new Flyout { Content = new StackPanel { Children = { picker, apply } } };
        flyout.Opening += (_, _) => picker.Color = Theme.ParseHex(get(_host.Settings.Current), Theme.ResolveAccent(_host.Settings.Current));
        apply.Click += (_, _) => { _host.Settings.Update(s => set(s, Theme.ToHex(picker.Color))); flyout.Hide(); };
        var custom = new Button { Width = 30, Height = 30, Padding = new Thickness(0), CornerRadius = new CornerRadius(15), Flyout = flyout, Tag = "custom", Content = new FontIcon { Glyph = "\uE710", FontSize = 11 } };
        AutomationProperties.SetName(custom, L.T("Custom {0}", what));
        ToolTipService.SetToolTip(custom, L.T("Custom color"));
        row.Children.Add(custom);

        void AddSwatch(string name, string value, global::Windows.UI.Color? color)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 18, Height = 18 };
            if (color is { } fill) dot.Fill = new SolidColorBrush(fill);
            else (dot.Style, dot.StrokeThickness) = ((Style)Resources["ThemeColorDot"], 2);
            var button = new Button
            {
                Width = 30, Height = 30, Padding = new Thickness(0), CornerRadius = new CornerRadius(15), Tag = value,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(2),
                Content = dot,
            };
            AutomationProperties.SetName(button, L.T("{0}, {1}", name, what));
            ToolTipService.SetToolTip(button, name);
            button.Click += (_, _) => _host.Settings.Update(s => set(s, value));
            row.Children.Add(button);
        }
    }

    private static void SyncSwatches(WrapRow row, string chosen)
    {
        var matched = false;
        foreach (var b in row.Children.OfType<Button>())
        {
            var on = (string)b.Tag == chosen || ((string)b.Tag == "custom" && !matched);
            matched |= on;
            b.BorderBrush = on ? Theme.Brush("NxAccentBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
    }

    // ---- Shortcut recorder -------------------------------------------------------------------

    private void LoadHotkey()
    {
        var s = _host.Settings.Current;
        HotkeyButton.Content = s.Hotkey.Replace("+", " + ");
        HotkeyButton.IsEnabled = s.HotkeyEnabled;
        HotkeyRow.Description = _host.HotkeyError ?? L.T("Works in any app. Click the button and press the keys you want.");
        AutomationProperties.SetName(HotkeyButton, L.T("Global shortcut: {0}. Change", s.Hotkey));
    }

    private void OnRecordHotkey(object sender, RoutedEventArgs e)
    {
        if (_recording) return;
        _recording = true;
        _host.SuspendHotkey(true);
        HotkeyButton.Content = L.T("Press keys…");
        HotkeyRow.Description = L.T("Use Ctrl, Alt or Win with another key. Esc cancels.");
        HotkeyButton.Focus(FocusState.Programmatic);
    }

    private void OnHotkeyKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;
        var key = e.OriginalKey;
        if (key == VirtualKey.Escape) { StopRecording(); return; }
        if (key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            HotkeyButton.Content = new HotkeyGesture(Modifiers(), 0) is var held && held.ToString() is { Length: > 0 } text ? text.Replace("+", " + ") + " + …" : L.T("Press keys…");
            return;
        }
        var gesture = new HotkeyGesture(Modifiers(), (int)key);
        if (!HotkeyGesture.TryParse(gesture.ToString(), out var valid))
        {
            HotkeyRow.Description = L.T("That needs Ctrl, Alt or Win held down as well.");
            return;
        }
        _recording = false;
        if (_host.Settings.Current.Hotkey == valid.ToString()) StopRecording();
        else _host.Settings.Update(s => s with { Hotkey = valid.ToString() });
    }

    private void OnHotkeyKeyUp(object sender, KeyRoutedEventArgs e)
    {
        // Without this, releasing Space or Enter would click the button again.
        if (_recording) e.Handled = true;
    }

    private void OnHotkeyLostFocus(object sender, RoutedEventArgs e)
    {
        if (_recording) StopRecording();
    }

    private void StopRecording()
    {
        _recording = false;
        _host.SuspendHotkey(false);
        LoadHotkey();
    }

    private static HotkeyModifiers Modifiers()
    {
        static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(CoreVirtualKeyStates.Down);
        return (Down(VirtualKey.Control) ? HotkeyModifiers.Control : 0) | (Down(VirtualKey.Menu) ? HotkeyModifiers.Alt : 0) | (Down(VirtualKey.Shift) ? HotkeyModifiers.Shift : 0)
               | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? HotkeyModifiers.Win : 0);
    }

    // ---- Desktop -----------------------------------------------------------------------------

    private void LoadTidy()
    {
        var archived = _host.Library.Data.ArchivedShortcuts.Count;
        TidyRow.Description = archived == 0
            ? L.T("Move app shortcuts off the desktop. You choose which, and you can put them back.")
            : L.N(archived, "{0} shortcut is stored in {1}.", "{0} shortcuts are stored in {1}.", _host.Paths.DocumentsName);
        RestoreButton.Visibility = archived > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnTidy(object sender, RoutedEventArgs e) => _ = TidyDialog.ShowAsync(_host, XamlRoot);
    private void OnRestore(object sender, RoutedEventArgs e) => _ = TidyDialog.RestoreAsync(_host, _host.Library.Data.ArchivedShortcuts);

    private void OnDesktopIcons(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (!DesktopIcons.SetVisible(IconsSwitch.IsOn)) _host.Post(new Notice(NoticeKind.Error, L.T("Windows didn't switch the desktop icons.")));
    }

    private void OnDesktopMode(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var mode = (DesktopMode)DesktopModeBox.SelectedIndex;
        _host.Settings.Update(s => s with { DesktopMode = mode });
        // "My desktop" only makes sense if it is there after every sign-in.
        if (mode == DesktopMode.Replace && StartupManager.GetState() != StartupState.On) StartupSetting.Apply(_host, true);
        Load();
    }

    // ---- Finding apps ------------------------------------------------------------------------

    private void LoadScan()
    {
        ScanRow.Description = _host.Apps.Status;
        ScanButton.IsEnabled = !_host.Catalog.IsScanning;
    }

    private void OnRescan(object sender, RoutedEventArgs e) => _ = _host.RescanAsync(force: true);

    private void LoadSources()
    {
        var reports = _host.LastReports.ToDictionary(r => r.Source);
        foreach (var (flag, name) in EditAppDialog.SourceNames)
        {
            if (flag == AppSources.Manual) continue;
            // Reused, because this runs after every tick: a new box would lose the keyboard focus.
            if (SourcesPanel.Children.OfType<CheckBox>().FirstOrDefault(b => (AppSources)b.Tag == flag) is not { } box)
            {
                box = new CheckBox { Tag = flag, MinHeight = 30 };
                box.Click += (_, _) => _host.Settings.Update(s => s with { Sources = box.IsChecked == true ? s.Sources | flag : s.Sources & ~flag });
                SourcesPanel.Children.Add(box);
            }
            box.Content = !reports.TryGetValue(flag, out var r) ? L.T(name)
                : r.Error is not null ? L.T("{0} (couldn't be read last time)", L.T(name))
                : L.T("{0} ({1} found)", L.T(name), r.Found);
            box.IsChecked = _host.Settings.Current.Sources.HasFlag(flag);
        }
    }

    private void LoadFolders()
    {
        FoldersPanel.Children.Clear();
        foreach (var folder in _host.Settings.Current.ExtraFolders)
            FoldersPanel.Children.Add(Line(Dialogs.PathText(folder, "NxBody"), L.T("Remove"), L.T("Remove {0}", folder), () => _host.Settings.Update(s => s with { ExtraFolders = s.ExtraFolders.Where(f => f != folder).ToList() })));
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        if (await Pickers.FolderAsync(XamlRoot) is not { } folder) return;
        if (Path.GetPathRoot(folder) == folder) { _host.Post(new Notice(NoticeKind.Error, L.T("Pick a folder rather than a whole drive."))); return; }
        _host.Settings.Update(s => s.ExtraFolders.Contains(folder, StringComparer.OrdinalIgnoreCase) ? s : s with { ExtraFolders = [.. s.ExtraFolders, folder] });
    }

    // ---- Data --------------------------------------------------------------------------------

    private void LoadBackup()
    {
        var latest = _host.Backup.ListBackups().FirstOrDefault();
        BackupRow.Description = L.T("Settings, favorites, collections, packs and edits in one file.")
                                + (latest.Path is null ? "" : " " + L.T("Last automatic backup: {0}.", latest.When.LocalDateTime.ToString("d MMMM", L.Culture)));
    }

    private void LoadRemoved()
    {
        var names = _host.Catalog.Current.Entries.ToDictionary(x => x.Id, x => x.Name);
        var removed = _host.Library.Data.Apps.Where(a => a.Value.Removed).Select(a => (a.Key, Name: a.Value.Name ?? names.GetValueOrDefault(a.Key) ?? a.Value.LastKnownName ?? L.T("Unknown app")))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        RemovedExpander.Visibility = removed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RemovedTitle.Text = L.T("Removed from NaRa ({0})", removed.Count);
        RemovedPanel.Children.Clear();
        foreach (var (id, name) in removed) RemovedPanel.Children.Add(Line(Dialogs.Text(name), L.T("Restore"), L.T("Restore {0}", name), () => _host.Library.SetRemoved(id, false)));
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (await Pickers.SaveFileAsync(XamlRoot, "NaRa " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), L.T("NaRa export"), ".json") is not { } path) return;
        try
        {
            _host.Backup.Export(path);
            _host.Post(new Notice(NoticeKind.Success, L.T("Exported to {0}.", Path.GetFileName(path))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Export", ex);
            _host.Post(new Notice(NoticeKind.Error, L.T("That file couldn't be written. Try another folder.")));
        }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (await Pickers.OpenFileAsync(XamlRoot, ".json") is not { } path) return;
        try
        {
            var content = new StackPanel { Spacing = 12, Children = { Dialogs.Text(L.T("Your current settings, favorites, collections, packs and edits are replaced by the ones in the file. NaRa backs up the current ones first.")) } };
            var import = _host.Backup.Review(path, _host.Catalog.Current.Entries);
            var commands = import.Commands;
            if (commands.Count > 0) content.Children.Add(CommandList(commands));
            var dialog = Dialogs.Create(XamlRoot, L.T("Import {0}?", Path.GetFileName(path)), content, L.T("Import"));
            if (commands.Count > 0) dialog.DefaultButton = ContentDialogButton.Close;
            if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
            _host.Backup.Import(import);
            _host.Library.Reconcile(_host.Catalog.Current.Entries);
            _ = _host.RescanAsync(force: false);
            _host.Post(new Notice(NoticeKind.Success, L.T("Import finished.")));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.Warn("Import", ex);
            _host.Post(new Notice(NoticeKind.Error, ex is InvalidDataException ? ex.Message : L.T("That file couldn't be read.")));
        }
    }

    /// <summary>All of them, however many: a file that hides one bad command behind many good ones is the case that matters.</summary>
    private static StackPanel CommandList(IReadOnlyList<ImportedCommand> commands)
    {
        var lines = commands.Select(c => c.AsAdmin ? L.T("{0} (as administrator): {1}", c.Name, c.Command) : L.T("{0}: {1}", c.Name, c.Command));
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Dialogs.Text(L.T("The file also decides what these start or where they come from. Import it only if you made it yourself or trust who did.")),
                new ScrollViewer { MaxHeight = 220, Content = Dialogs.Text(string.Join("\n", lines)) },
            },
        };
    }

    private async void OnClearHistory(object sender, RoutedEventArgs e)
    {
        var text = Dialogs.Text(L.T("Recent and Most used start from zero. Favorites and collections stay."));
        if (await Dialogs.ShowAsync(Dialogs.Create(XamlRoot, L.T("Clear launch history?"), text, L.T("Clear"))) == ContentDialogResult.Primary) _host.Library.ClearHistory();
    }

    private void OnOpenData(object sender, RoutedEventArgs e) => _ = _host.Launcher.LaunchAsync(new LaunchSpec(LaunchKind.ShellItem, _host.Paths.Root));
    private void OnQuit(object sender, RoutedEventArgs e) => _ = _host.AskToQuitAsync();

    private static Grid Line(TextBlock label, string action, string actionName, Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        label.FontSize = 13;
        label.VerticalAlignment = VerticalAlignment.Center;
        var button = new Button { Content = action, CornerRadius = new CornerRadius(8), Style = (Style)Application.Current.Resources["NxGhostButton"] };
        AutomationProperties.SetName(button, actionName);
        button.Click += (_, _) => onClick();
        Grid.SetColumn(button, 1);
        grid.Children.Add(label);
        grid.Children.Add(button);
        return grid;
    }
}
