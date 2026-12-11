using System.Globalization;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Dude.Tools.Import;

/// <summary>Rows read from a file: column names and string (or typed, for XLSX) values.</summary>
public sealed record TabularData(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows);

/// <summary>How to read delimited text.</summary>
public sealed record CsvReadOptions
{
    /// <summary>Field delimiter; null detects it from the first lines (comma, semicolon, tab or pipe).</summary>
    public char? Delimiter { get; init; }

    public char Quote { get; init; } = '"';

    /// <summary>Escape character inside quoted fields besides a doubled quote (e.g. backslash); null for none.</summary>
    public char? Escape { get; init; }

    public bool Header { get; init; } = true;

    /// <summary>Lines to skip before the header (titles, comments).</summary>
    public int SkipLines { get; init; }

    /// <summary>Field text read as NULL (e.g. "", "NULL", "\N").</summary>
    public IReadOnlyList<string> NullValues { get; init; } = ["", "\\N"];

    public bool TrimFields { get; init; }

    public Encoding Encoding { get; init; } = Encoding.UTF8;
}

/// <summary>Readers for the file formats DUDE imports.</summary>
public static class TabularReaders
{
    private static readonly char[] Candidates = [',', ';', '\t', '|'];

    /// <summary>The delimiter that splits the first lines into the most equal, largest number of fields.</summary>
    public static char DetectDelimiter(string sample, char quote = '"')
    {
        ArgumentNullException.ThrowIfNull(sample);
        var lines = sample.Split('\n').Where(l => l.Trim().Length > 0).Take(10).ToList();
        return Candidates
            .Select(c => (Delimiter: c, Counts: lines.Select(l => Fields(l, c, quote, null).Count).ToList()))
            .Where(c => c.Counts.Count > 0 && c.Counts[0] > 1)
            .OrderByDescending(c => c.Counts.Distinct().Count() == 1)
            .ThenByDescending(c => c.Counts[0])
            .Select(c => c.Delimiter)
            .DefaultIfEmpty(',')
            .First();
    }

    public static TabularData ReadCsv(string text, CsvReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        options ??= new CsvReadOptions();
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text[1..];
        }

        var delimiter = options.Delimiter ?? DetectDelimiter(string.Join('\n', text.Split('\n').Skip(options.SkipLines).Take(10)), options.Quote);
        var records = Records(text, delimiter, options).Skip(options.SkipLines).ToList();
        if (records.Count == 0)
        {
            return new TabularData([], []);
        }

        var width = records.Max(r => r.Count);
        var columns = options.Header
            ? [.. records[0].Select((name, i) => string.IsNullOrWhiteSpace(name) ? $"column{i + 1}" : name.Trim()).Concat(Enumerable.Range(records[0].Count + 1, width - records[0].Count).Select(i => $"column{i}"))]
            : Enumerable.Range(1, width).Select(i => $"column{i}").ToList();
        var rows = records.Skip(options.Header ? 1 : 0)
            .Select(record => Enumerable.Range(0, columns.Count).Select(i => i < record.Count ? Value(record[i], options) : null).ToArray())
            .ToList();
        return new TabularData(columns, rows);
    }

    public static TabularData ReadCsv(Stream stream, CsvReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= new CsvReadOptions();
        using var reader = new StreamReader(stream, options.Encoding, detectEncodingFromByteOrderMarks: true);
        return ReadCsv(reader.ReadToEnd(), options);
    }

    private static object? Value(string field, CsvReadOptions options)
    {
        var text = options.TrimFields ? field.Trim() : field;
        return options.NullValues.Contains(text) ? null : text;
    }

    /// <summary>Splits text into records, honouring quoted fields that contain delimiters and line breaks.</summary>
    private static IEnumerable<List<string>> Records(string text, char delimiter, CsvReadOptions options)
    {
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var fieldStarted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (options.Escape is { } escape && c == escape && escape != options.Quote && i + 1 < text.Length)
                {
                    field.Append(text[++i]);
                }
                else if (c == options.Quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == options.Quote)
                    {
                        field.Append(c);
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == options.Quote && (!fieldStarted || field.ToString().Trim().Length == 0))
            {
                // Spaces before an opening quote are tolerated (and dropped).
                field.Clear();
                quoted = true;
                fieldStarted = true;
            }
            else if (c == delimiter)
            {
                record.Add(field.ToString());
                field.Clear();
                fieldStarted = false;
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                record.Add(field.ToString());
                yield return record;
                record = [];
                field.Clear();
                fieldStarted = false;
            }
            else
            {
                field.Append(c);
                fieldStarted = true;
            }
        }

        if (field.Length > 0 || record.Count > 0 || fieldStarted)
        {
            record.Add(field.ToString());
            yield return record;
        }
    }

    private static List<string> Fields(string line, char delimiter, char quote, char? escape) =>
        Records(line, delimiter, new CsvReadOptions { Quote = quote, Escape = escape }).First();

    /// <summary>A JSON array of objects, or JSON Lines (one object per line). Columns are the union of all keys, in first-seen order.</summary>
    public static TabularData ReadJson(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart();
        var objects = new List<JsonElement>();
        if (trimmed.StartsWith('['))
        {
            using var document = JsonDocument.Parse(text);
            objects.AddRange(document.RootElement.EnumerateArray().Select(e => e.Clone()));
        }
        else
        {
            foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                using var document = JsonDocument.Parse(line);
                objects.Add(document.RootElement.Clone());
            }
        }

        var columns = new List<string>();
        foreach (var property in objects.Where(o => o.ValueKind == JsonValueKind.Object).SelectMany(o => o.EnumerateObject()))
        {
            if (!columns.Contains(property.Name))
            {
                columns.Add(property.Name);
            }
        }

        var rows = objects.Where(o => o.ValueKind == JsonValueKind.Object)
            .Select(o => columns.Select(c => o.TryGetProperty(c, out var value) ? JsonValue(value) : null).ToArray())
            .ToList();
        return new TabularData(columns, rows);
    }

    private static object? JsonValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.TryGetInt64(out var l) ? l : value.GetDecimal(),
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(), // objects and arrays stay as JSON text (for json/jsonb columns)
    };

    /// <summary>
    /// A Markdown (pipe) table: the first row names the columns, the |---| line under it is skipped, cells are trimmed,
    /// escaped pipes (\|) stay in the value and empty cells read as NULL.
    /// </summary>
    public static TabularData ReadMarkdown(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        static List<string?> Cells(string line)
        {
            var body = line.Trim();
            body = body.StartsWith('|') ? body[1..] : body;
            body = body.EndsWith('|') && !body.EndsWith("\\|", StringComparison.Ordinal) ? body[..^1] : body;
            var cells = new List<string?>();
            var cell = new StringBuilder();
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] == '\\' && i + 1 < body.Length && body[i + 1] == '|')
                {
                    cell.Append('|');
                    i++;
                }
                else if (body[i] == '|')
                {
                    cells.Add(cell.ToString().Trim());
                    cell.Clear();
                }
                else
                {
                    cell.Append(body[i]);
                }
            }

            cells.Add(cell.ToString().Trim());
            return [.. cells.Select(c => c!.Length == 0 ? null : c)];
        }

        static bool IsRule(string line) => line.Trim().Trim('|').Split('|').All(c => c.Trim().Length > 0 && c.Trim().All(ch => ch is '-' or ':'));
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0)
        {
            return new TabularData([], []);
        }

        var columns = Cells(lines[0]).Select((name, i) => name ?? "column" + (i + 1).ToString(CultureInfo.InvariantCulture)).ToList();
        var rows = lines.Skip(1).Where(l => !IsRule(l))
            .Select(l => Cells(l))
            .Select(cells => columns.Select((_, i) => i < cells.Count ? (object?)cells[i] : null).ToArray())
            .ToList();
        return new TabularData(columns, rows);
    }

    /// <summary>
    /// Text pasted from the clipboard, read as what it looks like: JSON (an array or lines of objects), a Markdown table
    /// (lines starting with a pipe), or delimited text whose delimiter is detected (tab from spreadsheets, comma, ...).
    /// </summary>
    public static TabularData ReadPasted(string text, bool header = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            return ReadJson(text);
        }

        return trimmed.StartsWith('|') ? ReadMarkdown(text) : ReadCsv(text, new CsvReadOptions { Header = header });
    }

    /// <summary>
    /// Fixed-width text: each line is cut at the 0-based <paramref name="starts"/> (the first column starts at the first
    /// of them); values are trimmed and empty ones read as NULL. With <paramref name="header"/>, the first line names the columns.
    /// </summary>
    public static TabularData ReadFixedWidth(string text, IReadOnlyList<int> starts, bool header = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(starts);
        if (starts.Count == 0)
        {
            throw new ArgumentException("At least one column start is needed.", nameof(starts));
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => l.Trim().Length > 0).ToList();
        string?[] Cut(string line) => starts.Select((start, i) =>
        {
            var end = i + 1 < starts.Count ? Math.Min(starts[i + 1], line.Length) : line.Length;
            var value = start < line.Length ? line[start..Math.Max(start, end)].Trim() : string.Empty;
            return value.Length == 0 ? null : value;
        }).ToArray();
        var columns = header && lines.Count > 0
            ? Cut(lines[0]).Select((name, i) => name ?? "column" + (i + 1).ToString(CultureInfo.InvariantCulture)).ToList()
            : starts.Select((_, i) => "column" + (i + 1).ToString(CultureInfo.InvariantCulture)).ToList();
        var rows = lines.Skip(header ? 1 : 0).Select(l => Cut(l).Cast<object?>().ToArray()).ToList();
        return new TabularData(columns, rows);
    }

    /// <summary>
    /// XML whose root holds one element per row; a row's child elements (or, without children, its attributes) are its
    /// columns. Columns are the union of all names, in first-seen order; an empty element reads as NULL.
    /// </summary>
    public static TabularData ReadXml(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var root = System.Xml.Linq.XDocument.Parse(text).Root!;
        var records = root.Elements().Select(row => row.HasElements
            ? row.Elements().Select(e => (Name: e.Name.LocalName, Value: e.IsEmpty || e.Value.Length == 0 ? null : e.Value)).ToList()
            : row.Attributes().Select(a => (Name: a.Name.LocalName, Value: (string?)a.Value)).ToList()).ToList();
        var columns = new List<string>();
        foreach (var (name, _) in records.SelectMany(r => r).Where(f => !columns.Contains(f.Name)))
        {
            columns.Add(name);
        }

        var rows = records.Select(r => columns.Select(c => (object?)r.FirstOrDefault(f => f.Name == c).Value).ToArray()).ToList();
        return new TabularData(columns, rows);
    }

    /// <summary>Reads one sheet of an XLSX workbook (the first, or <paramref name="sheetName"/>).</summary>
    public static TabularData ReadXlsx(Stream stream, string? sheetName = null, bool header = true)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var document = SpreadsheetDocument.Open(stream, false);
        var workbook = document.WorkbookPart ?? throw new FormatException("The file has no workbook.");
        var sheets = workbook.Workbook!.Sheets?.Elements<Sheet>().ToList() ?? [];
        var sheet = (sheetName is null ? sheets.FirstOrDefault() : sheets.FirstOrDefault(s => string.Equals(s.Name?.Value, sheetName, StringComparison.OrdinalIgnoreCase)))
            ?? throw new FormatException(sheetName is null ? "The workbook has no sheets." : $"No sheet named '{sheetName}'.");
        var part = (WorksheetPart)workbook.GetPartById(sheet.Id!.Value!);
        var shared = workbook.SharedStringTablePart?.SharedStringTable!.Elements<SharedStringItem>().Select(s => s.InnerText).ToList() ?? [];
        var dateStyles = DateStyles(workbook);
        var grid = new List<object?[]>();
        foreach (var row in part.Worksheet!.Descendants<Row>())
        {
            var cells = new List<object?>();
            foreach (var cell in row.Elements<Cell>())
            {
                var column = ColumnIndex(cell.CellReference?.Value) ?? cells.Count;
                while (cells.Count < column)
                {
                    cells.Add(null);
                }

                cells.Add(CellValue(cell, shared, dateStyles));
            }

            grid.Add([.. cells]);
        }

        if (grid.Count == 0)
        {
            return new TabularData([], []);
        }

        var width = grid.Max(r => r.Length);
        var columns = header
            ? Enumerable.Range(0, width).Select(i => i < grid[0].Length && grid[0][i] is { } name && name.ToString()!.Trim().Length > 0 ? name.ToString()!.Trim() : $"column{i + 1}").ToList()
            : Enumerable.Range(1, width).Select(i => $"column{i}").ToList();
        var rows = grid.Skip(header ? 1 : 0).Select(r => Enumerable.Range(0, width).Select(i => i < r.Length ? r[i] : null).ToArray()).ToList();
        return new TabularData(columns, rows);
    }

    /// <summary>Sheet names of a workbook.</summary>
    public static IReadOnlyList<string> XlsxSheets(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var document = SpreadsheetDocument.Open(stream, false);
        return [.. document.WorkbookPart?.Workbook!.Sheets?.Elements<Sheet>().Select(s => s.Name?.Value ?? string.Empty) ?? []];
    }

    private static object? CellValue(Cell cell, List<string> shared, HashSet<uint> dateStyles)
    {
        var raw = cell.CellValue?.Text;
        var type = cell.DataType?.Value;
        if (type == CellValues.InlineString)
        {
            return cell.InlineString?.InnerText;
        }

        if (raw is null)
        {
            return null;
        }

        if (type == CellValues.SharedString)
        {
            return shared[int.Parse(raw, CultureInfo.InvariantCulture)];
        }

        if (type == CellValues.Boolean)
        {
            return raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        if (type == CellValues.String || type == CellValues.Error)
        {
            return raw;
        }

        var number = decimal.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (cell.StyleIndex?.Value is { } style && dateStyles.Contains(style))
        {
            return DateTime.FromOADate((double)number);
        }

        return number == decimal.Truncate(number) && Math.Abs(number) <= long.MaxValue ? (object)(long)number : number;
    }

    /// <summary>Cell formats whose number format is a date or time (built-in ids 14–22 and 45–47, or custom ones with y/m/d/h).</summary>
    private static HashSet<uint> DateStyles(WorkbookPart workbook)
    {
        var result = new HashSet<uint>();
        var stylesheet = workbook.WorkbookStylesPart?.Stylesheet;
        var custom = stylesheet?.NumberingFormats?.Elements<NumberingFormat>()
            .Where(f => f.FormatCode?.Value is { } code && code.Replace("\"", string.Empty, StringComparison.Ordinal).Any(ch => ch is 'y' or 'd' or 'h'))
            .Select(f => f.NumberFormatId!.Value).ToHashSet() ?? [];
        var formats = stylesheet?.CellFormats?.Elements<CellFormat>().ToList() ?? [];
        for (var i = 0; i < formats.Count; i++)
        {
            var id = formats[i].NumberFormatId?.Value ?? 0;
            if (id is >= 14 and <= 22 or >= 45 and <= 47 || custom.Contains(id))
            {
                result.Add((uint)i);
            }
        }

        return result;
    }

    /// <summary>"C7" → 2 (zero-based column).</summary>
    internal static int? ColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return null;
        }

        var index = 0;
        foreach (var c in reference.TakeWhile(char.IsAsciiLetter))
        {
            index = (index * 26) + (char.ToUpperInvariant(c) - 'A' + 1);
        }

        return index - 1;
    }
}
