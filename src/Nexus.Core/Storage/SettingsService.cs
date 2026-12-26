using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Updates;

namespace Nexus.Core.Storage;

/// <summary>settings.json in memory. Changed is raised on the thread that called Update, always with the newest settings.</summary>
public sealed class SettingsService : ISettingsService, IDisposable
{
    private readonly DocumentStore<NexusSettings> _store;
    private readonly Lock _gate = new();
    private volatile NexusSettings _current;

    public SettingsService(NexusPaths paths)
    {
        var defaults = new NexusSettings();
        _store = new DocumentStore<NexusSettings>(paths.Settings, NexusJson.Default.NexusSettings, defaults, NexusSettings.CurrentSchema);
        _current = _store.Load() is { } loaded ? SettingsRules.Sanitize(loaded, defaults) : defaults;
    }

    public NexusSettings Current => _current;

    public event EventHandler<NexusSettings>? Changed;

    public void Update(Func<NexusSettings, NexusSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var before = _current;
            // An unusable new value falls back to the one it was meant to replace.
            var after = SettingsRules.Sanitize(change(before), before);
            if (SettingsRules.AreEqual(before, after)) return;
            _current = after;
            _store.Save(after);
        }

        // Handing every handler the newest value, rather than this call's, means that nobody is left with a stale one
        // when two threads update at once or when a handler itself calls Update.
        foreach (var handler in Delegate.EnumerateInvocationList(Changed))
        {
            try { handler(this, _current); }
            catch (Exception ex) { Log.Error("A settings listener failed", ex); }
        }
    }

    public void Flush() => _store.Flush();

    public void Dispose() => _store.Dispose();
}

internal static class SettingsRules
{
    private const int LongestRescanMinutes = 7 * 24 * 60;

    /// <summary>Replaces every value that cannot be used with the one from <paramref name="fallback"/>.</summary>
    public static NexusSettings Sanitize(NexusSettings s, NexusSettings fallback) => s with
    {
        Schema = NexusSettings.CurrentSchema,
        Language = Defined(s.Language, fallback.Language),
        Theme = Defined(s.Theme, fallback.Theme),
        Accent = Accent(s.Accent) ?? fallback.Accent,
        SidebarColor = LibraryRules.HexColor(s.SidebarColor),
        HeadingColor = LibraryRules.HexColor(s.HeadingColor),
        Backdrop = Defined(s.Backdrop, fallback.Backdrop),
        IconScale = Defined(s.IconScale, fallback.IconScale),
        Layout = Defined(s.Layout, fallback.Layout),
        Sort = Defined(s.Sort, fallback.Sort),
        GridClick = Defined(s.GridClick, fallback.GridClick),
        Hotkey = HotkeyGesture.TryParse(s.Hotkey, out var gesture) ? gesture.ToString() : fallback.Hotkey,
        HotkeyAction = Defined(s.HotkeyAction, fallback.HotkeyAction),
        DesktopMode = Defined(s.DesktopMode, fallback.DesktopMode),
        RescanMinutes = s.RescanMinutes < 0 ? fallback.RescanMinutes : Math.Min(s.RescanMinutes, LongestRescanMinutes),
        Sources = s.Sources == AppSources.None || (s.Sources & AppSources.All) != 0 ? s.Sources & AppSources.All : fallback.Sources,
        ExtraFolders = Folders(s.ExtraFolders, fallback.ExtraFolders),
        HiddenParts = Parts(s.HiddenParts, fallback.HiddenParts),
        Placement = Placement(s.Placement),
        AnnouncedUpdate = ReleaseFeed.ParseVersion(s.AnnouncedUpdate)?.ToString(3),
    };

    /// <summary>Record equality compares lists by reference; settings with the same folders are the same settings.</summary>
    public static bool AreEqual(NexusSettings a, NexusSettings b) =>
        a.ExtraFolders.SequenceEqual(b.ExtraFolders) && a.HiddenParts.SequenceEqual(b.HiddenParts) && a == b with { ExtraFolders = a.ExtraFolders, HiddenParts = a.HiddenParts };

    private static T Defined<T>(T value, T fallback) where T : struct, Enum => Enum.IsDefined(value) ? value : fallback;

    private static string? Accent(string? text)
    {
        text = text?.Trim();
        if (string.Equals(text, "system", StringComparison.OrdinalIgnoreCase)) return "system";
        return LibraryRules.HexColor(text);
    }

    private static IReadOnlyList<string> Parts(IReadOnlyList<string>? parts, IReadOnlyList<string> fallback)
    {
        if (parts is null) return [];
        if (ReferenceEquals(parts, fallback)) return parts;
        return parts.Where(p => !string.IsNullOrWhiteSpace(p) && p.Length <= 200).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToArray();
    }

    private static IReadOnlyList<string> Folders(IReadOnlyList<string>? folders, IReadOnlyList<string> fallback)
    {
        if (folders is null) return [];
        if (ReferenceEquals(folders, fallback)) return folders;
        // Copied, so a list the caller keeps changing cannot reach into the settings.
        return folders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static WindowPlacement? Placement(WindowPlacement? p)
    {
        const int limit = 100_000;
        if (p is null || p.Width is <= 0 or > limit || p.Height is <= 0 or > limit) return null;
        if (p.X is < -limit or > limit || p.Y is < -limit or > limit) return null;
        return p.Dpi > 0 ? p : p with { Dpi = 96 };
    }
}
