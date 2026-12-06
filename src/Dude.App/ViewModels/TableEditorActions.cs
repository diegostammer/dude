using System.Globalization;
using System.Text;
using Dude.App.Localization;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Export;

namespace Dude.App.ViewModels;

/// <summary>Cell actions of the data editor: open and save values, read long values in full, more filters.</summary>
public sealed partial class TableEditorViewModel
{
    /// <summary>Opens a link or a file with the system's default application (set by the view).</summary>
    public Func<string, Task<bool>>? Launch { get; set; }

    /// <summary>Folder of the files written to open values and grids in other applications.</summary>
    internal static string OpenFolder => Path.Combine(Path.GetTempPath(), "dude-open");

    /// <summary>A web or mail link (opened as is rather than written to a file).</summary>
    internal static bool IsLink(string text) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "ftp";

    /// <summary>The file extension a value is best opened with: pictures by their bytes, HTML, XML, JSON or text.</summary>
    internal static string ExtensionOf(object value)
    {
        if (value is byte[] bytes)
        {
            return bytes.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47]) ? ".png"
                : bytes.AsSpan().StartsWith((byte[])[0xFF, 0xD8]) ? ".jpg"
                : bytes.AsSpan().StartsWith("GIF8"u8) ? ".gif"
                : ".bin";
        }

        var text = GridRow.Text(value, CultureInfo.InvariantCulture).TrimStart();
        return text.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ? ".html"
            : text.StartsWith('<') ? ".xml"
            : text.StartsWith('{') || text.StartsWith('[') ? ".json"
            : ".txt";
    }

    private (GridRow Row, int Column, object Value)? CurrentValue =>
        CurrentRow is { } row && CurrentColumn is { } column && Masked(row.Row.Values)[column] is { } value ? (row, column, value) : null;

    private string CurrentColumnName => Columns.First(c => c.Ordinal == CurrentColumn).Name;

    private static async Task WriteValueAsync(string path, object value)
    {
        if (value is byte[] bytes)
        {
            await File.WriteAllBytesAsync(path, bytes).ConfigureAwait(true);
        }
        else
        {
            await File.WriteAllTextAsync(path, GridRow.Text(value, CultureInfo.InvariantCulture), Encoding.UTF8).ConfigureAwait(true);
        }
    }

    private static string TempFile(string name)
    {
        Directory.CreateDirectory(OpenFolder);
        return Path.Combine(OpenFolder, string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)));
    }

    /// <summary>
    /// Opens the current value with the system: a link in the browser, a path to an existing file with its
    /// application, anything else written to a file (picture, HTML, XML, JSON or text) and opened.
    /// </summary>
    public async Task OpenValueAsync()
    {
        if (CurrentValue is not { } current || Launch is null)
        {
            return;
        }

        var text = current.Value as string;
        var target = text is not null && (IsLink(text) || File.Exists(text.Trim())) ? text.Trim() : TempFile(CurrentColumnName + ExtensionOf(current.Value));
        if (target != text?.Trim())
        {
            await WriteValueAsync(target, current.Value).ConfigureAwait(true);
        }

        await Launch(target).ConfigureAwait(true);
    }

    /// <summary>
    /// Opens the current spatial value (or the row's latitude and longitude) in the online map of the data editor
    /// settings; says so when the cell holds no point.
    /// </summary>
    public async Task OpenOnlineMapAsync()
    {
        if (Launch is null || CurrentRow is not { } row || CurrentColumn is not { } column)
        {
            return;
        }

        var template = _services.Settings.Current.DataEditor.MapUrl;
        var values = Masked(row.Row.Values);
        var url = Tools.Values.GeoColumns.MapUrl(template, values[column])
            ?? (Tools.Values.GeoColumns.LatitudeLongitude(VisibleColumns) is var (latitude, longitude)
                ? Tools.Values.GeoColumns.MapUrl(template, Tools.Values.GeoColumns.Point(values[latitude], values[longitude]) is { } point ? new[] { point } : null)
                : null);
        if (url is null)
        {
            Status = Loc.Instance["Table.MapNothing"];
            return;
        }

        await Launch(url).ConfigureAwait(true);
    }

    /// <summary>
    /// Loads the records of a CSV file the user picks as new rows (staged, submitted like any other change): a header
    /// naming the table's columns maps the fields, else they fill the columns in order.
    /// </summary>
    public async Task LoadCsvAsync()
    {
        if (!Guard() || PickFile is null
            || await PickFile(new FileChoice(Loc.Instance["Table.LoadCsv"], false, string.Empty, ["*.csv", "*.tsv", "*.txt", "*"])).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var rows = Buffer!.CsvRows(await File.ReadAllTextAsync(path).ConfigureAwait(true));
        Buffer.AddRows(rows);
        Status = Loc.Instance.Format("Table.CsvLoaded", rows.Count, Path.GetFileName(path));
        StatusIsError = false;
    }

    /// <summary>Saves the current value to a file the user picks (bytes as they are, anything else as text).</summary>
    public async Task SaveValueAsync()
    {
        if (CurrentValue is { } current && PickFile is not null
            && await PickFile(new FileChoice(Loc.Instance["Table.SaveValue"], true, CurrentColumnName + ExtensionOf(current.Value), ["*" + ExtensionOf(current.Value), "*"])).ConfigureAwait(true) is { } path)
        {
            await WriteValueAsync(path, current.Value).ConfigureAwait(true);
        }
    }

    /// <summary>Saves the selected rows (or all shown rows) as aligned text to a file the user picks.</summary>
    public async Task SaveSelectionTextAsync()
    {
        if (PickFile is not null && await PickFile(new FileChoice(Loc.Instance["Table.SaveText"], true, Table.Name + ".txt", ["*.txt"])).ConfigureAwait(true) is { } path)
        {
            await File.WriteAllTextAsync(path, await CopyAsync(ExportFormat.Text).ConfigureAwait(true), Encoding.UTF8).ConfigureAwait(true);
        }
    }

    /// <summary>Writes the shown rows as CSV (for a spreadsheet) or HTML (for a browser) and opens the file.</summary>
    public async Task OpenRowsInAsync(ExportFormat format)
    {
        if (Launch is null)
        {
            return;
        }

        var path = TempFile(Table.Name + (format == ExportFormat.Html ? ".html" : ".csv"));
        var text = await RowExporter.ToTextAsync(Buffer?.Columns ?? [], Rows.Select(r => Masked(r.Row.Values)), ExportOptions.For(format) with
        {
            Columns = [.. VisibleColumns.Select(c => c.Ordinal)],
        }, Dialect).ConfigureAwait(true);
        await File.WriteAllTextAsync(path, text, Encoding.UTF8).ConfigureAwait(true);
        await Launch(path).ConfigureAwait(true);
    }

    /// <summary>Raised with an XML editor of the current cell's value.</summary>
    public event EventHandler<XmlEditorViewModel>? XmlEditorRequested;

    /// <summary>
    /// Opens the current cell's value in the XML editor, checked against the column's XML schema collection on SQL
    /// Server; what the editor applies goes back to the cell (unless the column cannot be edited or the value was cut).
    /// </summary>
    public async Task OpenXmlEditorAsync()
    {
        if (CurrentRow is not { } row || CurrentColumn is not { } column)
        {
            return;
        }

        var value = Masked(row.Row.Values)[column];
        var name = CurrentColumnName;
        var schemas = Source.DriverId == "sqlserver" ? await XmlSchemaCollectionAsync(name).ConfigureAwait(true) : [];
        Action<string>? apply = CanEdit && !Buffer!.IsReadOnly(column) && !IsMasked(column) && value is not TruncatedValue ? xml => SetCell(row, column, xml) : null;
        XmlEditorRequested?.Invoke(this, new XmlEditorViewModel($"{Title} · {name}", value is null ? string.Empty : GridRow.Text(value, CultureInfo.InvariantCulture), schemas, apply));
    }

    /// <summary>The XML schema collection a SQL Server xml column is typed with (none for untyped xml and other types).</summary>
    private async Task<IReadOnlyList<XmlSchemaSource>> XmlSchemaCollectionAsync(string column)
    {
        var sql = "SELECT x.name, XML_SCHEMA_NAMESPACE(SCHEMA_NAME(x.schema_id), x.name) FROM sys.columns AS c "
            + "JOIN sys.xml_schema_collections AS x ON x.xml_collection_id = c.xml_collection_id "
            + $"WHERE c.object_id = OBJECT_ID({Dialect.StringLiteral(Table.ToSql(Dialect))}) AND c.name = {Dialect.StringLiteral(column)}";
        var schemas = new List<XmlSchemaSource>();
        if (await TryConnectAsync().ConfigureAwait(true) is { } connection)
        {
            await foreach (var e in connection.Session.ExecuteAsync(sql).ConfigureAwait(true))
            {
                if (e is RowsChunk chunk)
                {
                    schemas.AddRange(chunk.Rows.Select(r => new XmlSchemaSource((string)r[0]!, GridRow.Text(r[1], CultureInfo.InvariantCulture))));
                }
            }
        }

        return schemas;
    }

    /// <summary>Reads a value that was cut at the length limit again, in full, by the row's key.</summary>
    public async Task LoadFullValueAsync()
    {
        if (CurrentValue is not { Value: TruncatedValue } current || Buffer!.KeyCondition(current.Row.Row, Dialect) is not { } where
            || await TryConnectAsync().ConfigureAwait(true) is not { } connection)
        {
            return;
        }

        var sql = $"SELECT {Dialect.QuoteIfNeeded(CurrentColumnName)} FROM {Table.ToSql(Dialect)} WHERE {where}";
        await foreach (var e in connection.Session.ExecuteAsync(sql).ConfigureAwait(true))
        {
            if (e is RowsChunk { Rows: [var values, ..] })
            {
                Buffer.Fill(current.Row.Row, current.Column, values[0]);
            }
        }
    }

    // ---- More filters ------------------------------------------------------------------------------

    /// <summary>Filters the current column with an operator: "IS NULL", "IS NOT NULL", or a comparison with the current value.</summary>
    public Task FilterCompareAsync(string op)
    {
        if (CurrentColumn is not { } column)
        {
            return Task.CompletedTask;
        }

        var value = CurrentRow!.Row.Values[column]; // a current column comes with its row
        var local = op switch
        {
            "IS NULL" => "NULL",
            "IS NOT NULL" => "!NULL",
            _ => op + GridRow.Text(value, CultureInfo.CurrentCulture),
        };
        if ((value is not null || op.StartsWith("IS", StringComparison.Ordinal)) && FilterLocally(column, local))
        {
            return Task.CompletedTask;
        }

        var name = Dialect.QuoteIfNeeded(CurrentColumnName);
        return op.StartsWith("IS", StringComparison.Ordinal)
            ? AddFilterAsync($"{name} {op}")
            : value is not null ? AddFilterAsync($"{name} {op} {Dialect.Literal(value)}") : Task.CompletedTask;
    }

    /// <summary>Keeps rows whose current column holds one of the values on the clipboard (one per line, tab or comma).</summary>
    public async Task FilterPastedValuesAsync()
    {
        if (CurrentColumn is { } column && !IsVirtual(column) && ReadClipboard is not null && await ReadClipboard().ConfigureAwait(true) is { } text
            && text.Split(['\r', '\n', '\t', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } values)
        {
            await AddFilterAsync(TableDataSql.In(CurrentColumnName, values, Dialect)).ConfigureAwait(true);
        }
    }

    /// <summary>Offers the column's loaded values to pick from (typing narrows them) and filters by the chosen one.</summary>
    public async Task PickFilterValueAsync()
    {
        if (CurrentColumn is not { } column)
        {
            return;
        }

        var values = Rows.Select(r => r.Row.Values[column]).Where(v => v is not null).Select(v => GridRow.Text(v, CultureInfo.InvariantCulture)).Distinct().Order().ToList();
        if (await Ask("Table.PickValuePrompt", string.Empty, typed => values.Where(v => v.Contains(typed, StringComparison.OrdinalIgnoreCase))).ConfigureAwait(true) is { Length: > 0 } value)
        {
            await FilterByValueAsync(column, value).ConfigureAwait(true);
        }
    }
}
