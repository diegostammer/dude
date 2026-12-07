using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server Agent as a user works with it on a real server: jobs built with T-SQL, PowerShell and CmdExec steps,
/// flow, output, tokens, schedules (own and shared) and notifications, saved, scripted, run, run at a step, stopped,
/// enabled and disabled, watched in the job list and history; operators, alerts on errors and performance
/// counters with their responses, proxies over credentials; and the server's and Agent's logs read, filtered,
/// cycled and exported.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlAgentUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("AUTO-0001", "AUTO-0050", "AUTO-0051", "AUTO-0052", "AUTO-0053", "AUTO-0055", "AUTO-0056", "AUTO-0057", "AUTO-0058", "AUTO-0059",
        "AUTO-0060", "AUTO-0061", "AUTO-0062", "AUTO-0063", "AUTO-0064")]
    public async Task Jobs_are_built_saved_run_stopped_and_watched()
    {
        var name = Unique("ui_job");
        var category = Unique("ui_cat");
        var op = Unique("ui_op");
        var shared = Unique("ui_shared");
        await Sql($"EXEC dbo.sp_add_operator @name = N'{op}', @email_address = N'ops@example.com'; EXEC dbo.sp_add_schedule @schedule_name = N'{shared}', @freq_type = 4, @freq_interval = 1, @freq_subday_type = 1, @active_start_time = 30000;");
        var (h, u, _) = Open();
        using (h)
        {
            var agent = await OpenTool<SqlAgentViewModel>(h, u, "Agent.Menu");
            agent.Title.ShouldBe(Format("Agent.Title", "Ms"));

            // A new job: its name, owner, a new category, description, enabled.
            u.Click(u.Find<Button>(T("Agent.NewJob")));
            u.TypeInto(u.Find<TextBox>(T("Agent.JobName")), name);
            u.TypeInto(u.Find<TextBox>(T("Agent.Owner")), "sa");
            u.Click(u.Find<Button>(T("Agent.NewCategory")));
            await u.AnswerPrompt(h, category);
            await Until(() => agent.Job!.Category == category, "the new category");
            u.Pick(T("Agent.Category"), category);
            u.TypeInto(u.Find<TextBox>(T("Agent.Description")), "made by the UI test");
            u.Check(T("Agent.JobEnabled"), false);
            u.Check(T("Agent.JobEnabled"));

            // Step 1: T-SQL with a token, its flow, retries and output.
            u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "first");
            u.Pick(T("Agent.StepType"), "TSQL");
            u.Pick(T("Agent.Database"), "master");
            u.TypeInto(u.Find<TextBox>(T("Agent.Command")), "PRINT 'job ' + N'");
            u.Pick(T("Agent.InsertToken"), "JOBNAME");
            agent.SelectedStep!.Command += "';";
            agent.SelectedStep.Command.ShouldBe("PRINT 'job ' + N'$(ESCAPE_SQUOTE(JOBNAME))';");
            u.Pick(T("Agent.OnSuccess"), T("Agent.Action.QuitWithSuccess"));
            u.Number(T("Agent.OnSuccessStep"), 0);
            u.Pick(T("Agent.OnFailure"), T("Agent.Action.GoToStep"));
            u.Number(T("Agent.OnFailureStep"), 4);
            u.Number(T("Agent.Retries"), 2);
            u.Number(T("Agent.RetryInterval"), 1);
            u.TypeInto(u.Find<TextBox>(T("Agent.OutputFile")), "/var/opt/mssql/log/" + name + ".txt");
            u.Check(T("Agent.AppendOutput"));
            u.Check(T("Agent.LogToTable"));
            u.Check(T("Agent.OutputToHistory"));
            u.Pick(T("Agent.RunAs"), string.Empty);

            // CmdExec, then PowerShell moved above it, a long wait, and a step added by mistake and removed.
            u.Click(u.Find<Button>(T("Agent.AddStep")));
            u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "shell");
            u.Pick(T("Agent.StepType"), "CmdExec");
            u.TypeInto(u.Find<TextBox>(T("Agent.Command")), "echo two");
            u.Click(u.Find<Button>(T("Agent.AddStep")));
            u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "ps");
            u.Pick(T("Agent.StepType"), "PowerShell");
            u.TypeInto(u.Find<TextBox>(T("Agent.Command")), "Write-Output 'three'");
            u.Click(u.Find<Button>(T("Agent.MoveUp")));
            u.Click(u.Find<Button>(T("Agent.AddStep")));
            u.TypeInto(u.Find<TextBox>(T("Agent.StepName")), "wait");
            u.TypeInto(u.Find<TextBox>(T("Agent.Command")), "WAITFOR DELAY '00:03:00';");
            u.Click(u.Find<Button>(T("Agent.AddStep")));
            u.Click(u.Find<Button>(T("Agent.RemoveStep")));
            agent.Job!.Steps.Select(s => s.Name).ShouldBe(["first", "ps", "shell", "wait"]);
            u.Number(T("Agent.StartStep"), 1);

            // A weekly schedule of its own, a shared one attached, and one added by mistake and removed.
            u.Click(u.Find<Button>(T("Agent.AddSchedule")));
            u.TypeInto(u.Find<TextBox>(T("Agent.ScheduleName")), name + "_weekly");
            u.Check(T("Agent.ScheduleEnabled"), false);
            u.Check(T("Agent.ScheduleEnabled"));
            u.Pick(T("Agent.Frequency"), T("Agent.Frequency.Weekly"));
            u.Number(T("Agent.Recurrence"), 2);
            u.Number(T("Agent.Interval"), 1);
            u.Pick(T("Agent.Occurrence"), T("Agent.First"));
            foreach (var day in new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" })
            {
                u.Check(T("Agent.Day." + day));
            }

            u.Check(T("Agent.Day.Sunday"), false);
            u.Check(T("Agent.Day.Saturday"), false);
            u.Check(T("Agent.Day.Monday"), false);
            u.Check(T("Agent.Day.Monday"));
            u.Pick(T("Agent.Repeat"), T("Agent.Subday.Minutes"));
            u.Number(T("Agent.RepeatEvery"), 30);
            u.TypeInto(u.Find<TextBox>(T("Agent.StartDate")), "2030-01-07");
            u.TypeInto(u.Find<TextBox>(T("Agent.StartTime")), "08:00:00");
            u.TypeInto(u.Find<TextBox>(T("Agent.EndTime")), "18:00:00");
            u.Pick(T("Agent.SharedSchedule"), shared);
            u.Click(u.Find<Button>(T("Agent.Attach")));
            u.Click(u.Find<Button>(T("Agent.AddSchedule")));
            u.Click(u.Find<Button>(T("Agent.RemoveSchedule")));
            ClickItem(u, T("Agent.Schedules"), shared);
            agent.SelectedSchedule!.Name.ShouldBe(shared);
            agent.Job.Schedules.Select(s => s.Name).ShouldBe([name + "_weekly", shared]);

            // Notifications: e-mail and page an operator, the event log, never deleted.
            u.Pick(T("Agent.EmailOperator"), op);
            u.Pick(T("Agent.EmailWhen"), T("Agent.Notify.OnFailure"));
            u.Pick(T("Agent.PageOperator"), op);
            u.Pick(T("Agent.PageWhen"), T("Agent.Notify.OnCompletion"));
            u.Pick(T("Agent.EventLog"), T("Agent.Notify.OnFailure"));
            u.Pick(T("Agent.AutoDelete"), T("Agent.Notify.Never"));
            h.Screenshot("sqlserver-agent-job");

            u.Click(u.Find<Button>(T("Agent.SaveJob")));
            await Done(agent, Format("Agent.Saved", name));
            await Until(() => agent.SelectedJob?.Name == name && agent.Job?.LoadedName == name && !agent.IsBusy, "the saved job to open");
            var job = (await Rows($"SELECT j.job_id, j.enabled, c.name, j.description, j.notify_level_email, j.notify_level_page, j.notify_level_eventlog, j.delete_level, j.start_step_id FROM dbo.sysjobs j JOIN dbo.syscategories c ON c.category_id = j.category_id WHERE j.name = N'{name}'"))[0];
            job[1..].ShouldBe([(byte)1, category, "made by the UI test", 2, 3, 2, 0, 1]);
            var steps = await Rows($"SELECT step_name, subsystem, on_success_action, on_fail_action, on_fail_step_id, retry_attempts, retry_interval, flags, output_file_name, command FROM dbo.sysjobsteps WHERE job_id = '{job[0]}' ORDER BY step_id");
            steps.Select(s => $"{s[0]}:{s[1]}").ShouldBe(["first:TSQL", "ps:PowerShell", "shell:CmdExec", "wait:TSQL"]);
            steps[0][2..9].ShouldBe([(byte)1, (byte)4, 4, 2, 1, 22, "/var/opt/mssql/log/" + name + ".txt"]);
            steps[0][9].ShouldBe("PRINT 'job ' + N'$(ESCAPE_SQUOTE(JOBNAME))';");
            (await Rows($"SELECT s.name, s.freq_type, s.freq_interval, s.freq_recurrence_factor, s.freq_subday_type, s.freq_subday_interval, s.active_start_date, s.active_start_time, s.active_end_time FROM dbo.sysjobschedules js JOIN dbo.sysschedules s ON s.schedule_id = js.schedule_id WHERE js.job_id = '{job[0]}' ORDER BY s.name"))
                .Select(r => string.Join(",", r)).Order().ShouldBe(new[] { $"{name}_weekly,8,62,2,4,30,20300107,80000,180000", $"{shared},4,1,0,1,0,{(await Scalar($"SELECT active_start_date FROM dbo.sysschedules WHERE name = N'{shared}'"))},30000,235959" }.Order());

            // Its script opens in a console.
            u.Click(u.Find<Button>(T("Agent.ScriptJob")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldContain("sp_update_job");
            console.Text.ShouldContain("sp_add_jobstep");
            u.Click(u.TabHeader(h, agent));

            // The job activity monitor: filtered to the job, which runs and succeeds.
            u.TypeInto(u.Find<TextBox>(T("Agent.Filter")), name);
            await Until(() => agent.Jobs.Count == 1, "the filtered job list");
            await RefreshUntil(u, agent, () => agent.Jobs.Count == 1 && !string.IsNullOrEmpty(agent.Jobs[0].NextRun), "the job's next run"); // the Agent works it out a moment later
            var grid = u.Find<DataGrid>(T("Agent.Jobs"));
            u.ClickCell(grid, 0, T("Agent.JobName"));
            await Until(() => !agent.IsBusy && agent.Job?.LoadedName == name, "the job to open");
            agent.Jobs[0].Category.ShouldBe(category);
            u.Click(u.Find<Button>(T("Agent.Start")));
            await Done(agent, Format("Agent.Started", name));
            await RefreshUntil(u, agent, () => agent.Jobs[0].Outcome == T("Agent.Outcome.1") && agent.Jobs[0].Status == T("Agent.Idle"), "the job to succeed");
            agent.Jobs[0].LastRun.ShouldNotBeEmpty();

            // Started at its waiting step, seen running, and stopped.
            ClickItem(u, T("Agent.Steps"), "wait");
            (agent.SelectedStep!.Subsystem, agent.SelectedStep.Database).ShouldBe(("TSQL", "master")); // refreshes keep what the drop-downs show
            u.Click(u.Find<Button>(T("Agent.StartAtStep")));
            await Done(agent, Format("Agent.Started", name));
            await RefreshUntil(u, agent, () => agent.Jobs[0].Status == Format("Agent.RunningStep", "4"), "the job to run its fourth step");
            h.Screenshot("sqlserver-agent-running");
            u.Click(u.Find<Button>(T("Agent.Stop")));
            await Done(agent, Format("Agent.Stopped", name));
            await RefreshUntil(u, agent, () => agent.Jobs[0].Status == T("Agent.Idle") && agent.Jobs[0].Outcome == T("Agent.Outcome.3"), "the job to stop");

            // Its runs in the logs, as job history.
            u.Click(u.Find<TabItem>(T("Agent.Logs")));
            u.Pick(T("Agent.Log"), T("Agent.Log.History"));
            await Until(() => !agent.IsBusy && agent.LogEntries.Any(e => e.Text.StartsWith(name + ":", StringComparison.Ordinal)), "the job in the history log");

            // History of the job, then of every job; the job's own cleared (not when the user says no).
            u.Click(u.Find<TabItem>(T("Agent.History")));
            await Until(() => agent.History.Any(r => r.Status == T("Agent.Outcome.3")) && agent.History.Any(r => r.Status == T("Agent.Outcome.1")), "the job's history");
            u.ClickCell(u.Find<DataGrid>(T("Agent.History")), 0, T("Agent.Message"));
            u.Check(T("Agent.AllJobs"));
            await Until(() => !agent.IsBusy && agent.AllHistory, "every job's history");
            u.Check(T("Agent.AllJobs"), false);
            await Until(() => !agent.IsBusy && agent.History.Count > 0, "the job's history again");
            u.Click(u.Find<Button>(T("Agent.ClearHistory")));
            await No(h, u);
            await Until(() => !agent.IsBusy, "nothing cleared");
            agent.History.Count.ShouldBeGreaterThan(0);
            u.Click(u.Find<Button>(T("Agent.ClearHistory")));
            await Yes(h, u);
            await Until(() => !agent.IsBusy && agent.History.Count == 0, "the cleared history");
            (await Scalar($"SELECT COUNT(*) FROM dbo.sysjobhistory WHERE job_id = '{job[0]}'")).ShouldBe(0);

            // Disabled and enabled again from the list, then deleted.
            u.Click(u.Find<TabItem>(T("Agent.Jobs")));
            u.Click(u.Find<Button>(T("Agent.Toggle")));
            await RefreshUntil(u, agent, () => agent.Jobs[0].Enabled == T("Common.No"), "the disabled job");
            (await Scalar($"SELECT enabled FROM dbo.sysjobs WHERE name = N'{name}'")).ShouldBe((byte)0);
            u.Click(u.Find<Button>(T("Agent.Toggle")));
            await RefreshUntil(u, agent, () => agent.Jobs[0].Enabled == T("Common.Yes"), "the enabled job");
            u.Click(u.Find<Button>(T("Agent.DeleteJob")));
            await No(h, u);
            agent.Jobs.Count.ShouldBe(1);
            u.Click(u.Find<Button>(T("Agent.DeleteJob")));
            await Yes(h, u);
            await Until(() => !agent.IsBusy && agent.Jobs.Count == 0 && agent.Job is null, "the deleted job");
            (await Scalar($"SELECT COUNT(*) FROM dbo.sysjobs WHERE name = N'{name}'")).ShouldBe(0);
            (await Scalar($"SELECT COUNT(*) FROM dbo.sysschedules WHERE name = N'{name}_weekly'")).ShouldBe(0); // its unused schedules go with it
        }

        await Sql($"EXEC dbo.sp_delete_operator @name = N'{op}'; IF EXISTS (SELECT 1 FROM dbo.sysschedules WHERE name = N'{shared}') EXEC dbo.sp_delete_schedule @schedule_name = N'{shared}', @force_delete = 1; EXEC dbo.sp_delete_category @class = N'JOB', @name = N'{category}';");
    }

    [AvaloniaFact]
    [Feature("AUTO-0065", "AUTO-0067", "AUTO-0068", "AUTO-0070", "AUTO-0071")]
    public async Task Operators_alerts_proxies_and_credentials_are_managed()
    {
        var op = Unique("ui_op");
        var error = Unique("ui_err");
        var counter = Unique("ui_perf");
        var credential = Unique("ui_cred");
        var proxy = Unique("ui_proxy");
        var response = Unique("ui_respond");
        await Sql($"EXEC dbo.sp_add_job @job_name = N'{response}'; EXEC dbo.sp_add_jobserver @job_name = N'{response}';");
        var (h, u, _) = Open();
        using (h)
        {
            var agent = await OpenTool<SqlAgentViewModel>(h, u, "Agent.Menu");

            // An operator on duty on weekdays, and one made by mistake and forgotten.
            u.Click(u.Find<TabItem>(T("Agent.Operators")));
            u.Click(u.Find<Button>(T("Agent.NewOperator")));
            u.Click(u.Find<Button>(T("Agent.Delete")));
            agent.Operators.ShouldNotContain(o => o.Name == T("Agent.NewOperator"));
            u.Click(u.Find<Button>(T("Agent.NewOperator")));
            u.TypeInto(u.Find<TextBox>(T("Agent.Name")), op);
            u.Check(T("Agent.Enabled"), false);
            u.Check(T("Agent.Enabled"));
            u.TypeInto(u.Find<TextBox>(T("Agent.EmailAddress")), "dba@example.com");
            u.TypeInto(u.Find<TextBox>(T("Agent.PagerAddress")), "pager@example.com");
            foreach (var day in new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" })
            {
                u.Check(T("Agent.Day." + day), day is not ("Sunday" or "Saturday"));
            }

            u.TypeInto(u.Find<TextBox>(T("Agent.StartTime")), "08:00:00");
            u.TypeInto(u.Find<TextBox>(T("Agent.EndTime")), "17:30:00");
            u.Click(u.Find<Button>(T("Agent.Save")));
            await Done(agent, Format("Agent.Saved", op));
            (await Rows($"SELECT enabled, email_address, pager_address, pager_days, weekday_pager_start_time, weekday_pager_end_time FROM dbo.sysoperators WHERE name = N'{op}'"))[0]
                .ShouldBe([(byte)1, "dba@example.com", "pager@example.com", (byte)62, 80000, 173000]);

            // An alert made by mistake is forgotten; then one on an error in a database with a message, that runs a
            // job and tells the operator.
            u.Click(u.Find<TabItem>(T("Agent.Alerts")));
            var alerts = agent.Alerts.Count;
            u.Click(u.Find<Button>(T("Agent.NewAlert")));
            u.Click(u.Find<Button>(T("Agent.Delete")));
            agent.Alerts.Count.ShouldBe(alerts);
            u.Click(u.Find<Button>(T("Agent.NewAlert")));
            u.TypeInto(u.Find<TextBox>(T("Agent.Name")), error);
            u.Check(T("Agent.Enabled"), false);
            u.Check(T("Agent.Enabled"));
            u.Pick(T("Agent.AlertType"), T("Agent.AlertKind.Event"));
            u.Number(T("Agent.Severity"), 0);
            u.Number(T("Agent.ErrorNumber"), 1205);
            u.Pick(T("Agent.Database"), "master");
            u.TypeInto(u.Find<TextBox>(T("Agent.Keyword")), error);
            u.Pick(T("Agent.RunJob"), response);
            u.Number(T("Agent.Delay"), 60);
            u.Check(T("Agent.DescribeByEmail"));
            u.Check(T("Agent.DescribeByPager"));
            u.TypeInto(u.Find<TextBox>(T("Agent.AlertMessage")), "Look at the deadlock.");
            u.Click(CheckIn(u, op, T("Agent.Email")));
            u.Click(CheckIn(u, op, T("Agent.Page")));
            h.Screenshot("sqlserver-agent-alert");
            u.Click(u.Find<Button>(T("Agent.Save")));
            await Done(agent, Format("Agent.Saved", error));
            (await Rows($"SELECT a.enabled, a.message_id, a.database_name, a.event_description_keyword, j.name, a.delay_between_responses, a.include_event_description, a.notification_message FROM dbo.sysalerts a JOIN dbo.sysjobs j ON j.job_id = a.job_id WHERE a.name = N'{error}'"))[0]
                .ShouldBe([(byte)1, 1205, "master", error, response, 60, 3, "Look at the deadlock."]);
            (await Scalar($"SELECT n.notification_method FROM dbo.sysnotifications n JOIN dbo.sysalerts a ON a.id = n.alert_id JOIN dbo.sysoperators o ON o.id = n.operator_id WHERE a.name = N'{error}' AND o.name = N'{op}'")).ShouldBe((byte)3);

            // An alert on a performance counter.
            u.Click(u.Find<Button>(T("Agent.NewAlert")));
            u.TypeInto(u.Find<TextBox>(T("Agent.Name")), counter);
            u.Pick(T("Agent.AlertType"), T("Agent.AlertKind.Performance"));
            u.TypeInto(u.Find<TextBox>(T("Agent.CounterObject")), "SQLServer:General Statistics");
            u.TypeInto(u.Find<TextBox>(T("Agent.Counter")), "User Connections");
            u.TypeInto(u.Find<TextBox>(T("Agent.Instance")), string.Empty);
            u.Pick(T("Agent.Comparator"), "<");
            u.Pick(T("Agent.Comparator"), ">");
            var limit = Random.Shared.Next(100_000, 900_000).ToString(System.Globalization.CultureInfo.InvariantCulture);
            u.TypeInto(u.Find<TextBox>(T("Agent.Threshold")), limit);
            u.Click(u.Find<Button>(T("Agent.Save")));
            await Done(agent, Format("Agent.Saved", counter));
            (await Scalar($"SELECT performance_condition FROM dbo.sysalerts WHERE name = N'{counter}'")).ShouldBe($"SQLServer:General Statistics|User Connections||>|{limit}");

            // Both alerts deleted.
            foreach (var alert in new[] { counter, error })
            {
                ClickItem(u, T("Agent.Alerts"), alert);
                u.Click(u.Find<Button>(T("Agent.Delete")));
                await Yes(h, u);
                await Until(() => !agent.IsBusy && agent.Alerts.All(a => a.Name != alert), "the deleted alert");
            }

            (await Scalar($"SELECT COUNT(*) FROM dbo.sysalerts WHERE name IN (N'{error}', N'{counter}')")).ShouldBe(0);

            // A credential, and a proxy over it for PowerShell and CmdExec; one grant taken back.
            u.Click(u.Find<TabItem>(T("Agent.Proxies")));
            u.Click(u.Find<Button>(T("Agent.NewCredential")));
            await u.AnswerPrompt(h, credential);
            await Until(() => h.ViewModel.Prompt.IsOpen, "the identity");
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await Until(() => !agent.IsBusy && !h.ViewModel.Prompt.IsOpen, "the cancelled credential");
            agent.CredentialNames.ShouldNotContain(credential);
            u.Click(u.Find<Button>(T("Agent.NewCredential")));
            await u.AnswerPrompt(h, credential);
            await u.AnswerPrompt(h, @"NT AUTHORITY\NETWORK SERVICE");
            await u.AnswerPrompt(h, "s3cret!");
            await Until(() => !agent.IsBusy && agent.CredentialNames.Contains(credential), "the new credential");
            u.Click(u.Find<Button>(T("Agent.NewProxy")));
            u.Click(u.Find<Button>(T("Agent.Delete")));
            u.Click(u.Find<Button>(T("Agent.NewProxy")));
            u.TypeInto(u.Find<TextBox>(T("Agent.Name")), proxy);
            u.Check(T("Agent.Enabled"), false);
            u.Check(T("Agent.Enabled"));
            u.Pick(T("Agent.Credential"), credential);
            u.TypeInto(u.Find<TextBox>(T("Agent.Description")), "runs shell steps");
            u.Check("CmdExec");
            u.Check("PowerShell");
            h.Screenshot("sqlserver-agent-proxy");
            u.Click(u.Find<Button>(T("Agent.Save")));
            await Done(agent, Format("Agent.Saved", proxy));
            const string Granted = "SELECT s.subsystem FROM dbo.sysproxysubsystem ps JOIN dbo.syssubsystems s ON s.subsystem_id = ps.subsystem_id JOIN dbo.sysproxies p ON p.proxy_id = ps.proxy_id WHERE p.name = N'{0}' ORDER BY s.subsystem";
            (await Rows(string.Format(System.Globalization.CultureInfo.InvariantCulture, Granted, proxy))).Select(r => r[0]).ShouldBe(["CmdExec", "PowerShell"]);
            (await Scalar($"SELECT c.name FROM dbo.sysproxies p JOIN sys.credentials c ON c.credential_id = p.credential_id WHERE p.name = N'{proxy}'")).ShouldBe(credential);
            await Until(() => !agent.IsBusy && agent.SelectedProxy?.Name == proxy, "the saved proxy");
            ClickItem(u, T("Agent.Proxies"), proxy);
            u.Check("PowerShell", false);
            u.Click(u.Find<Button>(T("Agent.Save")));
            await Done(agent, Format("Agent.Saved", proxy));
            (await Rows(string.Format(System.Globalization.CultureInfo.InvariantCulture, Granted, proxy))).Select(r => r[0]).ShouldBe(["CmdExec"]);
            u.Click(u.Find<Button>(T("Agent.Delete")));
            await Yes(h, u);
            await Until(() => !agent.IsBusy && agent.Proxies.All(p => p.Name != proxy), "the deleted proxy");
            u.Pick(T("Agent.Credentials"), credential);
            u.Click(u.Find<Button>(T("Agent.DropCredential")));
            await Yes(h, u);
            await Until(() => !agent.IsBusy && !agent.CredentialNames.Contains(credential), "the dropped credential");
            (await Scalar($"SELECT COUNT(*) FROM sys.credentials WHERE name = N'{credential}'")).ShouldBe(0);

            // The operator kept when the user says no, then deleted.
            u.Click(u.Find<TabItem>(T("Agent.Operators")));
            ClickItem(u, T("Agent.Operators"), op);
            u.Click(u.Find<Button>(T("Agent.Delete")));
            await No(h, u);
            agent.Operators.ShouldContain(o => o.Name == op);
            u.Click(u.Find<Button>(T("Agent.Delete")));
            await Yes(h, u);
            await Until(() => !agent.IsBusy && agent.Operators.All(o => o.Name != op), "the deleted operator");
        }

        await Sql($"EXEC dbo.sp_delete_job @job_name = N'{response}';");
    }

    [AvaloniaFact]
    [Feature("AUTO-0074", "MONI-0116", "MONI-0117")]
    public async Task Logs_are_read_filtered_cycled_and_exported()
    {
        var (h, u, dialogs) = Open();
        using (h)
        {
            var agent = await OpenTool<SqlAgentViewModel>(h, u, "Agent.Menu");
            u.Click(u.Find<TabItem>(T("Agent.Logs")));

            // SQL Server's log, filtered to the lines that name the server.
            u.Pick(T("Agent.Log"), T("Agent.Log.Server"));
            await Until(() => !agent.IsBusy && agent.LogEntries.Count > 0, "the server's log");
            var all = agent.LogEntries.Count;
            u.TypeInto(u.Find<TextBox>(T("Agent.Filter")), "Microsoft SQL Server");
            await Until(() => agent.LogEntries.Count > 0 && agent.LogEntries.Count < all, "the filtered log");
            u.ClickCell(u.Find<DataGrid>(T("Agent.Logs")), 0, T("Agent.Message"));
            h.Screenshot("sqlserver-agent-log");

            // A new log: the old one is now an archive.
            var archives = agent.LogChoices.Count;
            u.Click(u.Find<Button>(T("Agent.CycleLog")));
            await Done(agent, T("Agent.Cycled"));
            agent.LogChoices.Count.ShouldBeGreaterThanOrEqualTo(archives);
            agent.LogChoices.ShouldContain(c => c.Label == Format("Agent.Log.Archive", T("Agent.Log.Server"), 1));

            // The shown lines saved as CSV.
            u.Pick(T("Agent.Log"), Format("Agent.Log.Archive", T("Agent.Log.Server"), 1));
            await Until(() => !agent.IsBusy && agent.LogEntries.Count > 0, "the archived log");
            var file = Path.Combine(Harness.RepoRoot, "artifacts", "sqlserver-agent-log-" + Guid.NewGuid().ToString("N")[..6] + ".csv");
            dialogs.SaveAs.Enqueue(file);
            u.Click(u.Find<Button>(T("Reports.Export")));
            await Until(() => File.Exists(file), "the exported log");
            var csv = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            csv.ShouldStartWith("time,source,detail,text");
            csv.ShouldContain("Microsoft SQL Server");
            File.Delete(file);

            // The Agent's log (cycled too), job history and Database Mail as logs.
            u.Pick(T("Agent.Log"), T("Agent.Log.Agent"));
            await Until(() => !agent.IsBusy && agent.SelectedLog?.Log == 2, "the Agent's log");
            u.TypeInto(u.Find<TextBox>(T("Agent.Filter")), string.Empty);
            await Until(() => agent.LogEntries.Count > 0, "the Agent's log lines");
            u.Click(u.Find<Button>(T("Agent.CycleLog")));
            await Done(agent, T("Agent.Cycled"));
            u.Pick(T("Agent.Log"), T("Agent.Log.History"));
            await Until(() => !agent.IsBusy && agent.SelectedLog?.Log == LogChoice.JobHistory, "the job history log");
            u.Pick(T("Agent.Log"), T("Agent.Log.Mail"));
            await Until(() => !agent.IsBusy && agent.SelectedLog?.Log == LogChoice.Mail, "the mail log");
            agent.StatusIsError.ShouldBeFalse(agent.Status);
        }
    }
}
