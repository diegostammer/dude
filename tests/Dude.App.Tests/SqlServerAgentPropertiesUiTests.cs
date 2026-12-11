using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The Agent's properties as a user reads them: the form shows the server's restarts, error log, logging levels, job
/// history limits, idle CPU condition, login timeout, alert mail profile and fail-safe operator. On Linux the server keeps
/// these settings in mssql-conf and refuses the Agent's procedures, as the form says, so changing them needs a Windows
/// server; the statements a change makes there are proven by the unit test.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAgentPropertiesUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Operator = "dude_failsafe";

    private const string Profile = "dude_alerts";

    [AvaloniaFact]
    public async Task Agent_properties_are_shown()
    {
        await Server.ExecuteAsync($"""
            IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'{Operator}') EXEC msdb.dbo.sp_add_operator @name = N'{Operator}', @email_address = N'dba@example.com', @pager_address = N'dba-pager@example.com';
            IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysmail_profile WHERE name = N'{Profile}') EXEC msdb.dbo.sysmail_add_profile_sp @profile_name = N'{Profile}';
            """);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "agent");
                var agent = admin.Objects.ShouldHaveSingleItem();
                (agent.Name, agent["state"]).ShouldBe(("SQL Server Agent", "RUNNING"));
                u.Select(admin, "SQL Server Agent");
                await u.Act(admin, "Properties.Title");

                // The server's settings, and what Linux does with them.
                var form = admin.Task.ShouldNotBeNull();
                form["error_log"].ShouldEndWith("sqlagent.out");
                (form.On("restart_server"), form.On("log_errors"), form.On("log_warnings"), form.On("limit_history"), form.On("idle_cpu")).ShouldBe((true, true, true, true, false));
                (form["history_rows"], form["history_rows_per_job"], form["login_timeout"]).ShouldBe(("1000", "100", "30"));
                (form["mail_profile"], form["failsafe"]).ShouldBe((string.Empty, string.Empty));
                form.Hint.ShouldBe(agent["platform"] == "Linux" ? T("Ms.H.AgentLinux") : string.Empty);
                form.Script.ShouldBeEmpty();
                h.Screenshot("mssql-agent-properties");

                // On Linux the server refuses the Agent's procedures: a change makes no statement, and the form is left.
                u.Check(T("Ms.F.IdleCpu"));
                u.Fill(T("Ms.F.IdlePercent"), "20");
                u.Pick(T("Ms.F.FailSafeOperator"), Operator);
                await u.Tick(T("Ms.F.FailSafeEmail"));
                u.Pick(T("Ms.F.MailProfile"), Profile);
                form.Script.ShouldBeEmpty();
                u.Click(u.Find<Avalonia.Controls.Button>(T("Common.Cancel")));
                admin.Task.ShouldBeNull();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"EXEC msdb.dbo.sp_delete_operator @name = N'{Operator}';");
            await Server.ExecuteAsync($"EXEC msdb.dbo.sysmail_delete_profile_sp @profile_name = N'{Profile}';");
        }
    }

    private static TextTable Properties(string maxRows) => new(
        ["sqlserver_restart", "monitor_autostart", "errorlog_file", "errorlogging_level", "jobhistory_max_rows", "jobhistory_max_rows_per_job", "cpu_poller_enabled", "idle_cpu_percent", "idle_cpu_duration", "login_timeout",
            "oem_errorlog", "error_recipient", "job_shutdown_timeout", "alert_replace_runtime_tokens", "local_host_server"],
        [["1", "1", @"C:\log\SQLAGENT.OUT", "7", maxRows, "100", "0", "10", "600", "30", "0", string.Empty, "15", "0", string.Empty]]);

    private static readonly TextTable Alerts = new(
        ["AlertFailSafeOperator", "AlertNotificationMethod", "AlertForwardingServer", "AlertForwardingSeverity", "AlertPagerToTemplate", "AlertPagerCCTemplate", "AlertPagerSubjectTemplate", "AlertPagerSendSubjectOnly", "AlertForwardAlways"],
        [["ops", "3", "CENTRAL", "16", "<pager>@example.com", string.Empty, "alert", "0", "1"]]);

    [AvaloniaFact]
    public void Agent_property_changes_make_the_agent_procedures_on_windows()
    {
        var form = MsCategories.AgentForm(Properties("1000"), Alerts, ["mail"], ["ops", "other"], "mail", linux: false);
        form.Hint.ShouldBeEmpty();
        (form.On("failsafe_email"), form.On("failsafe_pager"), form["failsafe"], form["mail_profile"]).ShouldBe((true, true, "ops", "mail"));
        form.Script.ShouldBeEmpty();

        form.Field("restart_server").IsChecked = false;
        form.Field("restart_agent").IsChecked = false;
        form.Field("error_log").Text = @"D:\agent.out";
        form.Field("log_information").IsChecked = false;
        form.Field("history_rows").Text = "5000";
        form.Field("history_rows_per_job").Text = "500";
        form.Field("idle_cpu").IsChecked = true;
        form.Field("idle_percent").Text = "20";
        form.Field("idle_seconds").Text = "900";
        form.Field("login_timeout").Text = "45";
        form.Field("mail_profile").Choice = string.Empty;
        form.Field("failsafe").Choice = "other";
        form.Field("failsafe_pager").IsChecked = false;
        form.Statements.ShouldBe(
        [
            @"EXEC msdb.dbo.sp_set_sqlagent_properties @sqlserver_restart = 0, @monitor_autostart = 0, @errorlog_file = N'D:\agent.out', @errorlogging_level = 3, "
                + "@use_databasemail = 0, @databasemail_profile = N'', @jobhistory_max_rows = 5000, @jobhistory_max_rows_per_job = 500, "
                + "@cpu_poller_enabled = 1, @idle_cpu_percent = 20, @idle_cpu_duration = 900, @login_timeout = 45;",
            "EXEC master.dbo.sp_MSsetalertinfo @failsafeoperator = N'other', @notificationmethod = 1;",
        ]);

        // The other pages: error log extras, pager templates, tokens, net send, forwarding, job system, purge, connection.
        (form.On("forward"), form["forward_server"], form["forward_severity"], form.On("forward_all"), form.On("pager_body")).ShouldBe((true, "CENTRAL", "16", true, true));
        form.Field("oem_log").IsChecked = true;
        form.Field("net_send").Text = "desk";
        form.Field("shutdown_timeout").Text = "30";
        form.Field("replace_tokens").IsChecked = true;
        form.Field("local_host").Text = "ALIAS";
        form.Field("failsafe_netsend").IsChecked = true;
        form.Field("forward_severity").Text = "20";
        form.Field("forward_all").IsChecked = false;
        form.Field("pager_to").Text = "<p>@pager";
        form.Field("pager_cc").Text = "cc@example.com";
        form.Field("pager_subject").Text = "subject";
        form.Field("pager_body").IsChecked = false;
        form.Field("purge_days").Text = "30";
        form.Statements[0].ShouldContain("@oem_errorlog = 1, @error_recipient = N'desk'");
        form.Statements[0].ShouldContain("@job_shutdown_timeout = 30, @alert_replace_runtime_tokens = 1, @local_host_server = N'ALIAS', @login_timeout = 45;");
        form.Statements[1].ShouldBe("EXEC master.dbo.sp_MSsetalertinfo @failsafeoperator = N'other', @notificationmethod = 5, @forwardingserver = N'CENTRAL', @forwardingseverity = 20, @forwardalways = 0, "
            + "@pagertotemplate = N'<p>@pager', @pagercctemplate = N'cc@example.com', @pagersubjecttemplate = N'subject', @pagersendsubjectonly = 1;");
        form.Statements[2].ShouldBe("DECLARE @oldest datetime = DATEADD(day, -30, GETDATE()); EXEC msdb.dbo.sp_purge_jobhistory @oldest_date = @oldest;");
        form.Field("forward").IsChecked = false;
        form.Statements[1].ShouldContain("@notificationmethod = 5, @forwardingserver = N'', @pagertotemplate");

        // The history limit lifted, then set again on a server without one.
        form.Field("limit_history").IsChecked = false;
        form.Statements[0].ShouldContain("@jobhistory_max_rows = -1,");
        form.Statements[0].ShouldNotContain("per_job");
        var unlimited = MsCategories.AgentForm(Properties("-1"), Alerts, [], ["ops"], string.Empty, linux: false);
        (unlimited.On("limit_history"), unlimited["history_rows"]).ShouldBe((false, "1000"));
        unlimited.Field("limit_history").IsChecked = true;
        unlimited.Statements.ShouldBe(["EXEC msdb.dbo.sp_set_sqlagent_properties @jobhistory_max_rows = 1000;"]);

        // On Linux: the hint, and no statement.
        var linux = MsCategories.AgentForm(Properties("1000"), Alerts, [], ["ops"], string.Empty, linux: true);
        linux.Hint.ShouldBe(T("Ms.H.AgentLinux"));
        linux.Field("login_timeout").Text = "45";
        linux.Statements.ShouldBeEmpty();
    }
}
