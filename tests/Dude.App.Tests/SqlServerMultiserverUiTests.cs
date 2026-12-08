using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Multiserver administration from the administration tab, on the SQL Server test server (Linux). The master's side
/// works on Linux as on Windows, so two target servers that never poll are registered in msdb the way an enlistment
/// registers them: their status and polling interval listed; a polling interval, clock synchronization, enlistment
/// refresh and resynchronization posted for one, its instructions listed; a multiserver job made for it (its form
/// checked field by field), started, stopped, posted again, disabled and enabled, moved to the other target and dropped;
/// a multiserver maintenance plan; and a target removed. The target's side is refused by SQL Server on Linux, which has
/// no multiserver administration: its Agent does not answer an enlistment, and there is no master to defect from.
/// Making this server a master writes its MSXOperator and enlists another data source (refused the same way). The real
/// master and target run in WindowsMultiserverUiTests.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerMultiserverUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    /// <summary>
    /// Registers a target as an enlistment does. The table's insert trigger then tells an Agent that is no master yet
    /// about it, which SQL Server on Linux reports as a severe error after the row is in.
    /// </summary>
    private async Task RegisterTarget(string name, string location)
    {
        try
        {
            await Server.ExecuteAsync($"""
                INSERT msdb.dbo.systargetservers (server_name, location, time_zone_adjustment, enlist_date, last_poll_date, status, local_time_at_last_poll, enlisted_by_nt_user, poll_interval)
                VALUES (N'{name}', N'{location}', 0, GETDATE(), GETDATE(), 1, GETDATE(), N'test', 60);
                """);
        }
        catch (Microsoft.Data.SqlClient.SqlException e) when (e.Message.Contains("severe error", StringComparison.Ordinal))
        {
        }

        (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.systargetservers WHERE server_name = N'{name}'")).ShouldBe(1);
    }

    private static MsRow Row(MsAdminViewModel admin, string name) => admin.Objects.Single(o => o.Name == name);

    [AvaloniaFact]
    [Feature("AUTO-0072", "AUTO-0078")]
    public async Task A_master_lists_its_targets_posts_instructions_and_runs_multiserver_jobs_and_plans()
    {
        var target = Unique("TSX").ToUpperInvariant();
        var other = Unique("TSX").ToUpperInvariant();
        var job = Unique("msx_job");
        var plan = Unique("msx_plan");
        await RegisterTarget(target, "rack 1");
        await RegisterTarget(other, "rack 2");
        try
        {
            var (h, u, _) = Open();
            var second = h.Services.DataSources.Save(new DataSource { Name = "Ms2", DriverId = "sqlserver", Host = Server.Host, Port = Server.Port, User = Server.Login, PasswordSource = PasswordSource.Saved });
            h.Services.Secrets.Set(second.SecretKey, Server.LoginPassword);
            h.Services.DataSources.Save(new DataSource { Name = "Pg", DriverId = "postgresql", Host = "localhost" }); // not offered as a SQL Server
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                admin.OtherSqlServers.ShouldContain("Ms2");
                admin.OtherSqlServers.ShouldNotContain("Pg");
                admin.OtherSqlServers.ShouldNotContain(admin.Source.Name);
                await u.Category(admin, "msx-targets");
                var row = Row(admin, target);
                (row["location"], row["status"], row["poll_interval"], row["unread"], row["error"], row["enlisted_by"]).ShouldBe(("rack 1", "NORMAL", "60", "0", string.Empty, "test"));

                // Instructions for the target: polling interval (10 seconds to 8 hours), clock, enlistment.
                u.Select(admin, target);
                await u.Act(admin, "Ms.A.PollInterval");
                u.Fill(T("Ms.F.PollInterval"), "5");
                admin.Task!.Statements.ShouldBeEmpty("under 10 seconds");
                u.Fill(T("Ms.F.PollInterval"), "10");
                admin.Task!.Statements.ShouldBe([$"EXEC msdb.dbo.sp_post_msx_operation @operation = N'SET-POLL', @object_type = N'SERVER', @specific_target_server = N'{target}', @value = 10;"]);
                await u.RunForm(admin);
                u.Select(admin, target);
                await u.Do(admin, "Ms.A.SyncTime");
                u.Select(admin, target);
                await u.Do(admin, "Ms.A.ReEnlist");
                Row(admin, target)["unread"].ShouldBe("3");
                u.Select(admin, target);
                await u.Act(admin, "Ms.A.Instructions");
                admin.Results.Rows.Select(r => r[2]).ShouldBe(["9 (SET-POLL)", "8 (SYNC-TIME)", "6 (RE-ENLIST)"], ignoreOrder: true);
                await u.Act(admin, "Ms.A.AllInstructions");
                admin.Results.Rows.Count(r => r[5] == target).ShouldBe(3);
                u.Select(admin, target);
                await u.Do(admin, "Ms.A.Resync");
                Row(admin, target)["unread"].ShouldBe("0", "resynchronized: the instructions replaced by the target's jobs (none yet)");

                // A multiserver job, its form filled field by field.
                await u.Category(admin, "msx-jobs");
                await u.NewObject(admin);
                admin.Task!.Statements.ShouldBeEmpty("no name");
                u.Fill(T("DataSource.Name"), job);
                admin.Task!.Statements.ShouldBeEmpty("no command");
                u.Fill(T("Agent.Command"), "SELECT @@SERVERNAME;");
                admin.Task!.Statements.ShouldBeEmpty("no target");
                await u.Tick(target);
                u.Fill(T("Agent.Description"), "multiserver");
                u.Fill(T("Agent.Database"), string.Empty);
                admin.Task!.Script.ShouldContain("@database_name=N'master'");
                u.Fill(T("Agent.Database"), "tempdb");
                u.Pick(T("Ms.F.Schedule"), "ONCE");
                admin.Task!.Script.ShouldContain("@freq_type=1");
                u.Pick(T("Ms.F.Schedule"), "WEEKLY");
                admin.Task!.Script.ShouldContain("@freq_type=8");
                u.Fill(T("Ms.F.At"), "late");
                admin.Task!.Script.ShouldContain("@active_start_time=20000");
                u.Pick(T("Ms.F.Schedule"), "DAILY");
                u.Fill(T("Ms.F.At"), "03:30");
                admin.Task!.Script.ShouldContain("@freq_type=4");
                admin.Task!.Script.ShouldContain($"EXEC msdb.dbo.sp_add_jobserver @job_id=@job, @server_name=N'{target}';");
                admin.Task!.Script.ShouldNotContain("N'(local)'");
                admin.Task!.Script.ShouldContain("@category_name=N'[Uncategorized (Multi-Server)]'");
                h.Screenshot("mssql-multiserver-job");
                await u.RunForm(admin);
                var jobRow = Row(admin, job);
                (jobRow["state"], jobRow["targets"], jobRow["pending"]).ShouldBe(("ENABLED", target, "1"));

                // Started, stopped, posted again, disabled and enabled: each an instruction for the target.
                u.Select(admin, job);
                await u.Do(admin, "Agent.Start");
                u.Select(admin, job);
                await u.Do(admin, "Agent.Stop");
                u.Select(admin, job);
                await u.Do(admin, "Ms.A.PostAgain");
                u.Select(admin, job);
                await u.Do(admin, "Design.Action.disable");
                Row(admin, job)["state"].ShouldBe("DISABLED");
                u.Select(admin, job);
                await u.Do(admin, "Design.Action.enable");
                Row(admin, job)["state"].ShouldBe("ENABLED");
                u.Select(admin, job);
                await u.Act(admin, "Ms.A.Instructions");
                admin.Results.Rows.Select(r => r[2]).ShouldContain("4 (START)");
                u.Select(admin, job);
                await u.Act(admin, "Ms.A.Outcomes");
                admin.Results.Rows.ShouldHaveSingleItem()[1].ShouldBe(target);

                // Moved to the other target.
                u.Select(admin, job);
                await u.Act(admin, "Ms.A.Targets");
                u.Find<CheckBox>(target).IsChecked.ShouldBe(true);
                await u.Tick(other);
                await u.Tick(target, false);
                admin.Task!.Statements.ShouldBe(
                [
                    $"EXEC msdb.dbo.sp_add_jobserver @job_name = N'{job}', @server_name = N'{other}';",
                    $"EXEC msdb.dbo.sp_delete_jobserver @job_name = N'{job}', @server_name = N'{target}';",
                ]);
                await u.RunForm(admin);
                Row(admin, job)["targets"].ShouldBe(other);
                u.Select(admin, job);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldNotContain(o => o.Name == job);

                // A multiserver maintenance plan: its subplan's job runs on the target, which reports back here.
                await u.Category(admin, "maintenance-plans");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), plan);
                await u.Tick("master");
                await u.Tick("CHECKDB");
                await u.Tick(target);
                admin.Task!.Script.ShouldContain($"EXEC msdb.dbo.sp_add_jobserver @job_id=@job, @server_name=N'{target}';");
                await u.RunForm(admin);
                await u.Category(admin, "maintenance-subplans");
                var subplan = $"{plan}.Subplan_1";
                Row(admin, subplan)["targets"].ShouldBe(target);
                u.Select(admin, subplan);
                await u.Act(admin, "Ms.A.Outcomes");
                admin.Results.Rows.ShouldHaveSingleItem()[1].ShouldBe(target);
                u.Select(admin, subplan);
                await u.Act(admin, "Ms.A.EditSubplan");
                u.Find<CheckBox>(target).IsChecked.ShouldBe(true);
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // Opened in the designer and saved from there: the subplan's job still runs on the target.
                await u.Category(admin, "maintenance-plans");
                u.Select(admin, plan);
                await u.Act(admin, "Ms.A.DesignPlan");
                var designer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MaintenanceDesignerViewModel>();
                await Until(() => !designer.IsBusy && designer.Subplan is not null, "the designer");
                designer.Script.ShouldContain($"EXEC msdb.dbo.sp_add_jobserver @job_id=@job, @server_name=N'{target}';");
                u.Click(u.Find<Button>(T("Ms.Designer.Save")));
                u.Click(u.Find<Button>("ConfirmYes"));
                var done = T("Admin.Done").Split("{0}");
                await Until(() => !designer.IsBusy && designer.Status is { } status && status.StartsWith(done[0], StringComparison.Ordinal) && status.EndsWith(done[1], StringComparison.Ordinal), "the plan to save", 120);
                h.ViewModel.Factory.OpenDocument(admin);
                await u.Category(admin, "maintenance-subplans");
                Row(admin, subplan)["targets"].ShouldBe(target);
                await u.Category(admin, "maintenance-plans");
                u.Select(admin, plan);
                await u.Do(admin, "Design.Action.drop");

                // This server as a target: SQL Server on Linux has no master to defect from, and its Agent does not enlist.
                await u.Category(admin, "msx-targets");
                await u.Act(admin, "Ms.A.Enlist");
                admin.Task!.Statements.ShouldBeEmpty("no master");
                u.Fill(T("Ms.F.MasterServer"), "DUDE-NO-MASTER");
                u.Fill(T("Ms.F.Location"), "lab");
                u.Pick("MsxEncryptChannelOptions", "1");
                admin.Task!.Statements.ShouldBe(
                [
                    @"EXEC master.dbo.xp_instance_regwrite N'HKEY_LOCAL_MACHINE', N'SOFTWARE\Microsoft\MSSQLServer\SQLServerAgent', N'MsxEncryptChannelOptions', N'REG_DWORD', 1;",
                    "EXEC msdb.dbo.sp_msx_enlist @msx_server_name = N'DUDE-NO-MASTER', @location = N'lab';",
                ]);
                admin.Task!.Hint.ShouldBe(T("Ms.H.Enlist"));
                u.Click(u.Find<Button>(T("Common.Cancel")));
                await u.Act(admin, "Ms.A.Defect");
                u.Check(T("Ms.F.ForcedDefection"));
                admin.Task!.Statements.ShouldBe(["EXEC msdb.dbo.sp_msx_defect @forced_defection = 1;"]);
                u.Check(T("Ms.F.ForcedDefection"), false);
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("not currently enlisted");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // A target removed here: its instructions kept or cleared, a defection posted to it or not.
                u.Select(admin, other);
                await u.Act(admin, "Ms.A.DefectTarget");
                admin.Task!.Hint.ShouldBe(T("Ms.H.DefectTarget"));
                u.Check(T("Ms.F.ClearInstructions"), false);
                admin.Task!.Statements.ShouldBe([$"EXEC msdb.dbo.sp_delete_targetserver @server_name = N'{other}', @clear_downloadlist = 0, @post_defection = 1;"]);
                u.Check(T("Ms.F.ClearInstructions"));
                u.Check(T("Ms.F.PostDefection"), false);

                // Removed without a defection posted: the server then tells its Agent, which on Linux fails as the run's last step.
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("severe error");
                u.Click(u.Find<Button>(T("Common.Cancel")));
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !admin.IsBusy && admin.Objects.All(o => o.Name != other), "the target to go");
                u.Select(admin, target);
                await u.Act(admin, "Ms.A.DefectTarget");
                await u.RunForm(admin); // a defection posted to it first: the server has no Agent to tell
                admin.Objects.ShouldBeEmpty();

                // This server made a master: MSXOperator written, the targets' Agent logins, another data source enlisted.
                await u.Act(admin, "Ms.A.MakeMaster");
                admin.Task!.Hint.ShouldBe(T("Ms.H.MakeMaster"));
                u.Fill(T("Agent.EmailAddress"), "dba@example.com");
                u.Fill(T("Agent.PagerAddress"), "pager@example.com");
                u.Fill(T("Ms.F.NetSendAddress"), "OPS");
                u.Fill(T("Ms.F.TargetLogins"), @"DOMAIN\sqlagent");
                admin.Task!.Statements.Skip(1).ShouldBe(
                [
                    @"IF SUSER_ID(N'DOMAIN\sqlagent') IS NULL CREATE LOGIN [DOMAIN\sqlagent] FROM WINDOWS;",
                    @"IF USER_ID(N'DOMAIN\sqlagent') IS NULL CREATE USER [DOMAIN\sqlagent] FOR LOGIN [DOMAIN\sqlagent];",
                    @"ALTER ROLE TargetServersRole ADD MEMBER [DOMAIN\sqlagent];",
                ]);
                u.Fill(T("Ms.F.TargetLogins"), string.Empty);
                await u.Tick("Ms2");
                admin.Task!.Statements.Skip(1).First().ShouldBe("-- Ms2");
                u.Fill(T("Ms.F.MasterServer"), string.Empty);
                admin.Task!.Statements.ShouldHaveSingleItem().ShouldStartWith("IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'MSXOperator')");
                await u.RunForm(admin);
                (await Server.ScalarAsync("SELECT email_address + N' ' + pager_address + N' ' + netsend_address FROM msdb.dbo.sysoperators WHERE name = N'MSXOperator'")).ShouldBe("dba@example.com pager@example.com OPS");
                await u.Act(admin, "Ms.A.MakeMaster");
                admin.Task!["email"].ShouldBe("dba@example.com", "the operator as it is");
                u.Fill(T("Ms.F.MasterServer"), "DUDE-NO-MASTER");
                await u.Tick("Ms2");
                await u.RunForm(admin, succeeds: false);
                admin.Status.ShouldNotBeNull().ShouldContain("The enlist operation failed (reason: The time-out was exceeded while the server waited for a response from SQL Server Agent.");
                u.Click(u.Find<Button>(T("Common.Cancel")));

                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"""
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'{job}') EXEC msdb.dbo.sp_delete_job @job_name = N'{job}';
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'{plan}.Subplan_1') EXEC msdb.dbo.sp_delete_job @job_name = N'{plan}.Subplan_1';
                DELETE msdb.dbo.sysdownloadlist WHERE target_server IN (N'{target}', N'{other}');
                DELETE msdb.dbo.systargetservers WHERE server_name IN (N'{target}', N'{other}');
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'MSXOperator') EXEC msdb.dbo.sp_delete_operator @name = N'MSXOperator';
                """);
        }
    }

    [AvaloniaFact]
    [Feature("AUTO-0072", "AUTO-0078")]
    public void A_changed_multiserver_job_is_posted_to_its_targets_again()
    {
        var job = new JobDefinition { Id = Guid.Empty, Name = "j" };
        job.TargetServers.Add("TSX");
        SqlAgent.SaveJob(job).ShouldEndWith("EXEC msdb.dbo.sp_post_msx_operation @operation=N'INSERT', @object_type=N'JOB', @job_id=@job;" + Environment.NewLine);
        var subplan = MaintenancePlans.Job(new MaintenanceSubplan { Plan = "p", Name = "s", Tasks = ["CHECKDB"], Databases = ["master"], Targets = ["TSX"] });
        subplan.TargetServers.ShouldBe(["TSX"]);
    }
}
