namespace Nexus.Core.Store;

public static class StoreRanking
{
    /// <summary>The name that was typed, names that begin with it, words that begin with it, then the rest. Shorter names first.</summary>
    public static IReadOnlyList<StoreApp> Order(IEnumerable<StoreApp> apps, string text, int most) =>
        [.. apps.DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase)
            .Select((app, index) => (App: app, Index: index, Rank: Rank(app, text)))
            .OrderBy(x => x.Rank).ThenBy(x => x.Rank < 4 ? x.App.Name.Length : 0).ThenBy(x => x.Index)
            .Take(most).Select(x => x.App)];

    private static int Rank(StoreApp app, string text)
    {
        const StringComparison ignore = StringComparison.CurrentCultureIgnoreCase;
        if (app.Name.Equals(text, ignore)) return 0;
        if (app.Name.StartsWith(text, ignore)) return 1;
        if (app.Name.Contains(" " + text, ignore)) return 2;
        return app.Name.Contains(text, ignore) ? 3 : 4;
    }
}
