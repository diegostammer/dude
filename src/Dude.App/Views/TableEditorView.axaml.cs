using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Tools.Export;

namespace Dude.App.Views;

public sealed partial class TableEditorView : UserControl
{
    private readonly DataGrid _grid;
    private readonly DataGrid _transposed;
    private readonly ComboBox _pageSizes;
    private TableEditorViewModel? _editor;
    private IReadOnlyList<int> _sizes = [];
    private bool _shiftDown;
    private int _clicks;
    private bool _wholeGrid;

    /// <summary>The row double-clicked to select all of its cells, while it alone stays selected.</summary>
    private object? _wholeRow;

    public TableEditorView()
    {
        AvaloniaXamlLoader.Load(this);
        _grid = this.FindControl<DataGrid>("Grid")!;
        _transposed = this.FindControl<DataGrid>("TransposedGrid")!;
        _pageSizes = this.FindControl<ComboBox>("PageSizes")!;
        _pageSizes.SelectionChanged += OnPageSizeChanged;
        _grid.LoadingRow += (_, e) => EditableGrid.StyleRow(e.Row);
        _grid.Sorting += OnSorting;
        _grid.SelectionChanged += (_, _) => SyncSelection();
        _grid.CurrentCellChanged += (_, _) => SyncSelection();
        DragDrop.SetAllowDrop(_grid, true);
        _grid.AddHandler(DragDrop.DropEvent, OnFileDrop);
        _grid.AddHandler(PointerReleasedEvent, OnDoubleTapped, RoutingStrategies.Tunnel, handledEventsToo: true);
        _grid.AddHandler(PointerPressedEvent, (_, e) => _clicks = e.ClickCount, RoutingStrategies.Tunnel, handledEventsToo: true);
        _grid.ColumnReordered += (_, e) => _editor?.MoveColumn((string)e.Column.Tag!, e.Column.DisplayIndex);
        this.FindControl<TextBox>("WhereBox")!.KeyDown += OnFilterKeyDown;
        this.FindControl<TextBox>("OrderBox")!.KeyDown += OnFilterKeyDown;
        this.FindControl<TextBox>("FindBox")!.KeyDown += OnFindKeyDown;
        this.FindControl<Button>("CompareButton")!.Click += async (_, _) => await (_editor?.CompareWithAsync() ?? Task.CompletedTask).ConfigureAwait(true);
        this.FindControl<Button>("KeyButton")!.Click += async (_, _) => await (_editor?.ChooseKeyAsync() ?? Task.CompletedTask).ConfigureAwait(true);
        Hook("SetExpression", e => e.AskExpressionAsync());
        Hook("FilterValue", e => e.FilterByCurrentValueAsync(exclude: false));
        Hook("ExcludeValue", e => e.FilterByCurrentValueAsync(exclude: true));
        Hook("FilterSelected", e => e.FilterBySelectedValuesAsync());
        Hook("FilterContains", e => e.FilterContainsAsync());
        Hook("FilterLocal", e => e.FilterColumnLocallyAsync());
        Hook("GroupBy", e => Run(e.GroupByCurrentColumn));
        Hook("HeatmapColumn", e => Run(e.ToggleHeatmapCurrentColumn));
        Hook("PinColumn", e => Run(e.TogglePinCurrentColumn));
        Hook("WrapColumn", e => Run(e.ToggleWrapCurrentColumn));
        Hook("HideColumn", e => Run(e.HideCurrentColumn));
        Hook("OpenReferenced", e => Run(e.OpenReferencedRow));
        Hook("RevealColumn", e => Run(e.RevealCurrentColumn));
        Hook("CopyNames", e => e.CopyNamesAsync(rows: false));
        Hook("CopyWithNames", e => e.CopyNamesAsync(rows: true));
        Hook("ColumnStats", e => Run(e.ShowColumnStatistics));
        Hook("StripeColumn", e => e.ToggleStripeCurrentColumnAsync());
        Hook("HighlightRows", e => e.AddHighlightAsync());
        Hook("ClearHighlights", e => Run(e.ClearHighlights));
        Hook("ExpandColumn", e => e.ExpandCurrentColumnAsync());
        Hook("ExpandReference", e => e.ExpandReferenceAsync());
        Hook("CollapseColumns", e => e.CollapseAsync());
        Hook("SetSelected", e => e.SetSelectedCellsAsync());
        Hook("NewUuid", e => Run(e.SetNewUuids));
        Hook("UpperCase", e => Run(() => e.TransformCells(t => t.ToUpper(CultureInfo.CurrentCulture))));
        Hook("LowerCase", e => Run(() => e.TransformCells(t => t.ToLower(CultureInfo.CurrentCulture))));
        Hook("CapitalizeCase", e => Run(() => e.TransformCells(TableEditorViewModel.Capitalize)));
        Hook("TrimText", e => Run(() => e.TransformCells(t => t.Trim())));
        Hook("OpenValue", e => e.OpenValueAsync());
        Hook("OpenXmlEditor", e => e.OpenXmlEditorAsync());
        Hook("ShowOnMap", e => Run(e.ShowOnMap));
        Hook("OpenOnlineMap", e => e.OpenOnlineMapAsync());
        Hook("LoadFull", e => e.LoadFullValueAsync());
        Hook("SaveValue", e => e.SaveValueAsync());
        Hook("SaveText", e => e.SaveSelectionTextAsync());
        Hook("SavePng", _ => SaveImageAsync(_grid));
        Hook("OpenSpreadsheet", e => e.OpenRowsInAsync(ExportFormat.Csv));
        Hook("OpenBrowser", e => e.OpenRowsInAsync(ExportFormat.Html));
        Hook("FilterPick", e => e.PickFilterValueAsync());
        Hook("FilterPasted", e => e.FilterPastedValuesAsync());
        Hook("FilterNull", e => e.FilterCompareAsync("IS NULL"));
        Hook("FilterNotNull", e => e.FilterCompareAsync("IS NOT NULL"));
        Hook("FilterGreater", e => e.FilterCompareAsync(">"));
        Hook("FilterLess", e => e.FilterCompareAsync("<"));
        Hook("SelectColumn", _ => Run(_grid.SelectAll));
        Hook("ExtendSelection", _ => Run(Extend));
        Hook("ShrinkSelection", _ => Run(Shrink));
        this.FindControl<Button>("SaveMapButton")!.Click += async (_, _) => await SaveImageAsync(this.FindControl<Control>("Map")!).ConfigureAwait(true);
        Hook("CopyTsv", e => e.CopyToClipboardAsync(ExportFormat.Tsv));
        Hook("CopyInsert", e => e.CopyToClipboardAsync(ExportFormat.SqlInsert));
        Hook("CopyJson", e => e.CopyToClipboardAsync(ExportFormat.Json));
        Hook("PasteRows", e => e.PasteFromClipboardAsync());
        Hook("LoadCsv", e => e.LoadCsvAsync());
    }

    /// <summary>Extends the selection: the cell's row → its whole column (every row) → the whole grid (every column).</summary>
    private void Extend()
    {
        if (_grid.SelectedItems.Count < _editor!.Rows.Count)
        {
            _grid.SelectAll();
        }
        else
        {
            _wholeGrid = true;
            SyncSelection();
        }
    }

    /// <summary>Shrinks the selection one step: the whole grid → the column → the current cell.</summary>
    private void Shrink()
    {
        if (_wholeGrid)
        {
            _wholeGrid = false;
            SyncSelection();
            return;
        }

        var current = _editor!.CurrentRow;
        _grid.SelectedItems.Clear();
        _grid.SelectedItem = current;
    }

    /// <summary>Saves a picture of a control (the grid, the map) to a PNG file the user picks.</summary>
    private async Task SaveImageAsync(Control control)
    {
        if (_editor?.PickFile is { } pick
            && await pick(new FileChoice(Localization.Loc.Instance["Table.SavePng"], true, _editor.Table.Name + ".png", ["*.png"])).ConfigureAwait(true) is { } path)
        {
            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(Math.Max(1, (int)control.Bounds.Width), Math.Max(1, (int)control.Bounds.Height)));
            bitmap.Render(control);
            bitmap.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    }

    private static Task Run(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private static string PageSizeText(int size) => size == 0 ? Localization.Loc.Instance["Table.AllRows"] : size.ToString("N0", CultureInfo.CurrentCulture);

    private void Hook(string name, Func<TableEditorViewModel, Task> action)
    {
        static IEnumerable<MenuItem> All(IEnumerable<object?> items) => items.OfType<MenuItem>().SelectMany(i => All(i.Items).Prepend(i));
        var item = All(_grid.ContextMenu!.Items).First(i => i.Name == name);
        item.Click += async (_, _) =>
        {
            if (_editor is not null)
            {
                await action(_editor).ConfigureAwait(true);
            }
        };
    }

    protected override async void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_editor is not null)
        {
            _editor.ColumnsChanged -= OnColumnsChanged;
            _editor.Sort.CollectionChanged -= OnSortChanged;
            _editor.CellRequested -= OnCellRequested;
            _editor.FitColumnsRequested -= OnFitColumns;
            _editor.TransposedRows.CollectionChanged -= OnTransposedChanged;
            _editor.PropertyChanged -= OnEditorChanged;
        }

        _editor = DataContext as TableEditorViewModel;
        if (_editor is null)
        {
            return;
        }

        _editor.ColumnsChanged += OnColumnsChanged;
        _editor.Sort.CollectionChanged += OnSortChanged;
        _editor.CellRequested += OnCellRequested;
        _editor.FitColumnsRequested += OnFitColumns;
        _editor.TransposedRows.CollectionChanged += OnTransposedChanged;
        _editor.PropertyChanged += OnEditorChanged;
        _editor.GridFocus = () => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused
            && focused is not TextBox && (focused == _grid || focused.GetVisualAncestors().Contains(_grid));
        _editor.WriteClipboard = async text =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(text).ConfigureAwait(true);
            }
        };
        _editor.Launch = async target => TopLevel.GetTopLevel(this)?.Launcher is { } launcher
            && (TableEditorViewModel.IsLink(target) ? await launcher.LaunchUriAsync(new Uri(target)).ConfigureAwait(true) : await launcher.LaunchFileInfoAsync(new FileInfo(target)).ConfigureAwait(true));
        _editor.ReadClipboard = async () => TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync().ConfigureAwait(true) : null;
        PlacePager(_editor.Appearance.Pager);
        _sizes = _editor.PageSizeChoices;
        _pageSizes.ItemsSource = _sizes.Select(PageSizeText).ToList();
        _pageSizes.SelectedIndex = _sizes.ToList().IndexOf(_editor.PageSize);
        BuildColumns();
        if (_editor.Buffer is null)
        {
            await _editor.ReloadAsync().ConfigureAwait(true);
        }
    }

    private void OnColumnsChanged(object? sender, EventArgs e) => BuildColumns();

    /// <summary>Moves the page buttons under the grid (left, centre or right) when the settings say so.</summary>
    private void PlacePager(Core.Settings.PagerPlace place)
    {
        var pager = this.FindControl<StackPanel>("Pager")!;
        if (place == Core.Settings.PagerPlace.Toolbar || pager.Parent is not Panel toolbar)
        {
            return;
        }

        toolbar.Children.Remove(pager);
        var bottom = this.FindControl<ContentControl>("BottomPager")!;
        bottom.Content = pager;
        bottom.HorizontalAlignment = place switch
        {
            Core.Settings.PagerPlace.BottomLeft => Avalonia.Layout.HorizontalAlignment.Left,
            Core.Settings.PagerPlace.BottomCenter => Avalonia.Layout.HorizontalAlignment.Center,
            _ => Avalonia.Layout.HorizontalAlignment.Right,
        };
        this.FindControl<Border>("BottomPagerBar")!.IsVisible = true;
    }

    /// <summary>Double-click opens the value panel or copies the value when the settings say so (else it edits).</summary>
    private async void OnDoubleTapped(object? sender, PointerReleasedEventArgs e)
    {
        if (_clicks != 2)
        {
            return;
        }

        switch (_editor?.Appearance.DoubleClick)
        {
            case Core.Settings.GridDoubleClick.ValuePanel:
                _grid.CancelEdit();
                _editor.Panel = EditorPanel.Value;
                break;
            case Core.Settings.GridDoubleClick.Copy:
                _grid.CancelEdit();
                await _editor.CopyCellAsync().ConfigureAwait(true);
                break;
            case Core.Settings.GridDoubleClick.SelectRow:
                _grid.CancelEdit();
                _wholeRow = _grid.SelectedItem;
                SyncSelection();
                break;
        }
    }

    /// <summary>Opening the find bar puts the cursor in it.</summary>
    private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TableEditorViewModel.IsFindOpen) && _editor!.IsFindOpen)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("FindBox")!.Focus());
        }
    }

    private void OnSortChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateHeaders();

    private void OnPageSizeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_editor is not null && _pageSizes.SelectedIndex >= 0 && _sizes[_pageSizes.SelectedIndex] != _editor.PageSize)
        {
            _editor.PageSize = _sizes[_pageSizes.SelectedIndex];
            _ = _editor.FirstPageAsync();
        }
    }

    /// <summary>One grid column per shown table column (pinned ones first and frozen); cells show NULL, DEFAULT and expressions distinctly.</summary>
    private void BuildColumns()
    {
        _grid.Columns.Clear();
        var settings = _editor!.Appearance;
        foreach (var column in _editor.VisibleColumns)
        {
            _grid.Columns.Add(EditableGrid.Column(column, _editor.Buffer!.IsReadOnly(column.Ordinal), choices: _editor.ChoicesFor(column), look: EditableGrid.LookOf(column, settings),
                suggestions: settings.SuggestValues && column.ClrType == typeof(string) ? () => _editor.SuggestionsFor(column.Ordinal) : null, // columns exist once rows were read
                wrap: _editor.Wraps(column.Ordinal)));
            _grid.Columns[^1].CanUserSort = !_editor.IsVirtual(column.Ordinal); // the server cannot sort by an expanded column
        }

        if (settings.FontFamily.Length > 0)
        {
            _grid.FontFamily = new Avalonia.Media.FontFamily(settings.FontFamily);
        }

        if (settings.FontSize > 0)
        {
            _grid.FontSize = settings.FontSize;
        }

        if (settings.BorderColor.Length > 0 && Avalonia.Media.Color.TryParse(settings.BorderColor, out var border))
        {
            var lines = new Avalonia.Media.SolidColorBrush(border);
            (_grid.HorizontalGridLinesBrush, _grid.VerticalGridLinesBrush) = (lines, lines);
        }


        _grid.RowHeight = EditableGrid.RowHeight(_editor.WrapsAny);
        _grid.FrozenColumnCount = _editor.PinnedCount;
        UpdateHeaders();
    }

    /// <summary>Headers show the server-side sort: ↑/↓ and the level when sorting by several columns.</summary>
    private void UpdateHeaders()
    {
        foreach (var column in _grid.Columns)
        {
            var name = (string)column.Tag!;
            var index = _editor!.Sort.ToList().FindIndex(k => k.Column == name);
            var header = index < 0
                ? name
                : $"{name} {(_editor.Sort[index].Descending ? "↓" : "↑")}{(_editor.Sort.Count > 1 ? (index + 1).ToString(CultureInfo.InvariantCulture) : string.Empty)}";
            column.Header = _editor.Appearance.ShowColumnTypes ? $"{header}\n{_editor.TypeLineOf(name)}" : header;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(TipHeaders, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Pointing at a column header tells the column's data type.</summary>
    private void TipHeaders()
    {
        foreach (var header in _grid.GetVisualDescendants().OfType<DataGridColumnHeader>())
        {
            if (_grid.Columns.FirstOrDefault(c => header.Content is string text && Equals(c.Header, text))?.Tag is string name)
            {
                ToolTip.SetTip(header, $"{name}: {_editor!.TypeLineOf(name)}");
            }
        }
    }

    /// <summary>Fit: columns share the window's width; reset: each column sized to its content again.</summary>
    private void OnFitColumns(object? sender, bool fit)
    {
        foreach (var column in _grid.Columns)
        {
            column.Width = fit ? new DataGridLength(1, DataGridLengthUnitType.Star) : DataGridLength.Auto;
        }
    }

    /// <summary>Header click sorts on the server (Shift+click adds a level) instead of sorting the loaded page.</summary>
    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        _ = _editor!.ToggleSortAsync((string)e.Column.Tag!, add: _shiftDown);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        base.OnPointerPressed(e);
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();

        // Header clicks are handled by the grid before they bubble here: note Shift on the way down.
        AddHandler(PointerPressedEvent, (_, e) => _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
    }

    private void SyncSelection()
    {
        if (_editor is null)
        {
            return;
        }

        var rows = _grid.SelectedItems.OfType<GridRow>().ToList();
        _editor.SelectedRows = rows;
        _wholeGrid &= rows.Count == _editor.Rows.Count;
        _wholeRow = rows is [var only] && only == _wholeRow ? only : null;
        var ordinal = _grid.CurrentColumn?.Tag is string name ? _editor.Columns.First(c => c.Name == name).Ordinal : -1;
        IReadOnlyList<int> ordinals = _wholeGrid || _wholeRow is not null ? [.. _editor.VisibleColumns.Select(c => c.Ordinal)] : [ordinal];
        _editor.SelectedCells = ordinal < 0 ? [] : [.. rows.SelectMany(r => ordinals.Select(o => (r, o)))];
        _editor.SelectionChanged();
    }

    /// <summary>Selects a cell the editor asked for (a find match, a row number) and scrolls it into view.</summary>
    private void OnCellRequested(object? sender, (GridRow Row, int Column) cell)
    {
        var column = _grid.Columns.FirstOrDefault(c => (string)c.Tag! == _editor!.Columns.First(i => i.Ordinal == cell.Column).Name);
        _grid.SelectedItem = cell.Row;
        _grid.CurrentColumn = column;
        _grid.ScrollIntoView(cell.Row, column);
        SyncSelection();
    }

    private void OnTransposedChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var rows = _editor!.TransposedRows.Count == 0 ? 0 : _editor.TransposedRows[0].Values.Count;
        if (_transposed.Columns.Count == rows + 1)
        {
            return;
        }

        _transposed.Columns.Clear();
        _transposed.Columns.Add(new DataGridTextColumn { Header = Localization.Loc.Instance["Table.Column"], Binding = new Binding(nameof(TransposedRow.Column)) });
        for (var i = 0; i < rows; i++)
        {
            _transposed.Columns.Add(new DataGridTextColumn
            {
                Header = (_editor.Offset + i + 1).ToString(CultureInfo.CurrentCulture),
                Binding = new Binding($"{nameof(TransposedRow.Values)}[{i}]"),
            });
        }
    }

    /// <summary>A CSV, JSON or Excel file dropped on the grid is imported into the table.</summary>
    private void OnFileDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault() is { } path)
        {
            _editor!.ImportFile(path);
            e.Handled = true;
        }
    }

    private async void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _editor is not null)
        {
            e.Handled = true;
            await _editor.ApplyFilterAsync().ConfigureAwait(true);
        }
    }

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                _editor!.FindPrevious();
                break;
            case Key.Enter:
                _editor!.FindNext();
                break;
            case Key.Escape:
                _editor!.CloseFind();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

}
