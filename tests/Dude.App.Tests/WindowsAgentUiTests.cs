using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The Agent's properties on SQL Server on Windows (DUDE_TEST_MSSQL_WINDOWS), where the server writes them: a user changes
/// every page (restarts, error log, alert system with its pager templates and fail-safe operator, event forwarding, job
/// system, history and its purge, idle CPU, connection), runs the form, and the server's own procedures read the new
/// values back; then the settings as they were are put back the same way. Skipped without the server.
/// </summary>
[Collection(WindowsServerCollection.Name)]
public sealed class WindowsAgentUiTests(WindowsTestServer server) : SqlServerToolUiTests(server)
{
    private const string Operator = "dude_failsafe_win";

    /// <summary>The Agent's properties and the alert system's settings by column name, as the server's procedures give them.</summary>
    private async Task<Dictionary<string, string>> Properties()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(Server.ConnectionString("msdb"));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        foreach (var sql in new[] { "EXEC msdb.dbo.sp_get_sqlagent_properties;", "EXEC master.dbo.sp_MSgetalertinfo;" })
        {
            await using var command = new Microsoft.Data.SqlClient.SqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            await reader.ReadAsync(TestContext.Current.CancellationToken);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                result[reader.GetName(i)] = reader.IsDBNull(i) ? string.Empty : $"{reader.GetValue(i)}";
            }
        }

        return result;
    }

    [AvaloniaFact]
    [Feature("AUTO-0073", "AUTO-0066")]
    public async Task Every_agent_property_and_the_fail_safe_operator_are_written_and_read_back()
    {
        ((WindowsTestServer)Server).Require();
        await Server.ExecuteAsync($"""
            IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'{Operator}')
              EXEC msdb.dbo.sp_add_operator @name = N'{Operator}', @email_address = N'dba@example.com', @pager_address = N'dba-pager@example.com';
            """);
        var before = await Properties();
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "agent");
                u.Select(admin, "SQL Server Agent");
                await u.Act(admin, "Properties.Title");
                var form = admin.Task.ShouldNotBeNull();
                form.Hint.ShouldBeEmpty("Windows keeps the settings the procedures write");
                form["error_log"].ShouldEndWith("SQLAGENT.OUT", Case.Insensitive);

                // General: restarts, error log.
                u.Check(T("Ms.F.RestartServer"), false);
                u.Check(T("Ms.F.OemErrorLog"));
                u.Check(T("Ms.F.LogInformation"), false);
                u.Fill(T("Ms.F.NetSendRecipient"), "dba-desk");

                // Alert system: pager templates, tokens, the fail-safe operator notified by email and pager.
                u.Fill(T("Ms.F.PagerTo"), "<pager>@pager.example.com");
                u.Fill(T("Ms.F.PagerCc"), "oncall@example.com");
                u.Fill(T("Ms.F.PagerSubject"), "DUDE alert");
                u.Check(T("Ms.F.PagerBody"), false);
                u.Check(T("Ms.F.ReplaceTokens"));
                u.Pick(T("Ms.F.FailSafeOperator"), Operator);
                await u.Tick(T("Ms.F.FailSafeEmail"));
                await u.Tick(T("Ms.F.FailSafePager"));
                await u.Tick(T("Ms.F.FailSafeNetSend"), false);

                // Advanced: event forwarding to this server for severities from 16, unhandled events only.
                u.Check(T("Ms.F.Forward"));
                await Until(() => { Harness.Pump(); return u.TryFind<Avalonia.Controls.TextBox>(T("Ms.F.ForwardServer")) is { IsEffectivelyVisible: true }; }, "the forwarding fields");
                u.Fill(T("Ms.F.ForwardServer"), "DUDE-MSSQL");
                u.Fill(T("Ms.F.ForwardSeverity"), "16");
                u.Check(T("Ms.F.ForwardAll"), false);

                // Job system, history, idle CPU, connection.
                u.Fill(T("Ms.F.ShutdownTimeout"), "25");
                u.Check(T("Ms.F.LimitHistory"));
                u.Fill(T("Ms.F.HistoryRows"), "5000");
                u.Fill(T("Ms.F.HistoryRowsPerJob"), "250");
                u.Fill(T("Ms.F.PurgeHistoryDays"), "3650");
                u.Check(T("Ms.F.IdleCpu"));
                u.Fill(T("Ms.F.IdlePercent"), "15");
                u.Fill(T("Ms.F.IdleSeconds"), "900");
                u.Fill(T("Ms.F.LocalHostAlias"), "DUDE-ALIAS");
                u.Fill(T("Ms.F.LoginTimeout"), "40");
                form.Script.ShouldContain("EXEC master.dbo.sp_MSsetalertinfo @failsafeoperator = N'dude_failsafe_win', @notificationmethod = 3");
                form.Script.ShouldContain("EXEC msdb.dbo.sp_purge_jobhistory @oldest_date = @oldest;");
                h.Screenshot("mssql-agent-properties-windows");
                await u.RunForm(admin);
                admin.Task.ShouldBeNull();

                var after = await Properties();
                (after["sqlserver_restart"], after["oem_errorlog"], after["errorlogging_level"], after["error_recipient"]).ShouldBe(("0", "1", "3", "dba-desk"));
                (after["alert_replace_runtime_tokens"], after["job_shutdown_timeout"], after["jobhistory_max_rows"], after["jobhistory_max_rows_per_job"]).ShouldBe(("1", "25", "5000", "250"));
                (after["cpu_poller_enabled"], after["idle_cpu_percent"], after["idle_cpu_duration"], after["local_host_server"], after["login_timeout"]).ShouldBe(("1", "15", "900", "DUDE-ALIAS", "40"));
                (after["AlertFailSafeOperator"], after["AlertNotificationMethod"]).ShouldBe((Operator, "3"));
                (after["AlertForwardingServer"], after["AlertForwardingSeverity"], after["AlertForwardAlways"]).ShouldBe(("DUDE-MSSQL", "16", "0"));
                (after["AlertPagerToTemplate"], after["AlertPagerCCTemplate"], after["AlertPagerSubjectTemplate"], after["AlertPagerSendSubjectOnly"]).ShouldBe(("<pager>@pager.example.com", "oncall@example.com", "DUDE alert", "1"));

                // The form opens on what the server now says; the forwarding is turned off again from it.
                await u.Act(admin, "Properties.Title");
                form = admin.Task.ShouldNotBeNull();
                (form["failsafe"], form.On("failsafe_email"), form.On("failsafe_pager"), form.On("forward"), form["forward_server"]).ShouldBe((Operator, true, true, true, "DUDE-MSSQL"));
                (form["local_host"], form["shutdown_timeout"], form.On("oem_log"), form.On("pager_body")).ShouldBe(("DUDE-ALIAS", "25", true, false));
                u.Check(T("Ms.F.Forward"), false);
                form.Statements.ShouldBe(["EXEC master.dbo.sp_MSsetalertinfo @forwardingserver = N'';"]);
                await u.RunForm(admin);
                (await Properties())["AlertForwardingServer"].ShouldBeEmpty();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            // The settings as they were.
            string Text(string key) => $"N'{before[key].Replace("'", "''", StringComparison.Ordinal)}'";
            await Server.ExecuteAsync($"""
                EXEC msdb.dbo.sp_set_sqlagent_properties @sqlserver_restart = {before["sqlserver_restart"]}, @oem_errorlog = {before["oem_errorlog"]},
                  @errorlogging_level = {before["errorlogging_level"]}, @error_recipient = {Text("error_recipient")}, @alert_replace_runtime_tokens = {before["alert_replace_runtime_tokens"]},
                  @job_shutdown_timeout = {before["job_shutdown_timeout"]}, @jobhistory_max_rows = {before["jobhistory_max_rows"]}, @jobhistory_max_rows_per_job = {before["jobhistory_max_rows_per_job"]},
                  @cpu_poller_enabled = {before["cpu_poller_enabled"]}, @idle_cpu_percent = {before["idle_cpu_percent"]}, @idle_cpu_duration = {before["idle_cpu_duration"]},
                  @local_host_server = {Text("local_host_server")}, @login_timeout = {before["login_timeout"]};
                EXEC master.dbo.sp_MSsetalertinfo @failsafeoperator = {Text("AlertFailSafeOperator")}, @notificationmethod = {before["AlertNotificationMethod"]}, @forwardingserver = {Text("AlertForwardingServer")},
                  @pagertotemplate = {Text("AlertPagerToTemplate")}, @pagercctemplate = {Text("AlertPagerCCTemplate")}, @pagersubjecttemplate = {Text("AlertPagerSubjectTemplate")}, @pagersendsubjectonly = {before["AlertPagerSendSubjectOnly"]};
                EXEC msdb.dbo.sp_delete_operator @name = N'{Operator}';
                """);
        }
    }
}
