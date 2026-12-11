using Avalonia.Headless.XUnit;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;

namespace Dude.App.Tests;

/// <summary>The edges of @export that need no database: its settings, formats and the administrator's folders.</summary>
public class ToolCommandsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlyList<ColumnInfo> Columns = [new ColumnInfo { Ordinal = 0, Name = "x", TypeName = "int" }];

    private static ClientCommandContext Context(string folder, DataSource? source = null) =>
        new(null!, Dude.Drivers.PostgreSql.PostgresDialect.Instance, folder, source);

    private static async Task<string> Export(IClientCommands commands, string sql = "SELECT 1")
    {
        var capture = commands.Capture(sql).ShouldNotBeNull();
        capture.Start(Columns);
        capture.Add([[1], [null]]);
        return await capture.FinishAsync(Ct);
    }

    [AvaloniaFact]
    public async Task Export_settings_formats_and_names()
    {
        using var h = new Harness();
        var commands = new ToolCommands(h.Services);
        var folder = Path.Combine(h.Root, "exports");
        commands.Handles("EXPORT").ShouldBeTrue();
        commands.Handles("Import").ShouldBeTrue();
        commands.Handles("copy").ShouldBeTrue();
        commands.Handles("echo").ShouldBeFalse();
        commands.Capture("SELECT 1").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => commands.RunAsync(null!, "", Context(folder), Ct));
        Should.Throw<ArgumentNullException>(() => commands.RunAsync("export", null!, Context(folder), Ct));
        Should.Throw<ArgumentNullException>(() => commands.RunAsync("export", "", null!, Ct));
        (await commands.RunAsync("export", "", Context(folder), Ct)).Failed.ShouldBeTrue();

        // DBeaver's JSON: defaults, another extension, a section that is not an object, a null type.
        (await commands.RunAsync("export", """{ "consumer": 5 }""", Context(folder), Ct)).Message!.ShouldContain(Path.Combine(folder, "${table}_${timestamp}.csv"));
        (await Export(commands)).ShouldContain(Path.Combine(folder, "export_"));
        commands.Capture("SELECT 2").ShouldBeNull("the JSON form exports only the next statement");
        await commands.RunAsync("export", """{ "type": null, "consumer": { "outputFilePattern": "q", "outputEncodingBOM": true }, "processor": { "extension": "dat", "quoteChar": "'", "header": "none", "delimiter": "\\t" } }""", Context(folder), Ct);
        await Export(commands);
        File.ReadAllBytes(Path.Combine(folder, "q.dat")).ShouldBe([0xEF, 0xBB, 0xBF, (byte)'1', (byte)'\n', (byte)'\n']);
        foreach (var (name, format) in new[]
        {
            ("tsv", ExportFormat.Tsv), ("jsonl", ExportFormat.JsonLines), ("jsonlines", ExportFormat.JsonLines), ("markdown", ExportFormat.Markdown),
            ("markdown.table", ExportFormat.Markdown), ("md", ExportFormat.Markdown), ("html", ExportFormat.Html), ("xml", ExportFormat.Xml),
            ("sql", ExportFormat.SqlInsert), ("txt", ExportFormat.Text), ("text", ExportFormat.Text), ("excel", ExportFormat.Xlsx), ("xls", ExportFormat.Xlsx),
            ("xlsx", ExportFormat.Xlsx), (" CSV ", ExportFormat.Csv), ("json", ExportFormat.Json),
        })
        {
            ToolCommands.FormatNamed(name).ShouldBe(format, name);
        }

        // DbVisualizer's block: the extension names the format unless one was named; unknown extensions keep it.
        await commands.RunAsync("export", "on", Context(folder), Ct);
        commands.Capture("SELECT 1").ShouldBeNull("no file yet");
        (await commands.RunAsync("export", "set Filename=\"a.html\"", Context(folder), Ct)).Message.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Script.ExportSet", Path.Combine(folder, "a.html"), ExportFormat.Html));
        (await commands.RunAsync("export", "set Filename=\"b.xyz\"", Context(folder), Ct)).Message.ShouldEndWith(Dude.App.Localization.Loc.Instance.Format("Script.ExportSet", Path.Combine(folder, "b.xyz"), ExportFormat.Html));
        (await commands.RunAsync("export", "set Format=xml", Context(folder), Ct)).Message!.ShouldContain("Xml");
        (await commands.RunAsync("export", "set Filename=\"c.csv\"", Context(folder), Ct)).Message!.ShouldContain("Xml");
        await Export(commands);
        await Export(commands);
        File.Exists(Path.Combine(folder, "c-2.csv")).ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task The_administrator_refuses_exports_and_their_folders()
    {
        using var h = AdminSecurityUiTests.WithPolicy("""{ "restrictions": ["export"] }""");
        var source = h.Services.DataSources.Save(new DataSource { Name = "Unit", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var refused = await new ToolCommands(h.Services).RunAsync("export", "on", Context(h.Root, source), Ct);
        refused.Failed.ShouldBeTrue();
        refused.Message.ShouldBe(PolicyGuard.Blocked(Dude.Core.Settings.Restriction.Export));

        var allowed = Path.Combine(Path.GetTempPath(), "dude-allowed-" + Guid.NewGuid().ToString("N"));
        using var confined = AdminSecurityUiTests.WithPolicy($$"""{ "exportDirectories": [{{System.Text.Json.JsonSerializer.Serialize(allowed)}}] }""");
        var commands = new ToolCommands(confined.Services);
        await commands.RunAsync("export", "on", Context(confined.Root), Ct);
        await commands.RunAsync("export", "set Filename=\"elsewhere.csv\"", Context(confined.Root), Ct);
        (await Export(commands)).ShouldStartWith(Dude.App.Localization.Loc.Instance.Format("Export.Refused.OutsideAllowedFolders", allowed));
        File.Exists(Path.Combine(confined.Root, "elsewhere.csv")).ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Import_and_copy_steps_on_a_scripted_server()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        DataSource Saved(string name, bool refused = false) => h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            DriverId = "scripted",
            Host = "localhost",
            PasswordSource = PasswordSource.None,
            Restrictions = new ConnectionRestrictions { NoImport = refused },
        });
        var source = Saved("Here");
        var refusedSource = Saved("Refused", refused: true);
        Saved("Other");
        await using var session = await driver.OpenAsync(new Sdk.Connections.ConnectionSettings { DriverId = "scripted" }, Ct);
        ClientCommandContext On(DataSource? at) => new(session, driver.Dialect, h.Root, at);
        var commands = new ToolCommands(h.Services);
        async Task<ClientCommandResult> Run(string command, string arguments, DataSource? at = null) => await commands.RunAsync(command, arguments, On(at ?? source), Ct);

        // A data source that refuses imports; then no step named, and steps before "@import on" (also without a data source).
        (await Run("import", "on", refusedSource)).Failed.ShouldBeTrue();
        (await Run("import", "")).Failed.ShouldBeTrue();
        foreach (var step in new[] { "x", "of", "sat", "ofX", "parsa", "targat", "executa", "unknown!" })
        {
            (await Run("import", step)).Message.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Script.CommandUnknown", "import", step));
        }

        foreach (var step in new[] { "set", "parse", "target", "execute" })
        {
            (await commands.RunAsync("import", step, On(null), Ct)).Failed.ShouldBeTrue(step);
        }

        // An Excel file written by @export, read back; CSV with a delimiter, an empty one and none; columns mapped by name.
        await Run("export", "on");
        await Run("export", "set Filename=\"rows.xlsx\"");
        await Export(commands);
        await Run("export", "set Filename=\"more.csv\" AppendFile=true");
        await Export(commands);
        await Export(commands);
        (await File.ReadAllLinesAsync(Path.Combine(h.Root, "more.csv"), Ct)).Length.ShouldBeGreaterThan(3, "appended");
        await Run("export", "off");
        await File.WriteAllTextAsync(Path.Combine(h.Root, "semi.csv"), "x;y\n1;2\n", Ct);
        await File.WriteAllTextAsync(Path.Combine(h.Root, "comma.csv"), "x,y\n1,2\n", Ct);
        await Run("import", "on");
        foreach (var (file, delimiter) in new[] { ("rows.xlsx", ""), ("comma.csv", ""), ("semi.csv", " CsvColumnDelimiter=\";\""), ("comma.csv", " CsvColumnDelimiter=\"\"") })
        {
            await Run("import", $"set ImportSource=\"{file}\"{delimiter}");
            var parsed = await Run("import", "parse");
            parsed.Failed.ShouldBeFalse(parsed.Message);
            parsed.Message!.ShouldContain(Path.Combine(h.Root, file));
        }

        (await Run("import", "target Table=\"t\" ColumnMapping=\"x=a, y\"")).Message!.ShouldContain("y → y");
        (await Run("import", "execute")).Failed.ShouldBeFalse();
        await Run("import", "off");

        // @copy: rows read from the source table, into this server or another, under the same or other names; refused
        // where imports are; a failing insert is reported; cancelled, the other server's connection is closed.
        driver.Results = sql => sql.StartsWith("SELECT", StringComparison.Ordinal)
            ? [new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "id", TypeName = "int" }]), new RowsChunk(0, [[1], [2]])]
            : [];
        (await Run("copy", "table SourceTable=\"t\"", refusedSource)).Failed.ShouldBeTrue();
        (await Run("copy", "table SourceTable=\"t\" TargetConnection=\"Refused\"")).Failed.ShouldBeTrue();
        (await commands.RunAsync("copy", "table SourceSchema=\"s\" SourceTable=\"t\" TargetTable=\"u\"", On(null), Ct)).Failed.ShouldBeFalse();
        (await Run("copy", "table SourceSchema=\"s\" SourceTable=\"t\" TargetConnection=\"Other\"")).Message!.ShouldContain("Other: ");
        (await Run("copy", "table SourceTable=\"t\" TargetConnection=\"Other\" TargetSchema=\"z\"")).Failed.ShouldBeFalse();
        driver.Results = sql => sql.StartsWith("SELECT", StringComparison.Ordinal)
            ? [new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "id", TypeName = "int" }]), new RowsChunk(0, [[1]])]
            : sql.StartsWith("INSERT", StringComparison.Ordinal) ? [new RequestCompleted(TimeSpan.Zero, new ServerMessage(MessageSeverity.Error, "denied"), false)] : [];
        (await Run("copy", "table SourceTable=\"t\"")).Message!.ShouldContain("denied");
        (await Run("copy", "table SourceTable=\"t\" TargetConnection=\"Other\"")).Message!.ShouldContain("denied");

        using var cancel = new CancellationTokenSource();
        driver.Results = sql => sql.StartsWith("SELECT", StringComparison.Ordinal)
            ? [new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "id", TypeName = "int" }]), new RowsChunk(0, [[1]])]
            : [];
        driver.OnExecute = (sql, _) =>
        {
            if (sql.StartsWith("INSERT", StringComparison.Ordinal))
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            }

            return Task.CompletedTask;
        };
        await Should.ThrowAsync<OperationCanceledException>(() => commands.RunAsync("copy", "table SourceTable=\"t\" TargetConnection=\"Other\"", On(source), cancel.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => commands.RunAsync("copy", "table SourceTable=\"t\"", On(source), CancellationToken.None));
    }
}
