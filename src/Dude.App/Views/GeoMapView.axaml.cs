using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>A map tab: rows' shapes or points, with a popup of the row under the pointer or clicked.</summary>
public sealed partial class GeoMapView : UserControl
{
    public GeoMapView() => AvaloniaXamlLoader.Load(this);
}
