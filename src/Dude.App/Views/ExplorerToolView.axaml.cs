using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class ExplorerToolView : UserControl
{
    /// <summary>Format of a dragged explorer node: "source:&lt;id&gt;" or "folder:&lt;path&gt;".</summary>
    internal static readonly DataFormat<string> NodeFormat = DataFormat.CreateStringApplicationFormat("dude-explorer-node");

    private PointerPressedEventArgs? _pressed;
    private Point _pressedAt;

    public ExplorerToolView()
    {
        AvaloniaXamlLoader.Load(this);
        var tree = this.FindControl<TreeView>("Tree")!;
        tree.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        tree.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        tree.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
        tree.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        tree.AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static ExplorerNode? NodeAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault()?.DataContext as ExplorerNode;

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && NodeAt(e.Source) is FolderNode or DataSourceNode ? e : null;
        _pressedAt = e.GetPosition(this);
    }

    /// <summary>Dragging a folder or data source a few pixels starts moving it.</summary>
    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || Point.Distance(e.GetPosition(this), _pressedAt) < 6)
        {
            return;
        }

        _pressed = null;
        var key = NodeAt(pressed.Source) switch
        {
            FolderNode folder => "folder:" + folder.Path,
            DataSourceNode node => "source:" + node.Source.Id.ToString("N"),
            _ => null,
        };
        if (key is null)
        {
            return;
        }

        var item = new DataTransferItem();
        item.Set(NodeFormat, key);
        var data = new DataTransfer();
        data.Add(item);
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Move).ConfigureAwait(true);
    }

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(NodeFormat) ? DragDropEffects.Move : DragDropEffects.None;

    /// <summary>Dropping on a folder moves into it, on a data source into its folder, on empty space to the top level.</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is ExplorerToolViewModel explorer && e.DataTransfer.TryGetValue(NodeFormat) is { } key)
        {
            Drop(explorer, key, NodeAt(e.Source));
            e.Handled = true;
        }
    }

    /// <summary>Moves the dragged node (see <see cref="NodeFormat"/>) onto <paramref name="target"/>.</summary>
    internal static void Drop(ExplorerToolViewModel explorer, string key, ExplorerNode? target)
    {
        var folder = target switch
        {
            FolderNode f => f.Path,
            DataSourceNode d => d.Source.Folder,
            ObjectNode o => o.Source.Source.Folder,
            _ => string.Empty,
        };
        if (key.StartsWith("source:", StringComparison.Ordinal) && Guid.TryParse(key["source:".Length..], out var id))
        {
            explorer.MoveDataSource(id, folder);
        }
        else if (key.StartsWith("folder:", StringComparison.Ordinal))
        {
            explorer.MoveFolder(key["folder:".Length..], folder);
        }
    }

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
