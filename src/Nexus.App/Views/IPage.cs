namespace Nexus.App.Views;

/// <summary>A page that fills the content instead of the library. MainWindow creates it when it is first opened.</summary>
public interface IPage
{
    /// <summary>What the search box says here. Null: the page has nothing to search, and typing goes to the library.</summary>
    string? SearchHint { get; }
    /// <summary>What the page keeps at the bottom, which a notice must not cover.</summary>
    double BarHeight => 0;
    event Action? BarChanged { add { } remove { } }

    /// <summary>Every time it comes into view, also by a second click on its row.</summary>
    void OnShown();
    void Search(string text);
    void FocusContent();
}
