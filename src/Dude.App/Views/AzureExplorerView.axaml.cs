using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class AzureExplorerView : UserControl
{
    public AzureExplorerView() => AvaloniaXamlLoader.Load(this);
}
