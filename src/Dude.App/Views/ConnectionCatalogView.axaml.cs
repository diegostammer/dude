using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class ConnectionCatalogView : UserControl
{
    public ConnectionCatalogView() => AvaloniaXamlLoader.Load(this);
}
