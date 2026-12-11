using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The tuning advisor as a user works with it on a real server: a query sent from the editor's menu is analyzed for
/// indexes and statistics with its estimated improvement and reports; workloads come from a file, the plan cache,
/// Query Store and a trace table; the recommendations are saved and opened in a console; and query hints are tried on
/// a statement within a time budget.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerTuningAdvisorUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Setup = """
        ALTER DATABASE CURRENT SET AUTO_CREATE_STATISTICS OFF;
        ALTER DATABASE CURRENT SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL);
        CREATE TABLE dbo.orders (id int IDENTITY PRIMARY KEY, customer int NOT NULL, amount decimal(9, 2) NOT NULL, pad char(200) NOT NULL DEFAULT 'x');
        INSERT dbo.orders (customer, amount) SELECT TOP (20000) ABS(CHECKSUM(NEWID())) % 500, ABS(CHECKSUM(NEWID())) % 1000 FROM sys.all_objects a CROSS JOIN sys.all_objects b;
        CREATE TABLE dbo.customers (id int PRIMARY KEY, name nvarchar(50) NOT NULL);
        INSERT dbo.customers SELECT DISTINCT customer, CONCAT(N'c', customer) FROM dbo.orders;
        CREATE TABLE dbo.trace (RowNumber int IDENTITY PRIMARY KEY, EventClass int, TextData ntext);
        INSERT dbo.trace (EventClass, TextData) VALUES
          (10, N'SELECT c.name, SUM(o.amount) FROM dbo.orders o JOIN dbo.customers c ON c.id = o.customer WHERE o.customer = 42 GROUP BY c.name'),
          (14, N'-- a login, not a batch'), (12, NULL);
        """;

    private const string Query = "SELECT c.name, SUM(o.amount) FROM dbo.orders o JOIN dbo.customers c ON c.id = o.customer WHERE o.customer < 20 AND o.amount > 5 GROUP BY c.name";

    private static async Task Analyzed(TuningAdvisorViewModel tool)
    {
        await Until(() => !tool.IsBusy && (tool.HasReport || tool.StatusIsError), "the analysis");
        tool.StatusIsError.ShouldBeFalse(tool.Status);
    }

    private static string Cell(TextTable table, int row, string column) => table.Rows[row][table.Columns.ToList().IndexOf(column)];

    [AvaloniaFact]
    [Feature("MONI-0111", "MONI-0112", "MONI-0113", "MONI-0114", "MONI-0115")]
    public async Task Workloads_are_tuned_reported_and_hints_tried()
    {
        var db = await Server.NewDatabaseAsync("dta", Setup);
        await Server.ExecuteAsync($"{Query}; EXEC sys.sp_query_store_flush_db;", db);
        try
        {
            var (h, u, dialogs) = Open(db);
            using (h)
            {
                // From the editor: the statement goes to the advisor, in the console's database.
                var console = h.ViewModel.OpenConsole(h.Services.DataSources.All.Single(s => s.Name == "Ms"));
                u.Write(h, console, Query);
                u.ChooseFromMenu(h.EditorOf(console), T("Tuning.AnalyzeMenu"));
                var tool = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TuningAdvisorViewModel>();
                await Loaded(tool);
                tool.Title.ShouldStartWith(Format("Tuning.Title", "Ms"));
                (tool.Database, tool.Workload, tool.HintStatement).ShouldBe((db, Query, Query));
                u.Find<TextBox>(T("Tuning.Workload")).Text.ShouldBe(Query);

                // The analysis: an index on the orders' customer, statistics, and the estimated improvement.
                u.Click(u.Find<Button>(T("Tuning.Analyze")));
                await Analyzed(tool);
                var index = tool.Recommendations.Rows.Single(r => r[0].StartsWith("dude_ix_orders_customer", StringComparison.Ordinal));
                index[3].ShouldStartWith($"CREATE NONCLUSTERED INDEX [{index[0]}] ON [dbo].[orders] ([customer]");
                tool.Recommendations.Rows.ShouldContain(r => r[3].StartsWith("CREATE STATISTICS", StringComparison.Ordinal));
                Cell(tool.Statements, 0, "uses").ShouldBe(index[0]);
                tool.Summary.ShouldStartWith(Format("Tuning.Analyzed", 1, 1, string.Empty).Split(';')[0]);
                tool.Status.ShouldBe(tool.Summary);
                (await Server.ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE name LIKE N'dude_ix_%'", db)).ShouldBe(0);
                h.Screenshot("mssql-tuning-advisor");

                // The reports saved, and the recommendations opened in a console to run.
                var report = Path.Combine(h.Root, "tuning.txt");
                dialogs.SaveAs.Enqueue(report);
                u.Click(u.Find<Button>(T("Tuning.SaveReport")));
                await Until(() => File.Exists(report), "the report file");
                var text = await File.ReadAllTextAsync(report);
                text.ShouldContain("Statement cost report");
                text.ShouldContain("Index usage report");
                text.ShouldContain(index[0] + "\t1");
                u.Click(u.Find<Button>(T("File.OpenInConsole")));
                h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldContain($"USE [{db}];\nGO\nCREATE NONCLUSTERED INDEX [{index[0]}]");
                u.Click(u.TabHeader(h, tool));

                // Typed, without statistics or indexes and with a budget that is not a number: nothing to recommend.
                u.TypeInto(u.Find<TextBox>(T("Tuning.Workload")), Query);
                u.Check(T("Tuning.Indexes"), false);
                u.Check(T("Tuning.Statistics"), false);
                u.Fill(T("Tuning.Budget"), "soon");
                var before = tool.Statements;
                u.Click(u.Find<Button>(T("Tuning.Analyze")));
                await Until(() => !tool.IsBusy && !ReferenceEquals(tool.Statements, before), "the plain analysis");
                tool.Recommendations.Rows.ShouldBeEmpty();
                u.Check(T("Tuning.Indexes"));
                u.Check(T("Tuning.Statistics"));
                u.Fill(T("Tuning.Budget"), "0");

                // A workload file with two batches (a USE left out), then one that does not compile.
                var file = Path.Combine(h.Root, "workload.sql");
                await File.WriteAllTextAsync(file, $"USE [{db}];\nGO\n{Query}\nGO\nSELECT * FROM dbo.nothing_here\nGO\n");
                dialogs.Files.Enqueue([file]);
                u.Click(u.Find<Button>(T("Tuning.OpenFile")));
                await Until(() => tool.Workload.Contains("nothing_here", StringComparison.Ordinal), "the workload file");
                u.Click(u.Find<Button>(T("Tuning.Analyze")));
                await Until(() => !tool.IsBusy && tool.Statements.Rows.Count == 2, "the file's analysis");
                Cell(tool.Statements, 1, "uses").ShouldContain("nothing_here");
                tool.Summary.ShouldStartWith(Format("Tuning.Analyzed", 1, 2, string.Empty).Split(';')[0]);

                // The plan cache, Query Store and a trace table as workloads, in the test's database (picked again).
                u.Pick(T("Agent.Database"), "master");
                u.Pick(T("Agent.Database"), db);
                foreach (var (source, label) in new[] { ("PlanCache", "Tuning.Source.PlanCache"), ("QueryStore", "Tuning.Source.QueryStore"), ("TraceTable", "Tuning.Source.TraceTable") })
                {
                    u.Pick(T("Tuning.Source"), T(label));
                    (tool.WorkloadSource.Key, tool.IsScript).ShouldBe((source, false));
                    if (source == "TraceTable")
                    {
                        u.Fill(T("Tuning.TraceTableName"), "dbo.trace");
                    }
                    else
                    {
                        u.Fill(T("Tuning.Top"), "50");
                    }

                    var previous = tool.Statements;
                    u.Click(u.Find<Button>(T("Tuning.Analyze")));
                    await Until(() => !tool.IsBusy && (!ReferenceEquals(tool.Statements, previous) || tool.StatusIsError), "the " + source + " workload");
                    tool.StatusIsError.ShouldBeFalse(tool.Status);
                    tool.Statements.Rows.ShouldContain(r => r[5].Contains("o.customer", StringComparison.Ordinal), source);
                    tool.Recommendations.Rows.ShouldContain(r => r[0].StartsWith("dude_ix_orders_customer", StringComparison.Ordinal), source);
                }

                tool.Statements.Rows.ShouldHaveSingleItem()[5].ShouldContain("= 42");

                // Hints: each is tried on the statement within the budget; the ones that make no plan say so.
                u.Fill(T("Tuning.HintStatement"), "SELECT COUNT(*) FROM dbo.orders a JOIN dbo.orders b ON a.id < b.id AND b.id < a.id + 3 WHERE a.id < 2000");
                u.Fill(T("Tuning.HintBudget"), "120");
                u.Click(u.Find<Button>(T("Tuning.FindHints")));
                await Until(() => !tool.IsBusy && tool.HintTrials.Rows.Count > 0, "the hints");
                tool.StatusIsError.ShouldBeFalse(tool.Status);
                tool.HintTrials.Rows.Count.ShouldBe(Dude.Tools.SqlServer.TuningAdvisor.Hints.Count);
                tool.HintTrials.Rows[0][0].ShouldBe(T("Tuning.NoHint"));
                tool.HintTrials.Rows.Single(r => r[0] == "MERGE JOIN")[2].ShouldNotBeEmpty();
                tool.HintAdvice.ShouldNotBeEmpty();
                tool.Status.ShouldBe(tool.HintAdvice);
                h.Screenshot("mssql-tuning-hints");

                // A budget too short: the hints stop after the statement as it is, the analysis of statements slow to plan after some.
                u.Fill(T("Tuning.HintStatement"), "WAITFOR DELAY '00:00:00.700'");
                u.Fill(T("Tuning.HintBudget"), "1");
                u.Click(u.Find<Button>(T("Tuning.FindHints")));
                await Until(() => !tool.IsBusy && tool.HintTrials.Rows.Count < Dude.Tools.SqlServer.TuningAdvisor.Hints.Count, "the hints out of time");
                tool.Status.ShouldBe(Format("Tuning.HintOutOfTime", tool.HintTrials.Rows.Count, Dude.Tools.SqlServer.TuningAdvisor.Hints.Count));
                u.Pick(T("Tuning.Source"), T("Tuning.Source.Script"));
                u.TypeInto(u.Find<TextBox>(T("Tuning.Workload")), string.Join("\nGO\n", Enumerable.Range(0, 200).Select(i => "SELECT COUNT(*) FROM sys.all_columns a JOIN sys.all_objects b ON b.object_id = a.object_id JOIN sys.all_parameters p ON p.object_id = b.object_id JOIN sys.all_sql_modules m ON m.object_id = b.object_id WHERE a.name LIKE N'x" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%'")));
                u.Fill(T("Tuning.Budget"), "1");
                var full = tool.Statements;
                u.Click(u.Find<Button>(T("Tuning.Analyze")));
                await Until(() => !tool.IsBusy && !ReferenceEquals(tool.Statements, full), "the analysis out of time");
                tool.Status.ShouldBe(Format("Tuning.OutOfTime", tool.Statements.Rows.Count, 200));

                // The data source's menu brings the same tab back.
                (await OpenTool<TuningAdvisorViewModel>(h, u, "Tuning.Menu")).Id.ShouldBe(tool.Id);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
            await Server.DropDatabaseAsync(db);
        }
    }
}
