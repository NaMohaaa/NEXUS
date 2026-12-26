using Microsoft.UI.Xaml;
using Nexus.Core;
using Nexus.Windows.Integration;

namespace Nexus.App.Theming;

/// <summary>Arabic reads from right to left, and so does the whole window with it.</summary>
public static class Direction
{
    public static FlowDirection Flow => L.IsArabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>The page and the buttons Windows draws next to it, which otherwise would lie on top of the page.</summary>
    public static void Apply(FrameworkElement root, nint window)
    {
        root.FlowDirection = Flow;
        if (L.IsArabic) WindowPlacementHelper.MirrorFrame(window);
    }
}
