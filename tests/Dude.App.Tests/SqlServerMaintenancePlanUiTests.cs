using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A maintenance plan as a user builds it: the wizard makes a nightly subplan (integrity check, index rebuild,
/// statistics, a backup and history cleanup, scheduled, reporting to a file and emailing an operator), a weekly subplan
/// is added, the nightly one is changed (a task added, the order changed, a failure stops it), the plan is run, its
/// history and the text report are read, and the plan is dropped with its subplans.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerMaintenancePlanUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Plan = "dude_nightly";

    private const string Nightly = Plan + ".Subplan_1";

    private const string Weekly = Plan + ".weekly";

    private const string Operator = "dude_dba";

    private const string Reports = "/var/opt/mssql/log/dude_maintenance";

    private static async Task Tasks(User u, params string[] tasks)
    {
        foreach (var task in Dude.Tools.SqlServer.MaintenancePlans.Tasks)
        {
            await u.Tick(task, tasks.Contains(task));
        }
    }

    private async Task<int> Runs(string job) => (int)(await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysjobhistory h JOIN msdb.dbo.sysjobs j ON j.job_id = h.job_id WHERE j.name = N'{job}' AND h.step_id = 0"))!;

    [AvaloniaFact]
    [Feature("AUTO-0076", "AUTO-0077", "AUTO-0079")]
    public async Task A_plan_is_built_changed_run_reported_and_dropped()
    {
        var db = await Server.NewDatabaseAsync("maint");
        await Server.ExecuteAsync("CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20) INDEX ix_v); INSERT dbo.t VALUES (1, N'a'), (2, N'b');", db);
        await Server.ExecuteAsync($"IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'{Operator}') EXEC msdb.dbo.sp_add_operator @name = N'{Operator}', @email_address = N'dba@example.com';");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);

                // The wizard: the plan and its first subplan.
                await u.Category(admin, "maintenance-plans");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), Plan);
                await u.Tick(db);
                await Tasks(u, "CHECKDB", "REBUILD", "STATISTICS", "BACKUP", "HISTORY CLEANUP");
                u.Fill(T("Ms.F.BackupFolder"), "/var/opt/mssql/data/dude_maintenance");
                u.Pick(T("Ms.F.Schedule"), "DAILY");
                u.Fill(T("Ms.F.At"), "02:30");
                u.Fill(T("Ms.F.ReportFolder"), Reports);
                u.Pick(T("Agent.EmailOperator"), Operator);
                u.Check(T("Ms.F.EmailOnFailure"));
                admin.Task!.Script.ShouldContain("EXEC msdb.dbo.sp_add_job @job_name=N'dude_nightly.Subplan_1'");
                h.Screenshot("mssql-maintenance-wizard");
                await u.RunForm(admin);
                var plan = admin.Objects.ShouldHaveSingleItem();
                (plan.Name, plan["subplans"]).ShouldBe((Plan, "1"));

                // A weekly subplan added: shrink, on demand.
                u.Select(admin, Plan);
                await u.Act(admin, "Ms.A.AddSubplan");
                u.Fill(T("Ms.F.Subplan"), "weekly");
                await u.Tick(db);
                await Tasks(u, "SHRINK");
                u.Pick(T("Ms.F.Schedule"), "WEEKLY");
                u.Fill(T("Ms.F.At"), "03:00");
                admin.Task!.Script.ShouldContain("EXEC msdb.dbo.sp_add_job @job_name=N'dude_nightly.weekly'");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem()["subplans"].ShouldBe("2");

                // The subplans: tasks in order, schedule, report and operator.
                await u.Category(admin, "maintenance-subplans");
                admin.Objects.Select(o => o.Name).ShouldBe([Nightly, Weekly]);
                var nightly = admin.Objects[0];
                nightly["tasks"].ShouldBe("CHECKDB > REBUILD > STATISTICS > BACKUP > HISTORY CLEANUP");
                nightly["schedule"].ShouldBe("DAILY 02:30:00");
                nightly["report"].ShouldBe($"{Reports}/{Nightly}.txt");
                nightly["operator"].ShouldBe(Operator);
                admin.Objects[1]["schedule"].ShouldBe("WEEKLY 03:00:00");

                // Changed: statistics before the rebuild, a reorganization added, a failure stops the subplan.
                u.Select(admin, Nightly);
                await u.Act(admin, "Ms.A.EditSubplan");
                u.Find<CheckBox>(db).IsChecked.ShouldBe(true);
                u.Find<CheckBox>("BACKUP").IsChecked.ShouldBe(true);
                await u.Tick("REORGANIZE");
                u.Fill(T("Ms.F.TaskOrder"), "CHECKDB\nSTATISTICS\nREORGANIZE\nREBUILD\nBACKUP\nHISTORY CLEANUP");
                u.Pick(T("Ms.F.OnFailure"), "STOP");
                h.Screenshot("mssql-maintenance-designer");
                await u.RunForm(admin);
                admin.Objects[0]["tasks"].ShouldBe("CHECKDB (STOP ON FAILURE) > STATISTICS (STOP ON FAILURE) > REORGANIZE (STOP ON FAILURE) > REBUILD (STOP ON FAILURE) > BACKUP (STOP ON FAILURE) > HISTORY CLEANUP");

                // The plan run: both subplans succeed, the backup is taken, the report is written.
                await u.Category(admin, "maintenance-plans");
                u.Select(admin, Plan);
                await u.Do(admin, "Agent.Start");
                await BackupUserExtensions.UntilAsync(async () => await Runs(Nightly) > 0 && await Runs(Weekly) > 0, "the subplans to run", 180);
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.backupset WHERE database_name = N'{db}'")).ShouldBe(1);
                u.Select(admin, Plan);
                await u.Act(admin, "Agent.History");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                var outcome = admin.Results.Columns.ToList().IndexOf("outcome");
                var task = admin.Results.Columns.ToList().IndexOf("task");
                admin.Results.Rows.Where(r => r[task] == "REBUILD").ShouldHaveSingleItem()[outcome].ShouldBe("SUCCEEDED");
                admin.Results.Rows.Where(r => r[task] == "SHRINK").ShouldHaveSingleItem()[outcome].ShouldBe("SUCCEEDED");
                u.Click(u.Find<Button>(T("Common.Close")));

                await u.Category(admin, "maintenance-subplans");
                admin.Objects[0]["outcome"].ShouldBe("SUCCEEDED");
                u.Select(admin, Nightly);
                await u.Act(admin, "Ms.A.Report");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                var report = admin.Results.Rows.ShouldHaveSingleItem()[0];
                report.ShouldContain("CHECKDB");
                report.ShouldContain("HISTORY CLEANUP");
                h.Screenshot("mssql-maintenance-report");
                u.Click(u.Find<Button>(T("Common.Close")));

                // One subplan dropped, then the plan with the other.
                u.Select(admin, Weekly);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldHaveSingleItem().Name.ShouldBe(Nightly);
                await u.Category(admin, "maintenance-plans");
                u.Select(admin, Plan);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysjobs WHERE name LIKE N'{Plan}.%'")).ShouldBe(0);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"""
                DECLARE @job sysname;
                WHILE EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name LIKE N'{Plan}.%')
                BEGIN
                  SELECT TOP (1) @job = name FROM msdb.dbo.sysjobs WHERE name LIKE N'{Plan}.%';
                  EXEC msdb.dbo.sp_delete_job @job_name = @job;
                END;
                IF EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'{Operator}') EXEC msdb.dbo.sp_delete_operator @name = N'{Operator}';
                """);
            await Server.DropDatabaseAsync(db);
        }
    }
}
