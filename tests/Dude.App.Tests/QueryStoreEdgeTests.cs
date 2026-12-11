using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the Query Store tab that its end-to-end test does not reach: commands with nothing to act on, a server
/// before SQL Server 2022 (no hints), plans with nobody to open them, and the view without a tab.
/// </summary>
public sealed class QueryStoreEdgeTests
{
    private const string Showplan = """<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" /></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>""";

    private static DataSource Unreachable(Harness h) =>
        h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost", Port = 1, User = "sa" });

    /// <summary>SQL Server 2019 with one user database whose store recorded query 42 with two plans.</summary>
    private static ScriptedSqlServerDriver Server2019() => new ScriptedSqlServerDriver()
        .Answer("WHERE plan_id = ", ["query_plan"], [Showplan])
        .Answer("WHERE p.query_id = 42", ["plan_id", "forced", "executions", "duration", "last", "failures", "reason"],
            [7L, false, 3L, 1.5, DateTime.UtcNow, 0L, ""], [8L, false, 3L, 9.5, DateTime.UtcNow, 0L, ""])
        .Answer("ORDER BY a.total DESC", ["query_id", "text", "object", "plans", "executions", "total", "average", "maximum", "deviation"],
            [42L, "SELECT 1", "", 2L, 6L, 33.0, 5.5, 9.5, 4.0])
        .Answer("FROM sys.databases WHERE database_id > 4", ["name"], ["shop"])
        .Answer("ProductMajorVersion", ["major"], [15])
        .Answer("FROM sys.database_query_store_options", ["desired", "actual", "capture", "max", "current", "stale", "flush", "interval", "plans", "cleanup", "waits"],
            ["READ_WRITE", "READ_WRITE", "AUTO", 100L, 1L, 30L, 900L, 60L, 200L, "AUTO", "ON"]);

    [AvaloniaFact]
    public async Task Query_Store_commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var qs = new QueryStoreViewModel(h.Services, Unreachable(h)) { Confirm = (_, _) => Task.FromResult(false) };
        await qs.SaveOptions();
        await qs.ClearData();
        await qs.ShowPlans();
        await qs.ForcePlan();
        await qs.UnforcePlan();
        await qs.SaveHints();
        qs.TrackQuery();
        qs.Status.ShouldBeNull();
        (qs.HasQuery, qs.CanSetHints, qs.IsTracked, qs.HasMetric).ShouldBe((false, false, false, true));

        // Without a database the settings change nothing; a purge not confirmed does not run.
        qs.Report = QueryStoreViewModel.Reports.Single(r => r.Value == QueryStoreReport.Overall);
        qs.HasMetric.ShouldBeFalse();
        qs.Options = new QueryStoreOptions();
        await qs.SaveOptions();
        qs.Status.ShouldBeNull();
        qs.Database = "shop"; // without a server, the reload fails
        await Until(() => qs.StatusIsError, "the reload to fail");
        qs.Status = null;
        await qs.ClearData();
        qs.Status.ShouldBeNull();

        // A database whose settings have not been read: nothing to save.
        var fresh = new QueryStoreViewModel(h.Services, Unreachable(h), id: "fresh") { Database = "shop" };
        await fresh.SaveOptions();
        fresh.Options.ShouldBeNull();
        await Until(() => !fresh.IsBusy, "the failed reload");
    }

    [AvaloniaFact]
    public async Task A_server_before_2022_has_no_hints_and_plans_with_nobody_to_open_them_open_nothing()
    {
        var driver = Server2019();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var qs = new QueryStoreViewModel(h.Services, driver.Source(h));
        qs.EnsureStarted();
        await Until(() => !qs.IsBusy && qs.Table.Rows.Count == 1, "the top queries");
        qs.StatusIsError.ShouldBeFalse(qs.Status);
        qs.HintsAvailable.ShouldBeFalse();

        // The query chosen: its plans, but no hints to read or save.
        qs.SelectedRows.Add(qs.Table.Rows[0]);
        await Until(() => !qs.IsBusy && qs.PlanTable.Rows.Count == 2, "the plans");
        qs.SelectedQuery.ShouldBe(42);
        qs.Hints.ShouldBeEmpty();
        qs.CanSetHints.ShouldBeFalse();
        var sent = driver.Executed.Count;
        qs.Hints = "OPTION (MAXDOP 1)";
        await qs.SaveHints();
        driver.Executed.Count.ShouldBe(sent);
        driver.Executed.ShouldNotContain(s => s.Contains("query_store_query_hints", StringComparison.Ordinal));

        // No plan chosen: nothing shown or forced.
        await qs.ShowPlans();
        await qs.ForcePlan();
        driver.Executed.Count.ShouldBe(sent);

        // A plan chosen, with nobody to open its tab: read, then dropped.
        qs.SelectedPlans.Add(qs.PlanTable.Rows[0]);
        await qs.ShowPlans();
        qs.StatusIsError.ShouldBeFalse(qs.Status);
        driver.Executed.ShouldContain(s => s.Contains("WHERE plan_id = 7", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void The_view_without_a_tab_starts_nothing()
    {
        var window = new Window { Content = new QueryStoreView { DataContext = "not a tab" } };
        window.Show();
        Harness.Pump();
        window.Close();
    }
}
