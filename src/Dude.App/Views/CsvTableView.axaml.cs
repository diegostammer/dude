using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>A CSV file as an editable table.</summary>
public sealed partial class CsvTableView : UserControl
{
    private readonly DataGrid _grid;
    private CsvTableViewModel? _csv;

    public CsvTableView()
    {
        AvaloniaXamlLoader.Load(this);
        _grid = this.FindControl<DataGrid>("Grid")!;
        _grid.SelectionChanged += (_, _) => _csv!.SelectedRows = [.. _grid.SelectedItems.OfType<CsvRow>()];
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_csv is not null)
        {
            _csv.ColumnsChanged -= OnColumnsChanged;
        }

        _csv = DataContext as CsvTableViewModel;
        if (_csv is not null)
        {
            _csv.ColumnsChanged += OnColumnsChanged;
            OnColumnsChanged(this, EventArgs.Empty);
        }
    }

    private void OnColumnsChanged(object? sender, EventArgs e)
    {
        _grid.Columns.Clear();
        for (var i = 0; i < _csv!.Columns.Count; i++)
        {
            _grid.Columns.Add(new DataGridTextColumn { Header = _csv.Columns[i], Binding = new Binding($"[{i}]") { Mode = BindingMode.TwoWay } });
        }
    }
}
