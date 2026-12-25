using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Nexus.App.ViewModels;

namespace Nexus.App.Controls;

/// <summary>Any visual that stands for one app.</summary>
public interface IAppElement
{
    AppItem? AppItem { get; }
}

public static class AppElements
{
    /// <summary>The app under a pointer or keyboard event, found by walking up from its source.</summary>
    public static AppItem? FromSource(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            switch (d)
            {
                case IAppElement { AppItem: { } item }: return item;
                case SelectorItem { Content: AppItem item }: return item;
                case SelectorItem { Content: SearchResult result }: return result.Item;
                case SelectorItem { ContentTemplateRoot: IAppElement { AppItem: { } item } }: return item;
                case ScrollViewer: return null;
            }
        }
        return null;
    }
}
