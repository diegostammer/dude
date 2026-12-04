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
}
