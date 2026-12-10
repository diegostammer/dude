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
    /// <param name="choices">Values offered in a drop-down (booleans, enum labels); null for free typing.</param>
    /// <param name="look">Text colour and alignment by the column's type (grid appearance settings), or null.</param>
    /// <param name="suggestions">Values offered while typing (the column's other loaded values), or null.</param>
    /// <param name="maxLength">Characters shown before the text is cut off with "…" (0 shows all; editing shows the whole value).</param>
    /// <param name="wrap">The text wraps within the column's width and the row grows to show it.</param>
    public static DataGridTemplateColumn Column(ColumnInfo column, bool readOnly, string? header = null, IReadOnlyList<string>? choices = null, CellLook? look = null,
        Func<IEnumerable<string>>? suggestions = null, int maxLength = 0, bool wrap = false)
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
                var text = new TextBlock
                {
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Margin = new Thickness(6, wrap ? 2 : 0),
                    TextTrimming = wrap ? Avalonia.Media.TextTrimming.None : Avalonia.Media.TextTrimming.CharacterEllipsis,
                    TextWrapping = wrap ? Avalonia.Media.TextWrapping.Wrap : Avalonia.Media.TextWrapping.NoWrap,
                };
                text.Bind(TextBlock.TextProperty, new Binding($"{nameof(GridRow.Display)}[{ordinal}]") { Converter = maxLength > 0 ? Cut(maxLength) : null });
                text.BindClass("null", new Binding($"{nameof(GridRow.Muted)}[{ordinal}]"), null!);
                if (look is not null)
                {
                    text.Foreground = look.Foreground;
                    text.TextAlignment = look.Alignment;
                }

                var border = new Border { Child = text };
                border.BindClass("changed", new Binding($"{nameof(GridRow.Changed)}[{ordinal}]"), null!);
                border.Bind(Border.BackgroundProperty, new Binding($"{nameof(GridRow.Backgrounds)}[{ordinal}]") { Converter = BrushOf });
                border.Bind(ToolTip.TipProperty, new Binding($"{nameof(GridRow.Tips)}[{ordinal}]"));
                return border;
            }),
            CellEditingTemplate = new FuncDataTemplate<GridRow>((_, _) => Editor(column, choices, suggestions)),
        };
    }

    /// <summary>The height of grid rows: fixed, or as tall as their wrapped text when a column wraps.</summary>
    public static double RowHeight(bool wraps) => wraps ? double.NaN : 24;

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
            row.Classes.Set("band", item.Band);
            row.Classes.Set("odd", item.Odd);
            row.Classes.Set("highlighted", item.Highlighted);
        }

        Apply();
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName is nameof(GridRow.State) or nameof(GridRow.Band) or nameof(GridRow.Odd) or nameof(GridRow.Highlighted))
            {
                Apply();
            }
        };
        item.PropertyChanged += handler;
        row.DataContextChanged += (_, _) => item.PropertyChanged -= handler;
    }

    /// <summary>Text cut off after <paramref name="maxLength"/> characters with "…".</summary>
    internal static FuncValueConverter<string?, string?> Cut(int maxLength) =>
        new(text => text is { } shown && shown.Length > maxLength ? string.Concat(shown.AsSpan(0, maxLength), "…") : text);

    /// <summary>A heatmap colour (#AARRGGBB) as a brush; no colour leaves the cell transparent.</summary>
    private static readonly FuncValueConverter<string?, IBrush?> BrushOf = new(hex => hex is null ? null : Brush.Parse(hex));

    /// <summary>Text shown in the cell editor: empty for NULL; what is typed is staged as text for the server to convert.</summary>
    /// <summary>
    /// The editor of a cell, by the column's type: a drop-down of the allowed values (with NULL), a date picker, a
    /// number box, or a text box. Every editor stages text that the server converts to the column's type.
    /// </summary>
    internal static Control Editor(ColumnInfo column, IReadOnlyList<string>? choices, Func<IEnumerable<string>>? suggestions = null)
    {
        var value = $"[{column.Ordinal}]";
        Control editor;
        if (choices is not null)
        {
            var combo = new ComboBox { ItemsSource = choices.Append(Null).ToList(), MinHeight = 22, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            combo.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedItemProperty, new Binding(value) { Mode = BindingMode.TwoWay, Converter = ChoiceText.Instance });
            editor = combo;
        }
        else if (column.ClrType == typeof(DateTime) || column.ClrType == typeof(DateOnly))
        {
            var picker = new CalendarDatePicker { MinHeight = 22, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, SelectedDateFormat = CalendarDatePickerFormat.Custom, CustomDateFormatString = "yyyy-MM-dd" };
            picker.Bind(CalendarDatePicker.SelectedDateProperty, new Binding(value) { Mode = BindingMode.TwoWay, Converter = DateValue.Instance });
            editor = picker;
        }
        else if (NumberTypes.Contains(column.ClrType))
        {
            var number = new NumericUpDown { MinHeight = 22, ShowButtonSpinner = false, FormatString = "G29", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
            number.Bind(NumericUpDown.ValueProperty, new Binding(value) { Mode = BindingMode.TwoWay, Converter = NumberValue.Instance });
            editor = number;
        }
        else if (suggestions is not null)
        {
            var complete = new AutoCompleteBox
            {
                MinHeight = 22,
                MinimumPrefixLength = 1,
                FilterMode = AutoCompleteFilterMode.StartsWith,
                ItemsSource = suggestions().ToList(),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            };
            complete.Bind(AutoCompleteBox.TextProperty, new Binding(value) { Mode = BindingMode.TwoWay, Converter = EditText.Instance, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            complete.TemplateApplied += (_, e) =>
            {
                // The grid focuses the editor it shows; typing goes to the box's text field.
                var text = e.NameScope.Find<TextBox>("PART_TextBox")!;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    text.Focus();
                    text.SelectAll();
                });
            };
            editor = complete;
        }
        else
        {
            var box = new TextBox { Padding = new Thickness(4, 0), MinHeight = 22, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center };
            box.Bind(TextBox.TextProperty, new Binding(value) { Mode = BindingMode.TwoWay, Converter = EditText.Instance, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            editor = box;
        }

        AutomationProperties.SetName(editor, column.Name);
        return editor;
    }

    /// <summary>How a column's cells look by its type: a colour (numbers, dates, booleans) and right alignment of numbers.</summary>
    internal sealed record CellLook(IBrush? Foreground, TextAlignment Alignment);

    /// <summary>The look of a column under the appearance settings, or null when none applies.</summary>
    internal static CellLook? LookOf(ColumnInfo column, Core.Settings.DataEditorSettings settings)
    {
        var number = NumberTypes.Contains(column.ClrType);
        IBrush? colour = !settings.ColorByType ? null
            : number ? Brushes.SteelBlue
            : column.ClrType == typeof(DateTime) || column.ClrType == typeof(DateOnly) || column.ClrType == typeof(DateTimeOffset) || column.ClrType == typeof(TimeSpan) ? Brushes.MediumPurple
            : column.ClrType == typeof(bool) ? Brushes.DarkOrange
            : null;
        var alignment = number && settings.RightAlignNumbers ? TextAlignment.Right : TextAlignment.Left;
        return colour is null && alignment == TextAlignment.Left ? null : new CellLook(colour, alignment);
    }

    private const string Null = "NULL";

    private static readonly HashSet<Type> NumberTypes = [typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(decimal), typeof(double), typeof(float)];

    /// <summary>A drop-down entry: the value as text, NULL for null; choosing NULL stages NULL.</summary>
    internal sealed class ChoiceText : IValueConverter
    {
        public static readonly ChoiceText Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            null => Null,
            bool b => b ? "true" : "false",
            _ => GridRow.Text(value, CultureInfo.InvariantCulture),
        };

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value as string == Null ? null : value;
    }

    /// <summary>A date for the picker; a picked date is staged as ISO text.</summary>
    internal sealed class DateValue : IValueConverter
    {
        public static readonly DateValue Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            DateTime d => d,
            DateOnly d => d.ToDateTime(TimeOnly.MinValue),
            _ => null,
        };

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is DateTime d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    /// <summary>A number for the number box; a typed number is staged as invariant text.</summary>
    internal sealed class NumberValue : IValueConverter
    {
        public static readonly NumberValue Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Tools.Grid.ValueDisplay.Number(value);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is decimal d ? d.ToString(CultureInfo.InvariantCulture) : null;
    }

    private sealed class EditText : IValueConverter
    {
        public static readonly EditText Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null ? string.Empty : GridRow.Text(value, CultureInfo.InvariantCulture);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value;
    }
}
