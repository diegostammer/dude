using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>
/// A data model: overview, diagrams with their tools, the catalog (drag objects onto a diagram), properties and navigator
/// palettes, the object editor and the task panel.
/// </summary>
public partial class ModelView : UserControl
{
    private Point _pressedAt;
    private PointerPressedEventArgs? _pressed;

    public ModelView()
    {
        InitializeComponent();
        var catalog = this.FindControl<TreeView>("Catalog")!;
        catalog.AddHandler(PointerPressedEvent, OnCatalogPressed, RoutingStrategies.Tunnel);
        catalog.AddHandler(PointerMovedEvent, OnCatalogMoved, RoutingStrategies.Tunnel);
        catalog.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
    }

    private ModelDocumentViewModel? Model => DataContext as ModelDocumentViewModel;

    private static CatalogNode? NodeAt(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault()?.DataContext as CatalogNode;

    private void OnCatalogPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && NodeAt(e.Source) is { Id: not null } ? e : null;
        _pressedAt = e.GetPosition(this);
    }

    /// <summary>Dragging a catalog object starts a drag the diagram canvas takes.</summary>
    private async void OnCatalogMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || Point.Distance(e.GetPosition(this), _pressedAt) < 6)
        {
            return;
        }

        _pressed = null;
        var item = new DataTransferItem();
        item.Set(DiagramCanvas.ObjectFormat, NodeAt(pressed.Source)!.Id!);
        var data = new DataTransfer();
        data.Add(item);
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy).ConfigureAwait(true);
    }

    /// <summary>A double click on a catalog object opens its editor.</summary>
    private void OnCatalogDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (NodeAt(e.Source) is { Id: { } id })
        {
            Model?.Edit(id);
        }
    }

    private void OnDiagramScrolled(object? sender, ScrollChangedEventArgs e) =>
        (sender as ScrollViewer)?.GetVisualDescendants().OfType<DiagramCanvas>().FirstOrDefault()?.ReportViewport();

    /// <summary>The model asks whether a text box has the focus: the window's undo keys then leave its typing to it.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Model is { } model)
        {
            model.Typing = () => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
        }
    }
}
