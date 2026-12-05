using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Dude.App.ViewModels;

namespace Dude.App.Controls;

/// <summary>A read-only grid showing a <see cref="TextTable"/>: one column per column of the table, whatever the query.</summary>
public sealed class TextTableGrid : DataGrid
{
    public static readonly StyledProperty<TextTable?> TableProperty = AvaloniaProperty.Register<TextTableGrid, TextTable?>(nameof(Table));

    /// <summary>Where the selected rows go (the view model's list of selected rows).</summary>
    public static readonly StyledProperty<IList?> SelectedRowsProperty = AvaloniaProperty.Register<TextTableGrid, IList?>(nameof(SelectedRows));

    public TextTableGrid()
    {
        IsReadOnly = true;
        AutoGenerateColumns = false;
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        SelectionMode = DataGridSelectionMode.Extended;
        SelectionChanged += (_, _) =>
        {
            if (SelectedRows is { } rows)
            {
                rows.Clear();
                foreach (var item in SelectedItems)
                {
                    rows.Add(item);
                }
            }
        };
    }

    protected override Type StyleKeyOverride => typeof(DataGrid);

    public TextTable? Table
    {
        get => GetValue(TableProperty);
        set => SetValue(TableProperty, value);
    }

    public IList? SelectedRows
    {
        get => GetValue(SelectedRowsProperty);
        set => SetValue(SelectedRowsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TableProperty)
        {
            var table = Table ?? TextTable.Empty;
            Columns.Clear();
            for (var i = 0; i < table.Columns.Count; i++)
            {
                Columns.Add(new DataGridTextColumn { Header = table.Columns[i], Binding = new Binding($"[{i}]") });
            }

            ItemsSource = table.Rows;
        }
    }
}
