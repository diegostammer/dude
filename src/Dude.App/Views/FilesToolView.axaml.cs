using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The Files tool window; double-clicking a file opens it.</summary>
public sealed partial class FilesToolView : UserControl
{
    public FilesToolView()
    {
        AvaloniaXamlLoader.Load(this);
        var tree = this.FindControl<TreeView>("FileTree")!;
        tree.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);

        // Like the explorer: the selected row scrolls into view up or down only, so a double-click stays on its row.
        tree.SelectionChanged += (_, _) =>
        {
            (DataContext as FilesToolViewModel)?.SetSelection(tree.SelectedItems.OfType<object>()); // a tree always has its list of selected items
            Dispatcher.UIThread.Post(() => ExplorerToolView.ShowSelected(tree), DispatcherPriority.Loaded);
        };
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is FilesToolViewModel { IsFileSelected: true } files)
        {
            files.OpenCommand.Execute(null);
        }
    }
}
