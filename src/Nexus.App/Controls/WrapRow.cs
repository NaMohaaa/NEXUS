using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nexus.App.Controls;

/// <summary>A row of buttons that goes on in the next line instead of cutting off the last one.</summary>
public sealed partial class WrapRow : Panel
{
    public double Spacing { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(availableSize);
        return Place(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Place(double available, bool arrange)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var size = child.DesiredSize;
            // Half a pixel, because Windows rounds sizes when the display is scaled.
            if (x > 0 && x + size.Width > available + 0.5) (x, y, line) = (0, y + line + Spacing, 0);
            if (arrange) child.Arrange(new Rect(x, y, size.Width, size.Height));
            widest = Math.Max(widest, x + size.Width);
            line = Math.Max(line, size.Height);
            x += size.Width + Spacing;
        }
        return new Size(widest, y + line);
    }
}
