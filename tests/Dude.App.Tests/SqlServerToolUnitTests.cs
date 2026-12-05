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
        var window = new Window { Content = new SqlAgentView() };
        window.Show();
        Harness.Pump();
        window.Close();
    }
}
