using Nexus.Core;
using Nexus.Core.Model;

namespace Nexus.Probe;

/// <summary>Just enough to print something in the category column; the app uses the real categorizer.</summary>
internal sealed class ProbeCategorizer : ICategorizer
{
    public string Categorize(AppEntry entry) => entry.Kind switch
    {
        EntryKind.Game => BuiltInCategories.Games,
        EntryKind.SystemTool => BuiltInCategories.System,
        _ => BuiltInCategories.Other,
    };
}
