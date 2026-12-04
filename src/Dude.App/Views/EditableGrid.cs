using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Dude.App.ViewModels;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;

namespace Dude.App.Views;

/// <summary>
/// Grid pieces shared by the data editor and editable query results: a column whose cells show NULL, DEFAULT and SQL
/// expressions distinctly and tint pending edits, and row colours for new, changed and deleted rows.
/// </summary>
internal static class EditableGrid
{
    /// <param name="header">Shown name when it differs from the column's (a query alias).</param>
    public static DataGridTemplateColumn Column(ColumnInfo column, bool readOnly, string? header = null)
    {
        var ordinal = column.Ordinal;
        return new DataGridTemplateColumn
        {
            Header = header ?? column.Name,
            Tag = column.Name,
            IsReadOnly = readOnly,
            SortMemberPath = column.Name,
            CanUserSort = true,
            MaxWidth = 400, // long text and binary stay readable in the value panel
            CellTemplate = new FuncDataTemplate<GridRow>((_, _) =>
            {
                var text = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Margin = new Thickness(6, 0), TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
                text.Bind(TextBlock.TextProperty, new Binding($"{nameof(GridRow.Display)}[{ordinal}]"));
                text.BindClass("null", new Binding($"{nameof(GridRow.Muted)}[{ordinal}]"), null!);
                var border = new Border { Child = text };
                border.BindClass("changed", new Binding($"{nameof(GridRow.Changed)}[{ordinal}]"), null!);
                border.Bind(Border.BackgroundProperty, new Binding($"{nameof(GridRow.Backgrounds)}[{ordinal}]") { Converter = BrushOf });
                border.Bind(ToolTip.TipProperty, new Binding($"{nameof(GridRow.Tips)}[{ordinal}]"));
                return border;
            }),
            CellEditingTemplate = new FuncDataTemplate<GridRow>((_, _) =>
            {
                var box = new TextBox { Padding = new Thickness(4, 0), MinHeight = 22, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center };
                box.Bind(TextBox.TextProperty, new Binding($"[{ordinal}]") { Mode = BindingMode.TwoWay, Converter = EditText.Instance, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
                AutomationProperties.SetName(box, column.Name);
                return box;
            }),
        };
    }

    /// <summary>Colours a row by its pending state and keeps the colour current.</summary>
    public static void StyleRow(DataGridRow row)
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

    /// <summary>A heatmap colour (#AARRGGBB) as a brush; no colour leaves the cell transparent.</summary>
    private static readonly FuncValueConverter<string?, IBrush?> BrushOf = new(hex => hex is null ? null : Brush.Parse(hex));

    /// <summary>Text shown in the cell editor: empty for NULL; what is typed is staged as text for the server to convert.</summary>
    private sealed class EditText : IValueConverter
    {
        public static readonly EditText Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null ? string.Empty : GridRow.Text(value, CultureInfo.InvariantCulture);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
    }
}
