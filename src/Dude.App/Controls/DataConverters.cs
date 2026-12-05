using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Tools.Values;

namespace Dude.App.Controls;

/// <summary>Converters of the data editor, export and import views.</summary>
public static class DataConverters
{
    /// <summary>An enum value as the user reads it: the "Enum.{Type}.{Value}" string, or a fixed technical name.</summary>
    public static readonly IValueConverter EnumText = new FuncValueConverter<object?, string>(Text);

    /// <summary>Image bytes → picture (SVG drawn as shapes, others decoded); null when they are not a picture.</summary>
    public static readonly IValueConverter BytesToBitmap = new FuncValueConverter<byte[]?, Avalonia.Media.IImage?>(bytes =>
    {
        if (bytes is not { Length: > 0 })
        {
            return null;
        }

        if (SvgImage.IsSvg(bytes))
        {
            return SvgImage.Load(System.Text.Encoding.UTF8.GetString(bytes));
        }

        try
        {
            using var stream = new MemoryStream(bytes);
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    });

    /// <summary>Italics for true (a preview tab's title).</summary>
    public static readonly IValueConverter ItalicWhen = new FuncValueConverter<bool, Avalonia.Media.FontStyle>(v => v ? Avalonia.Media.FontStyle.Italic : Avalonia.Media.FontStyle.Normal);

    /// <summary>True only for true (a nullable flag as a style class).</summary>
    public static readonly IValueConverter IsTrue = new FuncValueConverter<bool?, bool>(v => v == true);

    /// <summary>True only for false.</summary>
    public static readonly IValueConverter IsFalse = new FuncValueConverter<bool?, bool>(v => v == false);

    /// <summary>Auto-refresh seconds → "Off" or "10 s".</summary>
    public static readonly IValueConverter IntervalText = new FuncValueConverter<int, string>(TableEditorViewModel.IntervalText);

    public static string Text(object? value) => value switch
    {
        null => string.Empty,
        _ when Labels.TryGetValue(value, out var label) => label,
        Enum e => Loc.Instance[$"Enum.{e.GetType().Name}.{e}"],
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Fixed labels (format names, examples) that are the same in every language.</summary>
    private static readonly Dictionary<object, string> Labels = new()
    {
        [BinaryEncoding.Utf8] = "UTF-8",
        [BinaryEncoding.Latin1] = "Latin-1",
        [BinaryEncoding.Ascii] = "ASCII",
        [BinaryEncoding.Utf16LittleEndian] = "UTF-16 LE",
        [BinaryEncoding.Utf16BigEndian] = "UTF-16 BE",
        [Tools.Export.BinaryFormat.Hex] = "Hex",
        [ValueView.Hex] = "Hex",
        [Tools.Grid.DisplayFormat.Hex] = "Hex",
        [Tools.Grid.DisplayFormat.Wkt] = "WKT",
        [Tools.Export.BinaryFormat.Base64] = "Base64",
        [ValueView.Json] = "JSON",
        [Tools.Export.ExportFormat.Json] = "JSON",
        [ValueView.Xml] = "XML",
        [Tools.Export.ExportFormat.Xml] = "XML",
        [Tools.Export.ExportFormat.Csv] = "CSV",
        [Tools.Export.ExportFormat.Tsv] = "TSV",
        [Tools.Export.ExportFormat.JsonLines] = "JSON Lines",
        [Tools.Export.ExportFormat.Markdown] = "Markdown",
        [Tools.Export.ExportFormat.Html] = "HTML",
        [Tools.Export.ExportFormat.SqlInsert] = "SQL INSERT",
        [Tools.Export.ExportFormat.Xlsx] = "Excel (XLSX)",
        [Tools.Grid.DisplayFormat.Decimals2] = "1,234.50",
        [Tools.Grid.DisplayFormat.Thousands] = "1,234",
        [Tools.Grid.DisplayFormat.Percent] = "12.5 %",
        [Tools.Grid.DisplayFormat.Check] = "☑ ☐",
    };
}
