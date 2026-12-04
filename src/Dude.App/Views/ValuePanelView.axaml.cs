using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The data editor's value panel: the current cell as text, JSON, XML, hex, an image, a time or an array.</summary>
public sealed partial class ValuePanelView : UserControl
{
    public ValuePanelView() => AvaloniaXamlLoader.Load(this);
}
