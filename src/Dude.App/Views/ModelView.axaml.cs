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

    /// <summary>Shares of the view the side panels and the editor may take at most: the pages keep the rest.</summary>
    internal const double PaletteShare = 0.2, TaskShare = 0.35, WideTaskShare = 0.4, EditorShare = 0.6;

    /// <summary>The height the object editors' forms need: a lower editor scrolls.</summary>
    internal const double EditorContentHeight = 320;

    private double _paletteWidth = 230;
    private double _taskWidth = 380;
    private double _editorHeight = 420;
    private ModelDocumentViewModel? _subscribed;

    public ModelView()
    {
        InitializeComponent();
        var body = this.FindControl<Grid>("Body")!;
        body.SizeChanged += (_, _) => Arrange();
        // A splitter dragged: its panel keeps that size (still within its share of the view).
        this.FindControl<GridSplitter>("PaletteSplitter")!.DragCompleted += (_, _) => _paletteWidth = body.ColumnDefinitions[0].ActualWidth;
        this.FindControl<GridSplitter>("TaskSplitter")!.DragCompleted += (_, _) => _taskWidth = body.ColumnDefinitions[4].ActualWidth;
        this.FindControl<GridSplitter>("EditorSplitter")!.DragCompleted += (_, _) => _editorHeight = body.RowDefinitions[2].ActualHeight;
        // The editor's forms fill its height, but never get less than they need: below that, it scrolls.
        var content = this.FindControl<ContentControl>("EditorContent")!;
        this.FindControl<ScrollViewer>("EditorScroll")!.SizeChanged += (_, e) => content.Height = Math.Max(e.NewSize.Height, EditorContentHeight);

        var catalog = this.FindControl<TreeView>("Catalog")!;
        catalog.AddHandler(PointerPressedEvent, OnCatalogPressed, RoutingStrategies.Tunnel);
        catalog.AddHandler(PointerMovedEvent, OnCatalogMoved, RoutingStrategies.Tunnel);
        catalog.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
    }

    private ModelDocumentViewModel? Model => DataContext as ModelDocumentViewModel;

    private static CatalogNode? NodeAt(object? source) =>
        ((Visual)source!).GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault()?.DataContext as CatalogNode;

    /// <summary>
    /// A press on a catalog object may start a drag; a second one opens its editor (the row's look changes once it is
    /// selected, so the second press may land on another part of the same row).
    /// </summary>
    private void OnCatalogPressed(object? sender, PointerPressedEventArgs e)
    {
        var left = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        _pressed = left && NodeAt(e.Source) is { Id: not null } ? e : null;
        _pressedAt = e.GetPosition(this);
        if (left && e.ClickCount == 2 && NodeAt(e.Source) is { Id: { } id })
        {
            _pressed = null;
            Model!.Edit(id);
        }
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

    private void OnDiagramScrolled(object? sender, ScrollChangedEventArgs e) =>
        ((ScrollViewer)sender!).GetVisualDescendants().OfType<DiagramCanvas>().First().ReportViewport();

    /// <summary>The model asks whether a text box has the focus: the window's undo keys then leave its typing to it.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnModelChanged;
        }

        _subscribed = Model;
        if (Model is { } model)
        {
            model.Typing = () => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
            model.PropertyChanged += OnModelChanged;
            Arrange();
        }
    }

    private void OnModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModelDocumentViewModel.ActiveTask))
        {
            _taskWidth = Model!.ActiveTask is ModelSyncViewModel ? 640 : 380; // the comparison shows two scripts side by side
        }

        if (e.PropertyName is nameof(ModelDocumentViewModel.ActiveTask) or nameof(ModelDocumentViewModel.ShowEditorBody) or nameof(ModelDocumentViewModel.ShowPalettes))
        {
            Arrange();
        }
    }

    /// <summary>
    /// Sizes the palettes, the task panel and the object editor: each at its width (or height) unless that would take more
    /// than its share of the view, so on a narrow or low window the diagram keeps its space; hidden ones take none.
    /// </summary>
    private void Arrange()
    {
        if (Model is not { } model)
        {
            return;
        }

        var body = this.FindControl<Grid>("Body")!;
        var (width, height) = (body.Bounds.Width, body.Bounds.Height);
        var columns = body.ColumnDefinitions;
        var rows = body.RowDefinitions;
        columns[0].Width = model.ShowPalettes ? new GridLength(_paletteWidth) : GridLength.Auto;
        columns[0].MaxWidth = width > 0 ? Math.Max(140, width * PaletteShare) : double.PositiveInfinity;
        columns[4].Width = model.HasTask ? new GridLength(_taskWidth) : GridLength.Auto;
        columns[4].MaxWidth = width > 0 ? Math.Max(220, width * (model.ActiveTask is ModelSyncViewModel ? WideTaskShare : TaskShare)) : double.PositiveInfinity;
        rows[2].Height = model.ShowEditorBody ? new GridLength(_editorHeight) : GridLength.Auto;
        rows[2].MaxHeight = height > 0 ? Math.Max(140, height * EditorShare) : double.PositiveInfinity;
    }
}
