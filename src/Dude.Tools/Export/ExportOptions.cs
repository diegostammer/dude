using System.Globalization;
using System.Text;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Export;

/// <summary>File and clipboard formats for rows.</summary>
public enum ExportFormat
{
    Csv,
    Tsv,

    /// <summary>Delimiter-separated values with a custom delimiter.</summary>
    Dsv,
    Json,

    /// <summary>One JSON object per line.</summary>
    JsonLines,
    Markdown,
    Html,
    Xml,

    /// <summary>INSERT statements.</summary>
    SqlInsert,

    /// <summary>Plain text in aligned columns.</summary>
    Text,
    Xlsx,

    /// <summary>DUDE's own table data file: typed values, read back by the import (see <see cref="TableDataFile"/>).</summary>
    Dude,
}

/// <summary>When to quote a delimited field.</summary>
public enum QuoteMode
{
    /// <summary>Only fields containing the delimiter, a quote or a line break (RFC 4180).</summary>
    WhenNeeded,

    /// <summary>Every field.</summary>
    Always,

    /// <summary>Every non-numeric field.</summary>
    Strings,

    Never,
}

/// <summary>How binary values are written.</summary>
public enum BinaryFormat
{
    Hex,
    Base64,
}

/// <summary>Options shared by every exporter; each format uses those that apply to it.</summary>
public sealed record ExportOptions
{
    public ExportFormat Format { get; init; } = ExportFormat.Csv;

    public string Delimiter { get; init; } = ",";

    public char Quote { get; init; } = '"';

    public QuoteMode Quoting { get; init; } = QuoteMode.WhenNeeded;

    public bool Header { get; init; } = true;

    /// <summary>Text written for NULL in text formats.</summary>
    public string NullText { get; init; } = string.Empty;

    public string LineEnding { get; init; } = "\n";

    /// <summary>Write a byte-order mark at the start of text files (Excel needs one for UTF-8 CSV).</summary>
    public bool ByteOrderMark { get; init; }

    public Encoding Encoding { get; init; } = new UTF8Encoding(false);

    /// <summary>Format for date-time values (null: ISO 8601).</summary>
    public string? DateTimeFormat { get; init; }

    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;

    public BinaryFormat Binary { get; init; } = BinaryFormat.Hex;

    /// <summary>Indent JSON and XML.</summary>
    public bool Pretty { get; init; } = true;

    /// <summary>Table name for INSERT statements, the HTML title and the XML element names.</summary>
    public string TableName { get; init; } = "data";

    /// <summary>Rows per INSERT statement (1 writes one statement per row).</summary>
    public int RowsPerInsert { get; init; } = 1;

    /// <summary>Columns to write, by ordinal; null writes all.</summary>
    public IReadOnlyList<int>? Columns { get; init; }

    /// <summary>Stop after this many rows (0 = all).</summary>
    public long MaxRows { get; init; }

    /// <summary>Excel's number format of numeric cells (e.g. "#,##0.00"); null keeps Excel's General format.</summary>
    public string? NumberFormat { get; init; }

    /// <summary>Told once per limit of Excel's that the data goes past (the extra rows, columns or characters are left out).</summary>
    public Action<ExcelLimit>? ExcelLimitReached { get; init; }

    /// <summary>Rows an Excel sheet holds, the header included.</summary>
    internal int ExcelMaxRows { get; init; } = 1_048_576;

    /// <summary>Columns an Excel sheet holds.</summary>
    internal int ExcelMaxColumns { get; init; } = 16_384;

    /// <summary>Characters an Excel cell holds.</summary>
    internal int ExcelMaxCellText { get; init; } = 32_767;

    public static ExportOptions For(ExportFormat format) => format switch
    {
        ExportFormat.Tsv => new ExportOptions { Format = format, Delimiter = "\t" },
        _ => new ExportOptions { Format = format },
    };
}

/// <summary>A limit of Excel's sheets that an export went past.</summary>
public enum ExcelLimit
{
    /// <summary>More rows than a sheet holds: the rest were left out.</summary>
    Rows,

    /// <summary>More columns than a sheet holds: the rest were left out.</summary>
    Columns,

    /// <summary>A value longer than a cell holds: it was cut.</summary>
    CellText,
}

/// <summary>Turns cell values into text the same way everywhere (export files, clipboard copies).</summary>
public static class ValueText
{
    public static string? Format(object? value, ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return value switch
        {
            null or DBNull => null,
            string s => s,
            bool b => b ? "true" : "false",
            byte[] bytes => options.Binary == BinaryFormat.Base64 ? Convert.ToBase64String(bytes) : "\\x" + Convert.ToHexString(bytes),
            DateTime dt => options.DateTimeFormat is { } f ? dt.ToString(f, options.Culture) : dt.ToString(dt.TimeOfDay == TimeSpan.Zero && dt.Kind == DateTimeKind.Unspecified ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            DateTimeOffset dto => options.DateTimeFormat is { } f ? dto.ToString(f, options.Culture) : dto.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            TruncatedValue truncated => Format(truncated.Preview, options),
            IFormattable formattable => formattable.ToString(null, options.Culture),
            System.Collections.IEnumerable list => "{" + string.Join(",", list.Cast<object?>().Select(v => Format(v, options) ?? "NULL")) + "}",
            _ => value.ToString(),
        };
    }

    /// <summary>True for values a spreadsheet or JSON writer should keep as numbers.</summary>
    public static bool IsNumber(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;
}
