using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.Tests;

/// <summary>Activity Monitor's commands with nothing selected or nobody listening, and its view with another document.</summary>
public class ActivityMonitorEdgeTests
{
    [AvaloniaFact]
    public async Task Nothing_selected_or_nobody_listening_does_nothing()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var monitor = new ActivityMonitorViewModel(h.Services, source);

        // The buttons are disabled with nothing selected; the commands then do nothing.
        await monitor.LivePlanCommand.ExecuteAsync(null);
        await monitor.ShowPlanCommand.ExecuteAsync(null);
        monitor.CopyQuery();
        monitor.IsBusy.ShouldBeFalse();
        monitor.Status.ShouldBeNull();

        // A selected query with no clipboard to copy it to.
        monitor.SelectedQuery = new ExpensiveListRow(new ExpensiveRow("select 1", "db", 1, 1, 1, 1, 1, 1, 1, "0x01"));
        monitor.CopyQuery();

        ViewAttach.Cycle(h, () => new ActivityMonitorView(), "not a document", monitor);
    }

    [AvaloniaFact]
    public async Task A_cached_plan_opens_only_where_someone_listens()
    {
        var driver = new ScriptedSqlServerDriver().Answer("dm_exec_query_plan", ["query_plan"], ["""<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" /></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>"""]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var monitor = new ActivityMonitorViewModel(h.Services, driver.Source(h))
        {
            SelectedQuery = new ExpensiveListRow(new ExpensiveRow("select 1", "db", 1, 1, 1, 1, 1, 1, 1, "0x01")),
        };
        await monitor.ShowPlanCommand.ExecuteAsync(null);
        monitor.StatusIsError.ShouldBeFalse(monitor.Status);
        var opened = new List<DudeDocument>();
        monitor.OpenDocument = opened.Add;
        await monitor.ShowPlanCommand.ExecuteAsync(null);
        opened.ShouldHaveSingleItem().ShouldBeOfType<SqlPlanViewModel>();
    }

    [AvaloniaFact]
    public async Task The_picked_query_stays_picked_when_the_figures_are_read_again()
    {
        var driver = new ScriptedSqlServerDriver()
            .Answer("RING_BUFFER_SCHEDULER_MONITOR", ["cpu", "waiting", "io", "batches"], [10, 0, 0, 0])
            .Answer("CONVERT(nvarchar(130), q.plan_handle, 1)", ["handle", "text", "db", "n", "cpu", "reads", "writes", "a", "b", "c"], ["0x01", "select 1", "db", 1, 1, 1, 1, 1, 1, 1]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var monitor = new ActivityMonitorViewModel(h.Services, driver.Source(h));
        await monitor.RefreshAsync();
        monitor.StatusIsError.ShouldBeFalse(monitor.Status);
        monitor.SelectedQuery.ShouldBeNull();
        monitor.SelectedQuery = monitor.Queries.ShouldHaveSingleItem();
        await monitor.RefreshAsync();
        monitor.SelectedQuery.ShouldNotBeNull().Row.PlanHandle.ShouldBe("0x01");
    }
}
