using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The Agent's step types and alerts that need SQL Server on Windows: Integration Services package steps (catalog, msdb
/// and file packages with their environment, parameters and runtime), Analysis Services command and query steps, and
/// WMI event alerts. The Linux server takes the Analysis Services steps as they are; it lists no SSIS subsystem, so the
/// test registers one in msdb for its run, and it refuses WMI alerts (no WMI), which the tab reports. The statements
/// are read back from the server and from the alert's script.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlAgentSsisUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string RegisterSsis = """
        IF NOT EXISTS (SELECT 1 FROM dbo.syssubsystems WHERE subsystem = N'SSIS')
          INSERT dbo.syssubsystems (subsystem_id, subsystem, description_id, subsystem_dll, agent_exe, start_entry_point, event_entry_point, stop_entry_point, max_worker_threads)
          VALUES (11, N'SSIS', 14565, N'DTSSSS.DLL', N'DTExec.exe', N'DtsStartFunction', N'DtsEventFunction', N'DtsStopFunction', 100);
        """;

    [AvaloniaFact]
    [Feature("AUTO-0054")]
    public async Task Integration_and_analysis_services_steps_are_built_saved_and_read_back()
    {
        var name = Unique("ui_ssis");
        var registered = (int)(await Scalar("SELECT COUNT(*) FROM dbo.syssubsystems WHERE subsystem = N'SSIS'"))! == 0;
        await Sql(RegisterSsis);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var agent = await OpenTool<SqlAgentViewModel>(h, u, "Agent.Menu");
                agent.Subsystems.ShouldContain("SSIS");
                u.Click(u.Find<Button>(T("Agent.NewJob")));
                u.TypeInto(u.Find<TextBox>(T("Agent.JobName")), name);

                // A catalog package: server, path, environment, parameters and the 32-bit runtime make its command.
                u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "load");
                u.Pick(T("Agent.StepType"), "SSIS");
                u.TryFind<ComboBox>(T("Agent.Database")).ShouldBeNull();
                u.Pick(T("Agent.PackageSource"), T("Agent.Package.Catalog"));
                u.TypeInto(u.Find<TextBox>(T("Agent.PackageServer")), "etl01");
                u.TypeInto(u.Find<TextBox>(T("Agent.PackagePath")), @"\SSISDB\Sales\Loads\Daily.dtsx");
                u.TypeInto(u.Find<TextBox>(T("Agent.EnvironmentReference")), "3");
                u.TypeInto(u.Find<TextBox>(T("Agent.PackageParameters")), "$Project::Region=EU\n$Package::Batch=10");
                u.Check(T("Agent.Use32Bit"));
                u.Find<TextBox>(T("Agent.Command")).IsReadOnly.ShouldBeTrue();
                agent.SelectedStep!.Command.ShouldBe("""/ISSERVER "\"\SSISDB\Sales\Loads\Daily.dtsx\"" /SERVER "\"etl01\"" /X86 /ENVREFERENCE 3 /Par "\"$Project::Region\"";"\"EU\"" /Par "\"$Package::Batch\"";"\"10\"" /CALLERINFO SQLAGENT /REPORTING E""");
                h.Screenshot("sqlserver-agent-ssis-step");

                // A package in msdb, then one on the file system (no server, environment or parameters).
                u.Click(u.Find<Button>(T("Agent.AddStep")));
                u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "msdb");
                u.Pick(T("Agent.StepType"), "SSIS");
                u.Pick(T("Agent.PackageSource"), T("Agent.Package.SqlServer"));
                u.TryFind<TextBox>(T("Agent.EnvironmentReference")).ShouldBeNull();
                u.TypeInto(u.Find<TextBox>(T("Agent.PackageServer")), "etl02");
                u.TypeInto(u.Find<TextBox>(T("Agent.PackagePath")), @"\Maintenance\Archive");
                agent.SelectedStep!.Command.ShouldBe("""/SQL "\"\Maintenance\Archive\"" /SERVER "\"etl02\"" /CHECKPOINTING OFF /REPORTING E""");
                u.Click(u.Find<Button>(T("Agent.AddStep")));
                u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "file");
                u.Pick(T("Agent.StepType"), "SSIS");
                u.Pick(T("Agent.PackageSource"), T("Agent.Package.FileSystem"));
                u.TypeInto(u.Find<TextBox>(T("Agent.PackagePath")), "/srv/etl/clean.dtsx");
                u.Check(T("Agent.Use32Bit"));
                u.Check(T("Agent.Use32Bit"), false);
                agent.SelectedStep!.Command.ShouldBe("""/FILE "\"/srv/etl/clean.dtsx\"" /CHECKPOINTING OFF /REPORTING E""");

                // Analysis Services: an XMLA command and an MDX query on a server and database of their own.
                u.Click(u.Find<Button>(T("Agent.AddStep")));
                u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "process");
                u.Pick(T("Agent.StepType"), "ANALYSISCOMMAND");
                u.TypeInto(u.Find<TextBox>(T("Agent.AnalysisServer")), "olap01");
                u.TypeInto(u.Find<TextBox>(T("Agent.AnalysisDatabase")), "SalesCube");
                u.TypeInto(u.Find<TextBox>(T("Agent.Command")), """<Process xmlns="http://schemas.microsoft.com/analysisservices/2003/engine"><Type>ProcessFull</Type></Process>""");
                u.Click(u.Find<Button>(T("Agent.AddStep")));
                u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "check");
                u.Pick(T("Agent.StepType"), "ANALYSISQUERY");
                u.TypeInto(u.Find<TextBox>(T("Agent.AnalysisServer")), "olap01");
                u.TypeInto(u.Find<TextBox>(T("Agent.AnalysisDatabase")), "SalesCube");
                u.TypeInto(u.Find<TextBox>(T("Agent.Command")), "SELECT [Measures].[Amount] ON 0 FROM [Sales]");
                h.Screenshot("sqlserver-agent-analysis-step");

                u.Click(u.Find<Button>(T("Agent.SaveJob")));
                await Done(agent, Format("Agent.Saved", name));
                var steps = await Rows($"SELECT s.step_name, s.subsystem, ISNULL(s.server, ''), ISNULL(s.database_name, ''), s.command FROM dbo.sysjobsteps s JOIN dbo.sysjobs j ON j.job_id = s.job_id WHERE j.name = N'{name}' ORDER BY s.step_id");
                steps.Select(s => string.Join("|", s)).ShouldBe(
                [
                    """load|SSIS|||/ISSERVER "\"\SSISDB\Sales\Loads\Daily.dtsx\"" /SERVER "\"etl01\"" /X86 /ENVREFERENCE 3 /Par "\"$Project::Region\"";"\"EU\"" /Par "\"$Package::Batch\"";"\"10\"" /CALLERINFO SQLAGENT /REPORTING E""",
                    """msdb|SSIS|||/SQL "\"\Maintenance\Archive\"" /SERVER "\"etl02\"" /CHECKPOINTING OFF /REPORTING E""",
                    """file|SSIS|||/FILE "\"/srv/etl/clean.dtsx\"" /CHECKPOINTING OFF /REPORTING E""",
                    """process|ANALYSISCOMMAND|olap01|SalesCube|<Process xmlns="http://schemas.microsoft.com/analysisservices/2003/engine"><Type>ProcessFull</Type></Process>""",
                    "check|ANALYSISQUERY|olap01|SalesCube|SELECT [Measures].[Amount] ON 0 FROM [Sales]",
                ]);

                // Opened again, the package fields come back from the command; a change rewrites it (sp_add_jobstep again).
                await Until(() => agent.Job?.LoadedName == name && !agent.IsBusy, "the saved job");
                ClickItem(u, T("Agent.Steps"), "load");
                u.Find<TextBox>(T("Agent.PackagePath")).Text.ShouldBe(@"\SSISDB\Sales\Loads\Daily.dtsx");
                u.Find<TextBox>(T("Agent.EnvironmentReference")).Text.ShouldBe("3");
                u.Find<CheckBox>(T("Agent.Use32Bit")).IsChecked.ShouldBe(true);
                u.TypeInto(u.Find<TextBox>(T("Agent.EnvironmentReference")), string.Empty);
                u.TypeInto(u.Find<TextBox>(T("Agent.PackageParameters")), string.Empty);
                ClickItem(u, T("Agent.Steps"), "process");
                u.Find<TextBox>(T("Agent.AnalysisServer")).Text.ShouldBe("olap01");
                u.Click(u.Find<Button>(T("Agent.SaveJob")));
                await Done(agent, Format("Agent.Saved", name));
                (await Scalar($"SELECT s.command FROM dbo.sysjobsteps s JOIN dbo.sysjobs j ON j.job_id = s.job_id WHERE j.name = N'{name}' AND s.step_id = 1"))
                    .ShouldBe("""/ISSERVER "\"\SSISDB\Sales\Loads\Daily.dtsx\"" /SERVER "\"etl01\"" /X86 /CALLERINFO SQLAGENT /REPORTING E""");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Sql($"IF EXISTS (SELECT 1 FROM dbo.sysjobs WHERE name = N'{name}') EXEC dbo.sp_delete_job @job_name = N'{name}';");
            if (registered)
            {
                await Sql("DELETE dbo.syssubsystems WHERE subsystem = N'SSIS';");
            }
        }
    }

    [AvaloniaFact]
    [Feature("AUTO-0069")]
    public async Task A_wmi_event_alert_is_scripted_and_sent_to_the_server()
    {
        var name = Unique("ui_wmi");
        var (h, u, _) = Open();
        using (h)
        {
            var agent = await OpenTool<SqlAgentViewModel>(h, u, "Agent.Menu");
            u.Click(u.Find<TabItem>(T("Agent.Alerts")));
            u.Click(u.Find<Button>(T("Agent.NewAlert")));
            u.TypeInto(u.Find<TextBox>(T("Agent.Name")), name);
            u.TryFind<TextBox>(T("Agent.WmiQuery")).ShouldBeNull();
            u.Pick(T("Agent.AlertType"), T("Agent.AlertKind.Wmi"));
            u.Find<TextBox>(T("Agent.WmiNamespace")).Text.ShouldBe(@"\\.\root\Microsoft\SqlServer\ServerEvents\MSSQLSERVER");
            u.TypeInto(u.Find<TextBox>(T("Agent.WmiNamespace")), @"\\.\root\Microsoft\SqlServer\ServerEvents\SALES");
            u.TypeInto(u.Find<TextBox>(T("Agent.WmiQuery")), "SELECT * FROM DEADLOCK_GRAPH");
            h.Screenshot("sqlserver-agent-wmi-alert");

            // The script shows what Save sends.
            u.Click(u.Find<Button>(T("Agent.ScriptAlert")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldContain($"""EXEC msdb.dbo.sp_add_alert @name=N'{name}', @enabled=1, @delay_between_responses=0, @include_event_description_in=0, @notification_message=N'', @job_name=NULL, @wmi_namespace=N'\\.\root\Microsoft\SqlServer\ServerEvents\SALES', @wmi_query=N'SELECT * FROM DEADLOCK_GRAPH';""");
            u.Click(u.TabHeader(h, agent));

            // SQL Server on Linux has no WMI: the Agent checks the query on the namespace and refuses it.
            u.Click(u.Find<Button>(T("Agent.Save")));
            await Until(() => !agent.IsBusy && agent.StatusIsError, "the server's answer");
            agent.Status.ShouldNotBeNull().ShouldContain("WMI");
            (await Scalar($"SELECT COUNT(*) FROM dbo.sysalerts WHERE name = N'{name}'")).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
    }
}
