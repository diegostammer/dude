using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Maintenance plans as Agent jobs: the tasks' T-SQL, the steps and their links, schedule, report and email.</summary>
public sealed class MaintenancePlansTests
{
    private static MaintenanceSubplan Subplan(params string[] tasks) => new()
    {
        Plan = "p",
        Name = "s",
        Tasks = tasks,
        Databases = ["a", "b]"],
        BackupFolder = "/backups/",
        ReportFolder = "/reports",
        KeepDays = 7,
    };

    [Fact]
    public void Every_task_has_its_tsql()
    {
        var subplan = Subplan();
        MaintenancePlans.Command("CHECKDB", subplan).ShouldBe("-- databases: a, b]\nDBCC CHECKDB([a]) WITH NO_INFOMSGS;\nDBCC CHECKDB([b]]]) WITH NO_INFOMSGS;");
        MaintenancePlans.Command("SHRINK", subplan).ShouldContain("DBCC SHRINKDATABASE([a], 10) WITH NO_INFOMSGS;");
        MaintenancePlans.Command("REBUILD", subplan).ShouldContain("N' REBUILD;' FROM [a].sys.tables t");
        MaintenancePlans.Command("REORGANIZE", subplan).ShouldContain("N' REORGANIZE;'");
        MaintenancePlans.Command("STATISTICS", subplan).ShouldContain("EXEC [b]]].sys.sp_updatestats;");
        MaintenancePlans.Command("BACKUP", subplan).ShouldContain("DECLARE @file nvarchar(4000) = N'/backups/a_' + FORMAT(");
        var cleanup = MaintenancePlans.Command("BACKUP CLEANUP", subplan);
        cleanup.ShouldContain("DATEADD(DAY, -7, GETDATE())");
        cleanup.ShouldContain("EXEC master.dbo.xp_delete_file 0, N'/backups', N'bak', @before;");
        cleanup.Split('\n').Length.ShouldBe(3);
        MaintenancePlans.Command("HISTORY CLEANUP", subplan).ShouldContain("EXEC msdb.dbo.sp_purge_jobhistory @oldest_date = @before;");
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Command("CHECKDB", null!));
        MaintenancePlans.DatabasesOf(MaintenancePlans.Command("SHRINK", subplan)).ShouldBe(["a", "b]"]);
        MaintenancePlans.DatabasesOf("SELECT 1").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.DatabasesOf(null!));
    }

    [Fact]
    public void A_subplan_is_a_job_of_linked_steps()
    {
        var job = MaintenancePlans.Job(Subplan("STATISTICS", "CHECKDB", "NOPE", "CHECKDB") with { Schedule = "WEEKLY", At = new TimeSpan(3, 0, 0), Operator = "dba" });
        job.Name.ShouldBe("p.s");
        job.Description.ShouldBe("DUDE maintenance plan: p");
        job.Category.ShouldBe(MaintenancePlans.Category);
        (job.EmailOperator, job.EmailLevel).ShouldBe(("dba", NotifyLevel.OnCompletion));
        job.Steps.Select(s => s.Name).ShouldBe(["STATISTICS", "CHECKDB"]);
        (job.Steps[0].OnSuccess, job.Steps[0].OnFailure, job.Steps[0].AppendOutput).ShouldBe((StepAction.NextStep, StepAction.NextStep, false));
        (job.Steps[1].OnSuccess, job.Steps[1].OnFailure, job.Steps[1].AppendOutput).ShouldBe((StepAction.QuitWithSuccess, StepAction.QuitWithFailure, true));
        job.Steps[0].OutputFile.ShouldBe("/reports/p.s.txt");
        job.Schedules.ShouldHaveSingleItem().Frequency.ShouldBe(ScheduleFrequency.Weekly);
        job.Schedules[0].StartTime.ShouldBe(new TimeSpan(3, 0, 0));

        var stop = MaintenancePlans.Job(Subplan("CHECKDB", "SHRINK") with { StopOnFailure = true, Schedule = "ONCE", ReportFolder = "", Operator = "dba", EmailOnFailure = true });
        stop.Steps[0].OnFailure.ShouldBe(StepAction.QuitWithFailure);
        stop.Steps[0].OutputFile.ShouldBeNull();
        stop.EmailLevel.ShouldBe(NotifyLevel.OnFailure);
        stop.Schedules[0].Frequency.ShouldBe(ScheduleFrequency.Once);
        MaintenancePlans.Job(Subplan("CHECKDB") with { Schedule = "DAILY" }).Schedules[0].Frequency.ShouldBe(ScheduleFrequency.Daily);
        var demand = MaintenancePlans.Job(Subplan("CHECKDB"));
        demand.Schedules.ShouldBeEmpty();
        (demand.EmailOperator, demand.EmailLevel).ShouldBe((null, NotifyLevel.Never));
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Job(null!));
    }

    [Fact]
    public void Plans_are_made_run_listed_and_dropped()
    {
        var statements = MaintenancePlans.Create(Subplan("BACKUP"));
        statements[0].ShouldBe("IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'p.s') EXEC msdb.dbo.sp_delete_job @job_name = N'p.s', @delete_unused_schedule = 1;");
        statements[1].ShouldBe("EXEC master.dbo.xp_create_subdir N'/backups/';");
        statements[2].ShouldBe("EXEC master.dbo.xp_create_subdir N'/reports';");
        statements[3].ShouldContain("EXEC msdb.dbo.sp_add_job @job_name=N'p.s'");
        MaintenancePlans.Create(Subplan("CHECKDB") with { ReportFolder = "" }).Count.ShouldBe(2);
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Create(null!));
        MaintenancePlans.ForEachJob("p", drop: false).ShouldContain("EXEC msdb.dbo.sp_start_job @job_name = @job;");
        MaintenancePlans.ForEachJob("p", drop: true).ShouldContain("j.description = N'DUDE maintenance plan: p'");
        MaintenancePlans.PlansQuery.ShouldContain("GROUP BY j.description");
        MaintenancePlans.SubplansQuery.ShouldContain("(STOP ON FAILURE)");
        MaintenancePlans.History("p").ShouldContain("j.description LIKE N'DUDE maintenance plan: %' AND j.description = N'DUDE maintenance plan: p'");
        MaintenancePlans.ReportQuery("/r/p.s.txt").ShouldBe("SELECT BulkColumn AS report FROM OPENROWSET(BULK N'/r/p.s.txt', SINGLE_NCLOB) AS r;");
        Subplan().Report.ShouldBe("/reports/p.s.txt");
    }
}
