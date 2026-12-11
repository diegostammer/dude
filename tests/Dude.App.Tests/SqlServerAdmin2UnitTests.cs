using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edge cases of the SQL Server administration and monitoring tools without a server: restored tabs, views without a
/// tool, commands with nothing to act on, the hints' advice, failovers that need no :CONNECT and odd input.
/// </summary>
public class SqlServerAdmin2UnitTests
{
    private static string Format(string key, params object[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, T(key), values);

    private static DataSource Source(Harness h, string driver = "sqlserver") =>
        h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = driver, Host = "localhost", Port = 1, User = "sa" });

    [AvaloniaFact]
    public void Tool_tabs_come_back_from_their_id()
    {
        using var h = new Harness();
        var source = Source(h);
        h.ViewModel.CreateDocument(TuningAdvisorViewModel.KindName, $"{TuningAdvisorViewModel.KindName}:{source.Id:N}").ShouldBeOfType<TuningAdvisorViewModel>();
        h.ViewModel.CreateDocument(AssessmentViewModel.KindName, $"{AssessmentViewModel.KindName}:{source.Id:N}").ShouldBeOfType<AssessmentViewModel>();
        h.ViewModel.CreateDocument(InsightsViewModel.KindName, $"{InsightsViewModel.KindName}:{source.Id:N}").ShouldBeOfType<InsightsViewModel>().OpenAdmin.ShouldNotBeNull();
    }

    [AvaloniaFact]
    public void Health_checks_are_the_assessment_on_sql_server_and_the_health_tab_elsewhere()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = null;
        h.ViewModel.OpenAdmin("health", new DataSourceNode(explorer, Source(h))).ShouldBeOfType<AssessmentViewModel>();
        h.ViewModel.OpenAdmin("health", new DataSourceNode(explorer, Source(h, "postgresql"))).ShouldBeOfType<HealthViewModel>();
    }

    [AvaloniaFact]
    public void A_tool_view_without_a_tool_shows_nothing()
    {
        foreach (var view in new Control[] { new InsightsView(), new TuningAdvisorView(), new AssessmentView() })
        {
            var window = new Window { Content = view };
            window.Show();
            Harness.Pump();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Commands_with_nothing_to_act_on_do_nothing()
    {
        using var h = new Harness();
        var source = Source(h);

        // The tuning advisor: no report to save or open, no database from the console, odd budgets.
        var tuning = new TuningAdvisorViewModel(h.Services, source);
        await tuning.SaveReport();
        tuning.OpenRecommendations();
        tuning.Database = "kept";
        tuning.Analyze("SELECT 1", null);
        tuning.Analyze("SELECT 2", string.Empty);
        (tuning.Workload, tuning.Database).ShouldBe(("SELECT 2", "kept"));

        // The insights: a database widget run on master without a database, nothing to open the admin tabs with.
        new InsightsViewModel(h.Services, source).NewQuery(); // nobody listening
        var insights = new InsightsViewModel(h.Services, source) { OpenConsole = sql => tuning.Workload = sql };
        insights.BackUp();
        insights.Restore();
        insights.NewQuery();
        tuning.Workload.ShouldBeEmpty();
        insights.Database = "master";
        insights.NewQuery();
        tuning.Workload.ShouldBeEmpty();
        insights.Database = string.Empty;
        insights.NewQuery();
        tuning.Workload.ShouldBeEmpty();
        insights.Database = null;
        insights.InDatabase(new InsightWidget { Database = true }, "SELECT 1").ShouldContain("[master]");
        var widget = new InsightWidgetView(new InsightWidget { Name = "n", Type = "count" }, _ => { });
        widget.Show(TextTable.Empty);
        widget.Count.ShouldBeEmpty();

        // Script to job with nobody listening.
        new MsBackupViewModel(h.Services, source).ScriptToJob();
        new MsRestoreViewModel(h.Services, source).ScriptToJob();
    }

    [AvaloniaFact]
    public void Script_to_job_runs_where_the_form_works()
    {
        using var h = new Harness();
        var source = Source(h);
        var inDatabase = MsCategories.All.First(c => c.InDatabase).Key;
        var admin = new MsAdminViewModel(h.Services, source, category: inDatabase);
        admin.ScriptToJobCommand.CanExecute(null).ShouldBeTrue();
        var requests = new List<JobRequest>();
        admin.Task = new MsTask("t", null, _ => ["SELECT 1;"]);
        admin.ScriptToJob(); // nobody listening
        admin.JobRequested += (_, r) => requests.Add(r);
        admin.Database = "shop";
        admin.ScriptToJob();
        admin.Database = null;
        admin.ScriptToJob();
        var server = new MsAdminViewModel(h.Services, source, category: MsCategories.All.First(c => !c.InDatabase).Key);
        server.JobRequested += (_, r) => requests.Add(r);
        server.Task = new MsTask("t", null, _ => ["SELECT 1;"]);
        server.Database = "shop";
        server.ScriptToJob();
        requests.Select(r => r.Database).ShouldBe(["shop", "master", "master"]);
    }

    [AvaloniaFact]
    public void A_choice_offered_new_options_keeps_its_value_or_takes_the_first()
    {
        var field = new MsField("k", MsFieldKind.Choice, "label");
        field.Offer(["a", "b"]);
        field.Choice.ShouldBe("a");
        field.Choice = "b";
        field.Offer(["b", "c"]);
        field.Choice.ShouldBe("b");
        field.Offer(["c"]);
        field.Choice.ShouldBe("c");
    }

    [AvaloniaFact]
    public void The_hints_advice_says_what_the_trials_found()
    {
        TuningAdvisorViewModel.Advice(new HintReport([], false)).ShouldBeEmpty();
        TuningAdvisorViewModel.Advice(new HintReport([new HintTrial(string.Empty, 0, "bad")], false)).ShouldBe("bad");
        TuningAdvisorViewModel.Advice(new HintReport([new HintTrial("LOOP JOIN", 3)], true)).ShouldBeEmpty();
        TuningAdvisorViewModel.Advice(new HintReport([new HintTrial(string.Empty, 10), new HintTrial("HASH JOIN", 9.5)], false)).ShouldBe(Format("Tuning.HintNone", 10.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        TuningAdvisorViewModel.Advice(new HintReport([new HintTrial(string.Empty, 10), new HintTrial("HASH JOIN", 2)], false)).ShouldStartWith(Format("Tuning.HintBest", "HASH JOIN", "2", "10")[..10]);
    }

    [AvaloniaFact]
    public void Failovers_without_a_target_or_on_a_cluster_need_one_statement_at_most()
    {
        MsCategories.FailoverScript("ag", "NONE", "a", string.Empty, false, ["db"]).ShouldBeEmpty();
        MsCategories.FailoverScript("ag", "WSFC", "a", "b", false, ["db"]).ShouldBe([":CONNECT b\nALTER AVAILABILITY GROUP [ag] FAILOVER;"]);
        MsCategories.FailoverScript("ag", "WSFC", "a", "b", true, ["db"]).ShouldBe([":CONNECT b\nALTER AVAILABILITY GROUP [ag] FORCE_FAILOVER_ALLOW_DATA_LOSS;"]);
    }

    [AvaloniaFact]
    public void Only_a_SQL_Server_console_with_text_sends_it_to_the_tuning_advisor()
    {
        using var h = new Harness();
        var sent = new List<string>();
        var console = h.ViewModel.OpenConsole(Source(h));
        console.AnalyzeInTuningAdvisor(); // nothing to send
        console.Text = "  \n ";
        console.AnalyzeInTuningAdvisor();
        console.Text = "SELECT 1";
        console.OpenTuningAdvisor = null;
        console.AnalyzeInTuningAdvisor(); // nobody listening
        console.OpenTuningAdvisor = sent.Add;
        console.AnalyzeInTuningAdvisor();
        sent.ShouldBe(["SELECT 1"]);
        var postgres = h.ViewModel.OpenConsole(Source(h, "postgresql"));
        postgres.Text = "SELECT 1";
        postgres.OpenTuningAdvisor = sent.Add;
        postgres.AnalyzeInTuningAdvisor();
        sent.Count.ShouldBe(1);
    }
}
