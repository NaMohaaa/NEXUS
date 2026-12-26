namespace Nexus.Core.Model;

/// <summary>The parts of the window that can be hidden, as they are written in the settings.</summary>
public static class ShownParts
{
    public const string Collections = "section:collections", Categories = "section:categories";
    public const string HomeFavorites = "home:favorites", HomeRecent = "home:recent", HomeFrequent = "home:frequent", HomeCollections = "home:collections", HomeApps = "home:apps";

    public static string Row(string name) => "row:" + name.ToLowerInvariant();
    public static string Collection(string id) => "collection:" + id;
    public static string Category(string id) => "category:" + id;
}
