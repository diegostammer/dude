using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The SQL Server tools' edge cases without a server: restored tabs, commands with nothing to act on, odd input.</summary>
public class SqlServerToolUnitTests
{
    private static DataSource Source(Harness h, string driver = "sqlserver", string? database = null) =>
        h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = driver, Host = "localhost", Port = 1, Database = database, User = "sa" });

    [AvaloniaFact]
    public void Tool_tabs_come_back_from_their_id_and_only_for_their_kinds()
    {
        using var h = new Harness();
        var source = Source(h);
        h.ViewModel.CreateDocument(SqlAgentViewModel.KindName, $"{SqlAgentViewModel.KindName}:{source.Id:N}").ShouldBeOfType<SqlAgentViewModel>().Source.Id.ShouldBe(source.Id);
        h.ViewModel.CreateDocument(SqlAgentViewModel.KindName, $"{SqlAgentViewModel.KindName}:{Guid.NewGuid():N}").ShouldBeNull();
        h.ViewModel.CreateDocument(ActivityMonitorViewModel.KindName, $"{ActivityMonitorViewModel.KindName}:{source.Id:N}").ShouldBeOfType<ActivityMonitorViewModel>();
        h.ViewModel.CreateDocument(QueryStoreViewModel.KindName, $"{QueryStoreViewModel.KindName}:{source.Id:N}").ShouldBeOfType<QueryStoreViewModel>();
        h.ViewModel.CreateDocument(XEventSessionsViewModel.KindName, $"{XEventSessionsViewModel.KindName}:{source.Id:N}").ShouldBeOfType<XEventSessionsViewModel>();
        h.ViewModel.CreateDocument(TSqltViewModel.KindName, $"{TSqltViewModel.KindName}:{source.Id:N}").ShouldBeOfType<TSqltViewModel>();
        h.ViewModel.CreateDocument(ReportsViewModel.KindName, $"{ReportsViewModel.KindName}:{source.Id:N}").ShouldBeOfType<ReportsViewModel>();
        h.ViewModel.CreateDocument("no-such-tool", $"no-such-tool:{source.Id:N}").ShouldBeNull();
    }

    [AvaloniaFact]
    public void The_explorer_offers_the_tools_for_SQL_Server_sources_only()
    {
        using var h = new Harness();
        var postgres = Source(h, "postgresql");
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Rebuild();
        explorer.IsSqlServerSource.ShouldBeFalse();
        var opened = 0;
        explorer.AdminRequested += (_, _) => opened++;
        explorer.Selected = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == postgres.Id);
        explorer.IsSqlServerSource.ShouldBeFalse();
        explorer.OpenSqlServerToolCommand.Execute(SqlAgentViewModel.KindName);
        opened.ShouldBe(0);
        var server = Source(h);
        explorer.Selected = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == server.Id);
        explorer.OpenSqlServerToolCommand.Execute(SqlAgentViewModel.KindName);
        opened.ShouldBe(1);

        // An explorer nobody listens to opens nothing.
        var alone = new ExplorerToolViewModel(h.Services);
        alone.Rebuild();
        alone.Selected = alone.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == server.Id);
        alone.IsSqlServerSource.ShouldBeTrue();
        alone.OpenSqlServerToolCommand.Execute(SqlAgentViewModel.KindName);
    }

    [AvaloniaFact]
    public async Task Agent_commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var agent = new SqlAgentViewModel(h.Services, Source(h, database: "shop"));
        await agent.SaveJob();
        agent.ScriptJob();
        await agent.StartJob(false);
        await agent.StopJob();
        await agent.ToggleJob();
        agent.AddStep();
        agent.RemoveStep();
        agent.MoveStepUp();
        agent.AddSchedule();
        agent.AttachSchedule();
        agent.RemoveSchedule();
        agent.Token = "JOBID";
        await agent.SaveAlert();
        await agent.DeleteAlert();
        await agent.SaveOperator();
        await agent.DeleteOperator();
        await agent.SaveProxy();
        await agent.DeleteProxy();
        await agent.DropCredential();
        agent.SelectedCredential = string.Empty;
        await agent.DropCredential();
        await agent.CycleLog();
        foreach (var log in new[] { LogChoice.Mail, 1, 2 })
        {
            agent.SelectedLog = new LogChoice("log", log, 0);
            await Until(() => !agent.IsBusy, "the log to fail");
            await agent.CycleLog(); // without a server, the log is not cycled
            agent.StatusIsError.ShouldBeTrue();
        }

        agent.SelectedLog = null;
        await agent.CycleLog();
        agent.ScheduleStart.ShouldBeEmpty();
        agent.ScheduleStart = "2030-01-01";

        // A new job runs in the source's database; without a console, its script goes nowhere.
        agent.NewJob();
        agent.Job!.Steps.ShouldHaveSingleItem().Database.ShouldBe("shop");
        agent.ScriptJob();
        agent.MoveStepUp();
        agent.SelectedStep = null;
        agent.RemoveStep();
        agent.MoveStepUp();
        agent.Token = "JOBID";
        agent.Job.Steps[0].Command.ShouldBeEmpty();
        agent.AttachSchedule();
        agent.RemoveSchedule();
        agent.AddSchedule();
        var start = agent.SelectedSchedule!.StartDate;
        agent.ScheduleStart = "next week";
        agent.SelectedSchedule.StartDate.ShouldBe(start);
        agent.SharedSchedule = agent.SelectedSchedule;
        agent.AttachSchedule();
        agent.Job.Schedules.ShouldHaveSingleItem();

        // A proxy without credentials to choose names none.
        agent.NewProxy();
        agent.SelectedProxy!.Credential.ShouldBeEmpty();

        // A job without a category lists none.
        new JobListRow(new AgentJobRow(Guid.Empty, "j", true)).Category.ShouldBeEmpty();
    }

    [Fact]
    public void Drop_down_lists_keep_the_entries_that_stay()
    {
        var list = new System.Collections.ObjectModel.ObservableCollection<string> { "b", "a", "gone" };
        var kept = list[0];
        SqlAgentViewModel.Sync(list, ["a", "b", "c"]);
        list.ShouldBe(["a", "b", "c"]);
        list.ShouldContain(kept);
    }

    [AvaloniaFact]
    public void A_new_job_runs_in_master_when_the_source_names_no_database()
    {
        using var h = new Harness();
        foreach (var database in new[] { null, string.Empty })
        {
            var agent = new SqlAgentViewModel(h.Services, Source(h, database: database));
            agent.NewJob();
            agent.Job!.Steps[0].Database.ShouldBe("master");
        }
    }

    [AvaloniaFact]
    public void A_tool_view_without_a_tool_shows_nothing()
    {
        foreach (var view in new Control[] { new SqlAgentView(), new ActivityMonitorView(), new SqlPlanView(), new QueryStoreView(), new XEventSessionsView(), new XEventViewerView(), new TSqltView(), new ReportsView() })
        {
            var window = new Window { Content = view };
            window.Show();
            Harness.Pump();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Activity_Monitor_commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var monitor = new ActivityMonitorViewModel(h.Services, Source(h));
        monitor.Tiles.Count.ShouldBe(4);
        await monitor.Kill();
        await monitor.LivePlan();
        await monitor.ShowPlan();
        monitor.CopyQuery();
        monitor.Status.ShouldBeNull();

        // Refreshes rest while the tab is hidden, and the timer skips a beat while one runs.
        monitor.AutoRefresh = false;
        monitor.AutoRefresh = true;
        monitor.Shown(true);
        monitor.Shown(false);
        monitor.IsBusy = true;
        monitor.Tick();
        monitor.Status.ShouldBeNull();
        monitor.IsBusy = false;
        monitor.Tick(); // without a server, the refresh fails
        await Until(() => monitor.StatusIsError, "the refresh to fail");
    }

    private const string Showplan = """<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" /></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>""";

    [AvaloniaFact]
    public async Task Plan_tabs_without_pickers_or_a_clipboard_do_nothing_and_a_failing_live_plan_stops()
    {
        var plan = new SqlPlanViewModel("p", Showplan);
        plan.ObjectKey.ShouldBe(plan.Id);
        plan.Status.ShouldBeNull();
        plan.Shown(true); // not live: nothing to follow
        await plan.Save();
        await plan.Compare();
        plan.CopyRaw(plan.Plan);
        Should.Throw<ArgumentNullException>(() => plan.CopyRaw(null!));
        plan.Path.ShouldBeNull();
        plan.IsComparing.ShouldBeFalse();

        // With them: the raw plan copied; no file picked, nothing saved.
        string? copied = null;
        plan.Copy = text => copied = text;
        plan.CopyRaw(plan.Plan);
        copied.ShouldBe(plan.Plan.RawText);
        plan.SaveFile = (_, _) => Task.FromResult<string?>(null);
        await plan.Save();
        plan.Path.ShouldBeNull();

        // A live plan whose server is gone keeps what it showed and says why.
        var live = new SqlPlanViewModel("live", Showplan, () => throw new InvalidOperationException("gone"));
        live.IsLive.ShouldBeTrue();
        live.Shown(true);
        live.Shown(false);
        var shown = live.Plan;
        await live.TickAsync();
        (live.IsLive, live.Status, live.Plan).ShouldBe((false, "gone", shown));
    }

    [AvaloniaFact]
    public void A_plan_view_follows_its_plan_on_screen_or_shows_nothing_without_one()
    {
        var window = new Window { Content = new SqlPlanView() };
        window.Show();
        var live = new SqlPlanViewModel("live", Showplan, () => Task.FromResult<string?>(null));
        window.Content = new SqlPlanView { DataContext = live };
        Harness.Pump();
        window.Close();
        live.IsLive.ShouldBeTrue();
    }

    [AvaloniaFact]
    public void A_plan_file_is_its_tab()
    {
        using var h = new Harness();
        var path = Path.Combine(h.Root, "a.sqlplan");
        File.WriteAllText(path, Showplan);
        var plan = SqlPlanViewModel.Open(path);
        (plan.Title, plan.Path, plan.ObjectKey).ShouldBe(("a.sqlplan", path, path));
    }

    [AvaloniaFact]
    public async Task Killing_a_process_is_asked_first()
    {
        using var h = new Harness();
        var monitor = new ActivityMonitorViewModel(h.Services, Source(h)) { Confirm = (_, _) => Task.FromResult(false) };
        monitor.SelectedProcess = new ProcessRow(51, "sa", "shop", "running", "SELECT", "app");
        await monitor.Kill();
        monitor.Status.ShouldBeNull();
        monitor.Confirm = null;
        await monitor.Kill(); // without a server, KILL fails
        monitor.StatusIsError.ShouldBeTrue();
        monitor.SelectedQuery = new ExpensiveListRow(new ExpensiveRow("SELECT 1", "shop", 0, 0, 0, 0, 0, 0, 1, "0x01"));
        monitor.CopyQuery(); // nowhere to copy to
    }

    [AvaloniaFact]
    public async Task Query_Store_commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var qs = new QueryStoreViewModel(h.Services, Source(h)) { Confirm = (_, _) => Task.FromResult(false) };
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
    }

    [AvaloniaFact]
    public async Task Extended_Events_commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var tool = new XEventSessionsViewModel(h.Services, Source(h)) { AskText = (_, suggested) => Task.FromResult<string?>(suggested) };
        await tool.StartSession();
        await tool.StopSession();
        await tool.DropSession();
        await tool.Watch();
        await tool.OpenFile(); // nobody opens the viewer
        tool.Status.ShouldBeNull();

        // A blank template chooses no events; an event is added once, and only when one is picked.
        tool.Template = XEventSessionsViewModel.Templates[2];
        tool.ChosenEvents.Count.ShouldBe(4);
        tool.Template = XEventSessionsViewModel.Templates[0];
        tool.ChosenEvents.ShouldBeEmpty();
        tool.AddEvent();
        tool.RemoveEvent();
        tool.SelectedAvailable = "sqlserver.login";
        tool.AddEvent();
        tool.AddEvent();
        tool.ChosenEvents.ShouldBe(["sqlserver.login"]);

        // A trace of a source without a database traces every database.
        tool.NewTrace();
        tool.TraceDatabase.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task An_event_viewer_without_events_or_a_session_does_nothing()
    {
        using var h = new Harness();
        var viewer = new XEventViewerViewModel(h.Services, Source(h), null, "/var/opt/mssql/log/x*.xel", trace: false);
        (viewer.IsLive, viewer.Watching).ShouldBe((false, false));
        await viewer.StopSession();
        viewer.FindNext(); // nothing to find
        viewer.Status.ShouldBeNull();

        // A merge needs both columns and a new name.
        viewer.MergeColumns();
        viewer.MergeFirst = "name";
        viewer.MergeColumns();
        viewer.MergeSecond = "timestamp";
        viewer.MergeColumns();
        viewer.MergeName = "name";
        viewer.MergeColumns();
        viewer.ColumnNames.ShouldBe(["name", "timestamp"]);
    }

    [Fact]
    public void Event_filters_compare_numbers_as_numbers_and_text_as_text()
    {
        var e = new XeEvent("sql_batch_completed", DateTimeOffset.UnixEpoch, new Dictionary<string, string> { ["duration"] = "900", ["batch_text"] = "SELECT 1" });
        bool Matches(string column, XeOperator op, string value) => new XeFilter(column, op, value).Matches(e);
        Matches("duration", XeOperator.Equals, "900").ShouldBeTrue();
        Matches("batch_text", XeOperator.NotEquals, "select 1").ShouldBeFalse();
        Matches("batch_text", XeOperator.Contains, "select").ShouldBeTrue();
        Matches("batch_text", XeOperator.NotContains, "select").ShouldBeFalse();
        Matches("duration", XeOperator.Greater, "1000").ShouldBeFalse(); // 900 < 1000, though "900" > "1000" as text
        Matches("duration", XeOperator.Less, "1000").ShouldBeTrue();
        Matches("batch_text", XeOperator.Greater, "A").ShouldBeTrue();
        Matches("batch_text", XeOperator.Less, "A").ShouldBeFalse();
        Matches("duration", XeOperator.Greater, "x").ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => new XeFilter("name", XeOperator.Equals, "x").Matches(null!));
    }

    [AvaloniaFact]
    public async Task tSQLt_commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var tool = new TSqltViewModel(h.Services, Source(h))
        {
            Confirm = (_, _) => Task.FromResult(false),
            AskText = (_, _) => Task.FromResult<string?>("x"),
            PickFiles = (_, _) => Task.FromResult<IReadOnlyList<string>>(["release.zip"]),
            Download = () => throw new InvalidOperationException("not asked"),
        };
        (tool.CanInstall, tool.IsInstalled, tool.HasClass, tool.HasTest).ShouldBe((false, false, false, false));
        tool.VersionText.ShouldBe(T("TSqlt.NotInstalled"));
        await tool.Install();
        await tool.InstallFromFile();
        await tool.Uninstall();
        await tool.NewTestClass();
        await tool.NewTest();
        await tool.EditTest();
        await tool.RunAll();
        await tool.RunClass();
        await tool.RunTest();
        tool.Status.ShouldBeNull();

        // With a database, an install not agreed to does not run (the database does not load without a server).
        tool.Database = "shop";
        await Until(() => tool.StatusIsError, "the load to fail");
        tool.Status = null;
        tool.CanInstall.ShouldBeTrue();
        await tool.Install();
        await tool.InstallFromFile();
        tool.Status.ShouldBeNull();

        // Nothing picked, nothing asked, nobody to open a console: nothing happens.
        tool.PickFiles = (_, _) => Task.FromResult<IReadOnlyList<string>>([]);
        await tool.InstallFromFile();
        tool.PickFiles = null;
        await tool.InstallFromFile();
        tool.SelectedClass = "c";
        tool.AskText = (_, _) => Task.FromResult<string?>(null);
        await tool.NewTest();
        tool.AskText = null;
        await tool.NewTest();
        tool.AskText = (_, _) => Task.FromResult<string?>("test x");
        await tool.NewTest(); // no console to open
        tool.Status.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Reports_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var tool = new ReportsViewModel(h.Services, Source(h)) { Launch = _ => throw new InvalidOperationException("not asked") };
        (tool.HasRun, tool.UsesDatabase, tool.HasParameters).ShouldBe((false, false, false));
        await tool.Run();
        await tool.ExportHtml();
        await tool.ExportCsv();
        await tool.Print();
        await tool.OpenCustom(); // no file dialog
        tool.PickFiles = (_, _) => Task.FromResult<IReadOnlyList<string>>([]);
        await tool.OpenCustom(); // nothing picked
        tool.Status.ShouldBeNull();

        // A file that cannot be read says why, and adds nothing.
        tool.PickFiles = (_, _) => Task.FromResult<IReadOnlyList<string>>([Path.Combine(h.Root, "missing.rdl")]);
        await tool.OpenCustom();
        tool.StatusIsError.ShouldBeTrue();
        (tool.Reports.Count, tool.SelectedReport).ShouldBe((15, null));

        // A report chosen then none: no parameters (the sections of a report without a server show its error).
        tool.SelectedReport = tool.Reports[0];
        await Until(() => !tool.IsBusy, "the run");
        tool.Sections.ShouldAllBe(s => s.HasError);
        tool.SelectedReport = null;
        tool.Parameters.ShouldBeEmpty();
    }
}
