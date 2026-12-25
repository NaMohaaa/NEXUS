using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nexus.App.Controls;

/// <summary>Sidebar row: a button with a persistent "this is where you are" state and a drop-target state.</summary>
public sealed partial class NavButton : Button
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(NavButton), new PropertyMetadata(false, (d, _) => ((NavButton)d).UpdateState()));

    private bool _dropTarget;
    private UIElement? _selected;

    public NavButton() => DefaultStyleKey = typeof(NavButton);

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool IsDropTarget
    {
        get => _dropTarget;
        set { _dropTarget = value; UpdateState(); }
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _selected = GetTemplateChild("Selected") as UIElement;
        UpdateState();
    }

    private void UpdateState()
    {
        VisualStateManager.GoToState(this, _dropTarget ? "DropTarget" : IsActive ? "Active" : "Inactive", true);
        // Not a state setter: leaving a state does not restore a property that has an implicit transition.
        if (_selected is not null) _selected.Opacity = _dropTarget || IsActive ? 1 : 0;
    }
}
