using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Sdk.Metadata;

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
        tree.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        tree.AddHandler(TextInputEvent, OnTextInput, RoutingStrategies.Bubble);
        tree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Bubble);
        tree.SelectionChanged += (_, _) =>
        {
            (DataContext as ExplorerToolViewModel)?.SetSelection(tree.SelectedItems.OfType<ExplorerNode>()); // a tree always has its list of selected items
            Dispatcher.UIThread.Post(() => ShowSelected(tree), DispatcherPriority.Loaded);
        };
    }

    /// <summary>An inline action of a data source row: selects the row, then edits, refreshes or deletes it.</summary>
    private void OnRowAction(object? sender, RoutedEventArgs e)
    {
        // Only the buttons of a data source row (tagged edit, refresh or delete) in this view's tree call this.
        var button = (Button)sender!;
        var node = (DataSourceNode)button.DataContext!;
        var explorer = (ExplorerToolViewModel)DataContext!;
        e.Handled = true;
        this.FindControl<TreeView>("Tree")!.SelectedItem = node;
        explorer.Selected = node;
        switch ((string)button.Tag!)
        {
            case "edit":
                explorer.EditCommand.Execute(null);
                break;
            case "refresh":
                explorer.RefreshCommand.Execute(null);
                break;
            default:
                explorer.DeleteCommand.Execute(null);
                break;
        }
    }

    /// <summary>F2 on an object renames it in its row.</summary>
    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && DataContext is ExplorerToolViewModel explorer && explorer.CanRenameObject)
        {
            explorer.BeginRenameCommand.Execute(null);
            e.Handled = true;

            // The row's name box takes the keyboard with its text selected, so typing replaces the name.
            var tree = (TreeView)sender!;
            Dispatcher.UIThread.Post(() =>
            {
                if (tree.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(b => b.IsEffectivelyVisible && b.DataContext is ObjectNode { IsRenaming: true }) is { } box)
                {
                    box.Focus();
                    box.SelectAll();
                }
            });
        }
    }

    /// <summary>Enter renames; Escape keeps the old name.</summary>
    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        // Only the name box of an object row in this view's tree calls this, while it has the keyboard.
        var node = (ObjectNode)((TextBox)sender!).DataContext!;
        var explorer = (ExplorerToolViewModel)DataContext!;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = explorer.CommitRenameAsync(node);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            node.IsRenaming = false;
        }
    }

    /// <summary>Clicking elsewhere ends the rename without changing the name.</summary>
    private void OnRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        // Only an object row's name box calls this; it loses the keyboard also when its row goes away (with its node).
        if (((TextBox)sender!).DataContext is ObjectNode node)
        {
            node.IsRenaming = false;
        }
    }

    /// <summary>
    /// Scrolls the selected row into view up or down only. (The tree's own scrolling also moved it sideways to show a
    /// whole long row, which shifted the row under the pointer between the two clicks of a double-click.)
    /// </summary>
    internal static void ShowSelected(TreeView tree)
    {
        if (tree.SelectedItem is { } selected
            && tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(i => i.DataContext == selected) is { } item
            && item.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault() is { } header)
        {
            header.BringIntoView(new Rect(0, 0, 1, header.Bounds.Height));
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ExplorerToolViewModel explorer)
        {
            explorer.ReadClipboard ??= ReadClipboardAsync;
            explorer.PickFile ??= PickFileAsync;
        }
    }

    private async Task<string?> ReadClipboardAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard; // none while the view is not shown
        return clipboard is null ? null : await clipboard.TryGetTextAsync().ConfigureAwait(true);
    }

    /// <summary>The platform's file chooser: a ZIP to write or to read.</summary>
    [ExcludeFromCodeCoverage(Justification = "Native file dialogs cannot open in the headless test window; tests answer through PickFile.")]
    private async Task<string?> PickFileAsync(FileRequest request)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return null;
        }

        var zip = new FilePickerFileType("ZIP") { Patterns = ["*.zip"] };
        if (request.Save)
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = request.Title, SuggestedFileName = request.SuggestedName, FileTypeChoices = [zip] }).ConfigureAwait(true);
            return file?.TryGetLocalPath();
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = request.Title, FileTypeFilter = [zip] }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static ExplorerNode? NodeAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault()?.DataContext as ExplorerNode;

    /// <summary>
    /// What a drag of a node carries: a folder or data source to move, or a database object ("object:{data source id}:{qualified
    /// name}") that a query console takes as its name, or a SELECT of it.
    /// </summary>
    internal static string? DragKey(ExplorerNode? node) => node switch
    {
        FolderNode folder => "folder:" + folder.Path,
        DataSourceNode source => "source:" + source.Source.Id.ToString("N"),
        ObjectNode { Model.Kind: not ObjectKind.Column } item => $"object:{item.Source.Source.Id:N}:{item.Source.Owner.Services.Drivers.Get(item.Source.Source.DriverId).Dialect.Qualify([.. item.Model.Path.Skip(1)])}",
        _ => null,
    };

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && NodeAt(e.Source) is FolderNode or DataSourceNode or ObjectNode ? e : null;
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
        if (DragKey(NodeAt(pressed.Source)) is not { } key)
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

    /// <summary>Dropping on a folder moves into it, on a data source just before it (in its folder), on empty space to the top level.</summary>
    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is ExplorerToolViewModel explorer && e.DataTransfer.TryGetValue(NodeFormat) is { } key)
        {
            Drop(explorer, key, NodeAt(e.Source));
            e.Handled = true;
        }
        else if (NodeAt(e.Source) is ObjectNode target && e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault() is { } file)
        {
            // A data file dropped on a table or schema opens the import wizard with it.
            _ = (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.ImportFileAsync(target, file);
            e.Handled = true;
        }
    }

    /// <summary>Moves the dragged node (see <see cref="NodeFormat"/>) onto <paramref name="target"/>.</summary>
    internal static void Drop(ExplorerToolViewModel explorer, string key, ExplorerNode? target)
    {
        var folder = target is FolderNode f ? f.Path : SourceOf(target)?.Source.Folder ?? string.Empty;
        if (key.StartsWith("source:", StringComparison.Ordinal) && Guid.TryParse(key["source:".Length..], out var id))
        {
            if (target is DataSourceNode before)
            {
                explorer.MoveDataSourceBefore(id, before.Source);
            }
            else
            {
                explorer.MoveDataSource(id, folder);
            }
        }
        else if (key.StartsWith("folder:", StringComparison.Ordinal))
        {
            explorer.MoveFolder(key["folder:".Length..], folder);
        }
    }

    private string _typed = string.Empty;
    private DateTime _typedAt;

    /// <summary>Typing in the tree jumps to the next shown row whose name starts with what was typed (type-to-jump).</summary>
    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (DataContext is not ExplorerToolViewModel explorer || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        var now = DateTime.UtcNow;
        _typed = (now - _typedAt).TotalSeconds > 1 ? e.Text : _typed + e.Text;
        _typedAt = now;
        if (explorer.JumpTo(_typed))
        {
            e.Handled = true;
        }
    }

    /// <summary>The data source a node belongs to (itself, or the one above an object, database or group).</summary>
    private static DataSourceNode? SourceOf(ExplorerNode? node)
    {
        while (node is not null and not DataSourceNode)
        {
            node = node.Parent;
        }

        return node as DataSourceNode;
    }

    /// <summary>
    /// Double-click opens a table or view (or an object with nothing under it), and expands or collapses anything
    /// else. A tree row toggles itself on a double-click (and marks the event handled); opening undoes that.
    /// </summary>
    /// <summary>Objects whose data a double-click opens (or whose DDL it shows), even when they have child rows.</summary>
    private static readonly HashSet<Sdk.Metadata.ObjectKind> DataKinds =
        [Sdk.Metadata.ObjectKind.Table, Sdk.Metadata.ObjectKind.View, Sdk.Metadata.ObjectKind.MaterializedView, Sdk.Metadata.ObjectKind.ForeignTable];

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not ExplorerToolViewModel explorer || explorer.Selected is not { } node)
        {
            return;
        }

        if (node is FileNode { IsDirectory: false })
        {
            explorer.OpenFileCommand.Execute(null);
            return;
        }

        var action = explorer.Options.DoubleClick;
        if (action == Core.Settings.ExplorerDoubleClick.OpenDesigner && node is ObjectNode && explorer.CanEditObject)
        {
            if (e.Handled)
            {
                node.IsExpanded = !node.IsExpanded; // the row's own toggle is undone: the designer opens instead
            }

            explorer.EditObjectCommand.Execute(null);
        }
        else if (action == Core.Settings.ExplorerDoubleClick.InsertName && node is ObjectNode named && explorer.InsertSelectedName())
        {
            if (e.Handled)
            {
                named.IsExpanded = !named.IsExpanded; // the row's own toggle is undone: the name goes to the console
            }
        }
        else if (action is Core.Settings.ExplorerDoubleClick.OpenData or Core.Settings.ExplorerDoubleClick.ShowDefinition && node is ObjectNode target && (target.Children.Count == 0 || DataKinds.Contains(target.Model.Kind)))
        {
            if (e.Handled)
            {
                node.IsExpanded = !node.IsExpanded;
            }

            if (action == Core.Settings.ExplorerDoubleClick.ShowDefinition)
            {
                explorer.ShowDefinitionCommand.Execute(null);
            }
            else
            {
                explorer.OpenCommand.Execute(null);
            }
        }
        else if (!e.Handled)
        {
            node.IsExpanded = !node.IsExpanded;
        }
    }

    /// <summary>"Export data…": every row of the selected table or view to a file.</summary>
    private void OnExportData(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.ExportObject((DataContext as ExplorerToolViewModel)?.Selected);

    /// <summary>"Import data…": a file into the selected table, or into a new table of the selected schema.</summary>
    private void OnImportData(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel)?.ImportInto((DataContext as ExplorerToolViewModel)?.Selected);
}
