using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The details pane: a list whose columns follow the chosen properties; double-click opens a row.</summary>
public sealed partial class ExplorerDetailsView : UserControl
{
    private readonly DataGrid _grid;
    private ExplorerDetailsViewModel? _details;

    public ExplorerDetailsView()
    {
        AvaloniaXamlLoader.Load(this);
        _grid = this.FindControl<DataGrid>("Grid")!;
        _grid.SelectionChanged += (_, _) =>
        {
            if (_details is not null)
            {
                _details.SelectedRows = [.. _grid.SelectedItems.OfType<DetailRow>()];
            }
        };
        _grid.DoubleTapped += (_, _) =>
        {
            if (_details is not null && _grid.SelectedItem is DetailRow row)
            {
                _ = _details.OpenAsync(row);
            }
        };
        DataContextChanged += (_, _) =>
        {
            if (_details is not null)
            {
                _details.ColumnsChanged -= OnColumnsChanged;
            }

            _details = DataContext as ExplorerDetailsViewModel;
            if (_details is not null)
            {
                _details.ColumnsChanged += OnColumnsChanged;
                BuildColumns();
            }
        };
    }

    private void OnColumnsChanged(object? sender, EventArgs e) => BuildColumns();

    /// <summary>The name, then each property column the user chose, in the order chosen.</summary>
    private void BuildColumns()
    {
        _grid.Columns.Clear();
        _grid.Columns.Add(Text(Localization.Loc.Instance["Details.Column.Name"], nameof(DetailRow.Name), "Name"));
        foreach (var column in _details!.Columns.Where(c => c.IsShown))
        {
            _grid.Columns.Add(column.Key switch
            {
                "Rows" => Text(column.Title, nameof(DetailRow.Rows), column.Key, row => ExplorerDetailsViewModel.RowsText(row.Rows)),
                "Size" => Text(column.Title, nameof(DetailRow.Size), column.Key, row => ExplorerDetailsViewModel.SizeText(row.Size)),
                _ => Text(column.Title, column.Key, column.Key),
            });
        }

        if (_details.Search.Trim().Length > 0)
        {
            _grid.Columns.Add(Text(Localization.Loc.Instance["Details.Column.Path"], nameof(DetailRow.Path), "Path"));
        }
    }

    /// <summary>A text column sorted by the row's own value (numbers as numbers) and shown as text.</summary>
    private static DataGridTextColumn Text(string header, string path, string key, Func<DetailRow, string>? shown = null) => new()
    {
        Header = header,
        Tag = key,
        SortMemberPath = path,
        Binding = shown is null ? new Binding(path) : new Binding(".") { Converter = new Avalonia.Data.Converters.FuncValueConverter<DetailRow, string>(r => r is null ? string.Empty : shown(r)) },
    };
}
