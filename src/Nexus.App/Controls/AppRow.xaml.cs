using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Theming;
using Nexus.App.ViewModels;

namespace Nexus.App.Controls;

public sealed partial class AppRow : UserControl, IAppElement
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(AppItem), typeof(AppRow), new PropertyMetadata(null));

    public static readonly DependencyProperty ResultProperty = DependencyProperty.Register(
        nameof(Result), typeof(SearchResult), typeof(AppRow), new PropertyMetadata(null, (d, e) => ((AppRow)d).OnResultChanged(e.NewValue as SearchResult)));

    public AppRow() => InitializeComponent();

    public AppItem? Item { get => (AppItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public SearchResult? Result { get => (SearchResult?)GetValue(ResultProperty); set => SetValue(ResultProperty, value); }
    public AppItem? AppItem => Item;

    private void OnResultChanged(SearchResult? result)
    {
        Item = result?.Item;
        NameText.TextHighlighters.Clear();
        if (result is not { Matches.Count: > 0 }) return;
        var highlighter = new TextHighlighter
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = Theme.Brush("NxAccentTextBrush"),
        };
        foreach (var m in result.Matches) highlighter.Ranges.Add(new TextRange(m.Start, m.Length));
        NameText.TextHighlighters.Add(highlighter);
    }
}
