using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Export;

/// <summary>Writes rows to a stream in any <see cref="ExportFormat"/>, streaming them one at a time.</summary>
public static class RowExporter
{
    /// <summary>Exports rows. <paramref name="dialect"/> is needed for SQL output (quoting and literals).</summary>
    public static async Task<long> WriteAsync(Stream output, IReadOnlyList<ColumnInfo> columns, IAsyncEnumerable<object?[]> rows, ExportOptions options, SqlDialect? dialect = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);
        var selected = options.Columns ?? [.. Enumerable.Range(0, columns.Count)];
        var limited = Limit(rows.WithCancellation(cancellationToken).ConfigureAwait(false), options.MaxRows);
        if (options.Format == ExportFormat.Xlsx)
        {
            return await WriteXlsxAsync(output, columns, selected, limited, options).ConfigureAwait(false);
        }

        if (options.ByteOrderMark)
        {
            // The configured encoding may omit its preamble (UTF8Encoding(false)); the code page's default one has it.
            await output.WriteAsync(Encoding.GetEncoding(options.Encoding.CodePage).GetPreamble(), cancellationToken).ConfigureAwait(false);
        }

        await using var writer = new StreamWriter(output, options.Encoding, 65536, leaveOpen: true) { NewLine = options.LineEnding };
        var count = options.Format switch
        {
            ExportFormat.Csv or ExportFormat.Tsv or ExportFormat.Dsv => await WriteDelimitedAsync(writer, columns, selected, limited, options).ConfigureAwait(false),
            ExportFormat.Json or ExportFormat.JsonLines => await WriteJsonAsync(writer, columns, selected, limited, options).ConfigureAwait(false),
            ExportFormat.Markdown => await WriteMarkdownAsync(writer, columns, selected, limited, options).ConfigureAwait(false),
            ExportFormat.Html => await WriteHtmlAsync(writer, columns, selected, limited, options).ConfigureAwait(false),
            ExportFormat.Xml => await WriteXmlAsync(writer, columns, selected, limited, options).ConfigureAwait(false),
            ExportFormat.Dude => await TableDataFile.WriteAsync(writer, columns, selected, limited).ConfigureAwait(false),
            ExportFormat.SqlInsert => await WriteInsertsAsync(writer, columns, selected, limited, options, dialect ?? throw new ArgumentNullException(nameof(dialect), "SQL export needs a dialect.")).ConfigureAwait(false),
            _ => await WriteTextAsync(writer, columns, selected, limited, options).ConfigureAwait(false),
        };
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return count;
    }

    /// <summary>Exports to a string (clipboard copies).</summary>
    public static async Task<string> ToTextAsync(IReadOnlyList<ColumnInfo> columns, IEnumerable<object?[]> rows, ExportOptions options, SqlDialect? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);
        using var buffer = new MemoryStream();
        await WriteAsync(buffer, columns, rows.ToAsyncEnumerable(), options with { ByteOrderMark = false }, dialect).ConfigureAwait(false);
        return options.Encoding.GetString(buffer.ToArray());
    }

    /// <summary>The first <paramref name="max"/> rows (all when 0); the caller's token already travels with <paramref name="rows"/>.</summary>
    private static async IAsyncEnumerable<object?[]> Limit(ConfiguredCancelableAsyncEnumerable<object?[]> rows, long max)
    {
        long count = 0;
        await foreach (var row in rows)
        {
            if (max > 0 && count++ >= max)
            {
                yield break;
            }

            yield return row;
        }
    }

    private static async Task<long> WriteDelimitedAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        var delimiter = options.Format == ExportFormat.Tsv ? "\t" : options.Delimiter;
        if (options.Header)
        {
            await writer.WriteLineAsync(string.Join(delimiter, selected.Select(i => Field(columns[i].Name, false, delimiter, options)))).ConfigureAwait(false);
        }

        long count = 0;
        await foreach (var row in rows.ConfigureAwait(false))
        {
            await writer.WriteLineAsync(string.Join(delimiter, selected.Select(i => Field(ValueText.Format(row[i], options), ValueText.IsNumber(row[i]), delimiter, options)))).ConfigureAwait(false);
            count++;
        }

        return count;
    }

    /// <summary>One delimited field with RFC 4180 quoting (doubled quotes inside).</summary>
    internal static string Field(string? text, bool number, string delimiter, ExportOptions options)
    {
        if (text is null)
        {
            return options.NullText;
        }

        var quote = options.Quoting switch
        {
            QuoteMode.Always => true,
            QuoteMode.Strings => !number,
            QuoteMode.Never => false,
            _ => text.Contains(delimiter, StringComparison.Ordinal) || text.Contains(options.Quote) || text.Contains('\n') || text.Contains('\r') || text.Length == 0 && options.NullText.Length == 0,
        };
        var q = options.Quote.ToString();
        return quote ? q + text.Replace(q, q + q, StringComparison.Ordinal) + q : text;
    }

    private static async Task<long> WriteJsonAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        var lines = options.Format == ExportFormat.JsonLines;
        var settings = new JsonWriterOptions { Indented = options.Pretty && !lines, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        long count = 0;
        if (!lines)
        {
            await writer.WriteAsync("[").ConfigureAwait(false);
        }

        await foreach (var row in rows.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, settings))
            {
                json.WriteStartObject();
                foreach (var i in selected)
                {
                    WriteJsonValue(json, columns[i].Name, row[i], options);
                }

                json.WriteEndObject();
            }

            var text = Encoding.UTF8.GetString(buffer.ToArray());
            if (lines)
            {
                await writer.WriteLineAsync(text).ConfigureAwait(false);
            }
            else
            {
                await writer.WriteAsync((count == 0 ? string.Empty : ",") + (options.Pretty ? options.LineEnding + "  " + text.Replace("\n", options.LineEnding + "  ", StringComparison.Ordinal) : text)).ConfigureAwait(false);
            }

            count++;
        }

        if (!lines)
        {
            await writer.WriteLineAsync(options.Pretty && count > 0 ? options.LineEnding + "]" : "]").ConfigureAwait(false);
        }

        return count;
    }

    private static void WriteJsonValue(Utf8JsonWriter json, string name, object? value, ExportOptions options)
    {
        switch (value)
        {
            case null or DBNull:
                json.WriteNull(name);
                break;
            case bool b:
                json.WriteBoolean(name, b);
                break;
            case decimal m:
                json.WriteNumber(name, m);
                break;
            case double d when double.IsFinite(d):
                json.WriteNumber(name, d);
                break;
            case float f when float.IsFinite(f):
                json.WriteNumber(name, f);
                break;
            case sbyte or byte or short or ushort or int or uint or long:
                json.WriteNumber(name, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong u:
                json.WriteNumber(name, u);
                break;
            default:
                json.WriteString(name, ValueText.Format(value, options));
                break;
        }
    }

    private static async Task<long> WriteMarkdownAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", "<br>", StringComparison.Ordinal);
        await writer.WriteLineAsync("| " + string.Join(" | ", selected.Select(i => Cell(columns[i].Name))) + " |").ConfigureAwait(false);
        await writer.WriteLineAsync("|" + string.Concat(selected.Select(i => Numeric(columns[i]) ? "---:|" : "---|"))).ConfigureAwait(false);
        long count = 0;
        await foreach (var row in rows.ConfigureAwait(false))
        {
            await writer.WriteLineAsync("| " + string.Join(" | ", selected.Select(i => Cell(ValueText.Format(row[i], options) ?? options.NullText))) + " |").ConfigureAwait(false);
            count++;
        }

        return count;
    }

    private static async Task<long> WriteHtmlAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        var title = WebUtility.HtmlEncode(options.TableName);
        await writer.WriteLineAsync($"<!DOCTYPE html>{options.LineEnding}<html><head><meta charset=\"utf-8\"><title>{title}</title>").ConfigureAwait(false);
        await writer.WriteLineAsync("<style>table{border-collapse:collapse;font-family:sans-serif}th,td{border:1px solid #ccc;padding:4px 8px}th{background:#f3f3f3}td.n{text-align:right}td.null{color:#999}</style></head><body>").ConfigureAwait(false);
        await writer.WriteLineAsync($"<table>{options.LineEnding}<thead><tr>{string.Concat(selected.Select(i => $"<th>{WebUtility.HtmlEncode(columns[i].Name)}</th>"))}</tr></thead>{options.LineEnding}<tbody>").ConfigureAwait(false);
        long count = 0;
        await foreach (var row in rows.ConfigureAwait(false))
        {
            var cells = selected.Select(i => row[i] is null ? $"<td class=\"null\">{WebUtility.HtmlEncode(options.NullText)}</td>"
                : ValueText.IsNumber(row[i]) ? $"<td class=\"n\">{WebUtility.HtmlEncode(ValueText.Format(row[i], options))}</td>"
                : $"<td>{WebUtility.HtmlEncode(ValueText.Format(row[i], options))}</td>");
            await writer.WriteLineAsync("<tr>" + string.Concat(cells) + "</tr>").ConfigureAwait(false);
            count++;
        }

        await writer.WriteLineAsync("</tbody></table></body></html>").ConfigureAwait(false);
        return count;
    }

    private static async Task<long> WriteXmlAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        var settings = new XmlWriterSettings { Async = true, Indent = options.Pretty, NewLineChars = options.LineEnding, Encoding = options.Encoding, CloseOutput = false };
        await using var xml = XmlWriter.Create(writer, settings);
        await xml.WriteStartDocumentAsync().ConfigureAwait(false);
        await xml.WriteStartElementAsync(null, XmlConvert.EncodeLocalName(options.TableName), null).ConfigureAwait(false);
        long count = 0;
        await foreach (var row in rows.ConfigureAwait(false))
        {
            await xml.WriteStartElementAsync(null, "row", null).ConfigureAwait(false);
            foreach (var i in selected)
            {
                await xml.WriteStartElementAsync(null, XmlConvert.EncodeLocalName(columns[i].Name), null).ConfigureAwait(false);
                if (row[i] is null)
                {
                    await xml.WriteAttributeStringAsync("xsi", "nil", "http://www.w3.org/2001/XMLSchema-instance", "true").ConfigureAwait(false);
                }
                else
                {
                    await xml.WriteStringAsync(ValueText.Format(row[i], options)).ConfigureAwait(false);
                }

                await xml.WriteEndElementAsync().ConfigureAwait(false);
            }

            await xml.WriteEndElementAsync().ConfigureAwait(false);
            count++;
        }

        await xml.WriteEndElementAsync().ConfigureAwait(false);
        await xml.WriteEndDocumentAsync().ConfigureAwait(false);
        await xml.FlushAsync().ConfigureAwait(false);
        await writer.WriteLineAsync().ConfigureAwait(false);
        return count;
    }

    private static async Task<long> WriteInsertsAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options, SqlDialect dialect)
    {
        var parts = options.TableName.Split('.', 2);
        var table = parts.Length == 2 ? dialect.Qualify(parts[0], parts[1]) : dialect.QuoteIfNeeded(options.TableName);
        var head = $"INSERT INTO {table} ({dialect.ColumnList(selected.Select(i => columns[i].Name))}) VALUES";
        var batch = new List<string>();
        long count = 0;
        async Task Flush()
        {
            if (batch.Count == 0)
            {
                return;
            }

            await writer.WriteLineAsync(batch.Count == 1 ? $"{head} {batch[0]};" : $"{head}{options.LineEnding}    {string.Join("," + options.LineEnding + "    ", batch)};").ConfigureAwait(false);
            batch.Clear();
        }

        await foreach (var row in rows.ConfigureAwait(false))
        {
            batch.Add("(" + string.Join(", ", selected.Select(i => dialect.Literal(row[i] is TruncatedValue t ? t.Preview : row[i] is UnreadableValue u ? u.Text : row[i]))) + ")");
            count++;
            if (batch.Count >= Math.Max(1, options.RowsPerInsert))
            {
                await Flush().ConfigureAwait(false);
            }
        }

        await Flush().ConfigureAwait(false);
        return count;
    }

    private static async Task<long> WriteTextAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        // Aligned columns need every width first, so plain text buffers the rows.
        var buffered = new List<string[]>();
        await foreach (var row in rows.ConfigureAwait(false))
        {
            buffered.Add([.. selected.Select(i => (ValueText.Format(row[i], options) ?? options.NullText).Replace("\n", " ", StringComparison.Ordinal))]);
        }

        var widths = selected.Select((c, k) => Math.Max(columns[c].Name.Length, buffered.Count == 0 ? 0 : buffered.Max(r => r[k].Length))).ToArray();
        var numeric = selected.Select(i => Numeric(columns[i])).ToArray();
        string Line(IReadOnlyList<string> cells) => string.Join(" | ", cells.Select((cell, k) => numeric[k] ? cell.PadLeft(widths[k]) : cell.PadRight(widths[k]))).TrimEnd();
        if (options.Header)
        {
            await writer.WriteLineAsync(Line([.. selected.Select(i => columns[i].Name)])).ConfigureAwait(false);
            await writer.WriteLineAsync(string.Join("-+-", widths.Select(w => new string('-', w)))).ConfigureAwait(false);
        }

        foreach (var row in buffered)
        {
            await writer.WriteLineAsync(Line(row)).ConfigureAwait(false);
        }

        return buffered.Count;
    }

    /// <summary>Numbers are right-aligned in text and Markdown output.</summary>
    private static bool Numeric(ColumnInfo column) => column.ClrType != typeof(bool) && column.ClrType != typeof(char) && (column.ClrType.IsPrimitive || column.ClrType == typeof(decimal));

    /// <summary>Streams rows into an XLSX workbook with one sheet: header in bold, numbers as numbers, dates as dates.</summary>
    private static async Task<long> WriteXlsxAsync(Stream output, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows, ExportOptions options)
    {
        // OpenXML needs a seekable stream; buffer when the target is not.
        var target = output.CanSeek ? output : new MemoryStream();
        long count = 0;
        using (var document = SpreadsheetDocument.Create(target, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var styles = workbook.AddNewPart<WorkbookStylesPart>();
            styles.Stylesheet = Styles(options.NumberFormat);
            var told = new HashSet<ExcelLimit>();
            void Tell(ExcelLimit limit)
            {
                if (told.Add(limit))
                {
                    options.ExcelLimitReached?.Invoke(limit);
                }
            }

            if (selected.Count > options.ExcelMaxColumns)
            {
                Tell(ExcelLimit.Columns);
                selected = [.. selected.Take(options.ExcelMaxColumns)];
            }

            var room = options.ExcelMaxRows - (options.Header ? 1 : 0);
            var sheetPart = workbook.AddNewPart<WorksheetPart>();
            using (var writer = OpenXmlWriter.Create(sheetPart))
            {
                writer.WriteStartElement(new Worksheet());
                writer.WriteStartElement(new SheetData());
                if (options.Header)
                {
                    writer.WriteStartElement(new Row());
                    foreach (var i in selected)
                    {
                        writer.WriteElement(new Cell { DataType = CellValues.InlineString, StyleIndex = 1, InlineString = new InlineString(new Text(columns[i].Name)) });
                    }

                    writer.WriteEndElement();
                }

                await foreach (var row in rows.ConfigureAwait(false))
                {
                    if (count == room)
                    {
                        Tell(ExcelLimit.Rows);
                        break;
                    }

                    writer.WriteStartElement(new Row());
                    foreach (var i in selected)
                    {
                        writer.WriteElement(XlsxCell(row[i], options, Tell));
                    }

                    writer.WriteEndElement();
                    count++;
                }

                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            var sheetName = new string([.. options.TableName.Where(c => !"[]:*?/\\".Contains(c, StringComparison.Ordinal))]);
            workbook.Workbook.AppendChild(new Sheets(new Sheet { Id = workbook.GetIdOfPart(sheetPart), SheetId = 1, Name = sheetName.Length == 0 ? "data" : sheetName[..Math.Min(31, sheetName.Length)] }));
        }

        if (target != output)
        {
            target.Position = 0;
            await target.CopyToAsync(output).ConfigureAwait(false);
            await target.DisposeAsync().ConfigureAwait(false);
        }

        return count;
    }

    private static Cell XlsxCell(object? value, ExportOptions options, Action<ExcelLimit> tell) => value switch
    {
        null or DBNull => new Cell(),
        bool b => new Cell { DataType = CellValues.Boolean, CellValue = new CellValue(b) },
        DateTime dt => new Cell { StyleIndex = 2, CellValue = new CellValue(dt.ToOADate().ToString(CultureInfo.InvariantCulture)) },
        DateTimeOffset dto => new Cell { StyleIndex = 2, CellValue = new CellValue(dto.UtcDateTime.ToOADate().ToString(CultureInfo.InvariantCulture)) },
        DateOnly d => new Cell { StyleIndex = 2, CellValue = new CellValue(d.ToDateTime(TimeOnly.MinValue).ToOADate().ToString(CultureInfo.InvariantCulture)) },
        _ when ValueText.IsNumber(value) && !(value is double dbl && !double.IsFinite(dbl)) && !(value is float flt && !float.IsFinite(flt)) =>
            new Cell { DataType = CellValues.Number, StyleIndex = options.NumberFormat is null ? null : 3U, CellValue = new CellValue(Convert.ToString(value, CultureInfo.InvariantCulture)!) },
        _ => new Cell { DataType = CellValues.InlineString, InlineString = new InlineString(new Text(CellText(ValueText.Format(value, options)!, options, tell)) { Space = SpaceProcessingModeValues.Preserve }) },
    };

    /// <summary>Text as long as an Excel cell holds (cut, and told, when longer).</summary>
    private static string CellText(string text, ExportOptions options, Action<ExcelLimit> tell)
    {
        if (text.Length <= options.ExcelMaxCellText)
        {
            return text;
        }

        tell(ExcelLimit.CellText);
        return text[..options.ExcelMaxCellText];
    }

    /// <summary>Plain, bold header, date and time, and (with a number format) numbers in that format.</summary>
    private static Stylesheet Styles(string? numberFormat)
    {
        var sheet = new Stylesheet();
        if (numberFormat is not null)
        {
            sheet.NumberingFormats = new NumberingFormats(new NumberingFormat { NumberFormatId = 164, FormatCode = numberFormat });
        }

        sheet.Fonts = new Fonts(new Font(), new Font(new Bold()));
        sheet.Fills = new Fills(new Fill(new PatternFill { PatternType = PatternValues.None }), new Fill(new PatternFill { PatternType = PatternValues.Gray125 }));
        sheet.Borders = new Borders(new Border());
        sheet.CellFormats = new CellFormats(
            new CellFormat(),
            new CellFormat { FontId = 1, ApplyFont = true },
            new CellFormat { NumberFormatId = 22, ApplyNumberFormat = true },
            new CellFormat { NumberFormatId = 164, ApplyNumberFormat = true });
        return sheet;
    }
}
