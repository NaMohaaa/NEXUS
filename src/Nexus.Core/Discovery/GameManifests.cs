using System.Text.Json;
using System.Text.RegularExpressions;
using Nexus.Core.Model;

namespace Nexus.Core.Discovery;

/// <summary>An installed game according to a store's own manifest.</summary>
public sealed record GameManifest(string Id, string Name, string InstallFolder, string LaunchUri, EntryKind Kind = EntryKind.Game, string? Executable = null);

/// <summary>Reads Steam's appmanifest_*.acf and Epic's *.item files. Pure; null means "not an installed game".</summary>
public static partial class GameManifests
{
    // Software sold on Steam that is not a game. Steam says so only in a binary cache, hence this short list of the common ones.
    private static readonly HashSet<string> SteamSoftware = ["431960" /* Wallpaper Engine */, "365670" /* Blender */, "1905180" /* OBS Studio */, "993090" /* Lossless Scaling */, "629520" /* Soundpad */, "388080" /* Borderless Gaming */, "227260" /* DisplayFusion */, "250820" /* SteamVR */];

    /// <summary>InstallFolder is the folder name inside "steamapps\common".</summary>
    public static GameManifest? Steam(string acf)
    {
        if (SteamKeyValues.Parse(acf).Child("AppState") is not { } state) return null;
        if (state["appid"] is not { Length: > 0 } id || state["name"] is not { Length: > 0 } name || state["installdir"] is not { Length: > 0 } folder) return null;
        const int fullyInstalled = 4;
        if (!int.TryParse(state["StateFlags"], out var flags) || (flags & fullyInstalled) == 0) return null;
        if (id is "228980" || NotAGame().IsMatch(name)) return null;
        return new GameManifest(id, name, folder, "steam://rungameid/" + id, SteamSoftware.Contains(id) ? EntryKind.App : EntryKind.Game);
    }

    public static GameManifest? Epic(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var item = document.RootElement;
            if (item.ValueKind != JsonValueKind.Object) return null;
            string? Text(string property) => item.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

            if (Text("AppName") is not { } app || Text("DisplayName") is not { } name || Text("InstallLocation") is not { } folder) return null;
            if (item.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True) return null;
            // Add-ons are installed into their game and cannot be started.
            if (Text("MainGameAppName") is { } main && main != app) return null;
            if (Text("LaunchExecutable") is not { } executable || NotAGame().IsMatch(name)) return null;

            string[] categories = item.TryGetProperty("AppCategories", out var list) && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Select(c => c.ToString().ToLowerInvariant())]
                : [];
            if (categories.Contains("addons") || categories.Contains("plugins")) return null;

            var id = Text("CatalogNamespace") is { } space && Text("CatalogItemId") is { } catalog ? $"{space}%3A{catalog}%3A{app}" : app;
            var kind = categories.Contains("games") || categories.Length == 0 ? EntryKind.Game : EntryKind.App; // Unreal Engine is "engines"
            return new GameManifest(app, name, folder.Replace('/', '\\'), $"com.epicgames.launcher://apps/{id}?action=launch&silent=true", kind, executable.Replace('/', '\\'));
        }
        catch (JsonException) { return null; } // half-written while Epic installs something
    }

    /// <summary>Library folders of libraryfolders.vdf, in both the current and the pre-2021 layout.</summary>
    public static IEnumerable<string> SteamLibraries(string vdf)
    {
        if (SteamKeyValues.Parse(vdf).Child("libraryfolders") is not { } folders) yield break;
        foreach (var child in folders.Children.Values)
            if (child["path"] is { Length: > 0 } path) yield return path;
        for (var i = 1; folders[i.ToString()] is { } path; i++) yield return path;
    }

    [GeneratedRegex(@"^steamworks\b|^proton(?: |$)(?:\d|experimental|hotfix|next|easyanticheat|battleye)|^steam linux runtime\b|\bredistributables?$|\bsoundtrack\b|\bdedicated server$|\bost$|\bsdk$|\bartbook$|\bauthoring tools$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotAGame();
}
