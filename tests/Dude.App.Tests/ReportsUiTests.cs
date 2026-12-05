using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server reports as a user works with them on a real server: the server dashboard and the Performance
/// Dashboard, a database report in one database then another, the report exported as HTML and CSV and opened to print,
/// and a custom report file opened and run with its parameters and an object as its context.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ReportsUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Rdl = """
        <?xml version="1.0" encoding="utf-8"?>
        <Report xmlns="http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition">
          <DataSets>
            <DataSet Name="Objects">
              <Query>
                <QueryParameters>
                  <QueryParameter Name="@ObjectName"><Value>=Parameters!ObjectName.Value</Value></QueryParameter>
                  <QueryParameter Name="@ObjectTypeName"><Value>=Parameters!ObjectTypeName.Value</Value></QueryParameter>
                  <QueryParameter Name="@DatabaseName"><Value>=Parameters!DatabaseName.Value</Value></QueryParameter>
                  <QueryParameter Name="@ServerName"><Value>=Parameters!ServerName.Value</Value></QueryParameter>
                  <QueryParameter Name="@MinRows"><Value>=Parameters!MinRows.Value</Value></QueryParameter>
                </QueryParameters>
                <CommandText>SELECT o.name AS object_name, @ObjectTypeName AS kind, @DatabaseName AS in_database, CASE WHEN @ServerName = @@SERVERNAME THEN 1 ELSE 0 END AS on_server
        FROM sys.objects o WHERE o.name = @ObjectName AND (SELECT COUNT(*) FROM dbo.orders) &gt;= @MinRows</CommandText>
              </Query>
            </DataSet>
            <DataSet Name="Broken"><Query><CommandText>SELECT * FROM dbo.nothing_here</CommandText></Query></DataSet>
          </DataSets>
          <ReportParameters>
            <ReportParameter Name="ObjectName"><DataType>String</DataType><Prompt>Object</Prompt></ReportParameter>
            <ReportParameter Name="ObjectTypeName"><DataType>String</DataType></ReportParameter>
            <ReportParameter Name="DatabaseName"><DataType>String</DataType></ReportParameter>
            <ReportParameter Name="ServerName"><DataType>String</DataType></ReportParameter>
            <ReportParameter Name="MinRows"><DataType>Integer</DataType><DefaultValue><Values><Value>1</Value></Values></DefaultValue><Prompt>Minimum rows</Prompt></ReportParameter>
            <ReportParameter Name="Label"><DataType>String</DataType></ReportParameter>
          </ReportParameters>
        </Report>
        """;

    private static async Task Ran(ReportsViewModel tool, string label)
    {
        await Until(() => !tool.IsBusy && tool.Status is not null && (tool.Status.StartsWith(label, StringComparison.Ordinal) || tool.StatusIsError), "the report");
        tool.StatusIsError.ShouldBeFalse(tool.Status);
        tool.SelectedReport!.Label.ShouldBe(label);
    }

    private static ReportSectionView Section(ReportsViewModel tool, string key) => tool.Sections.Single(s => s.Title == T("MsReports.Section." + key));

    private static string Cell(ReportSectionView section, string[] row, string column) => row[section.Table.Columns.ToList().IndexOf(T("MsReports.Col." + column))];

    [AvaloniaFact]
    [Feature("REPT-0036", "REPT-0044", "REPT-0050", "MONI-0110")]
    public async Task Standard_and_custom_reports_run_and_are_exported_and_printed()
    {
        var db = await Server.NewDatabaseAsync("ru", """
            CREATE TABLE dbo.orders (id int IDENTITY PRIMARY KEY, customer int NOT NULL, amount decimal(9, 2) NOT NULL, note nvarchar(200) NULL);
            INSERT dbo.orders (customer, amount) SELECT TOP (2000) ABS(CHECKSUM(NEWID())) % 50, ABS(CHECKSUM(NEWID())) % 1000 FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            """);
        await using var holder = new SqlConnection(Server.ConnectionString(db));
        try
        {
            var (h, u, dialogs) = Open(db);
            using (h)
            {
                var tool = await OpenTool<ReportsViewModel>(h, u, "MsReports.Menu");
                tool.Title.ShouldStartWith(Format("MsReports.Title", "Ms"));
                tool.Status.ShouldBe(Format("MsReports.Loaded", 15));
                tool.Database.ShouldBe(db);
                tool.HasRun.ShouldBeFalse();

                // The server dashboard: the server, and its databases.
                ClickItem(u, T("MsReports.List"), T("MsReports.Report.dashboard"));
                await Ran(tool, T("MsReports.Report.dashboard"));
                u.Find<ComboBox>(T("Agent.Database")).IsEffectivelyEnabled.ShouldBeFalse();
                tool.Sections.Select(s => s.Title).ShouldBe([T("MsReports.Section.server"), T("MsReports.Section.databases")]);
                var databases = Section(tool, "databases");
                databases.Table.Columns.ShouldContain(T("MsReports.Col.recovery"));
                databases.Table.Rows.ShouldContain(r => Cell(databases, r, "database") == db && Cell(databases, r, "state") == "ONLINE");

                // The Performance Dashboard, while one session blocks another.
                await holder.OpenAsync(TestContext.Current.CancellationToken);
                await using (var begin = new SqlCommand("BEGIN TRANSACTION; UPDATE dbo.orders SET note = N'held' WHERE id = 1;", holder))
                {
                    await begin.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }

                var blocked = Server.RowsAsync("SET LOCK_TIMEOUT 30000; SELECT note FROM dbo.orders WHERE id = 1", db);
                await Task.Delay(1500, TestContext.Current.CancellationToken);
                ClickItem(u, T("MsReports.List"), T("MsReports.Report.performance"));
                await Ran(tool, T("MsReports.Report.performance"));
                tool.Sections.Select(s => s.Title).ShouldBe(new[] { "cpu", "waits", "io", "queries", "missing", "blocking" }.Select(k => T("MsReports.Section." + k)));
                tool.Sections.ShouldAllBe(s => s.HasTable && !s.HasError);
                Section(tool, "waits").Table.Rows.ShouldNotBeEmpty();
                var io = Section(tool, "io");
                io.Table.Rows.ShouldContain(r => Cell(io, r, "database") == db);
                var blocking = Section(tool, "blocking");
                blocking.Table.Rows.ShouldContain(r => Cell(blocking, r, "database") == db && Cell(blocking, r, "query").Contains("orders", StringComparison.Ordinal));
                h.Screenshot("sqlserver-reports-performance");
                await using (var rollback = new SqlCommand("ROLLBACK", holder))
                {
                    await rollback.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }

                await blocked;

                // Exported as an HTML page (light and dark) and as CSV, and opened in the browser to print.
                var html = Path.Combine(h.Root, "performance.html");
                dialogs.SaveAs.Enqueue(html);
                u.Click(u.Find<Button>(T("MsReports.ExportHtml")));
                await Done(tool, Format("Reports.Saved", html));
                var page = await File.ReadAllTextAsync(html, TestContext.Current.CancellationToken);
                page.ShouldContain($"<h1>{T("MsReports.Report.performance")}</h1>");
                page.ShouldContain($"<h2>{T("MsReports.Section.waits")}</h2>");
                page.ShouldContain("prefers-color-scheme:dark");
                var csv = Path.Combine(h.Root, "performance.csv");
                dialogs.SaveAs.Enqueue(csv);
                u.Click(u.Find<Button>(T("MsReports.ExportCsv")));
                await Done(tool, Format("Reports.Saved", csv));
                var lines = await File.ReadAllLinesAsync(csv, TestContext.Current.CancellationToken);
                lines[0].ShouldBe(T("MsReports.Section.cpu"));
                lines.ShouldContain(string.Join(',', Section(tool, "waits").Table.Columns));

                string? printed = null;
                tool.Launch = file =>
                {
                    printed = file;
                    return false;
                };
                u.Click(u.Find<Button>(T("MsReports.Print")));
                await Until(() => !tool.IsBusy && tool.StatusIsError, "the print to fail");
                tool.Status.ShouldBe(Format("MsReports.PrintFailed", printed!));
                tool.Launch = file =>
                {
                    printed = file;
                    return true;
                };
                u.Click(u.Find<Button>(T("MsReports.Print")));
                await Done(tool, T("MsReports.Printed"));
                (await File.ReadAllTextAsync(printed!, TestContext.Current.CancellationToken)).ShouldContain($"<h1>{T("MsReports.Report.performance")}</h1>");
                File.Delete(printed!);

                // A database report, in the database the tool opened in, then in another.
                ClickItem(u, T("MsReports.List"), T("MsReports.Report.tables"));
                await Ran(tool, T("MsReports.Report.tables"));
                var tables = Section(tool, "tables");
                var orders = tables.Table.Rows.ShouldHaveSingleItem();
                (Cell(tables, orders, "schema"), Cell(tables, orders, "table"), Cell(tables, orders, "rows")).ShouldBe(("dbo", "orders", "2000"));
                u.PickScrolling(T("Agent.Database"), "msdb");
                await Until(() => !tool.IsBusy, "the report in msdb"); // busy from the pick on
                tool.StatusIsError.ShouldBeFalse(tool.Status);
                Section(tool, "tables").Table.Rows.ShouldNotContain(r => r[1] == "orders");
                u.PickScrolling(T("Agent.Database"), db);
                await Until(() => !tool.IsBusy && Section(tool, "tables").Table.Rows.Count == 1, "the report back in the database");

                // A custom report file: its parameters, run in the database with an object as its context; a dataset that fails shows why.
                var rdl = Path.Combine(h.Root, "Orders check.rdl");
                await File.WriteAllTextAsync(rdl, Rdl, TestContext.Current.CancellationToken);
                dialogs.Files.Enqueue([rdl]);
                u.Click(u.Find<Button>(T("MsReports.OpenCustom")));
                await Ran(tool, "Orders check");
                tool.Reports[^1].Group.ShouldBe(T("MsReports.CustomGroup"));
                tool.Parameters.Select(p => (p.Name, p.Prompt, p.Value)).ShouldBe([("MinRows", "Minimum rows", "1"), ("Label", "Label", string.Empty)]); // the context ones are filled in
                tool.Sections.Select(s => s.Title).ShouldBe(["Objects", "Broken"]);
                tool.Sections[0].Table.Columns.ShouldBe(["object_name", "kind", "in_database", "on_server"]);
                tool.Sections[0].Table.Rows.ShouldBeEmpty(); // no object yet
                tool.Sections[1].HasError.ShouldBeTrue();
                tool.Sections[1].Error!.ShouldContain("nothing_here");

                u.TypeInto(u.Find<TextBox>(T("MsReports.ObjectName")), "orders");
                u.Click(u.Find<Button>(T("MsReports.Run")));
                await Until(() => !tool.IsBusy && tool.Sections[0].Table.Rows.Count == 1, "the report for the object");
                tool.Sections[0].Table.Rows[0].ShouldBe(["orders", "USER_TABLE", db, "1"]);
                h.Screenshot("sqlserver-reports-custom");

                u.TypeInto(u.Find<TextBox>("Minimum rows"), "5000");
                u.Click(u.Find<Button>(T("MsReports.Run")));
                await Until(() => !tool.IsBusy && tool.Sections[0].Table.Rows.Count == 0, "the report with more rows asked for");

                // Refreshed: the list of databases loads again.
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !tool.IsBusy && tool.Status == Format("MsReports.Loaded", 16), "the refresh");
                tool.Databases.ShouldContain(db);
            }
        }
        finally
        {
            await holder.DisposeAsync();
            await Server.DropDatabaseAsync(db);
        }
    }
}
