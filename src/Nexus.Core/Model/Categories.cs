namespace Nexus.Core.Model;

/// <summary>Glyph is a Segoe Fluent Icons code point.</summary>
public sealed record CategoryInfo(string Id, string Name, string Glyph, bool BuiltIn = true);

public static class BuiltInCategories
{
    public const string Games = "games";
    public const string Development = "development";
    public const string Creative = "creative";
    public const string Media = "media";
    public const string Communication = "communication";
    public const string Internet = "internet";
    public const string Productivity = "productivity";
    public const string Hardware = "hardware";
    public const string Utilities = "utilities";
    public const string System = "system";
    public const string Other = "other";

    public static readonly IReadOnlyList<CategoryInfo> All =
    [
        new(Games, "Games", "\uE7FC"),
        new(Creative, "Creative", "\uE790"),
        new(Development, "Development", "\uE943"),
        new(Media, "Media", "\uE8D6"),
        new(Communication, "Communication", "\uE8BD"),
        new(Internet, "Internet", "\uE774"),
        new(Productivity, "Productivity", "\uE8A5"),
        new(Hardware, "Hardware", "\uE950"),
        new(Utilities, "Utilities", "\uE90F"),
        new(System, "Windows", "\uE770"),
        new(Other, "Other", "\uE71D"),
    ];
}
