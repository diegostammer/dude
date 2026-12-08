using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>SQL Server Agent's T-SQL on a live server: jobs, steps, schedules, history, alerts, operators, proxies and logs.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlAgentTests(SqlServerTestServer server)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private async Task<JobDefinition> LoadAsync(Guid id) => SqlAgent.Job(
        id, (await server.RowsAsync(SqlAgent.JobQuery(id)))[0], await server.RowsAsync(SqlAgent.StepsQuery(id)), await server.RowsAsync(SqlAgent.SchedulesQuery(id)));

    [Fact]
    [Feature("AUTO-0051", "AUTO-0052", "AUTO-0055", "AUTO-0056", "AUTO-0057", "AUTO-0058", "AUTO-0060", "AUTO-0062", "AUTO-0063")]
    public async Task Jobs_are_created_changed_run_and_read_back_with_steps_schedules_and_history()
    {
        var name = Unique("job");
        var category = Unique("cat");
        var op = Unique("op");
        await server.ExecuteAsync(SqlAgent.AddCategory(category));
        await server.ExecuteAsync(SqlAgent.SaveOperator(new AgentOperator { Name = op, Email = "dba@example.com" }));
        (await server.RowsAsync(SqlAgent.CategoriesQuery)).Select(r => (string)r[0]!).ShouldContain(category);
        var job = new JobDefinition { Name = name, Description = "nightly", Category = category, Owner = "sa", EmailOperator = op, EmailLevel = NotifyLevel.OnFailure };
        job.Steps.Add(new JobStep
        {
            Name = "first",
            Command = "PRINT '" + SqlAgent.Token("JOBNAME") + "'",
            Database = "master",
            OnSuccess = StepAction.GoToStep,
            OnSuccessStep = 2,
            OnFailure = StepAction.GoToStep,
            OnFailureStep = 2,
            RetryAttempts = 1,
            RetryInterval = 1,
            OutputFile = "/var/opt/mssql/log/" + name + ".txt",
            AppendOutput = true,
            LogToTable = true,
            OutputToHistory = true,
        });
        job.Steps.Add(new JobStep { Name = "second", Command = "SELECT 1", OnSuccess = StepAction.QuitWithSuccess });
        var weekly = new JobSchedule { Name = name + "_weekly", Frequency = ScheduleFrequency.Weekly, Monday = true, Friday = true, StartTime = new TimeSpan(2, 30, 0) };
        job.Schedules.Add(weekly);
        await server.ExecuteAsync(SqlAgent.SaveJob(job), "msdb");

        var row = (await server.RowsAsync(SqlAgent.JobsQuery)).Select(SqlAgent.JobRow).Single(j => j.Name == name);
        row.Category.ShouldBe(category);
        row.Enabled.ShouldBeTrue();
        var loaded = await LoadAsync(row.Id);
        loaded.Description.ShouldBe("nightly");
        loaded.EmailOperator.ShouldBe(op);
        loaded.EmailLevel.ShouldBe(NotifyLevel.OnFailure);
        loaded.Steps.Select(s => s.Name).ShouldBe(["first", "second"]);
        var first = loaded.Steps[0];
        (first.OnSuccess, first.OnSuccessStep, first.RetryAttempts, first.AppendOutput, first.LogToTable, first.OutputToHistory).ShouldBe((StepAction.GoToStep, 2, 1, true, true, true));
        first.Command.ShouldContain("$(ESCAPE_SQUOTE(JOBNAME))");
        var schedule = loaded.Schedules.ShouldHaveSingleItem();
        (schedule.Frequency, schedule.Monday, schedule.Friday, schedule.Sunday, schedule.StartTime).ShouldBe((ScheduleFrequency.Weekly, true, true, false, new TimeSpan(2, 30, 0)));
        schedule.Jobs.ShouldBe(1);

        // Renamed, the schedule changed to daily every two hours, one more shared schedule, the start step moved.
        loaded.Name = name + "x";
        loaded.StartStep = 2;
        schedule.Frequency = ScheduleFrequency.Daily;
        schedule.SubdayUnit = SubdayUnit.Hours;
        schedule.SubdayInterval = 2;
        var shared = new JobSchedule { Name = name + "_monthly", Frequency = ScheduleFrequency.MonthlyRelative, Interval = 2, Relative = 16 };
        loaded.Schedules.Add(shared);
        await server.ExecuteAsync(SqlAgent.SaveJob(loaded), "msdb");
        var again = await LoadAsync(row.Id);
        again.Name.ShouldBe(name + "x");
        again.StartStep.ShouldBe(2);
        again.Schedules.Count.ShouldBe(2);
        var daily = again.Schedules.Single(s => s.Name == name + "_weekly");
        (daily.Frequency, daily.SubdayUnit, daily.SubdayInterval).ShouldBe((ScheduleFrequency.Daily, SubdayUnit.Hours, 2));
        var relative = again.Schedules.Single(s => s.Name == name + "_monthly");
        (relative.Interval, relative.Relative).ShouldBe((2, 16));

        // A second job shares the monthly schedule; the first drops it, the schedule stays for the second.
        var other = new JobDefinition { Name = name + "y" };
        other.Steps.Add(new JobStep { Name = "only", Command = "SELECT 2" });
        var all = (await server.RowsAsync(SqlAgent.AllSchedulesQuery)).Select(SqlAgent.Schedule).Single(s => s.Name == name + "_monthly");
        other.Schedules.Add(all);
        await server.ExecuteAsync(SqlAgent.SaveJob(other), "msdb");
        again.Schedules.Remove(relative);
        await server.ExecuteAsync(SqlAgent.SaveJob(again), "msdb");
        (await LoadAsync(row.Id)).Schedules.ShouldHaveSingleItem();
        var otherId = (await server.RowsAsync(SqlAgent.JobsQuery)).Select(SqlAgent.JobRow).Single(j => j.Name == name + "y").Id;
        (await LoadAsync(otherId)).Schedules.ShouldHaveSingleItem().Name.ShouldBe(name + "_monthly");

        // Run from the second step: the history has its outcome and the step.
        await server.ExecuteAsync(SqlAgent.StartJob(row.Id, "second"), "msdb");
        List<JobHistoryRow> history = [];
        for (var i = 0; i < 60 && history.All(h => h.Step != 0); i++)
        {
            await Task.Delay(500, TestContext.Current.CancellationToken);
            history = [.. (await server.RowsAsync(SqlAgent.HistoryQuery(row.Id))).Select(SqlAgent.HistoryRow)];
        }

        history.Single(h => h.Step == 0).Status.ShouldBe(1);
        history.Single(h => h.Step == 2).StepName.ShouldBe("second");
        history[0].Job.ShouldBe(name + "x");
        (await server.RowsAsync(SqlAgent.HistoryQuery(null, 5))).Count.ShouldBeLessThanOrEqualTo(5);
        var ran = (await server.RowsAsync(SqlAgent.JobsQuery)).Select(SqlAgent.JobRow).Single(j => j.Id == row.Id);
        ran.LastOutcome.ShouldBe(1);
        ran.LastRun.ShouldNotBeNull();
        ran.NextRun.ShouldNotBeNull();

        // Stopping a job that does not run fails; disabling, clearing history and deleting work.
        await Should.ThrowAsync<Microsoft.Data.SqlClient.SqlException>(() => server.ExecuteAsync(SqlAgent.StopJob(row.Id), "msdb"));
        await server.ExecuteAsync(SqlAgent.EnableJob(row.Id, false), "msdb");
        (await server.RowsAsync(SqlAgent.JobsQuery)).Select(SqlAgent.JobRow).Single(j => j.Id == row.Id).Enabled.ShouldBeFalse();
        await server.ExecuteAsync(SqlAgent.ClearHistory(row.Id), "msdb");
        (await server.RowsAsync(SqlAgent.HistoryQuery(row.Id))).ShouldBeEmpty();
        await server.ExecuteAsync(SqlAgent.DeleteJob(row.Id), "msdb");
        await server.ExecuteAsync(SqlAgent.DeleteJob(otherId), "msdb");
        await server.ExecuteAsync(SqlAgent.DeleteOperator(op), "msdb");
    }

    [Fact]
    [Feature("AUTO-0065", "AUTO-0067", "AUTO-0068", "AUTO-0070", "AUTO-0071")]
    public async Task Operators_alerts_proxies_and_credentials_are_created_changed_and_deleted()
    {
        var op = Unique("op");
        var person = new AgentOperator { Name = op, Email = "a@example.com", Pager = "p@example.com", Saturday = true, DutyStart = new TimeSpan(7, 0, 0) };
        await server.ExecuteAsync(SqlAgent.SaveOperator(person), "msdb");
        var read = (await server.RowsAsync(SqlAgent.OperatorsQuery)).Select(SqlAgent.Operator).Single(o => o.Name == op);
        (read.Email, read.Pager, read.Saturday, read.Monday, read.Sunday, read.DutyStart).ShouldBe(("a@example.com", "p@example.com", true, true, false, new TimeSpan(7, 0, 0)));
        read.Enabled = false;
        read.Name = op + "x";
        await server.ExecuteAsync(SqlAgent.SaveOperator(read), "msdb");
        (await server.RowsAsync(SqlAgent.OperatorsQuery)).Select(SqlAgent.Operator).Single(o => o.Name == op + "x").Enabled.ShouldBeFalse();
        op += "x";

        var job = Unique("job");
        var definition = new JobDefinition { Name = job };
        definition.Steps.Add(new JobStep { Name = "s", Command = "SELECT 1" });
        await server.ExecuteAsync(SqlAgent.SaveJob(definition), "msdb");

        var byError = Unique("al");
        var alert = new AgentAlert { Name = byError, MessageId = 1205, Database = "master", Keyword = byError, Job = job, Delay = 60, DescribeByEmail = true, Message = "look" };
        alert.Notifications.Add(new AlertNotification(op) { Email = true });
        await server.ExecuteAsync(SqlAgent.SaveAlert(alert), "msdb");
        var bySeverity = Unique("al");
        await server.ExecuteAsync(SqlAgent.SaveAlert(new AgentAlert { Name = bySeverity, Severity = 19, Keyword = bySeverity }), "msdb");
        var byCounter = Unique("al");
        var counter = new AgentAlert { Name = byCounter, Kind = AlertKind.Performance };
        var limit = Random.Shared.Next(1000, 99999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        counter.SetCondition("SQLServer:General Statistics|User Connections||>|" + limit);
        await server.ExecuteAsync(SqlAgent.SaveAlert(counter), "msdb");

        var operators = (await server.RowsAsync(SqlAgent.OperatorsQuery)).Select(r => (string)r[0]!).ToList();
        var notifications = await server.RowsAsync(SqlAgent.NotificationsQuery);
        var alerts = (await server.RowsAsync(SqlAgent.AlertsQuery)).Select(r => SqlAgent.Alert(r, operators, notifications)).ToList();
        var loaded = alerts.Single(a => a.Name == byError);
        (loaded.Kind, loaded.MessageId, loaded.Database, loaded.Keyword, loaded.Job, loaded.Delay, loaded.DescribeByEmail, loaded.DescribeByPager, loaded.Message)
            .ShouldBe((AlertKind.Event, 1205, "master", byError, job, 60, true, false, "look"));
        loaded.Notifications.Single(n => n.Operator == op).Methods.ShouldBe(1);
        alerts.Single(a => a.Name == bySeverity).Severity.ShouldBe(19);
        var perf = alerts.Single(a => a.Name == byCounter);
        (perf.Kind, perf.Counter, perf.Comparator, perf.Value).ShouldBe((AlertKind.Performance, "User Connections", ">", limit));

        // Notified by pager too, then not at all; the job no longer runs.
        var notification = loaded.Notifications.Single(n => n.Operator == op);
        notification.Pager = true;
        loaded.Job = null;
        await server.ExecuteAsync(SqlAgent.SaveAlert(loaded), "msdb");
        notifications = await server.RowsAsync(SqlAgent.NotificationsQuery);
        loaded = (await server.RowsAsync(SqlAgent.AlertsQuery)).Select(r => SqlAgent.Alert(r, operators, notifications)).Single(a => a.Name == byError);
        loaded.Notifications.Single(n => n.Operator == op).Methods.ShouldBe(3);
        loaded.Job.ShouldBeNull();
        var off = loaded.Notifications.Single(n => n.Operator == op);
        (off.Email, off.Pager) = (false, false);
        loaded.Name = byError + "x";
        await server.ExecuteAsync(SqlAgent.SaveAlert(loaded), "msdb");
        (await server.RowsAsync(SqlAgent.NotificationsQuery)).ShouldNotContain(n => (string)n[0]! == byError + "x");

        // A proxy for CmdExec on a credential; then for PowerShell only.
        var credential = Unique("cr");
        await server.ExecuteAsync(SqlAgent.CreateCredential(credential, @"NT AUTHORITY\NETWORK SERVICE", "secret"));
        (await server.RowsAsync(SqlAgent.CredentialsQuery)).ShouldContain(r => (string)r[0]! == credential && (string)r[1]! == @"NT AUTHORITY\NETWORK SERVICE");
        var subsystems = (await server.RowsAsync(SqlAgent.SubsystemsQuery)).Select(r => (string)r[0]!).ToList();
        subsystems.ShouldContain("TSQL");
        subsystems.ShouldContain("CmdExec");
        var proxyName = Unique("px");
        var proxy = SqlAgent.Proxy([proxyName, credential, true, "runs commands"], subsystems, []);
        proxy.LoadedName = null;
        proxy.Subsystems.ShouldNotContain(s => s.Subsystem == "TSQL");
        proxy.Subsystems.Single(s => s.Subsystem == "CmdExec").Granted = true;
        await server.ExecuteAsync(SqlAgent.SaveProxy(proxy), "msdb");
        var grants = await server.RowsAsync(SqlAgent.ProxySubsystemsQuery);
        var stored = (await server.RowsAsync(SqlAgent.ProxiesQuery)).Select(r => SqlAgent.Proxy(r, subsystems, grants)).Single(p => p.Name == proxyName);
        (stored.Credential, stored.Description, stored.Enabled).ShouldBe((credential, "runs commands", true));
        stored.Subsystems.Single(s => s.Subsystem == "CmdExec").Granted.ShouldBeTrue();
        stored.Subsystems.Single(s => s.Subsystem == "CmdExec").Granted = false;
        stored.Subsystems.Single(s => s.Subsystem == "PowerShell").Granted = true;
        stored.Name = proxyName + "x";
        await server.ExecuteAsync(SqlAgent.SaveProxy(stored), "msdb");
        grants = await server.RowsAsync(SqlAgent.ProxySubsystemsQuery);
        grants.Where(g => (string)g[0]! == proxyName + "x").Select(g => (string)g[1]!).ShouldBe(["PowerShell"]);

        // A CmdExec step runs as the proxy.
        var withProxy = await server.RowsAsync($"SELECT job_id FROM msdb.dbo.sysjobs WHERE name = N'{job}'");
        var id = (Guid)withProxy[0][0]!;
        var withStep = SqlAgent.Job(id, (await server.RowsAsync(SqlAgent.JobQuery(id)))[0], await server.RowsAsync(SqlAgent.StepsQuery(id)), []);
        withStep.Steps.Add(new JobStep { Name = "cmd", Subsystem = "PowerShell", Command = "Get-Date", Proxy = proxyName + "x", Database = "ignored" });
        await server.ExecuteAsync(SqlAgent.SaveJob(withStep), "msdb");
        (await server.RowsAsync(SqlAgent.StepsQuery(id)))[1][12].ShouldBe(proxyName + "x");

        await server.ExecuteAsync(SqlAgent.DeleteJob(id), "msdb");
        await server.ExecuteAsync(SqlAgent.DeleteProxy(proxyName + "x"), "msdb");
        await server.ExecuteAsync(SqlAgent.DropCredential(credential));
        foreach (var name in new[] { byError + "x", bySeverity, byCounter })
        {
            await server.ExecuteAsync(SqlAgent.DeleteAlert(name), "msdb");
        }

        await server.ExecuteAsync(SqlAgent.DeleteOperator(op), "msdb");
        (await server.RowsAsync(SqlAgent.OperatorsQuery)).ShouldNotContain(r => (string)r[0]! == op);
    }

    [Fact]
    [Feature("AUTO-0074")]
    public async Task The_error_logs_of_the_server_and_the_agent_are_listed_read_and_cycled()
    {
        (await server.RowsAsync(SqlAgent.LogArchivesQuery(1))).ShouldNotBeEmpty();
        var archives = await server.RowsAsync(SqlAgent.LogArchivesQuery(2)); // none listed by SQL Server 2017 on Linux
        await server.ExecuteAsync(SqlAgent.CycleAgentLog);
        (await server.RowsAsync(SqlAgent.LogArchivesQuery(2))).Count.ShouldBeGreaterThanOrEqualTo(archives.Count);
        var server1 = (await server.RowsAsync(SqlAgent.ReadLogQuery(1, 0))).Select(r => SqlAgent.LogLine(r, "SQL Server")).ToList();
        server1.ShouldNotBeEmpty();
        server1[0].Source.ShouldBe("SQL Server");
        server1[0].Time.Year.ShouldBeGreaterThan(2000);
        (await server.RowsAsync(SqlAgent.ReadLogQuery(2, 1))).Select(r => SqlAgent.LogLine(r, "Agent")).ShouldContain(l => l.Text.Length > 0);
        await server.ExecuteAsync(SqlAgent.CycleServerLog);
        (await server.RowsAsync(SqlAgent.MailLogQuery)).ShouldNotBeNull();
    }

    [Fact]
    public void Dates_times_tokens_and_literals_are_written_as_the_agent_reads_them()
    {
        SqlAgent.Date(new DateTime(2026, 2, 3)).ShouldBe(20260203);
        SqlAgent.Date(null).ShouldBe(99991231);
        SqlAgent.Time(new TimeSpan(13, 5, 9)).ShouldBe(130509);
        SqlAgent.Moment(20260203, 130509).ShouldBe(new DateTime(2026, 2, 3, 13, 5, 9));
        SqlAgent.Moment(20260203, null).ShouldBe(new DateTime(2026, 2, 3));
        SqlAgent.Moment(0, 0).ShouldBeNull();
        SqlAgent.Moment(null, 0).ShouldBeNull();
        SqlAgent.Moment(20261399, 0).ShouldBeNull();
        SqlAgent.TimeOfDay(null).ShouldBe(TimeSpan.Zero);
        SqlAgent.Duration(10203).ShouldBe(new TimeSpan(1, 2, 3));
        SqlAgent.Duration(null).ShouldBe(TimeSpan.Zero);
        SqlAgent.Token("SRVR").ShouldBe("$(ESCAPE_SQUOTE(SRVR))");
        SqlAgent.Tokens.ShouldContain("JOBID");
        TSql.Literal("it's").ShouldBe("N'it''s'");
        TSql.Literal(null).ShouldBe("NULL");
        TSql.Name("a]b").ShouldBe("[a]]b]");
        TSql.Text(DBNull.Value).ShouldBeNull();
        TSql.Text(1.5).ShouldBe("1.5");
        TSql.Text(Guid.Empty).ShouldBe(Guid.Empty.ToString());
        TSql.Text(new Uri("http://x/")).ShouldBe("http://x/");
        TSql.Flag(null).ShouldBeFalse();
        TSql.Flag((byte)1).ShouldBeTrue();
        TSql.Time("no").ShouldBeNull();
        SqlAgent.StartJob(Guid.Empty).ShouldNotContain("@step_name");
        SqlAgent.ClearHistory(null).ShouldBe("EXEC msdb.dbo.sp_purge_jobhistory");
        SqlAgent.HistoryQuery(null).ShouldNotContain("WHERE");
        var job = SqlAgent.JobFor("j", "SELECT 1", "shop");
        (job.Steps[0].Command, job.Steps[0].Database, job.Steps[0].Subsystem).ShouldBe(("SELECT 1", "shop", "TSQL"));
        job.Steps[0].ToString().ShouldBe("1");
    }

    [Fact]
    public void Schedules_write_only_the_arguments_of_their_frequency()
    {
        var once = new JobSchedule { Name = "o", Frequency = ScheduleFrequency.Once, EndDate = new DateTime(2027, 1, 1) };
        once.FrequencyInterval.ShouldBe(0);
        var text = once.Arguments("@schedule_name");
        text.ShouldNotContain("@freq_subday_type");
        text.ShouldContain("@active_end_date=20270101");
        var start = new JobSchedule { Name = "s", Frequency = ScheduleFrequency.AgentStart }.Arguments("@n");
        start.ShouldNotContain("@freq_recurrence_factor");
        var monthly = new JobSchedule { Name = "m", Frequency = ScheduleFrequency.Monthly, Interval = 15, Recurrence = 2, SubdayUnit = SubdayUnit.Minutes, SubdayInterval = 30 };
        monthly.Arguments("@n").ShouldContain("@freq_interval=15, @freq_subday_type=4, @freq_subday_interval=30, @freq_recurrence_factor=2");
        monthly.ToString().ShouldBe("m");

        // Day flags: setting one to what it is changes nothing; the mask follows the days.
        var weekly = new JobSchedule { Frequency = ScheduleFrequency.Weekly, Monday = false, Tuesday = true, Wednesday = true, Thursday = true, Saturday = true, Sunday = true };
        var changes = new List<string?>();
        weekly.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        weekly.Tuesday = true;
        weekly.Friday = true;
        changes.ShouldBe(["Friday"]);
        weekly.FrequencyInterval.ShouldBe(1 + 4 + 8 + 16 + 32 + 64);
        weekly.Name = weekly.Name;
        changes.Count.ShouldBe(1);

        // A schedule read with no sub-day unit, relative interval or recurrence gets the defaults; an end date reads back.
        var read = SqlAgent.Schedule([7, "r", 1, 4, 0, 0, 0, 0, 0, 20260101, 20261231, 0, 235959, 2]);
        (read.SubdayUnit, read.Relative, read.Recurrence, read.Interval, read.EndDate, read.Jobs).ShouldBe((SubdayUnit.AtTime, 1, 1, 1, new DateTime(2026, 12, 31), 2));
        var nulls = SqlAgent.Schedule([8, "n", 0, 1, null, null, null, null, null, 0, 99991231, null, null, null]);
        (nulls.StartDate, nulls.EndDate, nulls.Enabled, nulls.Jobs).ShouldBe((DateTime.Today, (DateTime?)null, false, 0));
    }

    [Fact]
    public void Steps_alerts_operators_and_proxies_keep_their_options()
    {
        var step = new JobStep();
        step.SetFlags(16 | 4);
        (step.AppendOutput, step.LogToTable, step.OutputToHistory, step.Flags).ShouldBe((true, true, true, 22));
        step.SetFlags(8);
        (step.AppendOutput, step.LogToTable, step.Flags).ShouldBe((false, true, 8));
        step.SetFlags(2);
        step.Flags.ShouldBe(2);
        var tsql = SqlAgent.AddStep(new JobStep { Name = "t", Command = "x", Proxy = "p", Database = "" }, 1);
        tsql.ShouldNotContain("@proxy_name");
        tsql.ShouldNotContain("@database_name");
        tsql.ShouldNotContain("@output_file_name");

        var alert = new AgentAlert { Name = "a" };
        alert.SetCondition("only|two");
        alert.Condition.ShouldBe("|||>|0");
        alert.MessageId = 5;
        SqlAgent.SaveAlert(alert).ShouldContain("@message_id=5, @severity=0");
        alert.LoadedName = "a";
        SqlAgent.SaveAlert(alert).ShouldContain("@job_name=N''");
        alert.ToString().ShouldBe("a");
        var read = SqlAgent.Alert(["w", 1, 0, 0, null, null, null, null, null, null, null, 2, null], ["op"], [new object?[] { "w", "op", null }]);
        (read.Kind, read.DescribeByPager, read.Message).ShouldBe((AlertKind.Event, true, string.Empty));
        read.Notifications[0].Methods.ShouldBe(0);
        new AlertNotification("o", 4).NetSend.ShouldBeTrue();
        var netSend = new AlertNotification("o") { NetSend = true };
        netSend.Methods.ShouldBe(4);

        var op = SqlAgent.Operator(["o", 1, null, null, null, null, null, null]);
        (op.Email, op.Pager, op.NetSend, op.PagerDays, op.DutyStart).ShouldBe((string.Empty, string.Empty, string.Empty, 0, TimeSpan.Zero));
        op.NetSend = "host";
        op.Tuesday = true;
        op.Wednesday = true;
        op.Thursday = true;
        op.DutyEnd = new TimeSpan(17, 0, 0);
        SqlAgent.SaveOperator(op).ShouldContain("@netsend_address=N'host', @pager_days=28");
        op.ToString().ShouldBe("o");

        var proxy = SqlAgent.Proxy(["p", null, 0, null], ["TSQL", "CmdExec"], []);
        (proxy.Credential, proxy.Description, proxy.Enabled).ShouldBe((string.Empty, string.Empty, false));
        proxy.ToString().ShouldBe("p");
        proxy.Subsystems[0].WasGranted = true;
        SqlAgent.SaveProxy(proxy).ShouldContain("sp_revoke_proxy_from_subsystem");

        var line = SqlAgent.LogLine([null, null, null], "x");
        (line.Time, line.Text, line.Detail).ShouldBe((DateTime.MinValue, string.Empty, string.Empty));
        var history = SqlAgent.HistoryRow([1L, 0, null, 1, 0, 0, 5, null, null, null]);
        (history.StepName, history.RunAt, history.Message, history.Retries, history.Job).ShouldBe((string.Empty, DateTime.MinValue, string.Empty, 0, string.Empty));
        var row = SqlAgent.JobRow([Guid.Empty, "j", 0, null, null, null, 0, 0, null, null, null, null]);
        (row.CurrentStep, row.LastOutcome, row.LastRun, row.NextRun, row.Running).ShouldBe(((int?)null, (int?)null, (DateTime?)null, (DateTime?)null, false));
        var job = SqlAgent.Job(Guid.Empty, ["j", null, null, null, 0, null, null, null, null, null, null, null, null, null],
            [new object?[] { "s", "TSQL", null, null, 1, null, 2, null, null, null, null, null, null, null }], []);
        (job.Description, job.StartStep, job.EmailLevel, job.Steps[0].Command, job.Steps[0].RetryAttempts).ShouldBe((string.Empty, 1, NotifyLevel.Never, string.Empty, 0));
        var empty = new JobDefinition { Name = "e", Id = Guid.Empty, LoadedName = "e" };
        var script = SqlAgent.SaveJob(empty);
        script.ShouldNotContain("@start_step_id");
        script.ShouldNotContain("@new_name");
        script.ShouldContain("@category_name=N'[Uncategorized (Local)]'");
        empty.Id = Guid.Empty;
        empty.LoadedName = null;
        SqlAgent.SaveJob(empty).ShouldNotContain("@new_name");
    }

    [Fact]
    public void Disabled_and_partly_set_jobs_alerts_and_rows_are_written_and_read()
    {
        var job = new JobDefinition { Name = "j", Enabled = false, Category = null, EmailOperator = "a", PageOperator = "b", NetSendOperator = "c" };
        var script = SqlAgent.SaveJob(job);
        script.ShouldContain("@enabled=0");
        script.ShouldContain("@category_name=N'[Uncategorized (Local)]'");
        script.ShouldContain("@notify_netsend_operator_name=N'c'");
        // A multi-server job with no category is put in the multi-server one.
        var multi = new JobDefinition { Name = "m" };
        multi.TargetServers.Add("TARGET");
        SqlAgent.SaveJob(multi).ShouldContain("@category_name=N'[Uncategorized (Multi-Server)]'");
        SqlAgent.EnableJob(Guid.Empty, false).ShouldEndWith("@enabled=0");
        SqlAgent.EnableJob(Guid.Empty, true).ShouldEndWith("@enabled=1");
        new JobSchedule { Name = "off", Enabled = false }.Arguments("@n").ShouldContain("@enabled=0");

        var alert = new AgentAlert { Name = "a", Enabled = false, DescribeByEmail = true, DescribeByPager = true };
        var text = SqlAgent.SaveAlert(alert);
        text.ShouldContain("@enabled=0");
        text.ShouldContain("@include_event_description_in=3");
        text.ShouldContain("@job_name=NULL");

        var row = SqlAgent.JobRow([Guid.Empty, "r", 1, null, null, null, 1, 2, null, null, null, null]);
        (row.Running, row.CurrentStep, row.LastOutcome, row.LastRun, row.NextRun).ShouldBe((true, (int?)2, (int?)null, (DateTime?)null, (DateTime?)null));

        var days = new JobSchedule { Tuesday = true, Wednesday = true, Thursday = true };
        (days.Tuesday, days.Wednesday, days.Thursday).ShouldBe((true, true, true));
        TSql.Text(new object()).ShouldBe("System.Object");
        TSql.Text(null).ShouldBeNull();
        var changes = 0;
        days.PropertyChanged += (_, _) => changes++;
        days.Friday = true;
        days.Name = "renamed";
        changes.ShouldBe(2);
    }
}
