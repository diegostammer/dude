using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class ExplorerToolView : UserControl
{
    public ExplorerToolView() => AvaloniaXamlLoader.Load(this);

    /// <summary>Double-click opens an object, and expands or collapses anything else.</summary>
    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not ExplorerToolViewModel explorer)
        {
            return;
        }

        if (explorer.Selected is ObjectNode { Children.Count: 0 } or ObjectNode { Model.Kind: Sdk.Metadata.ObjectKind.Table or Sdk.Metadata.ObjectKind.View or Sdk.Metadata.ObjectKind.MaterializedView })
        {
            explorer.OpenCommand.Execute(null);
        }
        else if (explorer.Selected is { } node)
        {
            node.IsExpanded = !node.IsExpanded;
        }
    }
}
