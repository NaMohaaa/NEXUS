using System.Text.RegularExpressions;

namespace Nexus.Core.Discovery;

public static partial class Publishers
{
    /// <summary>A name fit for display, or null for certificate subjects, unresolved resources and template leftovers.</summary>
    public static string? Clean(string? publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher)) return null;
        var text = publisher.Trim().Trim('"').Trim();
        return text.Length is 0 or > 100 || Unusable().IsMatch(text) ? null : text;
    }

    /// <summary>"Mozilla" and "Mozilla Corporation", "Microsoft" and "Microsoft Corporation" are the same company.</summary>
    public static bool Same(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var x = FirstWord(a);
        return x.Length > 1 && x == FirstWord(b);
    }

    private static string FirstWord(string name)
    {
        var words = name.Split([' ', ',', '.', '(', '/'], StringSplitOptions.RemoveEmptyEntries);
        var first = words.FirstOrDefault(w => !w.Equals("the", StringComparison.OrdinalIgnoreCase) && !w.Equals("www", StringComparison.OrdinalIgnoreCase));
        return first is null ? "" : AppNames.Fold(first);
    }

    [GeneratedRegex(@"^(?:CN|O|OU)=|ms-resource|^@\{|^todo|[\\]|^<.*>$|^(?:unknown|n/?a|none|default company(?: name)?|my company.*|your company.*|company(?: ?name)?|publisher)$|^\{?[0-9a-f]{8}-[0-9a-f\-]{27}\}?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unusable();
}
