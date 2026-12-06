using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server showplans as a user reads them: estimated and actual plans of a batch in the console with operator
/// properties, warnings, missing index hints, run-time I/O, the top operations, a found node and folded subtrees; a
/// pasted showplan; .sqlplan files opened, saved and compared side by side or stacked; and the live plan of a running
/// query that follows it until it is killed.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ShowplanUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Setup = """
        CREATE TABLE dbo.big (id int IDENTITY PRIMARY KEY, code varchar(20) NOT NULL, n int NOT NULL, pad char(200) NOT NULL DEFAULT '');
        INSERT dbo.big (code, n) SELECT TOP (20000) CONVERT(varchar(20), ROW_NUMBER() OVER (ORDER BY (SELECT 1))), ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 500
        FROM sys.all_objects a CROSS JOIN sys.all_objects b;
        CREATE INDEX ix_code ON dbo.big (code);
        """;

    private const string Batch = "SELECT n, COUNT(*) FROM dbo.big WHERE n = 5 GROUP BY n;\nSELECT id FROM dbo.big WHERE code = N'7';";

    [AvaloniaFact]
    [Feature("MONI-0001", "MONI-0002", "MONI-0003", "MONI-0004", "MONI-0007", "MONI-0084", "MONI-0085", "MONI-0086", "MONI-0087", "MONI-0088")]
    public async Task Estimated_and_actual_plans_show_operators_warnings_missing_indexes_and_io()
    {
        var db = await Server.NewDatabaseAsync("sp", Setup);
        try
        {
            var (h, u, _) = Open(db);
            using (h)
            {
                var console = h.ViewModel.OpenConsole(h.Services.DataSources.All.Single(s => s.Name == "Ms"));
                u.Write(h, console, Batch);

                // The estimated plan of the batch: a statement per query under the batch.
                u.Click(h.In<Button>(console, T("Console.Explain")));
                await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the estimated plan");
                var plan = console.Results.Single(r => r.Plan is not null).Plan!;
                plan.Plan.Analyzed.ShouldBeFalse();
                plan.Plan.Root.Operation.ShouldBe("Batch");
                plan.Plan.Root.Children.Select(c => c.Operation).ShouldBe(["SELECT", "SELECT"]);
                plan.All.ShouldContain(r => r.Node.Operation == "Clustered Index Scan" && r.Node.Relation == "dbo.big");

                // An operator's properties.
                var tree = h.In<TreeView>(console, T("Plan.Tree"));
                var scan = plan.All.First(r => r.Node.Operation == "Clustered Index Scan");
                u.Click(tree.GetVisualDescendants().OfType<TreeViewItem>().First(i => i.DataContext == scan && i.IsEffectivelyVisible));
                plan.SelectedRow.ShouldBe(scan);
                plan.Details.ShouldContain(d => d.Name == "Estimated I/O cost");
                plan.Details.ShouldContain(d => d.Name == "Predicate");

                // The warnings and the missing index, among the issues.
                u.Click(h.In<TabItem>(console, T("Plan.Issues")));
                plan.Issues.ShouldContain(i => i.Message.StartsWith(Format("Plan.Issue.MissingIndex", string.Empty), StringComparison.Ordinal) && i.Message.Contains("[dbo].[big] ([n])", StringComparison.Ordinal));
                plan.Issues.ShouldContain(i => i.Message.StartsWith(Format("Plan.Issue.Warnings", string.Empty), StringComparison.Ordinal) && i.Message.Contains("CONVERT_IMPLICIT", StringComparison.Ordinal));
                u.Click(h.In<ListBox>(console, T("Plan.Issues")).GetVisualDescendants().OfType<ListBoxItem>().First());

                // The top operations by cost, and the expensive scan found by name.
                u.Click(h.In<TabItem>(console, T("Plan.Statistics")));
                plan.ByOperation.ShouldContain(s => s.Name == "Clustered Index Scan");
                u.Click(h.In<TabItem>(console, T("Plan.Tree")));
                u.TypeInto(h.In<TextBox>(console, T("Plan.Search")), "Index Scan");
                plan.Visible.ShouldNotBeEmpty();
                plan.Visible.ShouldAllBe(r => r.Node.Operation.Contains("Index Scan", StringComparison.OrdinalIgnoreCase));
                u.TypeInto(h.In<TextBox>(console, T("Plan.Search")), string.Empty);

                // A statement's subtree folds away.
                var first = tree.GetVisualDescendants().OfType<TreeViewItem>().First(i => i.DataContext == plan.Roots[0].Children[0]);
                u.Click(first.GetVisualDescendants().OfType<ToggleButton>().First());
                first.IsExpanded.ShouldBeFalse();
                Harness.Pump();
                tree.GetVisualDescendants().OfType<TreeViewItem>().ShouldNotContain(i => i.DataContext == plan.Roots[0].Children[0].Children[0] && i.IsEffectivelyVisible);

                // The actual plan: rows and I/O each operator read.
                u.Click(h.In<Button>(console, T("Console.ExplainAnalyze")));
                await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is { Plan.Analyzed: true }), "the actual plan");
                var actual = console.Results.Single(r => r.Plan is { Plan.Analyzed: true }).Plan!;
                var read = actual.All.First(r => r.Node.Operation == "Clustered Index Scan");
                read.Node.ActualRows.ShouldBe(40);
                read.Node.Details["Actual logical reads"].ShouldNotBe("0");
                read.Node.Details.ShouldContainKey("Actual scans");
                actual.Plan.Root.Children.Count.ShouldBe(2);
                h.Screenshot("sqlserver-showplan-actual");
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Server.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0005", "MONI-0006", "MONI-0082", "MONI-0083")]
    public async Task Plan_files_are_opened_saved_compared_and_pasted()
    {
        var db = await Server.NewDatabaseAsync("sp", Setup);
        try
        {
            var (h, u, dialogs) = Open(db);
            using (h)
            {
                var console = h.ViewModel.OpenConsole(h.Services.DataSources.All.Single(s => s.Name == "Ms"));
                u.Write(h, console, "SELECT id FROM dbo.big WHERE code = '7'");
                u.Click(h.In<Button>(console, T("Console.Explain")));
                await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the seek plan");
                u.Click(h.In<Button>(console, T("Plan.CopyRaw")));
                var seek = (await h.ClipboardText()).ShouldNotBeNull();
                seek.ShouldContain("ShowPlanXML");

                // A copied showplan pasted back is shown; text that is not one is reported.
                u.Write(h, console, seek);
                u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
                console.Results[^1].Title.ShouldBe(T("Plan.Pasted"));
                console.Results[^1].Plan!.All.ShouldContain(r => r.Node.Operation == "Index Seek");
                u.Write(h, console, "<ShowPlanXML");
                u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
                console.Output[^1].ShouldBe(T("SqlPlan.NotAPlan"));

                // The plan, kept as a .sqlplan file, opens in a tab of its own.
                var seekFile = Path.Combine(h.Root, "seek.sqlplan");
                await File.WriteAllTextAsync(seekFile, seek, TestContext.Current.CancellationToken);
                u.RunCommand("Cmd.OpenFile");
                await u.AnswerPrompt(h, seekFile);
                var tab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlPlanViewModel>();
                tab.Title.ShouldBe("seek.sqlplan");
                tab.Plan.All.ShouldContain(r => r.Node.Operation == "Index Seek");
                tab.IsLive.ShouldBeFalse();

                // Saved under another name.
                var copy = Path.Combine(h.Root, "copy.sqlplan");
                dialogs.SaveAs.Enqueue(copy);
                u.Click(u.Find<Button>(T("SqlPlan.Save")));
                await Until(() => File.Exists(copy), "the saved plan");
                (await File.ReadAllTextAsync(copy, TestContext.Current.CancellationToken)).ShouldBe(seek);
                tab.Status.ShouldBe(Format("Reports.Saved", copy));
                tab.Path.ShouldBe(copy);
                u.Click(u.Find<Button>(T("SqlPlan.Save"))); // cancelled
                tab.Path.ShouldBe(copy);

                // Its raw XML copied and its diagram saved as a picture, from the tab.
                var view = h.Window.GetVisualDescendants().OfType<SqlPlanView>().Single(v => v.IsEffectivelyVisible);
                u.Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == T("Plan.CopyRaw")));
                (await h.ClipboardText()).ShouldBe(tab.Plan.RawText);
                var png = Path.Combine(h.Root, "seek.png");
                dialogs.SaveAs.Enqueue(png);
                u.Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == T("Plan.SavePng")));
                await Until(() => File.Exists(png), "the picture");
                tab.Status.ShouldBe(Format("Plan.Saved", png));
                u.Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == T("Plan.SavePng"))); // cancelled

                // Compared with the scan plan: side by side, then one above the other, each with its own properties.
                var scanFile = Path.Combine(h.Root, "scan.sqlplan");
                await File.WriteAllTextAsync(scanFile, await ScanPlan(db), TestContext.Current.CancellationToken);
                u.Click(u.Find<Button>(T("SqlPlan.Compare"))); // cancelled
                tab.IsComparing.ShouldBeFalse();
                dialogs.Files.Enqueue([scanFile]);
                u.Click(u.Find<Button>(T("SqlPlan.Compare")));
                await Until(() => tab.IsComparing, "the comparison");
                tab.OtherTitle.ShouldBe("scan.sqlplan");
                tab.Other!.All.ShouldContain(r => r.Node.Operation == "Clustered Index Scan");
                Harness.Pump();
                var plans = view.GetVisualDescendants().OfType<PlanView>().Where(p => p.IsEffectivelyVisible).ToList();
                plans.Select(p => p.DataContext).ShouldBe(new object[] { tab.Plan, tab.Other });
                plans[0].Bounds.Top.ShouldBe(plans[1].Bounds.Top);
                view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ShouldContain("scan.sqlplan");
                h.Screenshot("sqlserver-showplan-compare");
                u.Click(u.Find<CheckBox>(T("SqlPlan.Stacked")));
                Harness.Pump();
                plans = [.. view.GetVisualDescendants().OfType<PlanView>().Where(p => p.IsEffectivelyVisible)];
                plans[1].TranslatePoint(default, view)!.Value.Y.ShouldBeGreaterThan(plans[0].TranslatePoint(default, view)!.Value.Y);
                u.Click(u.Find<Button>(T("SqlPlan.CloseCompare")));
                tab.IsComparing.ShouldBeFalse();
                Harness.Pump();
                view.GetVisualDescendants().OfType<PlanView>().Count(p => p.IsEffectivelyVisible).ShouldBe(1);

                // A file that is not a plan is reported, in the comparison and when opened.
                var broken = Path.Combine(h.Root, "broken.sqlplan");
                await File.WriteAllTextAsync(broken, "<ShowPlanXML", TestContext.Current.CancellationToken);
                dialogs.Files.Enqueue([broken]);
                u.Click(u.Find<Button>(T("SqlPlan.Compare")));
                await Until(() => tab.Status == T("SqlPlan.NotAPlan"), "the broken comparison");
                tab.IsComparing.ShouldBeFalse();
                u.RunCommand("Cmd.OpenFile");
                await u.AnswerPrompt(h, broken);
                await Until(() => h.ViewModel.Toasts.Any(t => t.Title == "broken.sqlplan"), "the broken file's notice");
                h.ViewModel.Toasts.Single(t => t.Title == "broken.sqlplan").Message.ShouldBe(T("SqlPlan.NotAPlan"));
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Server.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0080", "MONI-0081")]
    public async Task A_live_plan_follows_its_query_until_it_ends()
    {
        var db = await Server.NewDatabaseAsync("sp", Setup);
        var app = Unique("dude_live");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await using var runner = new SqlConnection(new SqlConnectionStringBuilder(Server.ConnectionString(db)) { ApplicationName = app }.ConnectionString);
            await runner.OpenAsync(ct);
            await using var endless = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.big a CROSS JOIN dbo.big b CROSS JOIN dbo.big c WHERE a.n + b.n + c.n < 0 OPTION (MAXDOP 1)", runner) { CommandTimeout = 0 };
            var running = endless.ExecuteScalarAsync(ct);
            var (h, u, _) = Open(db);
            using (h)
            {
                var monitor = await OpenTool<ActivityMonitorViewModel>(h, u, "Activity.Menu");
                u.Click(u.Find<CheckBox>(T("Monitor.AutoRefresh")));
                u.TypeInto(u.Find<TextBox>(T("Agent.Filter")), app);
                await RefreshUntil(u, monitor, () => monitor.Processes.Any(p => p.Active), "the running query");
                u.ClickCell(u.Find<DataGrid>(T("Activity.Processes")), 0, T("Monitor.Pid"));
                u.Click(u.Find<Button>(T("Activity.LivePlan")));
                await Until(() => h.ViewModel.Factory.ActiveDocument is SqlPlanViewModel || monitor.StatusIsError, "the live plan");
                monitor.StatusIsError.ShouldBeFalse(monitor.Status);
                var live = (SqlPlanViewModel)h.ViewModel.Factory.ActiveDocument!;
                live.IsLive.ShouldBeTrue();
                live.Status.ShouldBe(T("SqlPlan.Live"));
                live.Plan.Plan.Analyzed.ShouldBe(Server.Major >= 15); // lightweight profiling gives live counts from SQL Server 2019

                // It reads itself again while shown.
                var shown = live.Plan;
                await Until(() => live.Plan != shown || !live.IsLive, "the plan to be read again");
                live.IsLive.ShouldBeTrue(live.Status);
                live.Plan.All.ShouldContain(r => r.Node.Relation == "dbo.big");
                h.Screenshot("sqlserver-showplan-live");

                // The query is killed; the plan keeps its last counts.
                u.Click(u.TabHeader(h, monitor));
                var session = monitor.Processes.Single(p => p.Active);
                u.ClickCell(u.Find<DataGrid>(T("Activity.Processes")), monitor.Processes.IndexOf(session), T("Monitor.Pid"));
                u.Click(u.Find<Button>(T("Monitor.Terminate")));
                await Yes(h, u);
                await Until(() => running.IsCompleted, "the query to end");
                await RefreshUntil(u, monitor, () => !monitor.Processes.Any(p => p.Active), "the query to be gone");
                u.Click(u.TabHeader(h, live));
                await Until(() => !live.IsLive, "the live plan to end");
                live.Status.ShouldBe(T("SqlPlan.Finished"));
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Server.DropDatabaseAsync(db);
        }
    }

    /// <summary>The estimated plan of a scan, as SQL Server gives it.</summary>
    private async Task<string> ScanPlan(string db)
    {
        await using var connection = new SqlConnection(Server.ConnectionString(db));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using (var on = new SqlCommand("SET SHOWPLAN_XML ON", connection))
        {
            await on.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var plan = new SqlCommand("SELECT n, COUNT(*) FROM dbo.big WHERE n = 5 GROUP BY n", connection);
        return (string)(await plan.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
