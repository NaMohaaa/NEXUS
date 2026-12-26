using Nexus.Core.Discovery;

namespace Nexus.Core.Uninstalling;

/// <summary>An app that stays, and why.</summary>
public sealed record KeptApp(string Name, string Why);

/// <summary>Several apps that were chosen together: each program once, and what NaRa leaves alone.</summary>
public sealed record UninstallBatch(IReadOnlyList<UninstallPlan> Plans, IReadOnlyList<KeptApp> Kept)
{
    /// <param name="burn">Leftovers are looked for as well, so an app without an uninstaller is no reason to stop.</param>
    public static UninstallBatch From(IReadOnlyList<UninstallPlan> chosen, bool burn)
    {
        var plans = new List<UninstallPlan>();
        var kept = new List<KeptApp>();
        foreach (var plan in chosen)
        {
            if (plan.Refusal is { } why) kept.Add(new(plan.Name, why));
            else if (!burn && plan.PackageFamily is null && plan.Command is null) kept.Add(new(plan.Name, SeenElsewhere(plan) ?? L.T("It has no working uninstaller. “Burn” can look for its files.")));
            // Word and Excel are one program. Asked twice, its uninstaller would say that there is nothing left to do.
            else if (plans.FindIndex(p => IsSameProgram(p, plan)) is >= 0 and var at) { if (plans[at].Command is null) plans[at] = plan; }
            else plans.Add(plan);
        }
        return new(plans, kept);
    }

    /// <summary>What to try first when no uninstaller is certain to be the one of this app. Null when there is nothing to say.</summary>
    public static string? SeenElsewhere(UninstallPlan plan) =>
        plan.Command is null && plan.Namesake is { } same ? L.T("Windows also lists “{0}”, which may be this app. Try to uninstall it in Windows Settings under Apps first.", same) : null;

    public static bool IsSameProgram(UninstallPlan a, UninstallPlan b)
    {
        if (a.PackageFamily is not null || b.PackageFamily is not null) return string.Equals(a.PackageFamily, b.PackageFamily, StringComparison.OrdinalIgnoreCase);
        if (a.Records.Any(r => b.Records.Any(o => o.Key.Equals(r.Key, StringComparison.OrdinalIgnoreCase)))) return true;
        if (a.Command is not null && a.Command == b.Command) return true;
        // What a browser or a launcher starts is not the browser, and two of those are not each other.
        return !a.IsHosted && !b.IsHosted && a.Program is { } one && b.Program is { } other && PathRules.SamePath(one, other);
    }
}
