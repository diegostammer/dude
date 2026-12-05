using System.Globalization;
using System.Text.Json;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.Settings;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Dude.Tools.Import;

namespace Dude.App.Services;

/// <summary>
/// The client commands of scripts that use the export and import tools:
/// <list type="bullet">
/// <item><c>@export {"type":"csv","consumer":{…},"processor":{…}}</c> exports the next statement's results with those settings;</item>
/// <item><c>@export on</c>, <c>@export set Filename="…" Format=…</c>, <c>@export off</c> export every result in between;</item>
/// <item><c>@import on</c>, <c>set ImportSource="…"</c>, <c>parse</c>, <c>target Table="…"</c>, <c>execute</c>, <c>off</c> load a file into a table;</item>
/// <item><c>@copy table SourceTable="…" TargetTable="…" [TargetConnection="…"]</c> copies a table, creating the target.</item>
/// </list>
/// </summary>
public sealed class ToolCommands(AppServices services) : IClientCommands
{
    private ExportPlan? _export;
    private int _exported;
    private ImportSteps? _import;

    public bool Handles(string command) => command.ToLowerInvariant() is "export" or "import" or "copy";

    public async Task<ClientCommandResult> RunAsync(string command, string arguments, ClientCommandContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(context);
        var name = command.ToLowerInvariant();
        try
        {
            return name switch
            {
                "export" => Export(arguments, context),
                "import" => await ImportAsync(arguments, context, cancellationToken).ConfigureAwait(false),
                _ => await CopyAsync(ClientCommandArguments.Parse(arguments), context, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or FormatException or InvalidOperationException
            or JsonException or System.Xml.XmlException or ConnectionException or NotSupportedException or InvalidDataException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException)
        {
            return Failed(Loc.Instance.Format("Script.CommandFailed", name, e.Message));
        }
    }

    public IResultCapture? Capture(string sql)
    {
        if (_export is not { File.Length: > 0 } plan)
        {
            return null;
        }

        if (plan.Once)
        {
            _export = null;
        }

        return new FileCapture(services, plan, () => ++_exported);
    }

    private static ClientCommandResult Done(string message) => new(message);

    private static ClientCommandResult Failed(string message) => new(message, true);

    // ---- @export ----------------------------------------------------------------------------------

    private ClientCommandResult Export(string arguments, ClientCommandContext context)
    {
        if (context.Source is { } source && services.Refusal(Restriction.Export, source) is { } refusal)
        {
            return Failed(refusal);
        }

        if (arguments.TrimStart().StartsWith('{'))
        {
            _export = FromJson(arguments, context.Directory) with { Dialect = context.Dialect };
            _exported = 0;
            return Done(Loc.Instance.Format("Script.ExportNext", _export.File));
        }

        var args = ClientCommandArguments.Parse(arguments);
        switch (args.Words.FirstOrDefault()?.ToLowerInvariant())
        {
            case "on":
                _export = new ExportPlan(context.Directory) { Dialect = context.Dialect };
                return Done(Loc.Instance["Script.ExportOn"]);
            case "off":
                _export = null;
                return Done(Loc.Instance["Script.ExportOff"]);
            case "set" when _export is { Once: false } plan:
                _export = Set(plan, args, context.Directory);
                _exported = 0;
                return Done(Loc.Instance.Format("Script.ExportSet", _export.File ?? "…", _export.Options.Format));
            case "set":
                return Failed(Loc.Instance.Format("Script.CommandNeeds", "@export set", "@export on"));
            default:
                return Failed(Loc.Instance.Format("Script.CommandUnknown", "export", arguments.Trim()));
        }
    }

    /// <summary>DbVisualizer's <c>@export set</c> names: Filename, Format, AppendFile, CsvColumnDelimiter, CsvIncludeColumnHeader, NullText, Encoding.</summary>
    private static ExportPlan Set(ExportPlan plan, ClientCommandArguments args, string directory)
    {
        var file = args["Filename"] is { } name ? Path.GetFullPath(Path.Combine(directory, name)) : plan.File;
        // An explicit Format stays; otherwise the file's extension says.
        var format = args["Format"] is { } given ? FormatNamed(given) : file is null || plan.FormatGiven ? plan.Options.Format : FormatOfFile(file, plan.Options.Format);
        var options = plan.Options with
        {
            Format = format,
            Delimiter = args["CsvColumnDelimiter"] is { } delimiter ? Unescape(delimiter) : format == ExportFormat.Tsv ? "\t" : plan.Options.Delimiter,
            Header = args.Flag("CsvIncludeColumnHeader", plan.Options.Header),
            NullText = args["NullText"] ?? plan.Options.NullText,
            Encoding = args["Encoding"] is { } encoding ? ExportSettings.EncodingNamed(encoding) : plan.Options.Encoding,
        };
        return plan with { File = file, Options = options, Append = args.Flag("AppendFile", plan.Append), FormatGiven = plan.FormatGiven || args["Format"] is not null };
    }

    /// <summary>DBeaver's JSON: type, consumer (outputFolder, outputFilePattern, outputEncoding, outputEncodingBOM) and processor (extension, delimiter, header, nullString, quoteChar).</summary>
    private static ExportPlan FromJson(string json, string directory)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        string? Text(string section, string name) =>
            root.TryGetProperty(section, out var part) && part.ValueKind == JsonValueKind.Object && part.TryGetProperty(name, out var value)
                ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
                : null;
        var format = root.TryGetProperty("type", out var type) ? FormatNamed(type.GetString() ?? "csv") : ExportFormat.Csv;
        var extension = Text("processor", "extension") is { } ext ? "." + ext.TrimStart('.') : ExportSettings.Extension(format);
        var folder = Path.GetFullPath(Path.Combine(directory, Text("consumer", "outputFolder") ?? "."));
        var pattern = Text("consumer", "outputFilePattern") ?? "${table}_${timestamp}";
        var options = ExportOptions.For(format) with
        {
            Delimiter = Text("processor", "delimiter") is { } delimiter ? Unescape(delimiter) : ExportOptions.For(format).Delimiter,
            Header = Text("processor", "header") is not { } header || !string.Equals(header, "none", StringComparison.OrdinalIgnoreCase),
            NullText = Text("processor", "nullString") ?? string.Empty,
            Quote = Text("processor", "quoteChar") is { Length: 1 } quote ? quote[0] : '"',
            Encoding = ExportSettings.EncodingNamed(Text("consumer", "outputEncoding")),
            ByteOrderMark = Text("consumer", "outputEncodingBOM") == "true",
        };
        return new ExportPlan(directory) { File = Path.Join(folder, pattern + extension), Options = options, Once = true };
    }

    private static string Unescape(string text) => text.Replace("\\t", "\t", StringComparison.Ordinal);

    /// <summary>A format by the names DBeaver and DbVisualizer use (csv, excel/xlsx, json, html, xml, sql, txt, markdown…).</summary>
    internal static ExportFormat FormatNamed(string name) =>
        Formats.TryGetValue(name.Trim(), out var format) ? format : throw new FormatException(Loc.Instance.Format("Script.UnknownFormat", name));

    private static readonly Dictionary<string, ExportFormat> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        ["csv"] = ExportFormat.Csv,
        ["tsv"] = ExportFormat.Tsv,
        ["json"] = ExportFormat.Json,
        ["jsonl"] = ExportFormat.JsonLines,
        ["jsonlines"] = ExportFormat.JsonLines,
        ["markdown"] = ExportFormat.Markdown,
        ["markdown.table"] = ExportFormat.Markdown,
        ["md"] = ExportFormat.Markdown,
        ["html"] = ExportFormat.Html,
        ["xml"] = ExportFormat.Xml,
        ["sql"] = ExportFormat.SqlInsert,
        ["txt"] = ExportFormat.Text,
        ["text"] = ExportFormat.Text,
        ["xlsx"] = ExportFormat.Xlsx,
        ["excel"] = ExportFormat.Xlsx,
        ["xls"] = ExportFormat.Xlsx,
    };

    private static ExportFormat FormatOfFile(string file, ExportFormat fallback) =>
        Enum.GetValues<ExportFormat>().Where(f => f != ExportFormat.Dsv).FirstOrDefault(f => string.Equals(ExportSettings.Extension(f), Path.GetExtension(file), StringComparison.OrdinalIgnoreCase), fallback);

    /// <summary>Where exported results go: a file (with ${table}, ${timestamp}, ${date} variables) and the format's options.</summary>
    internal sealed record ExportPlan(string Directory)
    {
        public string? File { get; init; }

        public SqlDialect? Dialect { get; init; }

        public ExportOptions Options { get; init; } = ExportOptions.For(ExportFormat.Csv);

        /// <summary>Only the next statement (DBeaver's JSON form).</summary>
        public bool Once { get; init; }

        /// <summary>The format was named (so a file name's extension does not change it).</summary>
        public bool FormatGiven { get; init; }

        /// <summary>Every result set is added to the one file instead of numbered files.</summary>
        public bool Append { get; init; }
    }

    /// <summary>Writes the result sets of one statement to files as they arrive.</summary>
    private sealed class FileCapture(AppServices services, ExportPlan plan, Func<int> next) : IResultCapture
    {
        private System.Threading.Channels.Channel<object?[]>? _rows;
        private Task<long>? _writer;
        private FileStream? _stream;
        private string? _file;
        private string? _refusal;

        public void Start(IReadOnlyList<ColumnInfo> columns)
        {
            var count = next();
            var now = DateTime.Now;
            var table = columns.FirstOrDefault(c => c.Source is not null)?.Source!.Table ?? "export";
            var file = ExportSettings.ExpandVariables(plan.File!, new Dictionary<string, string>
            {
                ["table"] = table,
                ["timestamp"] = now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture),
                ["date"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });
            _file = count == 1 || plan.Append ? file : Path.Join(Path.GetDirectoryName(file), $"{Path.GetFileNameWithoutExtension(file)}-{count}{Path.GetExtension(file)}");
            _refusal = services.Settings.Policy.CheckExport(_file) is { } refused ? Loc.Instance.Format("Export.Refused." + refused, string.Join(", ", services.Settings.Policy.ExportDirectories)) : null;
            if (_refusal is not null)
            {
                return;
            }

            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            _rows = System.Threading.Channels.Channel.CreateUnbounded<object?[]>();
            _stream = new FileStream(_file, plan.Append ? FileMode.Append : FileMode.Create, FileAccess.Write);
            _writer = RowExporter.WriteAsync(_stream, columns, _rows.Reader.ReadAllAsync(), plan.Options, plan.Dialect);
        }

        public void Add(IReadOnlyList<object?[]> rows)
        {
            foreach (var row in rows)
            {
                _rows?.Writer.TryWrite(row);
            }
        }

        public async Task<string> FinishAsync(CancellationToken cancellationToken)
        {
            if (_refusal is { } refusal)
            {
                return refusal;
            }

            _rows!.Writer.TryComplete();
            var written = await _writer!.ConfigureAwait(false);
            await _stream!.DisposeAsync().ConfigureAwait(false);
            return Loc.Instance.Format("Console.WrittenToFile", written, _file);
        }
    }

    // ---- @import ----------------------------------------------------------------------------------

    private sealed class ImportSteps
    {
        public ClientCommandArguments? Settings { get; set; }

        public TabularData? Data { get; set; }

        public ImportPlan? Plan { get; set; }
    }

    private async Task<ClientCommandResult> ImportAsync(string arguments, ClientCommandContext context, CancellationToken cancellationToken)
    {
        if (context.Source is { } source && services.Refusal(Restriction.Import, source) is { } refusal)
        {
            return Failed(refusal);
        }

        var args = ClientCommandArguments.Parse(arguments);
        var step = args.Words.FirstOrDefault()?.ToLowerInvariant();
        switch (step)
        {
            case "on":
                _import = new ImportSteps();
                return Done(Loc.Instance["Script.ImportOn"]);
            case "off":
                _import = null;
                return Done(Loc.Instance["Script.ImportOff"]);
            case "set" or "parse" or "target" or "execute" when _import is null:
                return Failed(Loc.Instance.Format("Script.CommandNeeds", "@import " + step, "@import on"));
            case "set" when args["ImportSource"] is null && _import!.Settings is null:
                return Failed(Loc.Instance.Format("Script.CommandMissing", "@import set", "ImportSource"));
            case "set":
                _import!.Settings = _import.Settings is { } earlier
                    ? new ClientCommandArguments([], new Dictionary<string, string>(earlier.Named.Concat(args.Named).GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
                    : args;
                _import.Data = null;
                return Done(Loc.Instance.Format("Script.ImportSet", _import.Settings["ImportSource"]));
            case "parse" when _import!.Settings is null:
                return Failed(Loc.Instance.Format("Script.CommandNeeds", "@import parse", "@import set"));
            case "parse":
                var file = Path.GetFullPath(Path.Combine(context.Directory, _import.Settings["ImportSource"]!));
                _import.Data = await ReadAsync(file, _import.Settings, cancellationToken).ConfigureAwait(false);
                return Done(Loc.Instance.Format("Script.ImportParsed", _import.Data.Rows.Count, _import.Data.Columns.Count, file, string.Join(", ", _import.Data.Columns)));
            case "target" when _import!.Data is null:
                return Failed(Loc.Instance.Format("Script.CommandNeeds", "@import target", "@import parse"));
            case "target" when args["Table"] is null:
                return Failed(Loc.Instance.Format("Script.CommandMissing", "@import target", "Table"));
            case "target":
                _import.Plan = Target(_import.Data, args, context.Dialect);
                return Done(Loc.Instance.Format("Script.ImportTarget", _import.Plan.Target.ToSql(context.Dialect), string.Join(", ", _import.Plan.Columns.Select(c => $"{c.Source} → {c.Target}"))));
            case "execute" when _import!.Plan is null:
                return Failed(Loc.Instance.Format("Script.CommandNeeds", "@import execute", "@import target"));
            case "execute":
                var plan = _import.Plan with
                {
                    BatchSize = args.Number("BatchSize", 1000),
                    // Stops at the first failing row unless FailOnInsertFailure=false, which skips failing rows (each in its own transaction).
                    StopOnError = args.Flag("FailOnInsertFailure", true),
                    SingleTransaction = args.Flag("FailOnInsertFailure", true) && context.Session.TransactionStatus == TransactionStatus.Idle,
                };
                var result = await ImportRunner.RunAsync(context.Session, context.Dialect, _import.Data!, plan, cancellationToken: cancellationToken).ConfigureAwait(false);
                var text = Loc.Instance.Format("Script.Imported", result.Imported, plan.Target.ToSql(context.Dialect), result.Failed);
                return result.Errors.Count > 0
                    ? new ClientCommandResult(text + Environment.NewLine + string.Join(Environment.NewLine, result.Errors.Select(e => $"#{e.Row}: {e.Message}")), !result.Completed)
                    : Done(text);
            default:
                return Failed(Loc.Instance.Format("Script.CommandUnknown", "import", arguments.Trim()));
        }
    }

    /// <summary>Reads the import file: Format (CSV, TXT, JSON, XML, XLSX) or its extension; CSV/TXT options CsvColumnDelimiter, HeaderStartRow, TxtColumns (fixed width); ExcelSheetName.</summary>
    private static async Task<TabularData> ReadAsync(string file, ClientCommandArguments settings, CancellationToken cancellationToken)
    {
        var format = (settings["Format"] ?? Path.GetExtension(file).TrimStart('.')).ToLowerInvariant();
        var header = settings.Number("HeaderStartRow", 1) > 0;
        if (format is "xlsx" or "xls" or "xlsm" or "excel")
        {
            await using var stream = File.OpenRead(file);
            return TabularReaders.ReadXlsx(stream, settings["ExcelSheetName"], header);
        }

        var text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
        return format switch
        {
            "json" => TabularReaders.ReadJson(text),
            "xml" => TabularReaders.ReadXml(text),
            _ when settings["TxtColumns"] is { } starts => TabularReaders.ReadFixedWidth(text, [.. starts.Split(',').Select(s => int.Parse(s.Trim(), CultureInfo.InvariantCulture))], header),
            _ => TabularReaders.ReadCsv(text, new CsvReadOptions
            {
                Delimiter = settings["CsvColumnDelimiter"] is { Length: > 0 } d ? Unescape(d)[0] : null,
                Header = header,
            }),
        };
    }

    /// <summary>
    /// The target table: Table and Schema; ColumnMapping ("0=id, name=title": a file column by 0-based index or name, then the
    /// table column); CleanData=Clear empties the table first, Drop drops and creates it; CreateTableSQL, or CreateTable=true to
    /// create it from the file's inferred types.
    /// </summary>
    private static ImportPlan Target(TabularData data, ClientCommandArguments args, SqlDialect dialect)
    {
        var table = new TableRef(args["Schema"], args["Table"]!);
        var columns = args["ColumnMapping"] is { } mapping
            ? mapping.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(pair =>
            {
                var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);
                var source = int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < data.Columns.Count ? data.Columns[index] : parts[0];
                return new ColumnMapping(source, parts.Length > 1 ? parts[1] : source);
            }).ToList()
            : data.Columns.Select(c => new ColumnMapping(c, c)).ToList();
        var clean = args["CleanData"]?.ToLowerInvariant();
        var types = TypeInference.Infer(data);
        var create = args["CreateTableSQL"]
            ?? (clean == "drop" || args.Flag("CreateTable")
                ? TypeInference.CreateTable(table, [.. columns.Select(c => c.Target)], [.. columns.Select(c => TypeInference.TypeName(types[Math.Max(0, data.Columns.ToList().FindIndex(n => string.Equals(n, c.Source, StringComparison.OrdinalIgnoreCase)))], dialect))], dialect)
                : null);
        return new ImportPlan
        {
            Target = table,
            Columns = columns,
            Mode = clean == "clear" ? ImportMode.TruncateFirst : ImportMode.Append,

            // CleanData=Drop drops the table before creating it again.
            CreateTableSql = clean == "drop" ? $"DROP TABLE IF EXISTS {table.ToSql(dialect)};\n{create}" : create,
        };
    }

    // ---- @copy -----------------------------------------------------------------------------------

    /// <summary>
    /// <c>@copy table SourceSchema=… SourceTable=… [TargetConnection=…] [TargetSchema=…] [TargetTable=…] [ExcludeColumns=a,b] [BatchSize=…]</c>:
    /// creates the target table with the source's column types and copies the rows.
    /// </summary>
    private async Task<ClientCommandResult> CopyAsync(ClientCommandArguments args, ClientCommandContext context, CancellationToken cancellationToken)
    {
        if (!string.Equals(args.Words.FirstOrDefault(), "table", StringComparison.OrdinalIgnoreCase))
        {
            return Failed(Loc.Instance.Format("Script.CommandUnknown", "copy", string.Join(' ', args.Words)));
        }

        if (args["SourceTable"] is not { } sourceTable)
        {
            return Failed(Loc.Instance.Format("Script.CommandMissing", "@copy table", "SourceTable"));
        }

        DataSource? target = null;
        if (args["TargetConnection"] is { } name && (target = services.DataSources.FindByName(name)) is null)
        {
            return Failed(Loc.Instance.Format("Script.NoDataSource", name));
        }

        if ((target ?? context.Source) is { } into && services.Refusal(Restriction.Import, into) is { } refusal)
        {
            return Failed(refusal);
        }

        var from = new TableRef(args["SourceSchema"], sourceTable);
        var excluded = (args["ExcludeColumns"] ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<ColumnInfo> columns = [];
        var rows = new List<object?[]>();
        await foreach (var e in context.Session.ExecuteAsync($"SELECT * FROM {from.ToSql(context.Dialect)}", new ExecutionOptions { ChunkSize = 1000 }, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case ResultSetStarted set:
                    columns = set.Columns;
                    break;
                case RowsChunk chunk:
                    rows.AddRange(chunk.Rows);
                    break;
                case RequestCompleted { Error: { } error }:
                    return Failed(Loc.Instance.Format("Script.CommandFailed", "copy", error.Text));
            }
        }

        var kept = columns.Where(c => !excluded.Contains(c.Name)).ToList();
        var data = new TabularData([.. kept.Select(c => c.Name)], [.. rows.Select(r => kept.Select(c => r[c.Ordinal]).ToArray())]);
        Connection? connection = null;
        try
        {
            if (target is not null)
            {
                connection = await services.Connections.OpenAsync(target, services.DataSources, scripted: true, cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            var session = connection?.Session ?? context.Session;
            var dialect = target is null ? context.Dialect : services.Drivers.Get(target.DriverId).Dialect;
            var to = new TableRef(args["TargetSchema"] ?? (target is null ? from.Schema : null), args["TargetTable"] ?? sourceTable);
            var plan = new ImportPlan
            {
                Target = to,
                Columns = [.. data.Columns.Select(c => new ColumnMapping(c, c))],
                CreateTableSql = TypeInference.CreateTable(to, data.Columns, [.. kept.Select(c => TypeMapping.Translate(c, context.Dialect, dialect))], dialect),
                BatchSize = args.Number("BatchSize", 1000),
                SingleTransaction = session.TransactionStatus == TransactionStatus.Idle,
            };
            var result = await ImportRunner.RunAsync(session, dialect, data, plan, cancellationToken: cancellationToken).ConfigureAwait(false);
            return result.Completed
                ? Done(Loc.Instance.Format("Script.Copied", result.Imported, from.ToSql(context.Dialect), (target is null ? string.Empty : target.Name + ": ") + to.ToSql(dialect)))
                : Failed(Loc.Instance.Format("Script.CommandFailed", "copy", string.Join("; ", result.Errors.Select(e => e.Message))));
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
