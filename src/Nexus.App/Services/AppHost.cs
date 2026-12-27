using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.App.Views;
using Nexus.Core;
using Nexus.Core.Categorization;
using Nexus.Core.Diary;
using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Packs;
using Nexus.Core.Search;
using Nexus.Core.Storage;
using Nexus.Core.Store;
using Nexus.Windows.Discovery;
using Nexus.Windows.Icons;
using Nexus.Windows.Integration;
using Nexus.Windows.Launching;
using Nexus.Windows.Store;

namespace Nexus.App.Services;

public enum NoticeKind { Info, Success, Error }

public sealed record Notice(NoticeKind Kind, string Text, string? ActionText = null, Action? Action = null);

/// <summary>
/// Wires the modules together and owns everything that outlives a window: services, tray icon, hotkey, watcher.
/// Windows are created on demand, so a minimized start at sign-in costs neither time nor memory for UI.
/// </summary>
public sealed class AppHost
{
    /// <summary>NaRa looks again twice after a change, the last time more than a minute later.</summary>
    private const int QuietAfterDownloadsMs = 120_000;

    private readonly SettingsService _settings;
    private readonly LibraryService _library;
    private readonly ChangeWatcher _watcher = new();
    private readonly SingleInstance _instance;
    private MessageWindow? _messages;
    private TrayIcon? _tray;
    private DesktopFire? _desktopFire;
    private Action? _notificationAction;
    private GlobalHotkey? _hotkey;
    private MainWindow? _main;
    private QuickSearchWindow? _quick;
    private Timer? _rescanTimer;
    private Timer? _backupTimer;
    private Timer? _followUpTimer;
    private int _followUps;
    private DispatcherQueueTimer? _trimTimer;
    private DispatcherQueueTimer? _settleTimer;
    private NexusSettings _applied;
    private bool _quitting;
    private bool _startAgain;
    private bool _asking;
    private long _downloadsEnded = -QuietAfterDownloadsMs;
    private bool _highContrast = SystemAppearance.IsHighContrast();
    /// <summary>The catalog as of the last scan, for recording how to recognise apps before a new one replaces it.</summary>
    private IReadOnlyList<AppEntry> _knownEntries = [];

    public AppHost(NexusPaths paths, SingleInstance instance, DispatcherQueue ui)
    {
        Current = this;
        Paths = paths;
        Ui = ui;
        _instance = instance;
        _settings = new SettingsService(paths);
        L.Use(_settings.Current.Language);
        _library = new LibraryService(paths);
        IsFirstRun = !_settings.Current.FirstRunDone;
        // The purple of its fire, for whoever starts it for the first time. Everybody else keeps the colour they have.
        if (IsFirstRun && _settings.Current.Accent == new NexusSettings().Accent) _settings.Update(s => s with { Accent = Theme.FirePurple });
        _applied = _settings.Current;
        Catalog = new CatalogService(paths, WindowsDiscovery.CreateSources(), new RuleBasedCategorizer());
        Packs = new PackLibrary(paths);
        Backup = new BackupService(paths, _settings, _library, packs: Packs);
        Icons = new IconService(paths);
        Diary = new PcDiary(paths);
        Downloads = new StoreQueue(Store);
        Apps = new LibraryViewModel(this);
        Updates = new UpdateController(this);
    }

    public static AppHost Current { get; private set; } = null!;

    public NexusPaths Paths { get; }
    public DispatcherQueue Ui { get; }
    public ISettingsService Settings => _settings;
    public ILibraryService Library => _library;
    public ICatalogService Catalog { get; }
    public ISearchEngine Search { get; } = new SearchEngine();
    public IIconService Icons { get; }
    public IAppLauncher Launcher { get; } = new AppLauncher();
    public IBackupService Backup { get; }
    /// <summary>Connects only when the page "Get apps" asks for it.</summary>
    public IAppStore Store { get; } = new WingetStore();
    public StoreQueue Downloads { get; }
    public PackLibrary Packs { get; }
    /// <summary>What changed on this PC.</summary>
    public PcDiary Diary { get; }
    public LibraryViewModel Apps { get; }
    public UpdateController Updates { get; }
    public MainWindow? MainWindow => _main;
    public bool IsQuitting => _quitting;
    /// <summary>True for the whole first session. The setting changes with the first scan, which may be long before there is a window.</summary>
    public bool IsFirstRun { get; }
    /// <summary>Null while the shortcut works; otherwise why it does not.</summary>
    public string? HotkeyError { get; private set; }
    public IReadOnlyList<SourceReport> LastReports { get; private set; } = [];

    public event Action<Notice>? Noticed;
    public event Action? HotkeyStateChanged;
    /// <summary>Colours, contrast or animations of Windows are different now.</summary>
    public event Action? AppearanceChanged;

    /// <summary>Off when either NaRa or Windows says so.</summary>
    public bool Animate => _settings.Current.Animations && SystemAppearance.AnimationsEnabled();

    public int TileIconSize => _settings.Current.IconScale switch { IconScale.Small => 36, IconScale.Large => 72, _ => 48 };

    // ---- Lifetime ----------------------------------------------------------------------------

    public void Start(StartupOptions options)
    {
        var clock = Stopwatch.StartNew();
        Theme.ApplyAccent(Theme.ResolveAccent(_settings.Current));
        Theme.ApplyLabels(_settings.Current);

        var cached = Catalog.LoadCache();
        _knownEntries = Catalog.Current.Entries;
        Apps.Refresh();
        Catalog.Scanned += OnScanned;
        Catalog.ScanStateChanged += (_, _) => OnUi(Apps.UpdateStatus);
        _library.Changed += (_, _) => OnUi(() => Apps.ScheduleRefresh());
        _settings.Changed += (_, s) => OnUi(() => ApplySettings(s));
        Downloads.Finished += jobs => _ = OnDownloadsFinishedAsync(jobs);
        Downloads.Changed += job => { if (job.State == StoreJobState.Done || job.Progress.Phase == StorePhase.Installing) Diary.NoteOwnWork(job.Name, DiaryKind.Added); };
        _instance.ArgumentsReceived += args => OnUi(() => Handle(StartupOptions.Parse(args)));

        var hidden = options.Pack is null && (options.Minimized || (options.Autostart && _settings.Current.StartMinimized && _settings.Current.DesktopMode == DesktopMode.Supplement));
        if (!hidden) ShowMain();
        Log.Info($"Started in {clock.ElapsedMilliseconds} ms, cache={(cached ? Catalog.Current.Entries.Count : 0)} entries, hidden={hidden}");

        // Everything the first frame does not need waits until it is on screen.
        Ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            StartIntegration();
            _ = RescanAsync(force: false);
            if (options.Search) ShowQuickSearch();
            if (options.Settings) ShowSettings();
            if (options.Updated) Updates.ReportResult();
            if (options.Pack is { } pack) OpenPack(pack);
        });
    }

    private void StartIntegration()
    {
        _messages = new MessageWindow();
        _messages.SettingChanged += () => OnUi(OnSystemAppearanceChanged);
        _messages.SessionEnding += () =>
        {
            // Windows ends the process right after this, so Quit never runs.
            try { _main?.SavePlacement(); }
            catch (Exception ex) { Log.Warn("Saving the window position", ex); }
            Flush();
        };
        _messages.CloseRequested += () => OnUi(Quit);

        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "nara.ico");
        _tray = new TrayIcon(_messages, icon, "NaRa") { MenuProvider = BuildTrayMenu };
        _tray.Activated += ToggleMain;
        _tray.MenuInvoked += OnTrayCommand;
        _tray.NotificationClicked += () => (_notificationAction ?? ShowMain)();
        _tray.SetDarkMenu(Theme.ToElementTheme(_settings.Current.Theme) == ElementTheme.Dark);
        _tray.Show();
        _desktopFire = new DesktopFire(this);

        _hotkey = new GlobalHotkey(_messages);
        _hotkey.Pressed += OnHotkey;
        ApplyHotkey(_settings.Current);

        _followUpTimer = new Timer(_ => OnFollowUp());
        _watcher.Changed += (_, _) => OnAppsChanged();
        if (_settings.Current.WatchForChanges) Watch();
        ApplyRescanTimer(_settings.Current);
        _backupTimer = new Timer(_ => Backup.BackupIfDue(), null, TimeSpan.FromSeconds(30), TimeSpan.FromHours(6));
        Updates.Start();

        if (_main is null) TrimSoon();
    }

    /// <summary>Handles a second start of NaRa (or a command from the installer) in this instance.</summary>
    public void Handle(StartupOptions options)
    {
        if (options.Quit) { Quit(); return; }
        if (options.Rescan) _ = RescanAsync(force: true);
        if (options.Search) { ShowQuickSearch(); return; }
        if (options.Settings) { ShowSettings(); return; }
        if (options.Updated) { ShowMain(); Updates.ReportResult(); return; }
        if (options.Pack is { } pack) { OpenPack(pack); return; }
        if (!options.Autostart && !options.Minimized && !options.Rescan) ShowMain();
    }

    /// <summary>When the user wants it: while apps are being installed or uninstalled, only after a question. Windows and the setup do not wait for an answer.</summary>
    public async Task AskToQuitAsync(bool startAgain = false)
    {
        if (_asking) { ShowMain(); return; }
        if (ForceUninstallDialog.IsWorking)
        {
            _asking = true;
            try
            {
                ShowMain();
                var text = L.T("NaRa is still uninstalling apps. If it quits now, the uninstaller that is open goes on by itself, but nothing after it is removed.");
                if (Downloads.IsBusy) text = L.T("NaRa is still installing apps. If it quits now, the one it is working on may stay incomplete, and the ones after it are not installed.") + "\n\n" + text;
                // Not a dialog of the window: that would close the one that shows how far it is, and closing that one means "Stop".
                if (!await Question.AskAsync(_main!.Handle, L.T("Quit NaRa now?"), text, L.T("Quit NaRa"), L.T("Keep uninstalling"), L.IsArabic)) return;
            }
            finally { _asking = false; }
        }
        else if (Downloads.IsBusy)
        {
            _asking = true;
            try
            {
                ShowMain();
                if (!await Dialogs.CloseAsync()) { Post(new Notice(NoticeKind.Error, L.T("NaRa is in the middle of something. Quit it once that is done."))); return; }
                var text = L.T("NaRa is still installing apps. If it quits now, the one it is working on may stay incomplete, and the ones after it are not installed.");
                var dialog = Dialogs.Create(_main!.Content.XamlRoot, L.T("Quit NaRa now?"), Dialogs.Text(text), L.T("Quit NaRa"), L.T("Keep installing"));
                dialog.DefaultButton = ContentDialogButton.Close;
                if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
            }
            finally { _asking = false; }
        }
        _startAgain = startAgain;
        Quit();
    }

    public void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        try
        {
            _main?.SavePlacement();
            Flush(); // before the place is free: the next NaRa reads what this one writes
            _watcher.Dispose();
            _rescanTimer?.Dispose();
            _backupTimer?.Dispose();
            _followUpTimer?.Dispose();
            Updates.Dispose();
            _hotkey?.Dispose();
            _tray?.Dispose();
            _desktopFire?.Dispose();
            _messages?.Dispose();
            _instance.Dispose();
        }
        catch (Exception ex) { Log.Warn("Shutdown", ex); }
        Flush();
        Log.Info("Quit");
        if (_startAgain) StartAgain();
        Application.Current.Exit();
    }

    /// <summary>Closes NaRa and opens it on the settings page, for what only counts from the start.</summary>
    public void Restart() => _ = AskToQuitAsync(startAgain: true);

    /// <summary>Only after everything is saved and the place of the single instance is free again.</summary>
    private static void StartAgain()
    {
        try { using var _ = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--settings") { UseShellExecute = false }); }
        catch (Exception ex) { Log.Error("NaRa couldn't start itself again", ex); }
    }

    private void Flush()
    {
        _settings.Flush();
        _library.Flush();
        Packs.Flush();
        Diary.Flush();
    }

    // ---- Windows -----------------------------------------------------------------------------

    public void ShowMain()
    {
        _trimTimer?.Stop();
        _main ??= new MainWindow(this);
        _main.ShowAndActivate();
        SettleSoon();
    }

    /// <summary>
    /// Building a page leaves tens of megabytes behind that .NET keeps for later. In a launcher there is hardly a later, so they are
    /// given back once nothing has been opened for some seconds.
    /// </summary>
    public void SettleSoon()
    {
        if (_settleTimer is null)
        {
            _settleTimer = Ui.CreateTimer();
            _settleTimer.Interval = TimeSpan.FromSeconds(4);
            _settleTimer.IsRepeating = false;
            _settleTimer.Tick += (_, _) => Task.Run(MemoryTrimmer.Settle);
        }
        _settleTimer.Stop();
        _settleTimer.Start();
    }

    public void ShowSettings()
    {
        ShowMain();
        Apps.Navigate(new ViewKey(ViewKind.Settings));
    }

    /// <summary>Shows or hides a part of the window, see <see cref="ShownParts"/>.</summary>
    public void Show(string part, bool visible) => Settings.Update(s => s with { HiddenParts = visible ? [.. s.HiddenParts.Where(p => !p.Equals(part, StringComparison.OrdinalIgnoreCase))] : [.. s.HiddenParts, part] });

    /// <summary>Opens the page "Get apps", with a search if there is something to look for.</summary>
    public void ShowStore(string query = "")
    {
        ShowMain();
        _main!.ShowStore(query);
    }

    /// <summary>Since then no change goes unnoticed.</summary>
    public DateTimeOffset? WatchingSince { get; private set; }

    private void Watch()
    {
        _watcher.Start(ScanOptions(false));
        WatchingSince = DateTimeOffset.Now;
    }

    /// <summary>A pack file from Explorer: shows what is in it.</summary>
    public void OpenPack(string path)
    {
        ShowMain();
        _main!.ClearSearch();
        Apps.Navigate(new ViewKey(ViewKind.Packs));
        var root = (FrameworkElement)_main!.Content;
        if (root.IsLoaded) Show();
        else root.Loaded += OnLoaded; // dialogs need a window that is on screen

        void OnLoaded(object sender, RoutedEventArgs e) { root.Loaded -= OnLoaded; Show(); }
        void Show() => _ = PackOpenDialog.ShowAsync(this, root.XamlRoot, path);
    }

    public void ToggleMain()
    {
        if (_main is { IsShowing: true, IsForeground: true } && _settings.Current.DesktopMode == DesktopMode.Supplement) _main.HideToTray();
        else ShowMain();
    }

    public void ShowQuickSearch()
    {
        _trimTimer?.Stop();
        _quick ??= new QuickSearchWindow(this);
        _quick.Summon();
    }

    public void OnWindowHidden()
    {
        if (_main is { IsShowing: true } || _quick is { IsShowing: true }) return;
        TrimSoon();
    }

    /// <summary>Gives memory back once NaRa has been out of sight for a while; not at once, so quick reopening stays instant.</summary>
    private void TrimSoon()
    {
        if (_trimTimer is null)
        {
            _trimTimer = Ui.CreateTimer();
            _trimTimer.Interval = TimeSpan.FromSeconds(12);
            _trimTimer.IsRepeating = false;
            _trimTimer.Tick += (_, _) => Task.Run(() =>
            {
                var before = GC.GetGCMemoryInfo().TotalCommittedBytes;
                MemoryTrimmer.Trim();
                Log.Info($"Idle: managed heap {GC.GetTotalMemory(false) >> 20} MB, committed {before >> 20} -> {GC.GetGCMemoryInfo().TotalCommittedBytes >> 20} MB");
            });
        }
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    private void OnHotkey()
    {
        if (_settings.Current.HotkeyAction == HotkeyAction.Dashboard) { ToggleMain(); return; }
        if (_quick is { IsShowing: true }) _quick.Dismiss();
        else ShowQuickSearch();
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        var items = new List<TrayMenuItem>
        {
            new("open", L.T("Open NaRa"), IsDefault: true),
            new("search", L.T("Quick search") + (HotkeyError is null && _settings.Current.HotkeyEnabled ? "\t" + _settings.Current.Hotkey : "")),
        };
        var favorites = Apps.Favorites.Take(8).ToList();
        if (favorites.Count > 0)
        {
            items.Add(new("", "", IsSeparator: true));
            items.AddRange(favorites.Select(f => new TrayMenuItem("app:" + f.Id, f.Name.Replace("&", "&&"))));
        }
        items.Add(new("", "", IsSeparator: true));
        items.Add(new("rescan", Catalog.IsScanning ? L.T("Scanning…") : L.T("Rescan now"), Enabled: !Catalog.IsScanning));
        items.Add(new("icons", L.T("Show desktop icons"), Checked: DesktopIcons.AreVisible()));
        items.Add(new("settings", L.T("Settings")));
        items.Add(new("", "", IsSeparator: true));
        items.Add(new("quit", L.T("Quit NaRa")));
        return items;
    }

    private void OnTrayCommand(string id)
    {
        switch (id)
        {
            case "open": ShowMain(); break;
            case "search": ShowQuickSearch(); break;
            case "rescan": _ = RescanAsync(force: true); break;
            case "icons": DesktopIcons.SetVisible(!DesktopIcons.AreVisible()); break;
            case "settings": ShowSettings(); break;
            case "quit": _ = AskToQuitAsync(); break;
            default:
                if (id.StartsWith("app:", StringComparison.Ordinal) && Apps.Find(id[4..]) is { } item) _ = LaunchAsync(item);
                break;
        }
    }

    // ---- Settings ----------------------------------------------------------------------------

    private void ApplySettings(NexusSettings s)
    {
        var old = _applied;
        _applied = s;
        if (old.Accent != s.Accent) Theme.ApplyAccent(Theme.ResolveAccent(s));
        if (old.HeadingColor != s.HeadingColor || old.SidebarColor != s.SidebarColor) Theme.ApplyLabels(s);
        if (old.Theme != s.Theme || old.Backdrop != s.Backdrop || old.DesktopMode != s.DesktopMode)
        {
            _main?.ApplyAppearance(s);
            _quick?.ApplyAppearance(s);
            _tray?.SetDarkMenu(Theme.ToElementTheme(s.Theme) == ElementTheme.Dark);
        }
        if (old.Hotkey != s.Hotkey || old.HotkeyEnabled != s.HotkeyEnabled) ApplyHotkey(s);
        if (old.RescanMinutes != s.RescanMinutes) ApplyRescanTimer(s);
        if (old.WatchForChanges != s.WatchForChanges || !old.ExtraFolders.SequenceEqual(s.ExtraFolders))
        {
            _watcher.Stop();
            WatchingSince = null;
            if (s.WatchForChanges) Watch();
        }
        if (old.Sources != s.Sources || !old.ExtraFolders.SequenceEqual(s.ExtraFolders)) _ = RescanAsync(force: false);
        if (old.IconScale != s.IconScale) Apps.ReloadIcons();
        if (old.UpdateCheck && !s.UpdateCheck) Updates.Monitor.Forget();
        if (old.WithoutNotes() != s.WithoutNotes()) Apps.ScheduleRefresh();
    }

    private void OnSystemAppearanceChanged()
    {
        var s = _settings.Current;
        if (s.Accent == "system") Theme.ApplyAccent(Theme.ResolveAccent(s));
        var contrast = SystemAppearance.IsHighContrast();
        // A contrast theme replaces our colours too; also when one follows another, and when it goes away again.
        if (s.Theme == ThemeMode.System || contrast || _highContrast) { _main?.ApplyAppearance(s); _quick?.ApplyAppearance(s); _tray?.SetDarkMenu(Theme.ToElementTheme(s.Theme) == ElementTheme.Dark); }
        _highContrast = contrast;
        AppearanceChanged?.Invoke();
    }

    private void ApplyHotkey(NexusSettings s)
    {
        if (_hotkey is null) return;
        HotkeyError = null;
        if (!s.HotkeyEnabled) _hotkey.TrySet(null, out _);
        else if (!HotkeyGesture.TryParse(s.Hotkey, out var gesture)) HotkeyError = L.T("That shortcut can't be used.");
        else if (!_hotkey.TrySet(gesture, out var error))
        {
            HotkeyError = error ?? L.T("Another app already uses this shortcut.");
            // On the very first start pick one that is free, rather than starting with a broken shortcut.
            if (!s.FirstRunDone && FreeHotkey() is { } free)
            {
                Log.Info($"{s.Hotkey} is taken, using {free} instead");
                _settings.Update(x => x with { Hotkey = free.ToString() });
                return;
            }
        }
        HotkeyStateChanged?.Invoke();
    }

    private static HotkeyGesture? FreeHotkey()
    {
        // A global shortcut is taken away from every app. So not Ctrl+Space, which completes code and switches Chinese input, not
        // Ctrl+Alt with a letter, which is AltGr and types "ń" in Poland, and not Win+Alt+Space, which opens PowerToys' Command Palette.
        foreach (var text in (string[])["Win+Alt+N", "Ctrl+Shift+Space"])
            if (HotkeyGesture.TryParse(text, out var g) && GlobalHotkey.IsAvailable(g)) return g;
        return null;
    }

    /// <summary>While the settings page records a new shortcut, the old one must not fire.</summary>
    public void SuspendHotkey(bool suspend)
    {
        if (suspend) _hotkey?.TrySet(null, out _);
        else ApplyHotkey(_settings.Current);
    }

    private void ApplyRescanTimer(NexusSettings s)
    {
        _rescanTimer?.Dispose();
        _rescanTimer = null;
        if (s.RescanMinutes <= 0) return;
        var every = TimeSpan.FromMinutes(s.RescanMinutes);
        _rescanTimer = new Timer(_ => _ = RescanAsync(force: false), null, every, every);
    }

    // ---- Scanning ----------------------------------------------------------------------------

    private ScanOptions ScanOptions(bool force) => new()
    {
        Enabled = _settings.Current.Sources | AppSources.Manual,
        ExtraFolders = _settings.Current.ExtraFolders,
        ManualApps = _library.Data.ManualApps,
        ShortcutArchive = Paths.ShortcutArchive,
        Force = force,
    };

    public async Task RescanAsync(bool force)
    {
        try
        {
            var change = await Catalog.RescanAsync(ScanOptions(force)).ConfigureAwait(false);
            if (force && !_quitting)
                Post(new Notice(NoticeKind.Success, change.HasChanges ? Describe(change) : L.T("Everything is up to date.")));
        }
        catch (Exception ex)
        {
            Log.Error("Rescan failed", ex);
            if (force) Post(new Notice(NoticeKind.Error, L.T("The scan didn't finish. Your apps are unchanged.")));
        }
    }

    /// <summary>Windows updates its own app list some seconds after an install or uninstall, so look again twice before trusting it.</summary>
    private void OnAppsChanged()
    {
        _ = RescanAsync(force: false);
        Volatile.Write(ref _followUps, 2);
        _followUpTimer?.Change(TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
    }

    private void OnFollowUp()
    {
        if (_quitting) return;
        _ = RescanAsync(force: false);
        if (Interlocked.Decrement(ref _followUps) > 0) _followUpTimer?.Change(TimeSpan.FromSeconds(60), Timeout.InfiniteTimeSpan);
    }

    private void OnScanned(object? sender, CatalogChange change)
    {
        LastReports = change.Reports;
        // Without a list to compare with, everything looks new.
        var firstScan = !_settings.Current.FirstRunDone || _knownEntries.Count == 0;
        // First with the old list: an app the user touched since the last scan may be the very one that just changed its id.
        _library.Reconcile(_knownEntries);
        // Not only what can be seen: "Remove" has to know that an app was also added by hand. The list stays the same object while nothing changes.
        var isNewList = !ReferenceEquals(_knownEntries, change.Catalog.Entries);
        _knownEntries = change.Catalog.Entries;
        if (change.HasChanges)
        {
            foreach (var entry in change.Updated) Icons.Invalidate(entry);
            _library.Reconcile(change.Catalog.Entries);
            // An updated app gets a new icon file as well, which leaves its old one behind.
            if (change.Removed.Count + change.Updated.Count > 0)
                Icons.Prune(change.Catalog.Entries, _library.Data.Apps.Values.Select(a => a.IconPath).OfType<string>().ToList());
            Log.Info($"Scan {change.DurationMs:F0} ms: +{change.Added.Count} -{change.Removed.Count} ~{change.Updated.Count}, total {change.Catalog.Entries.Count}");
        }
        // What it noticed needs a second look, and nobody else has asked for one.
        if (DiaryKeeper.Record(this, change) && Volatile.Read(ref _followUps) <= 0 && !_quitting)
        {
            Volatile.Write(ref _followUps, 1);
            _followUpTimer?.Change(TimeSpan.FromSeconds(75), Timeout.InfiniteTimeSpan);
        }
        OnUi(() =>
        {
            if (isNewList) Apps.Refresh();
            else Apps.UpdateStatus();
            if (firstScan) _settings.Update(s => s with { FirstRunDone = true });
            else AnnounceNewApps(change);
        });
    }

    private void AnnounceNewApps(CatalogChange change)
    {
        // What "Get apps" installs gets one notice of its own, when all of it is done.
        if (Downloads.IsBusy || Environment.TickCount64 - Interlocked.Read(ref _downloadsEnded) < QuietAfterDownloadsMs) return;
        // An app that was used before and comes back, or that the user keeps out of sight, is not news.
        var fresh = change.Added.Where(a => !a.IsHelper && !LibraryQuery.IsNexus(a) && !a.Sources.HasFlag(AppSources.Manual)
                                            && _library.Get(a.Id) is { Hidden: false, Removed: false, LaunchCount: 0 }).ToList();
        if (fresh.Count == 0 || !_settings.Current.NotifyNewApps) return;
        var text = fresh.Count switch
        {
            1 => L.T("{0} is ready to launch.", fresh[0].Name),
            2 => L.T("{0} and {1} are ready to launch.", fresh[0].Name, fresh[1].Name),
            _ => L.N(fresh.Count - 1, "{1} and {0} more are ready to launch.", "{1} and {0} more are ready to launch.", fresh[0].Name),
        };
        if (_main is { IsShowing: true }) Post(new Notice(NoticeKind.Info, text, L.T("Show"), () => Apps.Navigate(new ViewKey(ViewKind.New))));
        else Notify(fresh.Count == 1 ? L.T("New app found") : L.T("New apps found"), text, () => { ShowMain(); Apps.Navigate(new ViewKey(ViewKind.New)); });
    }

    private async Task OnDownloadsFinishedAsync(IReadOnlyList<StoreJob> jobs)
    {
        Interlocked.Exchange(ref _downloadsEnded, Environment.TickCount64);
        var done = jobs.Where(j => j.State == StoreJobState.Done).ToList();
        var failed = jobs.Where(j => j.State == StoreJobState.Failed).ToList();
        if (done.Count > 0) await RescanAsync(force: false).ConfigureAwait(false);
        if (done.Count + failed.Count == 0 || _quitting) return;

        var parts = new List<string>(3);
        if (done.Count > 0) parts.Add(done.Count == 1 ? L.T("{0} is installed.", done[0].Name) : L.N(done.Count, "{0} app is installed.", "{0} apps are installed."));
        if (failed.Count > 0) parts.Add(failed.Count == 1 ? L.T("{0} could not be installed.", failed[0].Name) : L.N(failed.Count, "{0} app could not be installed.", "{0} apps could not be installed."));
        if (done.Any(j => j.Result is { NeedsRestart: true })) parts.Add(L.T("Restart Windows to finish."));
        var text = string.Join(' ', parts);
        OnUi(() =>
        {
            if (_main is { IsShowing: true }) Post(new Notice(failed.Count > 0 ? NoticeKind.Error : NoticeKind.Success, text, L.T("Show"), () => ShowStore()));
            else Notify(L.T("Get apps"), text, () => ShowStore());
        });
    }

    private static string Describe(CatalogChange c)
    {
        var parts = new List<string>(3);
        if (c.Added.Count > 0) parts.Add(L.N(c.Added.Count, "{0} added", "{0} added"));
        if (c.Removed.Count > 0) parts.Add(L.N(c.Removed.Count, "{0} removed", "{0} removed"));
        if (c.Updated.Count > 0) parts.Add(L.N(c.Updated.Count, "{0} updated", "{0} updated"));
        return L.T("Scan finished: {0}.", string.Join(L.T(", "), parts));
    }

    // ---- App commands ------------------------------------------------------------------------

    public async Task LaunchAsync(AppItem item, bool asAdmin = false)
    {
        if (item.IsRepeatedLaunch()) return;
        item.ShowLaunching();
        var app = item.App;
        var result = await Launcher.LaunchAsync(app.EffectiveLaunch, asAdmin || app.User.AlwaysAdmin);
        if (result.Ok)
        {
            _library.RecordLaunch(app.Id, DateTimeOffset.Now);
            if (_settings.Current is { HideAfterLaunch: true, DesktopMode: DesktopMode.Supplement }) OnUi(() => _main?.HideToTray());
        }
        else if (!result.Cancelled)
        {
            Post(new Notice(NoticeKind.Error, result.Error ?? L.T("{0} didn't start.", item.Name), L.T("Rescan"), () => _ = RescanAsync(force: true)));
        }
    }

    public async Task OpenLocationAsync(AppItem item) => Report(await Launcher.OpenLocationAsync(item.App.Entry), null);

    public async Task CreateShortcutAsync(AppItem item) =>
        Report(await Launcher.CreateDesktopShortcutAsync(item.App.Entry, item.Name, item.App.EffectiveLaunch), L.T("Shortcut to {0} is on your desktop.", item.Name));

    /// <summary>Hide and remove are both reversible, and the notice offers the way back at once.</summary>
    public void SetHidden(IReadOnlyList<AppItem> items, bool hidden)
    {
        foreach (var item in items) _library.SetHidden(item.Id, hidden);
        if (hidden)
            Post(new Notice(NoticeKind.Info, items.Count == 1 ? L.T("{0} is hidden.", items[0].Name) : L.N(items.Count, "{0} apps are hidden.", "{0} apps are hidden."), L.T("Undo"), () => SetHidden(items, false)));
    }

    public void Remove(IReadOnlyList<AppItem> items)
    {
        var data = _library.Data;
        foreach (var item in items)
        {
            // Several when the same program was added more than once.
            var manual = data.ManualApps.Where(m => item.App.Entry.Keys.Contains("manual:" + m.Id)).ToList();
            foreach (var m in manual) _library.RemoveManual(m.Id);
            // An app that was also discovered by itself would come straight back, so mark it removed as well.
            if (manual.Count == 0 || item.App.Entry.Sources != AppSources.Manual) _library.SetRemoved(item.Id, true);
        }
        var manualChanged = !ReferenceEquals(data.ManualApps, _library.Data.ManualApps);
        if (manualChanged) _ = RescanAsync(force: false);
        Post(new Notice(NoticeKind.Info, items.Count == 1 ? L.T("{0} was removed from NaRa. The app itself is untouched.", items[0].Name) : L.N(items.Count, "{0} apps were removed from NaRa.", "{0} apps were removed from NaRa."), L.T("Undo"), () =>
        {
            foreach (var item in items) _library.SetRemoved(item.Id, false);
            foreach (var m in data.ManualApps.Where(m => _library.Data.ManualApps.All(x => x.Id != m.Id))) _library.UpdateManual(m);
            if (manualChanged) _ = RescanAsync(force: false);
        }));
    }

    public void AddManual(string name, string target, string? arguments, string? workingDirectory)
    {
        _ = ShowAddedAsync(_library.AddManual(name, target, arguments, workingDirectory));
        Post(new Notice(NoticeKind.Success, L.T("{0} was added.", name)));
    }

    /// <summary>NaRa may know the program already, as one that was hidden or removed. Whoever adds it by hand wants to see it.</summary>
    private async Task ShowAddedAsync(ManualApp app)
    {
        await RescanAsync(force: false).ConfigureAwait(false);
        if (Catalog.Current.Entries.FirstOrDefault(e => e.Keys.Contains("manual:" + app.Id)) is not { } entry) return;
        _library.SetRemoved(entry.Id, false);
        _library.SetHidden(entry.Id, false);
    }

    /// <summary>Shown inside the window when it is open; errors still reach the user through the tray when it is not.</summary>
    public void Post(Notice notice) => OnUi(() =>
    {
        if (_main is { IsShowing: true }) Noticed?.Invoke(notice);
        else if (notice.Kind == NoticeKind.Error) Notify("NaRa", notice.Text, ShowMain);
    });

    /// <summary>Opens an address in the browser, or in the app that handles it.</summary>
    public async Task OpenLinkAsync(string url)
    {
        var result = await Launcher.LaunchAsync(new LaunchSpec(LaunchKind.Uri, url));
        if (result is not { Ok: false, Cancelled: false }) return;
        // Without the Microsoft Store on this PC, its page on the web says the same.
        const string store = "ms-windows-store://pdp/?ProductId=";
        if (url.StartsWith(store, StringComparison.Ordinal)) await OpenLinkAsync("https://apps.microsoft.com/detail/" + url[store.Length..]);
        else Post(new Notice(NoticeKind.Error, L.T("Your browser didn't open. The address is {0}", url)));
    }

    /// <summary>A message next to the clock. Windows shows one at a time, so a click always belongs to the latest.</summary>
    public void Notify(string title, string text, Action clicked)
    {
        _notificationAction = clicked;
        _tray?.ShowNotification(title, text);
    }

    public void OnUi(Action action)
    {
        if (Ui.HasThreadAccess) action();
        else Ui.TryEnqueue(() => action());
    }

    private void Report(LaunchResult result, string? success)
    {
        if (result.Ok) { if (success is not null) Post(new Notice(NoticeKind.Success, success)); }
        else if (!result.Cancelled) Post(new Notice(NoticeKind.Error, result.Error ?? L.T("That didn't work.")));
    }
}
