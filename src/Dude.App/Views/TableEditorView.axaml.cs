using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;
using Dude.Tools.Editing;
using Dude.Tools.Export;

namespace Dude.App.Views;

public sealed partial class TableEditorView : UserControl
{
    private readonly DataGrid _grid;
    private readonly ComboBox _pageSizes;
    private TableEditorViewModel? _editor;

    public TableEditorView()
    {
        AvaloniaXamlLoader.Load(this);
        _grid = this.FindControl<DataGrid>("Grid")!;
        _pageSizes = this.FindControl<ComboBox>("PageSizes")!;
        _pageSizes.ItemsSource = TableEditorViewModel.PageSizes.Select(PageSizeText).ToList();
        _pageSizes.SelectionChanged += OnPageSizeChanged;
        _grid.LoadingRow += (_, e) => StyleRow(e.Row);
        _grid.Sorting += OnSorting;
        _grid.SelectionChanged += (_, _) => SyncSelection();
        _grid.CurrentCellChanged += (_, _) => SyncSelection();
        _grid.KeyDown += OnGridKeyDown;
        this.FindControl<TextBox>("WhereBox")!.KeyDown += OnFilterKeyDown;
        this.FindControl<TextBox>("OrderBox")!.KeyDown += OnFilterKeyDown;
        Hook("FilterValue", () => FilterAsync(exclude: false));
        Hook("ExcludeValue", () => FilterAsync(exclude: true));
        Hook("CopyTsv", () => CopyAsync(ExportFormat.Tsv));
        Hook("CopyInsert", () => CopyAsync(ExportFormat.SqlInsert));
        Hook("CopyJson", () => CopyAsync(ExportFormat.Json));
        Hook("PasteRows", PasteAsync);
    }

    private static string PageSizeText(int size) => size == 0 ? Localization.Loc.Instance["Table.AllRows"] : size.ToString("N0", CultureInfo.CurrentCulture);

    private void Hook(string name, Func<Task> action)
    {
        if (_grid.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Name == name) is { } item)
        {
            item.Click += async (_, _) => await action().ConfigureAwait(true);
        }
    }

    protected override async void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_editor is not null)
        {
            _editor.ColumnsChanged -= OnColumnsChanged;
            _editor.Sort.CollectionChanged -= OnSortChanged;
        }

        _editor = DataContext as TableEditorViewModel;
        if (_editor is null)
        {
            return;
        }

        _editor.ColumnsChanged += OnColumnsChanged;
        _editor.Sort.CollectionChanged += OnSortChanged;
        _pageSizes.SelectedIndex = Math.Max(0, TableEditorViewModel.PageSizes.ToList().IndexOf(_editor.PageSize));
        BuildColumns();
        if (_editor.Buffer is null)
        {
            await _editor.ReloadAsync().ConfigureAwait(true);
        }
    }

    private void OnColumnsChanged(object? sender, EventArgs e) => BuildColumns();

    private void OnSortChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateHeaders();

    private void OnPageSizeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_editor is not null && _pageSizes.SelectedIndex >= 0 && TableEditorViewModel.PageSizes[_pageSizes.SelectedIndex] != _editor.PageSize)
        {
            _editor.PageSize = TableEditorViewModel.PageSizes[_pageSizes.SelectedIndex];
            _ = _editor.FirstPageAsync();
        }
    }

    /// <summary>One column per table column; cells show NULL, DEFAULT and SQL expressions distinctly and tint pending edits.</summary>
    private void BuildColumns()
    {
        _grid.Columns.Clear();
        if (_editor is null)
        {
            return;
        }

        foreach (var column in _editor.Columns)
        {
            var ordinal = column.Ordinal;
            var readOnly = _editor.Buffer?.IsReadOnly(ordinal) ?? true;
            _grid.Columns.Add(new DataGridTemplateColumn
            {
                Header = column.Name,
                Tag = column.Name,
                IsReadOnly = readOnly,
                SortMemberPath = column.Name,
                CellTemplate = new FuncDataTemplate<GridRow>((_, _) =>
                {
                    var text = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
                    text.Bind(TextBlock.TextProperty, new MultiBinding
                    {
                        Converter = CellText.Instance,
                        Bindings = { new Binding($"[{ordinal}]"), new Binding($"{nameof(GridRow.Pending)}[{ordinal}]") },
                    });
                    text.BindClass("null", new MultiBinding
                    {
                        Converter = IsNull.Instance,
                        Bindings = { new Binding($"[{ordinal}]"), new Binding($"{nameof(GridRow.Pending)}[{ordinal}]") },
                    }, null!);
                    var border = new Border { Child = text };
                    border.BindClass("changed", new Binding($"{nameof(GridRow.Changed)}[{ordinal}]"), null!);
                    return border;
                }),
                CellEditingTemplate = new FuncDataTemplate<GridRow>((_, _) =>
                {
                    var box = new TextBox { Padding = new Thickness(4, 0), MinHeight = 22, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    box.Bind(TextBox.TextProperty, new Binding($"[{ordinal}]") { Mode = BindingMode.TwoWay, Converter = EditText.Instance, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
                    AutomationProperties.SetName(box, column.Name);
                    return box;
                }),
            });
        }

        UpdateHeaders();
    }

    /// <summary>Headers show the server-side sort: ↑/↓ and the level when sorting by several columns.</summary>
    private void UpdateHeaders()
    {
        if (_editor is null)
        {
            return;
        }

        foreach (var column in _grid.Columns)
        {
            var name = (string)column.Tag!;
            var index = _editor.Sort.ToList().FindIndex(k => k.Column == name);
            column.Header = index < 0
                ? name
                : $"{name} {(_editor.Sort[index].Descending ? "↓" : "↑")}{(_editor.Sort.Count > 1 ? (index + 1).ToString(CultureInfo.InvariantCulture) : string.Empty)}";
        }
    }

    private static void StyleRow(DataGridRow row)
    {
        if (row.DataContext is not GridRow item)
        {
            return;
        }

        void Apply()
        {
            row.Classes.Set("inserted", item.State == RowState.Inserted);
            row.Classes.Set("modified", item.State == RowState.Modified);
            row.Classes.Set("deleted", item.State == RowState.Deleted);
        }

        Apply();
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName == nameof(GridRow.State))
            {
                Apply();
            }
        };
        item.PropertyChanged += handler;
        row.DataContextChanged += (_, _) => item.PropertyChanged -= handler;
    }

    /// <summary>Header click sorts on the server (Shift+click adds a level) instead of sorting the loaded page.</summary>
    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        if (_editor is not null && e.Column.Tag is string name)
        {
            _ = _editor.ToggleSortAsync(name, add: _shiftDown);
        }
    }

    private bool _shiftDown;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        _shiftDown = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        base.OnKeyUp(e);
    }

    private void SyncSelection()
    {
        if (_editor is null)
        {
            return;
        }

        var rows = _grid.SelectedItems.OfType<GridRow>().ToList();
        _editor.SelectedRows = rows;
        var ordinal = _grid.CurrentColumn?.Tag is string name ? _editor.Columns.FirstOrDefault(c => c.Name == name)?.Ordinal ?? -1 : -1;
        _editor.SelectedCells = ordinal < 0 ? [] : [.. rows.Select(r => (r, ordinal))];
        _editor.SelectionChanged();
    }

    private async void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (_editor is null || e.Source is TextBox)
        {
            return; // keys inside a cell editor belong to the editor
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        switch (e.Key)
        {
            case Key.Delete when !ctrl:
                _editor.DeleteRows();
                break;
            case Key.Z when ctrl && shift:
            case Key.Y when ctrl:
                _editor.Redo();
                break;
            case Key.Z when ctrl:
                _editor.Undo();
                break;
            case Key.D when ctrl:
                _editor.DuplicateRows();
                break;
            case Key.N when ctrl && alt:
                _editor.SetNull();
                break;
            case Key.C when ctrl:
                await CopyAsync(ExportFormat.Tsv).ConfigureAwait(true);
                break;
            case Key.V when ctrl:
                await PasteAsync().ConfigureAwait(true);
                break;
            case Key.Enter when ctrl:
                await _editor.SubmitAsync().ConfigureAwait(true);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private async void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _editor is not null)
        {
            e.Handled = true;
            await _editor.ApplyFilterAsync().ConfigureAwait(true);
        }
    }

    private Task FilterAsync(bool exclude)
    {
        if (_editor?.SelectedCells is [var (row, column), ..])
        {
            return _editor.FilterByValueAsync(column, row[column], exclude);
        }

        return Task.CompletedTask;
    }

    private async Task CopyAsync(ExportFormat format)
    {
        if (_editor is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(await _editor.CopyAsync(format, header: format != ExportFormat.Tsv).ConfigureAwait(true)).ConfigureAwait(true);
        }
    }

    private async Task PasteAsync()
    {
        if (_editor is not null && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && await clipboard.TryGetTextAsync().ConfigureAwait(true) is { Length: > 0 } text)
        {
            _editor.Paste(text);
        }
    }

    /// <summary>Cell text: the value, or the pending DEFAULT / SQL expression; NULL shows as "NULL".</summary>
    private sealed class CellText : IMultiValueConverter
    {
        public static readonly CellText Instance = new();

        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            values.Count > 1 && values[1] is string pending ? pending : Text(values.Count > 0 ? values[0] : null, culture);

        internal static string Text(object? value, CultureInfo culture) => value switch
        {
            null or UnsetValueType => "NULL",
            byte[] bytes => "0x" + System.Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 64))),
            IFormattable f => f.ToString(null, culture),
            _ => value.ToString() ?? string.Empty,
        };
    }

    /// <summary>Text shown in the cell editor: empty for NULL; what is typed is staged as text for the server to convert.</summary>
    private sealed class EditText : IValueConverter
    {
        public static readonly EditText Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null ? string.Empty : CellText.Text(value, CultureInfo.InvariantCulture);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
    }

    /// <summary>NULL, DEFAULT and SQL expressions are shown muted and italic.</summary>
    private sealed class IsNull : IMultiValueConverter
    {
        public static readonly IsNull Instance = new();

        public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            (values.Count > 1 && values[1] is string) || values.Count == 0 || values[0] is null or UnsetValueType;
    }
}
