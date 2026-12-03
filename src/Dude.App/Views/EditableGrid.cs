using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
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
