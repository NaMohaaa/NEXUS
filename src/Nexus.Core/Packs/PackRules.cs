using System.Globalization;
using System.Text;
using Nexus.Core.Library;
using Nexus.Core.Store;

namespace Nexus.Core.Packs;

/// <summary>What a valid pack looks like. Every pack goes through here, because any of them may come from somebody else.</summary>
public static class PackRules
{
    public const int MostApps = 200, LongestName = 60, LongestDescription = 160;
    public const string DefaultGlyph = "\uE7B8", DefaultColor = "#7C8CFF";
    private const int LongestId = 128;

    /// <summary>Parts that other programs bring along. They are in WinGet too, but nobody means them by "my apps".</summary>
    private static readonly string[] Runtimes =
    [
        "Microsoft.VCRedist.", "Microsoft.VCLibs.", "Microsoft.DotNet.Runtime.", "Microsoft.DotNet.DesktopRuntime.", "Microsoft.DotNet.AspNetCore.", "Microsoft.DotNet.HostingBundle.", "Microsoft.DotNet.Native.",
        "Microsoft.DotNet.Framework.", "Microsoft.UI.Xaml.", "Microsoft.WindowsAppRuntime.", "Microsoft.EdgeWebView2Runtime", "Microsoft.AppInstaller", "Microsoft.GameInput",
        "Microsoft.XNARedist", "Microsoft.DirectX", "Apple.Bonjour", "Apple.AppleMobileDeviceSupport", "Nvidia.PhysX", "OpenAL.OpenAL",
    ];

    public static bool IsRuntime(string id) => Runtimes.Any(r => id.StartsWith(r, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Publisher.App" in plain letters, so that no other alphabet can imitate a known one. Or an app of the shelf that is only in the Microsoft Store.</summary>
    public static bool IsStoreId(string? id) => id is { Length: > 0 and <= LongestId }
        && (StoreShelf.Find(id) is not null || (id.IndexOf('.') > 0 && id[^1] != '.' && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '-')));

    /// <summary>Null if there is nothing usable in it. An app from the shelf gets the name it has there, whatever the file calls it.</summary>
    public static PackApp? App(PackApp? app)
    {
        if (app is null || !IsStoreId(app.StoreId)) return null;
        return StoreShelf.Find(app.StoreId) is { } known ? new(known.Id, known.Name) : new(app.StoreId, Line(app.Name, LongestName) ?? app.StoreId);
    }

    public static Pack Sanitize(Pack pack) => new(
        pack.Id,
        Line(pack.Name, LongestName) ?? L.T("New pack"),
        Line(pack.Description, LongestDescription) ?? "",
        // Only signs of the icon font: letters would pose as something they are not.
        pack.Glyph is [>= '\uE700' and <= '\uF8FF'] ? pack.Glyph : DefaultGlyph,
        LibraryRules.HexColor(pack.Color) ?? DefaultColor,
        [.. (pack.Apps ?? []).Select(App).OfType<PackApp>().DistinctBy(a => a.StoreId, StringComparer.OrdinalIgnoreCase).Take(MostApps)]);

    /// <summary>One line without invisible signs, some of which turn the direction of writing around. Null if nothing is left to see.</summary>
    public static string? Line(string? text, int longest)
    {
        var line = new StringBuilder();
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            var isSpace = Rune.IsWhiteSpace(rune);
            if (isSpace ? line.Length == 0 || line[^1] == ' ' : category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned) continue;
            if (line.Length + rune.Utf16SequenceLength > longest) break;
            if (isSpace) line.Append(' ');
            else line.Append(rune.ToString());
        }
        return line.ToString().TrimEnd() is var result && Signs.HasAnyToSee(result) ? result : null;
    }
}
