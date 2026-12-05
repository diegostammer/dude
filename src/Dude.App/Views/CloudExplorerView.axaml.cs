using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class CloudExplorerView : UserControl
{
    public CloudExplorerView() => AvaloniaXamlLoader.Load(this);
}
