using Microsoft.UI.Xaml.Markup;
using Nexus.Core;

namespace Nexus.App.Controls;

/// <summary>A text of the interface in XAML: Text="{controls:T Text='Settings'}". See <see cref="L"/>.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed partial class T : MarkupExtension
{
    public string Text { get; set; } = "";

    protected override object ProvideValue() => L.T(Text);
}
