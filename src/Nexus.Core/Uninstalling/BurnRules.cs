using Nexus.Core.Discovery;

namespace Nexus.Core.Uninstalling;

/// <summary>When the icon of an app may go up in flames: only if the app itself goes, not one of its shortcuts.</summary>
public static class BurnRules
{
    /// <summary>Before the chosen things are removed: whether the program will be gone if that works.</summary>
    public static bool WillGo(UninstallPlan plan, IReadOnlyList<Leftover> chosen, int listed, Func<string, bool> exists) =>
        Home(plan) is not { } home ? plan.IsWebApp && chosen.Count == listed
        : !exists(home) || chosen.Any(i => i.Kind is LeftoverKind.InstallFolder or LeftoverKind.ProgramFile && (PathRules.SamePath(home, i.Path) || PathRules.IsUnder(home, i.Path)));

    /// <summary>Afterwards: whether it is gone.</summary>
    /// <param name="removed">How many of the things on the list were removed.</param>
    public static bool IsGone(UninstallPlan plan, int removed, int listed, Func<string, bool> exists) => removed > 0 && (Home(plan) is { } home ? !exists(home) : plan.IsWebApp && removed == listed);

    /// <summary>What tells whether the app is there. Null for what another program starts, and for games known only by name: their files may well stay.</summary>
    private static string? Home(UninstallPlan plan) => plan.IsHosted ? null : plan.Program ?? plan.Folder;
}
