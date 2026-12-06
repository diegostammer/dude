using System.Runtime.CompilerServices;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Dude.Drivers.MySql;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Editing;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

/// <summary>Workbooks written the way Excel writes them: shared strings, date styles, formulas, errors.</summary>
internal static class XlsxFixture
{
    public static MemoryStream Build()
    {
        var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var strings = workbook.AddNewPart<SharedStringTablePart>();
            strings.SharedStringTable = new SharedStringTable(new SharedStringItem(new Text("name")), new SharedStringItem(new Text("shared text")), new SharedStringItem(new Text("when")));
            var styles = workbook.AddNewPart<WorkbookStylesPart>();
            styles.Stylesheet = new Stylesheet(
                new NumberingFormats(
                    new NumberingFormat { NumberFormatId = 164, FormatCode = "dd\"/\"mm\"/\"yyyy hh:mm" }, new NumberingFormat { NumberFormatId = 165, FormatCode = "0.00" },
                    new NumberingFormat { NumberFormatId = 166, FormatCode = "yyyy" }, new NumberingFormat { NumberFormatId = 167, FormatCode = "hh:mm" }, new NumberingFormat { NumberFormatId = 168 }),
                new Fonts(new Font()), new Fills(new Fill()), new Borders(new Border()),
                new CellFormats(new CellFormat(), new CellFormat { NumberFormatId = 14 }, new CellFormat { NumberFormatId = 164 }, new CellFormat { NumberFormatId = 165 }, new CellFormat { NumberFormatId = 46 }, new CellFormat { NumberFormatId = 49 }, new CellFormat { NumberFormatId = 30 }));
            var first = workbook.AddNewPart<WorksheetPart>();
            first.Worksheet = new Worksheet(new SheetData(
                new Row(Shared("A1", 0), Shared("B1", 2)),
                new Row(Shared("A2", 1), new Cell { CellReference = "B2", StyleIndex = 1, CellValue = new CellValue("46024") }),
                new Row(
                    new Cell { CellReference = "A3", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("inline")) },
                    new Cell { CellReference = "B3", StyleIndex = 3, CellValue = new CellValue("1.5") },
                    new Cell { CellReference = "C3", DataType = CellValues.Error, CellValue = new CellValue("#N/A") }),
                new Row(
                    new Cell { CellReference = "A4", DataType = CellValues.Boolean, CellValue = new CellValue("0") },
                    new Cell { CellReference = "C4", DataType = CellValues.InlineString }),
                new Row(
                    new Cell { CellReference = "A5", DataType = CellValues.Boolean, CellValue = new CellValue("TRUE") },
                    new Cell { CellReference = "B5", StyleIndex = 4, CellValue = new CellValue("0.5") },
                    new Cell { CellReference = "C5", StyleIndex = 5, CellValue = new CellValue("12") }),
                new Row(new Cell { CellReference = "A6", DataType = CellValues.Boolean, CellValue = new CellValue("1") }, new Cell { CellReference = "B6", StyleIndex = 6, CellValue = new CellValue("3") })));
            var second = workbook.AddNewPart<WorksheetPart>();
            second.Worksheet = new Worksheet(new SheetData(new Row(
                new Cell { DataType = CellValues.String, CellFormula = new CellFormula("\"formula \"&\"text\""), CellValue = new CellValue("formula text") },
                new Cell { StyleIndex = 2, CellValue = new CellValue("46024.5") },
                new Cell { CellReference = "C1" })));
            workbook.Workbook.AppendChild(new Sheets(
                new Sheet { Id = workbook.GetIdOfPart(first), SheetId = 1, Name = "First" },
                new Sheet { Id = workbook.GetIdOfPart(second), SheetId = 2, Name = "Second" }));
        }

        stream.Position = 0;
        return stream;
    }

    private static Cell Shared(string reference, int index) => new() { CellReference = reference, DataType = CellValues.SharedString, CellValue = new CellValue(index.ToString(System.Globalization.CultureInfo.InvariantCulture)) };

    public static MemoryStream Empty() => Make(sheets: true);

    public static MemoryStream NoSheets() => Make(sheets: false);

    /// <summary>A workbook with one sheet and no styles part.</summary>
    public static MemoryStream Unstyled()
    {
        var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var part = workbook.AddNewPart<WorksheetPart>();
            part.Worksheet = new Worksheet(new SheetData(new Row(new Cell { CellValue = new CellValue("5") })));
            workbook.Workbook.AppendChild(new Sheets(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = 1, Name = "S" }));
        }

        stream.Position = 0;
        return stream;
    }

    /// <summary>A package without a workbook part.</summary>
    public static MemoryStream NoWorkbook()
    {
        var stream = new MemoryStream();
        SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook).Dispose();
        stream.Position = 0;
        return stream;
    }

    private static MemoryStream Make(bool sheets)
    {
        var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            workbook.AddNewPart<WorkbookStylesPart>().Stylesheet = new Stylesheet();
            if (sheets)
            {
                var part = workbook.AddNewPart<WorksheetPart>();
                part.Worksheet = new Worksheet(new SheetData());
                workbook.Workbook.AppendChild(new Sheets(new Sheet { Id = workbook.GetIdOfPart(part), SheetId = 1, Name = "Empty" }));
            }
        }

        stream.Position = 0;
        return stream;
    }
}

/// <summary>A session that records statements and fails those matching a rule.</summary>
internal sealed class RecordingSession : IDbSession
{
    public List<(string Sql, IReadOnlyList<QueryParameter> Parameters)> Executed { get; } = [];

    public Func<string, IReadOnlyList<QueryParameter>, string?> Fail { get; set; } = (_, _) => null;

    /// <summary>Whether each statement also reports its affected rows, as servers do, before it completes.</summary>
    public bool ReportsRows { get; set; }

    public ServerProfile Server { get; } = new() { Product = "Fake", Version = new Version(1, 0) };

    public string SessionId => "1";

    public bool IsOpen => true;

    public string? CurrentDatabase => null;

    public string? CurrentSchema => null;

    public TransactionMode TransactionMode => TransactionMode.Auto;

    public TransactionStatus TransactionStatus => TransactionStatus.Idle;

    public event EventHandler<ServerMessage>? MessageReceived;

    public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var parameters = options?.Parameters ?? [];
        Executed.Add((sql, parameters));
        await Task.Yield();
        var error = Fail(sql, parameters);
        if (ReportsRows)
        {
            yield return new RowsAffected(1, null);
        }

        yield return new RequestCompleted(TimeSpan.Zero, error is null ? null : new ServerMessage(MessageSeverity.Error, error), false);
    }

    public Task CancelAsync() => Task.CompletedTask;

    public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        MessageReceived?.Invoke(this, new ServerMessage(MessageSeverity.Info, "bye"));
        return ValueTask.CompletedTask;
    }
}

public class ImportRunnerTests
{
    private static readonly TabularData Data = TabularReaders.ReadCsv("ID,Name,Price\n1,Ann,9.5\n2,Bob,bad\n3,Cy,1\n");

    private static ImportPlan Plan(ImportMode mode = ImportMode.Append) => new()
    {
        Target = new TableRef("public", "items"),
        Columns = [new("id", "id"), new("name", "name"), new("price", "price")],
        Mode = mode,
        KeyColumns = mode is ImportMode.Upsert or ImportMode.SkipDuplicates ? ["id"] : [],
        BatchSize = 2,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("IOEX-0005", "IOEX-0074", "IOEX-0042", "IOEX-0024")]
    public async Task Inserts_in_batches_inside_one_transaction()
    {
        var session = new RecordingSession { ReportsRows = true };
        var progress = new List<long>();
        var result = await ImportRunner.RunAsync(session, PostgresDialect.Instance, Data, Plan(ImportMode.TruncateFirst), new Progress(progress), Ct);
        result.Imported.ShouldBe(3);
        result.Completed.ShouldBeTrue();
        result.Errors.ShouldBeEmpty();
        session.Executed.Select(e => e.Sql).ShouldBe(
        [
            "BEGIN",
            "DELETE FROM public.items",
            "INSERT INTO public.items (id, name, price) VALUES ($1, $2, $3), ($4, $5, $6)",
            "INSERT INTO public.items (id, name, price) VALUES ($1, $2, $3)",
            "COMMIT",
        ]);
        session.Executed[2].Parameters.Select(p => p.Value).ShouldBe(["1", "Ann", "9.5", "2", "Bob", "bad"]);
        session.Executed[2].Parameters.ShouldAllBe(p => p.TypeName == "unknown");
        progress.ShouldBe([2L, 3L]);
    }

    [Fact]
    [Feature("IOEX-0071", "XFER-0053")]
    public async Task MySQL_targets_get_question_marks_their_duplicate_handling_and_their_types()
    {
        var session = new RecordingSession();
        var typed = new TabularData(["id", "name", "price"], [[(byte)1, (ushort)2, 3u], [4UL, (sbyte)-5, new[] { 1, 2 }]]);
        await ImportRunner.RunAsync(session, MySqlDialect.Instance, typed, Plan(ImportMode.Upsert) with { SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Single().Sql.ShouldBe("INSERT INTO public.items (id, name, price) VALUES (?, ?, ?), (?, ?, ?) ON DUPLICATE KEY UPDATE name = VALUES(name), price = VALUES(price)");
        session.Executed.Single().Parameters.Select(p => p.Value).ShouldBe([1, 2, 3L, 4m, -5, "[1,2]"]);
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, MySqlDialect.Instance, typed, Plan(ImportMode.SkipDuplicates) with { SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Single().Sql.ShouldEndWith(" ON DUPLICATE KEY UPDATE id = id");
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, MySqlDialect.Instance, typed, Plan(ImportMode.Upsert) with { SingleTransaction = false, Columns = [new("id", "id")] }, cancellationToken: Ct);
        session.Executed.Single().Sql.ShouldEndWith(" ON DUPLICATE KEY UPDATE id = id");

        // Arrays stay arrays for PostgreSQL; a placeholder of the plan's own wins.
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, PostgresDialect.Instance, typed, Plan() with { SingleTransaction = false, Placeholder = i => ":p" + i }, cancellationToken: Ct);
        session.Executed.Single().Sql.ShouldContain("(:p1, :p2, :p3)");
        session.Executed.Single().Parameters[5].Value.ShouldBe(new[] { 1, 2 });

        TypeInference.TypeName(InferredType.Decimal, MySqlDialect.Instance).ShouldBe("decimal(38,10)");
        TypeInference.TypeName(InferredType.Timestamp, MySqlDialect.Instance).ShouldBe("datetime(6)");
        TypeInference.TypeName(InferredType.Uuid, MySqlDialect.Instance).ShouldBe("char(36)");
        TypeInference.TypeName(InferredType.Json, MySqlDialect.Instance).ShouldBe("json");
        TypeInference.TypeName(InferredType.Integer, MySqlDialect.Instance).ShouldBe("integer");
        TypeInference.TypeName(InferredType.Json, PostgresDialect.Instance).ShouldBe("jsonb");
        Should.Throw<ArgumentNullException>(() => TypeInference.TypeName(InferredType.Json, null!));
        ImportPlan.CanDisableTriggers(MySqlDialect.Instance).ShouldBeFalse();
        ImportPlan.CanDisableTriggers(PostgresDialect.Instance).ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => ImportPlan.CanDisableTriggers(null!));
    }

    [Fact]
    [Feature("IOEX-0043", "IOEX-0028", "IOEX-0025")]
    public async Task Upserts_skips_duplicates_creates_tables_and_runs_setup()
    {
        var session = new RecordingSession();
        var typed = new TabularData(["id", "name", "price"], [[1L, null, 2m]]);
        var plan = Plan(ImportMode.Upsert).WithoutTriggers(PostgresDialect.Instance) with { CreateTableSql = "CREATE TABLE public.items (id int)", SingleTransaction = false };
        await ImportRunner.RunAsync(session, PostgresDialect.Instance, typed, plan, cancellationToken: Ct);
        session.Executed.Select(e => e.Sql).ShouldBe(
        [
            "CREATE TABLE public.items (id int)",
            "ALTER TABLE public.items DISABLE TRIGGER USER",
            "INSERT INTO public.items (id, name, price) VALUES ($1, $2, $3) ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, price = EXCLUDED.price",
            "ALTER TABLE public.items ENABLE TRIGGER USER",
        ]);
        session.Executed[2].Parameters.ShouldAllBe(p => p.TypeName == null);

        session.Executed.Clear();
        await ImportRunner.RunAsync(session, PostgresDialect.Instance, typed, Plan(ImportMode.SkipDuplicates), cancellationToken: Ct);
        session.Executed[1].Sql.ShouldEndWith("ON CONFLICT (id) DO NOTHING");
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, PostgresDialect.Instance, typed, Plan(ImportMode.Upsert) with { Columns = [new("id", "id")] }, cancellationToken: Ct);
        session.Executed[1].Sql.ShouldEndWith("ON CONFLICT (id) DO NOTHING", Case.Sensitive, "nothing to update when only the key is imported");
    }

    [Fact]
    [Feature("IOEX-0027")]
    public async Task Stops_or_skips_failing_rows()
    {
        var session = new RecordingSession { Fail = (sql, parameters) => parameters.Any(p => p.Value as string == "bad") ? "invalid input syntax for type numeric: \"bad\"" : null };
        var stopped = await ImportRunner.RunAsync(session, PostgresDialect.Instance, Data, Plan(), cancellationToken: Ct);
        stopped.Completed.ShouldBeFalse();
        stopped.Imported.ShouldBe(0, "the transaction was rolled back");
        stopped.Errors.Single().ShouldBe(new ImportError(2, "invalid input syntax for type numeric: \"bad\""));
        session.Executed[^1].Sql.ShouldBe("ROLLBACK");

        session.Executed.Clear();
        var skipping = await ImportRunner.RunAsync(session, PostgresDialect.Instance, Data, Plan() with { StopOnError = false }, cancellationToken: Ct);
        (skipping.Imported, skipping.Failed, skipping.Completed).ShouldBe((2L, 1L, true));
        skipping.Errors.Single().Row.ShouldBe(2);
        session.Executed[^1].Sql.ShouldBe("COMMIT");

        var partial = await ImportRunner.RunAsync(new RecordingSession { Fail = session.Fail }, PostgresDialect.Instance, Data, Plan() with { SingleTransaction = false }, cancellationToken: Ct);
        partial.Imported.ShouldBe(0, "the first batch failed before any row was imported");
        partial.Completed.ShouldBeFalse();
    }

    [Fact]
    public async Task Checks_plans_and_rolls_back_on_exceptions()
    {
        await Should.ThrowAsync<ArgumentException>(() => ImportRunner.RunAsync(new RecordingSession(), PostgresDialect.Instance, Data, Plan() with { Mode = ImportMode.Upsert }, cancellationToken: Ct));
        (await Should.ThrowAsync<ArgumentException>(() => ImportRunner.RunAsync(new RecordingSession(), PostgresDialect.Instance, Data, Plan() with { Columns = [new("nope", "x")] }, cancellationToken: Ct)))
            .Message.ShouldContain("no column nope");
        var session = new RecordingSession { Fail = (sql, _) => sql.StartsWith("DELETE", StringComparison.Ordinal) ? "permission denied" : null };
        (await Should.ThrowAsync<InvalidOperationException>(() => ImportRunner.RunAsync(session, PostgresDialect.Instance, Data, Plan(ImportMode.TruncateFirst), cancellationToken: Ct)))
            .Message.ShouldContain("permission denied");
        session.Executed[^1].Sql.ShouldBe("ROLLBACK");
        var noTransaction = new RecordingSession { Fail = session.Fail };
        await Should.ThrowAsync<InvalidOperationException>(() => ImportRunner.RunAsync(noTransaction, PostgresDialect.Instance, Data, Plan(ImportMode.TruncateFirst) with { SingleTransaction = false }, cancellationToken: Ct));
        noTransaction.Executed.ShouldNotContain(e => e.Sql == "ROLLBACK");

        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => ImportRunner.RunAsync(new RecordingSession(), PostgresDialect.Instance, Data, Plan(), cancellationToken: cancel.Token));
        await Should.ThrowAsync<ArgumentNullException>(() => ImportRunner.RunAsync(null!, PostgresDialect.Instance, Data, Plan(), cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => ImportRunner.RunAsync(new RecordingSession(), null!, Data, Plan(), cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => ImportRunner.RunAsync(new RecordingSession(), PostgresDialect.Instance, null!, Plan(), cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => ImportRunner.RunAsync(new RecordingSession(), PostgresDialect.Instance, Data, null!, cancellationToken: Ct));
        Should.Throw<ArgumentNullException>(() => Plan().WithoutTriggers(null!));
        await new RecordingSession().DisposeAsync();
        Plan().Placeholder.ShouldBeNull("the dialect's placeholders are used");
    }

    private sealed class Progress(List<long> values) : IProgress<long>
    {
        public void Report(long value) => values.Add(value);
    }
}
