using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Multiserver administration between two SQL Server instances on Windows: the default instance
/// (DUDE_TEST_MSSQL_WINDOWS) made a master and a named instance (DUDE_TEST_MSSQL_WINDOWS_TARGET) enlisted as its target
/// from the master's form, its Agent's login given TargetServersRole and the channel encrypted without certificate
/// validation. The target polls faster when told; a multiserver job is downloaded and run by the target, which writes a
/// row in its own database and reports the outcome to the master; a multiserver maintenance plan runs there too. The
/// target defects from its own administration tab and enlists again; the master resynchronizes it, synchronizes its
/// clock, asks it to enlist again and finally defects it. Skipped without both servers.
/// </summary>
[Collection(WindowsServerCollection.Name)]
public sealed class WindowsMultiserverUiTests(WindowsTestServer server, WindowsTargetServer target) : SqlServerToolUiTests(server)
{
    private WindowsTargetServer Target { get; } = target;

    /// <summary>Clicks Refresh until the tab's list shows what is wanted (targets poll every few seconds).</summary>
    private static async Task RefreshUntil(User u, MsAdminViewModel admin, Func<bool> done, string what, int seconds = 150)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            await Until(() => !admin.IsBusy, "the list");
            if (done())
            {
                return;
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, $"waiting for {what}: {string.Join(" | ", admin.Objects.Select(o => o.Detail))}");
            await Task.Delay(2000, TestContext.Current.CancellationToken);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
        }
    }

    /// <summary>Runs a query action until its result's first row has <paramref name="value"/> in <paramref name="column"/>.</summary>
    private static async Task QueryUntil(User u, MsAdminViewModel admin, string row, string action, string column, string value, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(150);
        while (true)
        {
            u.Select(admin, row);
            await u.Act(admin, action);
            var index = admin.Results.Columns.ToList().IndexOf(column);
            if (admin.Results.Rows.Count > 0 && admin.Results.Rows[0][index] == value)
            {
                return;
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, $"waiting for {what}");
            await Task.Delay(2000, TestContext.Current.CancellationToken);
        }
    }

    [AvaloniaFact]
    [Feature("AUTO-0072", "AUTO-0078")]
    public async Task A_named_instance_is_enlisted_runs_multiserver_jobs_and_plans_and_defects()
    {
        ((WindowsTestServer)Server).Require();
        Target.Require();
        var master = (string)(await Server.ScalarAsync("SELECT @@SERVERNAME"))!;
        var tsx = ((string)(await Target.ScalarAsync("SELECT @@SERVERNAME"))!).ToUpperInvariant();
        var agent = (string)(await Target.ScalarAsync("SELECT service_account FROM sys.dm_server_services WHERE servicename LIKE N'SQL Server Agent%'"))!;
        var job = Unique("msx_job");
        var plan = Unique("msx_plan");
        var db = await Target.NewDatabaseAsync("msx", "CREATE TABLE dbo.runs (id int IDENTITY PRIMARY KEY, server sysname NOT NULL);");
        try
        {
            var (h, u, _) = Open();
            var second = h.Services.DataSources.Save(new DataSource { Name = "MsT", DriverId = "sqlserver", Host = Target.Host, Port = Target.Port, User = Target.Login, PasswordSource = PasswordSource.Saved });
            h.Services.Secrets.Set(second.SecretKey, Target.LoginPassword);
            h.ViewModel.Factory.Explorer.Rebuild();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "msx-targets");
                admin.Objects.ShouldBeEmpty();

                // The master made, the target enlisted from here.
                await u.Act(admin, "Ms.A.MakeMaster");
                admin.Task!["msx"].ShouldBe(master);
                u.Fill(T("Agent.EmailAddress"), "dba@example.com");
                u.Fill(T("Ms.F.TargetLogins"), agent);
                await u.Tick("MsT");
                u.Fill(T("Ms.F.Location"), "VM");
                u.Pick("MsxEncryptChannelOptions", "1");
                h.Screenshot("mssql-make-master");
                await u.RunForm(admin);
                var row = admin.Objects.ShouldHaveSingleItem();
                (row.Name, row["location"], row["status"]).ShouldBe((tsx, "VM", "NORMAL"));

                // Polling every 10 seconds, once the target has downloaded that.
                u.Select(admin, tsx);
                await u.Act(admin, "Ms.A.PollInterval");
                u.Fill(T("Ms.F.PollInterval"), "10");
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects[0]["unread"] == "0", "the polling interval to be downloaded");

                // A multiserver job: downloaded by the target, run there, its outcome reported here.
                await u.Category(admin, "msx-jobs");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), job);
                u.Fill(T("Agent.Command"), $"INSERT [{db}].dbo.runs (server) VALUES (@@SERVERNAME);"); // the step's database must be on the master too
                await u.Tick(tsx);
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects.Single(o => o.Name == job)["pending"] == "0", "the job to be downloaded");
                u.Select(admin, job);
                await u.Do(admin, "Agent.Start");
                await RefreshUntil(u, admin, () => admin.Objects.Single(o => o.Name == job)["succeeded"] == "1", "the target's run");
                ((string)(await Target.ScalarAsync("SELECT server FROM dbo.runs", db))!).ShouldBe(tsx, "the job ran on the target", StringCompareShould.IgnoreCase);
                u.Select(admin, job);
                await u.Act(admin, "Ms.A.Outcomes");
                admin.Results.Rows.ShouldHaveSingleItem()[admin.Results.Columns.ToList().IndexOf("last_outcome_message")].ShouldStartWith("The job succeeded.");
                u.Select(admin, job);
                await u.Do(admin, "Design.Action.drop");

                // A multiserver maintenance plan, run on the target.
                await u.Category(admin, "maintenance-plans");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), plan);
                await u.Tick("master");
                await u.Tick("CHECKDB");
                u.Fill(T("Ms.F.ReportFolder"), string.Empty);
                await u.Tick(tsx);
                await u.RunForm(admin);
                await u.Category(admin, "maintenance-subplans");
                var subplan = $"{plan}.Subplan_1";
                admin.Objects.Single(o => o.Name == subplan)["targets"].ShouldBe(tsx);
                await u.Category(admin, "msx-jobs");
                await RefreshUntil(u, admin, () => admin.Objects.Single(o => o.Name == subplan)["pending"] == "0", "the subplan's job to be downloaded");
                await u.Category(admin, "maintenance-subplans");
                u.Select(admin, subplan);
                await u.Do(admin, "Agent.Start");
                await QueryUntil(u, admin, subplan, "Ms.A.Outcomes", "last_run_outcome", "1", "the subplan's run on the target");
                await u.Category(admin, "maintenance-plans");
                u.Select(admin, plan);
                await u.Do(admin, "Design.Action.drop");

                // The target defects from its own tab, and enlists again.
                var targetAdmin = await u.OpenMsAdminOn(h, "MsT");
                await u.Category(targetAdmin, "msx-targets");
                await u.Act(targetAdmin, "Ms.A.Defect");
                await u.RunForm(targetAdmin);
                await u.Act(targetAdmin, "Ms.A.Enlist");
                targetAdmin.Task!["msx"].ShouldBeEmpty("no master any more");
                u.Fill(T("Ms.F.MasterServer"), master);
                u.Fill(T("Ms.F.Location"), "VM, again");
                await u.RunForm(targetAdmin);
                admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "msx-targets");
                await RefreshUntil(u, admin, () => admin.Objects.Count == 1 && admin.Objects[0]["location"] == "VM, again", "the enlistment");

                // The master's instructions: the clock (a target before CU 1 refuses it with error 529, which blocks its
                // downloads until it is resynchronized), the enlistment refreshed.
                u.Select(admin, tsx);
                await u.Do(admin, "Ms.A.SyncTime");
                await RefreshUntil(u, admin, () => admin.Objects[0]["unread"] == "0" || admin.Objects[0]["error"].Length > 0, "the clock instruction");
                if (admin.Objects[0]["error"].Length > 0)
                {
                    admin.Objects[0]["error"].ShouldContain("Error 529");
                    u.Select(admin, tsx);
                    await u.Do(admin, "Ms.A.Resync");
                    admin.Objects[0]["error"].ShouldBeEmpty("resynchronized: the instructions replaced");
                }

                u.Select(admin, tsx);
                await u.Do(admin, "Ms.A.ReEnlist");
                await RefreshUntil(u, admin, () => admin.Objects[0]["unread"] == "0", "the enlistment to be refreshed");
                u.Select(admin, tsx);
                await u.Act(admin, "Ms.A.Instructions");
                admin.Results.Rows.Select(r => r[2]).ShouldContain("6 (RE-ENLIST)");
                admin.Results.Rows.ShouldAllBe(r => r[9] == "1", "all downloaded");
                u.Select(admin, tsx);
                await u.Act(admin, "Ms.A.DefectTarget");
                await u.RunForm(admin);
                admin.Objects.ShouldBeEmpty();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Target.ExecuteAsync("""
                DECLARE @master sysname;
                DECLARE @p TABLE (auto_start int, msx_server_name sysname NULL, x1 sql_variant, x2 sql_variant, x3 sql_variant, x4 sql_variant, x5 sql_variant, x6 sql_variant, x7 sql_variant, x8 sql_variant,
                  x9 sql_variant, x10 sql_variant, x11 sql_variant, x12 sql_variant, x13 sql_variant, x14 sql_variant, x15 sql_variant, x16 sql_variant, x17 sql_variant, x18 sql_variant,
                  x19 sql_variant, x20 sql_variant, x21 sql_variant, x22 sql_variant, x23 sql_variant, x24 sql_variant);
                INSERT @p EXEC msdb.dbo.sp_get_sqlagent_properties;
                IF EXISTS (SELECT 1 FROM @p WHERE msx_server_name IS NOT NULL) EXEC msdb.dbo.sp_msx_defect @forced_defection = 1;
                """);
            await Server.ExecuteAsync($"""
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'{job}') EXEC msdb.dbo.sp_delete_job @job_name = N'{job}';
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'{plan}.Subplan_1') EXEC msdb.dbo.sp_delete_job @job_name = N'{plan}.Subplan_1';
                IF EXISTS (SELECT 1 FROM msdb.dbo.systargetservers) EXEC msdb.dbo.sp_delete_targetserver @server_name = N'{tsx}', @post_defection = 0;
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'MSXOperator') EXEC msdb.dbo.sp_delete_operator @name = N'MSXOperator';
                IF USER_ID(N'{agent}') IS NOT NULL EXEC (N'USE msdb; DROP USER [{agent}];');
                IF SUSER_ID(N'{agent}') IS NOT NULL DROP LOGIN [{agent}];
                """, "msdb");
            await Target.DropDatabaseAsync(db);
        }
    }
}
