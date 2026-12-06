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

    private static MaintenanceLink L(string from, string to, MaintenanceLinkKind kind = MaintenanceLinkKind.Success) => new(from, to, kind);

    [Fact]
    public void Arrows_drawn_as_the_form_orders_make_the_same_job()
    {
        string[] tasks = ["CHECKDB", "REBUILD", "BACKUP"];
        var stop = Subplan(tasks) with { StopOnFailure = true, Schedule = "DAILY", At = new TimeSpan(2, 0, 0) };
        var success = stop with { StopOnFailure = false, Links = [L("CHECKDB", "REBUILD"), L("REBUILD", "BACKUP")] };
        MaintenancePlans.Create(success).ShouldBe(MaintenancePlans.Create(stop));
        var completion = Subplan(tasks) with { Links = [L("CHECKDB", "REBUILD", MaintenanceLinkKind.Completion), L("REBUILD", "BACKUP", MaintenanceLinkKind.Completion)] };
        MaintenancePlans.Create(completion).ShouldBe(MaintenancePlans.Create(Subplan(tasks)));
        var single = Subplan("CHECKDB") with { Links = [] };
        MaintenancePlans.Create(single).ShouldBe(MaintenancePlans.Create(Subplan("CHECKDB")));
    }

    [Fact]
    public void An_arrow_that_skips_ahead_is_a_go_to_step()
    {
        // CHECKDB fails: straight to the history cleanup; succeeds: rebuild, then (either way) the cleanup.
        var subplan = Subplan("HISTORY CLEANUP", "REBUILD", "CHECKDB") with
        {
            Links = [L("CHECKDB", "REBUILD"), L("CHECKDB", "HISTORY CLEANUP", MaintenanceLinkKind.Failure), L("REBUILD", "HISTORY CLEANUP", MaintenanceLinkKind.Completion)],
        };
        var steps = MaintenancePlans.Job(subplan).Steps;
        steps.Select(s => s.Name).ShouldBe(["CHECKDB", "REBUILD", "HISTORY CLEANUP"]);
        (steps[0].OnSuccess, steps[0].OnFailure, steps[0].OnFailureStep).ShouldBe((StepAction.NextStep, StepAction.GoToStep, 3));
        (steps[1].OnSuccess, steps[1].OnFailure).ShouldBe((StepAction.NextStep, StepAction.NextStep));
        (steps[2].OnSuccess, steps[2].OnFailure).ShouldBe((StepAction.QuitWithSuccess, StepAction.QuitWithFailure));
        var script = MaintenancePlans.Create(subplan)[^1];
        script.ShouldContain("@step_name=N'CHECKDB', @subsystem=N'TSQL'");
        script.ShouldContain("@on_success_action=3, @on_fail_action=4, @on_fail_step_id=3");

        // A success arrow that skips a step.
        var skip = MaintenancePlans.Job(Subplan("CHECKDB", "SHRINK", "BACKUP") with { Links = [L("CHECKDB", "BACKUP"), L("SHRINK", "CHECKDB", MaintenanceLinkKind.Failure)] }).Steps;
        skip.Select(s => s.Name).ShouldBe(["SHRINK", "CHECKDB", "BACKUP"]);
        (skip[0].OnSuccess, skip[0].OnFailure).ShouldBe((StepAction.QuitWithSuccess, StepAction.NextStep));
        (skip[1].OnSuccess, skip[1].OnSuccessStep).ShouldBe((StepAction.NextStep, 3));

        // Read back from the steps: the same arrows, a pair of arrows to the same step being one completion arrow.
        var read = MaintenancePlans.LinksOf([.. steps.Select(s => (s.Name, s.OnSuccess, s.OnSuccessStep, s.OnFailure, s.OnFailureStep))]);
        read.ShouldBe(subplan.Links!, ignoreOrder: true);
        MaintenancePlans.LinksOf([("a", StepAction.GoToStep, 9, StepAction.NextStep, 0)]).ShouldBeEmpty();
        MaintenancePlans.LinksOf([("a", StepAction.GoToStep, 0, StepAction.QuitWithFailure, 0), ("b", StepAction.GoToStep, 1, StepAction.QuitWithSuccess, 0)])
            .ShouldBe([L("b", "a")]);
        MaintenancePlans.LinksOf([("a", StepAction.QuitWithSuccess, 0, StepAction.NextStep, 0), ("b", StepAction.NextStep, 0, StepAction.QuitWithFailure, 0)])
            .ShouldBe([L("a", "b", MaintenanceLinkKind.Failure)]);
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.LinksOf(null!));
    }

    [Fact]
    public void Arrows_that_cannot_make_a_job_are_found()
    {
        string[] tasks = ["CHECKDB", "SHRINK", "BACKUP"];
        MaintenancePlans.Problem(tasks, [L("CHECKDB", "SHRINK"), L("SHRINK", "BACKUP")]).ShouldBe(MaintenanceFlowProblem.None);
        MaintenancePlans.Problem(tasks, [L("CHECKDB", "SHRINK")]).ShouldBe(MaintenanceFlowProblem.SeveralStarts);
        MaintenancePlans.Problem(tasks, [L("CHECKDB", "SHRINK"), L("CHECKDB", "BACKUP")]).ShouldBe(MaintenanceFlowProblem.TwoWays);
        MaintenancePlans.Problem(tasks, [L("CHECKDB", "SHRINK", MaintenanceLinkKind.Failure), L("CHECKDB", "BACKUP", MaintenanceLinkKind.Completion)]).ShouldBe(MaintenanceFlowProblem.TwoWays);
        MaintenancePlans.Problem(tasks, [L("CHECKDB", "SHRINK"), L("SHRINK", "BACKUP"), L("BACKUP", "SHRINK", MaintenanceLinkKind.Failure)]).ShouldBe(MaintenanceFlowProblem.Cycle);
        MaintenancePlans.Order(tasks, [L("BACKUP", "CHECKDB"), L("CHECKDB", "SHRINK")]).ShouldBe(["BACKUP", "CHECKDB", "SHRINK"]);
        MaintenancePlans.Order(tasks, [L("SHRINK", "BACKUP"), L("BACKUP", "SHRINK")]).ShouldBe(["CHECKDB"]);
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Problem(null!, []));
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Problem(tasks, null!));
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Order(null!, []));
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Order(tasks, null!));
        (L("a", "b").OnSuccess, L("a", "b").OnFailure).ShouldBe((true, false));
        (L("a", "b", MaintenanceLinkKind.Failure).OnSuccess, L("a", "b", MaintenanceLinkKind.Failure).OnFailure).ShouldBe((false, true));
    }

    [Fact]
    public void The_designer_reads_a_plan_back_from_its_jobs()
    {
        var query = MaintenancePlans.DesignQuery("p'q");
        query.ShouldContain("j.description = N'DUDE maintenance plan: p''q'");
        query.ShouldContain("ORDER BY j.name, s.step_id");
        var subplan = Subplan("BACKUP", "BACKUP CLEANUP") with { BackupFolder = "/it's/backups/", KeepDays = 9 };
        MaintenancePlans.SettingsOf(subplan.Tasks.Select(t => MaintenancePlans.Command(t, subplan))).ShouldBe(("/it's/backups", 9));
        MaintenancePlans.SettingsOf([MaintenancePlans.Command("BACKUP", subplan)]).ShouldBe(("/it's/backups", 28));
        MaintenancePlans.SettingsOf([MaintenancePlans.Command("HISTORY CLEANUP", subplan)]).ShouldBe((string.Empty, 9));
        MaintenancePlans.SettingsOf([MaintenancePlans.Command("BACKUP CLEANUP", subplan)]).ShouldBe(("/it's/backups", 9));
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.SettingsOf(null!));
    }

    [Fact]
    public void Lists_read_back_the_schedule_the_report_folder_and_the_flow()
    {
        MaintenancePlans.ScheduleOf("ON DEMAND").ShouldBe(("ON DEMAND", "02:00"));
        MaintenancePlans.ScheduleOf(string.Empty).ShouldBe(("ON DEMAND", "02:00"));
        MaintenancePlans.ScheduleOf("WEEKLY 03:15:00").ShouldBe(("WEEKLY", "03:15"));
        MaintenancePlans.ScheduleOf("OTHER 01:00:00").ShouldBe(("DAILY", "01:00"));
        MaintenancePlans.ScheduleOf("ONCE").ShouldBe(("ONCE", "02:00"));
        MaintenancePlans.ScheduleOf("DAILY 1").ShouldBe(("DAILY", "02:00"));
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.ScheduleOf(null!));
        MaintenancePlans.FolderOf("/var/opt/mssql/log/p.s.txt").ShouldBe("/var/opt/mssql/log");
        MaintenancePlans.FolderOf(@"C:\Maintenance\Reports\p.s.txt").ShouldBe(@"C:\Maintenance\Reports");
        MaintenancePlans.FolderOf("p.s.txt").ShouldBeEmpty();
        MaintenancePlans.FolderOf(string.Empty).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.FolderOf(null!));
        MaintenancePlans.SubplansQuery.ShouldContain("THEN 'ARROWS' ELSE 'LIST' END AS flow");
        MaintenancePlans.Join("/backups/", "a_").ShouldBe("/backups/a_");
        MaintenancePlans.Join(@"C:\Backups\", "a_").ShouldBe(@"C:\Backups\a_");
        MaintenancePlans.Join(@"\\server\share", "a_").ShouldBe(@"\\server\share\a_");
        Should.Throw<ArgumentNullException>(() => MaintenancePlans.Join(null!, "a"));
        var windows = Subplan("BACKUP") with { BackupFolder = @"D:\Backups", ReportFolder = @"C:\Reports\" };
        windows.Report.ShouldBe(@"C:\Reports\p.s.txt");
        MaintenancePlans.Command("BACKUP", windows).ShouldContain(@"DECLARE @file nvarchar(4000) = N'D:\Backups\a_' + FORMAT(");
        MaintenancePlans.SettingsOf([MaintenancePlans.Command("BACKUP", windows)]).ShouldBe((@"D:\Backups", 28));
    }
}
