using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>
/// A subplan of a maintenance plan: the tasks it runs in order on the databases, what a failing task does to the rest,
/// when it runs, where its text report goes and whom it emails.
/// </summary>
public sealed record MaintenanceSubplan
{
    /// <summary>The plan the subplan belongs to.</summary>
    public required string Plan { get; init; }

    /// <summary>The subplan's name.</summary>
    public required string Name { get; init; }

    /// <summary>The tasks, in the order they run (keys of <see cref="MaintenancePlans.Tasks"/>).</summary>
    public required IReadOnlyList<string> Tasks { get; init; }

    /// <summary>The databases the tasks work on.</summary>
    public required IReadOnlyList<string> Databases { get; init; }

    /// <summary>A failing task stops the subplan (true) or the next task runs anyway (false).</summary>
    public bool StopOnFailure { get; init; }

    /// <summary>ON DEMAND, ONCE, DAILY or WEEKLY.</summary>
    public string Schedule { get; init; } = "ON DEMAND";

    /// <summary>The time of day it runs at.</summary>
    public TimeSpan At { get; init; }

    /// <summary>Where full backups go and old ones are deleted from.</summary>
    public string BackupFolder { get; init; } = string.Empty;

    /// <summary>How old (in days) backup files and history must be to be cleaned up.</summary>
    public int KeepDays { get; init; } = 28;

    /// <summary>The folder of the text report of each run; empty for none.</summary>
    public string ReportFolder { get; init; } = string.Empty;

    /// <summary>The operator emailed when a run ends; empty for none.</summary>
    public string Operator { get; init; } = string.Empty;

    /// <summary>Email the operator only when a run fails (else at every run).</summary>
    public bool EmailOnFailure { get; init; }

    /// <summary>
    /// The target servers the subplan runs on, from this master server (a multiserver plan); empty to run it here. Each
    /// target reports its runs' outcomes back to the master.
    /// </summary>
    public IReadOnlyList<string> Targets { get; init; } = [];

    /// <summary>
    /// The arrows between the tasks drawn in the designer; null for the form's straight order (a task after the other,
    /// <see cref="StopOnFailure"/> saying what a failure does).
    /// </summary>
    public IReadOnlyList<MaintenanceLink>? Links { get; init; }

    /// <summary>The Agent job that runs the subplan.</summary>
    public string Job => MaintenancePlans.JobName(Plan, Name);

    /// <summary>The text report of the subplan's last run.</summary>
    public string? Report => ReportFolder.Length == 0 ? null : MaintenancePlans.Join(ReportFolder, Job + ".txt");
}

/// <summary>When an arrow of the designer is followed: after its task succeeds, fails, or either.</summary>
public enum MaintenanceLinkKind
{
    Success,
    Failure,
    Completion,
}

/// <summary>An arrow from one task of a subplan to the next one to run.</summary>
public sealed record MaintenanceLink(string From, string To, MaintenanceLinkKind Kind)
{
    public bool OnSuccess => Kind != MaintenanceLinkKind.Failure;

    public bool OnFailure => Kind != MaintenanceLinkKind.Success;
}

/// <summary>Why the arrows of a subplan cannot make a job.</summary>
public enum MaintenanceFlowProblem
{
    None,

    /// <summary>More than one task has no arrow into it: a job starts at one.</summary>
    SeveralStarts,

    /// <summary>Two arrows leave a task on success (or two on failure): a job step goes to one.</summary>
    TwoWays,

    /// <summary>The arrows go round: the job would never end.</summary>
    Cycle,
}

/// <summary>
/// Maintenance plans made of Agent jobs: each subplan is a job in the Database Maintenance category whose steps are the
/// plan's tasks (integrity checks, shrinking, index rebuilds and reorganizations, statistics, backups, cleanups), linked
/// by what a failing step does, with the subplan's schedule, a text report of each run and an email to an operator.
/// </summary>
public static class MaintenancePlans
{
    /// <summary>The job category of maintenance plans.</summary>
    public const string Category = "Database Maintenance";

    /// <summary>The start of the description of the jobs DUDE makes for maintenance plans.</summary>
    public const string Marker = "DUDE maintenance plan";

    /// <summary>The tasks a subplan can run, in their usual order.</summary>
    public static IReadOnlyList<string> Tasks { get; } = ["CHECKDB", "SHRINK", "REORGANIZE", "REBUILD", "STATISTICS", "BACKUP", "BACKUP CLEANUP", "HISTORY CLEANUP"];

    /// <summary>The schedules a subplan can have.</summary>
    public static IReadOnlyList<string> Schedules { get; } = ["ON DEMAND", "ONCE", "DAILY", "WEEKLY"];

    /// <summary>The job of a subplan.</summary>
    public static string JobName(string plan, string subplan) => $"{plan}.{subplan}";

    private static string L(string text) => TSql.Literal(text);

    private static string Q(string name) => TSql.Name(name);

    /// <summary>The first line of each step: the databases it works on (read back when the subplan is edited).</summary>
    private const string Header = "-- databases: ";

    /// <summary>The T-SQL of each task per database (task, database, backup folder, days kept); the history cleanup is the rest.</summary>
    private static readonly Dictionary<string, Func<string, string, string, string, string>> Commands = new(StringComparer.Ordinal)
    {
        ["CHECKDB"] = (_, database, _, _) => $"DBCC CHECKDB({Q(database)}) WITH NO_INFOMSGS;",
        ["SHRINK"] = (_, database, _, _) => $"DBCC SHRINKDATABASE({Q(database)}, 10) WITH NO_INFOMSGS;",
        ["REORGANIZE"] = Indexes,
        ["REBUILD"] = Indexes,
        ["STATISTICS"] = (_, database, _, _) => $"EXEC {Q(database)}.sys.sp_updatestats;",
        ["BACKUP"] = (_, database, folder, _) => $"""
            DECLARE @file nvarchar(4000) = {L(Join(folder, database + "_"))} + FORMAT(SYSDATETIME(), 'yyyyMMdd_HHmmss') + N'.bak';
            BACKUP DATABASE {Q(database)} TO DISK = @file WITH CHECKSUM, INIT;
            """,
        ["BACKUP CLEANUP"] = (_, _, folder, days) => $"DECLARE @before datetime = DATEADD(DAY, -{days}, GETDATE());\nEXEC master.dbo.xp_delete_file 0, {L(folder)}, N'bak', @before;",
    };

    private static string Indexes(string task, string database, string folder, string days) => $"""
        DECLARE @sql nvarchar(max) = N'';
        SELECT @sql += N'ALTER INDEX ALL ON ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name) + N' {task};' FROM {Q(database)}.sys.tables t JOIN {Q(database)}.sys.schemas s ON s.schema_id = t.schema_id WHERE t.is_ms_shipped = 0;
        EXEC {Q(database)}.sys.sp_executesql @sql;
        """;

    private static string HistoryCleanup(string task, string database, string folder, string days) =>
        $"DECLARE @before datetime = DATEADD(DAY, -{days}, GETDATE());\nEXEC msdb.dbo.sp_delete_backuphistory @oldest_date = @before;\nEXEC msdb.dbo.sp_purge_jobhistory @oldest_date = @before;";

    /// <summary>The T-SQL of a task on the databases.</summary>
    public static string Command(string task, MaintenanceSubplan subplan)
    {
        ArgumentNullException.ThrowIfNull(subplan);
        var lines = new List<string> { Header + string.Join(", ", subplan.Databases) };
        var days = subplan.KeepDays.ToString(CultureInfo.InvariantCulture);
        var folder = subplan.BackupFolder.TrimEnd('/', '\\');
        var command = Commands.GetValueOrDefault(task, HistoryCleanup);
        var once = !Commands.ContainsKey(task) || task == "BACKUP CLEANUP"; // the cleanups are not per database
        lines.AddRange((once ? [string.Empty] : subplan.Databases).Select(database => command(task, database, folder, days)));
        return string.Join('\n', lines);
    }

    /// <summary>The databases a step works on, from its first line.</summary>
    public static IReadOnlyList<string> DatabasesOf(string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var first = command.Split('\n')[0];
        return first.StartsWith(Header, StringComparison.Ordinal)
            ? [.. first[Header.Length..].Split(", ", StringSplitOptions.RemoveEmptyEntries)]
            : [];
    }

    /// <summary>The Agent job of a subplan: a step per task, linked by what a failing step does.</summary>
    public static JobDefinition Job(MaintenanceSubplan subplan)
    {
        ArgumentNullException.ThrowIfNull(subplan);
        var job = new JobDefinition
        {
            Name = subplan.Job,
            Description = $"{Marker}: {subplan.Plan}",
            Category = Category,
            EmailOperator = subplan.Operator.Length == 0 ? null : subplan.Operator,
            EmailLevel = subplan.Operator.Length == 0 ? NotifyLevel.Never : subplan.EmailOnFailure ? NotifyLevel.OnFailure : NotifyLevel.OnCompletion,
        };
        job.TargetServers.AddRange(subplan.Targets);
        var tasks = subplan.Tasks.Where(Tasks.Contains).Distinct().ToList();
        if (subplan.Links is { } links)
        {
            tasks = [.. Order(tasks, links)];
        }

        for (var i = 0; i < tasks.Count; i++)
        {
            var last = i == tasks.Count - 1;
            var (onSuccess, successStep, onFailure, failureStep) = subplan.Links is { } arrows
                ? (Action(tasks, i, Target(arrows, tasks[i], success: true), StepAction.QuitWithSuccess), Step(tasks, Target(arrows, tasks[i], success: true)),
                   Action(tasks, i, Target(arrows, tasks[i], success: false), StepAction.QuitWithFailure), Step(tasks, Target(arrows, tasks[i], success: false)))
                : (last ? StepAction.QuitWithSuccess : StepAction.NextStep, 0, last || subplan.StopOnFailure ? StepAction.QuitWithFailure : StepAction.NextStep, 0);
            job.Steps.Add(new JobStep
            {
                Name = tasks[i],
                Command = Command(tasks[i], subplan),
                Database = "master",
                OnSuccess = onSuccess,
                OnSuccessStep = successStep,
                OnFailure = onFailure,
                OnFailureStep = failureStep,
                OutputFile = subplan.Report,
                AppendOutput = i > 0,
            });
        }

        if (subplan.Schedule != "ON DEMAND")
        {
            job.Schedules.Add(new JobSchedule
            {
                Name = subplan.Job,
                Frequency = subplan.Schedule switch
                {
                    "ONCE" => ScheduleFrequency.Once,
                    "WEEKLY" => ScheduleFrequency.Weekly,
                    _ => ScheduleFrequency.Daily,
                },
                StartTime = subplan.At,
            });
        }

        return job;
    }

    /// <summary>The task an arrow leads to after a task succeeds (or fails), or null where the job ends.</summary>
    private static string? Target(IReadOnlyList<MaintenanceLink> links, string task, bool success) =>
        links.FirstOrDefault(l => l.From == task && (success ? l.OnSuccess : l.OnFailure))?.To;

    /// <summary>What a step does: quit (no arrow), the next step (the arrow leads there) or go to the step it leads to.</summary>
    private static StepAction Action(List<string> tasks, int index, string? target, StepAction quit) =>
        target is null ? quit : tasks.IndexOf(target) == index + 1 ? StepAction.NextStep : StepAction.GoToStep;

    /// <summary>The number of the step an arrow leads to (0 where the job ends); only a go-to step writes it.</summary>
    private static int Step(List<string> tasks, string? target) => target is null ? 0 : tasks.IndexOf(target) + 1;

    /// <summary>
    /// What keeps the arrows from making a job: several tasks without an arrow into them, two arrows out of a task for
    /// the same outcome, or arrows that go round.
    /// </summary>
    public static MaintenanceFlowProblem Problem(IReadOnlyList<string> tasks, IReadOnlyList<MaintenanceLink> links)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(links);
        if (tasks.Count(t => !links.Any(l => l.To == t)) > 1)
        {
            return MaintenanceFlowProblem.SeveralStarts;
        }

        if (tasks.Any(t => links.Count(l => l.From == t && l.OnSuccess) > 1 || links.Count(l => l.From == t && l.OnFailure) > 1))
        {
            return MaintenanceFlowProblem.TwoWays;
        }

        return Order(tasks, links).Count < tasks.Count ? MaintenanceFlowProblem.Cycle : MaintenanceFlowProblem.None;
    }

    /// <summary>
    /// The steps' order: the start first, then each task once every task with an arrow into it is placed, earlier tasks
    /// of <paramref name="tasks"/> first (the designer lists them left to right). Tasks in a cycle are left out.
    /// </summary>
    public static IReadOnlyList<string> Order(IReadOnlyList<string> tasks, IReadOnlyList<MaintenanceLink> links)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(links);
        var order = new List<string>();
        var waiting = tasks.ToList();
        while (waiting.FirstOrDefault(t => links.Where(l => l.To == t).All(l => order.Contains(l.From))) is { } next)
        {
            order.Add(next);
            waiting.Remove(next);
        }

        return order;
    }

    /// <summary>
    /// The arrows of a job's steps, read back (step name, success action and step, failure action and step): where both
    /// outcomes go to the same step, one completion arrow; a step that quits has none.
    /// </summary>
    public static IReadOnlyList<MaintenanceLink> LinksOf(IReadOnlyList<(string Name, StepAction OnSuccess, int SuccessStep, StepAction OnFailure, int FailureStep)> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        string? To(int index, StepAction action, int step) => action switch
        {
            StepAction.NextStep when index + 1 < steps.Count => steps[index + 1].Name,
            StepAction.GoToStep when step >= 1 && step <= steps.Count => steps[step - 1].Name,
            _ => null,
        };
        var links = new List<MaintenanceLink>();
        for (var i = 0; i < steps.Count; i++)
        {
            var success = To(i, steps[i].OnSuccess, steps[i].SuccessStep);
            var failure = To(i, steps[i].OnFailure, steps[i].FailureStep);
            if (success is not null && success == failure)
            {
                links.Add(new MaintenanceLink(steps[i].Name, success, MaintenanceLinkKind.Completion));
                continue;
            }

            if (success is not null)
            {
                links.Add(new MaintenanceLink(steps[i].Name, success, MaintenanceLinkKind.Success));
            }

            if (failure is not null)
            {
                links.Add(new MaintenanceLink(steps[i].Name, failure, MaintenanceLinkKind.Failure));
            }
        }

        return links;
    }

    /// <summary>
    /// The subplans of a plan as the designer loads them: a row per step (job, step, name, command, success action and
    /// step, failure action and step, report), the job's schedule, its email operator and level, and its target servers.
    /// </summary>
    public static string DesignQuery(string plan) => $"""
        SELECT j.name, s.step_id, s.step_name, s.command, s.on_success_action, s.on_success_step_id, s.on_fail_action, s.on_fail_step_id,
          ISNULL(s.output_file_name, '') AS report,
          ISNULL((SELECT TOP (1) CONCAT(CASE sc.freq_type WHEN 1 THEN 'ONCE' WHEN 8 THEN 'WEEKLY' ELSE 'DAILY' END, ' ',
            STUFF(STUFF(RIGHT('000000' + CAST(sc.active_start_time AS varchar(6)), 6), 5, 0, ':'), 3, 0, ':'))
            FROM msdb.dbo.sysjobschedules js JOIN msdb.dbo.sysschedules sc ON sc.schedule_id = js.schedule_id WHERE js.job_id = j.job_id), 'ON DEMAND') AS schedule,
          ISNULL(o.name, '') AS [operator], j.notify_level_email,
          ISNULL(STUFF((SELECT N', ' + ts.server_name FROM msdb.dbo.sysjobservers js JOIN msdb.dbo.systargetservers ts ON ts.server_id = js.server_id
            WHERE js.job_id = j.job_id ORDER BY ts.server_name FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''), N'') AS targets
        FROM msdb.dbo.sysjobs j JOIN msdb.dbo.sysjobsteps s ON s.job_id = j.job_id LEFT JOIN msdb.dbo.sysoperators o ON o.id = j.notify_email_operator_id
        WHERE {Of(plan)} ORDER BY j.name, s.step_id
        """;

    /// <summary>The backup folder and days kept a step's command was made with (empty and 28 when it says none).</summary>
    public static (string Folder, int Days) SettingsOf(IEnumerable<string> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var text = string.Join('\n', commands);
        var folder = System.Text.RegularExpressions.Regex.Match(text, @"xp_delete_file 0, N'((?:[^']|'')*)'|DECLARE @file nvarchar\(4000\) = N'((?:[^']|'')*)[/\\][^/\\']*_'");
        var days = System.Text.RegularExpressions.Regex.Match(text, @"DATEADD\(DAY, -(\d+), GETDATE\(\)\)");
        return (folder.Success ? (folder.Groups[1].Success ? folder.Groups[1].Value : folder.Groups[2].Value).Replace("''", "'", StringComparison.Ordinal) : string.Empty,
            days.Success ? int.Parse(days.Groups[1].Value, CultureInfo.InvariantCulture) : 28);
    }

    /// <summary>Makes the job of a subplan (its folders first), replacing the one of the same name.</summary>
    public static IReadOnlyList<string> Create(MaintenanceSubplan subplan)
    {
        ArgumentNullException.ThrowIfNull(subplan);
        List<string> statements = [Drop(subplan.Job)];
        foreach (var folder in new[] { subplan.Tasks.Contains("BACKUP") ? subplan.BackupFolder : string.Empty, subplan.ReportFolder }.Where(f => f.Length > 0).Distinct())
        {
            statements.Add($"EXEC master.dbo.xp_create_subdir {L(folder)};");
        }

        statements.Add(SqlAgent.SaveJob(Job(subplan)));
        return statements;
    }

    /// <summary>Deletes a subplan's job when it is there.</summary>
    public static string Drop(string job) =>
        $"IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = {L(job)}) EXEC msdb.dbo.sp_delete_job @job_name = {L(job)}, @delete_unused_schedule = 1;";

    /// <summary>The filter of the jobs of a plan (all of them when the plan is null).</summary>
    private static string Of(string? plan) => $"j.description LIKE {L(Marker + ": %")}" + (plan is null ? string.Empty : $" AND j.description = {L($"{Marker}: {plan}")}");

    /// <summary>Runs every subplan of a plan (or deletes them all).</summary>
    public static string ForEachJob(string plan, bool drop) => $"""
        DECLARE @job sysname;
        DECLARE jobs CURSOR LOCAL FAST_FORWARD FOR SELECT j.name FROM msdb.dbo.sysjobs j WHERE {Of(plan)};
        OPEN jobs;
        FETCH NEXT FROM jobs INTO @job;
        WHILE @@FETCH_STATUS = 0
        BEGIN
          {(drop ? "EXEC msdb.dbo.sp_delete_job @job_name = @job, @delete_unused_schedule = 1;" : "EXEC msdb.dbo.sp_start_job @job_name = @job;")}
          FETCH NEXT FROM jobs INTO @job;
        END;
        CLOSE jobs;
        """;

    /// <summary>The plans: their subplans and when they last ran.</summary>
    public static string PlansQuery => $"""
        SELECT SUBSTRING(j.description, {Marker.Length + 3}, 400) AS name, COUNT(*) AS subplans,
          ISNULL(CONVERT(varchar(19), MAX(msdb.dbo.agent_datetime(NULLIF(h.run_date, 0), h.run_time)), 120), '') AS last_run
        FROM msdb.dbo.sysjobs j OUTER APPLY (SELECT TOP (1) run_date, run_time FROM msdb.dbo.sysjobhistory WHERE job_id = j.job_id AND step_id = 0 ORDER BY instance_id DESC) h
        WHERE {Of(null)} GROUP BY j.description ORDER BY 1
        """;

    /// <summary>
    /// A subplan's schedule as the lists show it ("ON DEMAND", "DAILY 02:30:00"): its kind and time of day (hh:mm). A
    /// schedule made elsewhere (OTHER) reads as daily; one with no time, at 02:00.
    /// </summary>
    public static (string Schedule, string At) ScheduleOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text is "ON DEMAND" or "")
        {
            return ("ON DEMAND", "02:00");
        }

        var parts = text.Split(' ', 2);
        return (Schedules.Contains(parts[0]) ? parts[0] : "DAILY", parts.Length > 1 && parts[1].Length >= 5 ? parts[1][..5] : "02:00");
    }

    /// <summary>
    /// A file in a folder, joined in the folder's own path style: a backslash for a Windows folder (C:\Backups,
    /// \\server\share), else a slash.
    /// </summary>
    public static string Join(string folder, string file)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var windows = folder.Contains('\\', StringComparison.Ordinal) && !folder.Contains('/', StringComparison.Ordinal);
        return folder.TrimEnd('/', '\\') + (windows ? "\\" : "/") + file;
    }

    /// <summary>The folder of a report file, in the server's own path style (/ on Linux, \ on Windows); empty for none.</summary>
    public static string FolderOf(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file[..Math.Max(0, file.LastIndexOfAny(['/', '\\']))];
    }

    /// <summary>
    /// The subplans: their tasks in order with what a failure does, schedule, report, last outcome, and whether their
    /// steps are a straight list (LIST: each step goes on to the next, all failing the same way) or arrows only the
    /// designer shows (ARROWS: a step that skips, quits early or fails differently).
    /// </summary>
    public static string SubplansQuery => $"""
        SELECT j.name, SUBSTRING(j.description, {Marker.Length + 3}, 400) AS [plan],
          ISNULL(STUFF((SELECT N' > ' + s.step_name + CASE WHEN s.on_fail_action = 2 AND s.step_id < (SELECT MAX(x.step_id) FROM msdb.dbo.sysjobsteps x WHERE x.job_id = j.job_id) THEN N' (STOP ON FAILURE)' ELSE N'' END FROM msdb.dbo.sysjobsteps s WHERE s.job_id = j.job_id ORDER BY s.step_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 3, N''), N'') AS tasks,
          ISNULL((SELECT TOP (1) CASE sc.freq_type WHEN 1 THEN 'ONCE' WHEN 4 THEN 'DAILY' WHEN 8 THEN 'WEEKLY' ELSE 'OTHER' END + ' ' + STUFF(STUFF(RIGHT('000000' + CAST(sc.active_start_time AS varchar(6)), 6), 5, 0, ':'), 3, 0, ':')
            FROM msdb.dbo.sysjobschedules js JOIN msdb.dbo.sysschedules sc ON sc.schedule_id = js.schedule_id WHERE js.job_id = j.job_id), 'ON DEMAND') AS schedule,
          ISNULL((SELECT TOP (1) s.output_file_name FROM msdb.dbo.sysjobsteps s WHERE s.job_id = j.job_id ORDER BY s.step_id), '') AS report,
          ISNULL(o.name, '') AS [operator],
          ISNULL(STUFF((SELECT N', ' + ts.server_name FROM msdb.dbo.sysjobservers js JOIN msdb.dbo.systargetservers ts ON ts.server_id = js.server_id
            WHERE js.job_id = j.job_id ORDER BY ts.server_name FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''), N'') AS targets,
          ISNULL((SELECT TOP (1) CASE run_status WHEN 1 THEN 'SUCCEEDED' WHEN 0 THEN 'FAILED' WHEN 3 THEN 'CANCELED' ELSE 'RUNNING' END FROM msdb.dbo.sysjobhistory WHERE job_id = j.job_id AND step_id = 0 ORDER BY instance_id DESC), '') AS outcome,
          CASE WHEN EXISTS (SELECT 1 FROM msdb.dbo.sysjobsteps s WHERE s.job_id = j.job_id AND (
                (s.step_id < m.last AND (s.on_success_action <> 3 OR s.on_fail_action NOT IN (2, 3)))
                OR (s.step_id = m.last AND (s.on_success_action <> 1 OR s.on_fail_action <> 2))))
            OR (SELECT COUNT(DISTINCT s.on_fail_action) FROM msdb.dbo.sysjobsteps s WHERE s.job_id = j.job_id AND s.step_id < m.last) > 1
          THEN 'ARROWS' ELSE 'LIST' END AS flow
        FROM msdb.dbo.sysjobs j LEFT JOIN msdb.dbo.sysoperators o ON o.id = j.notify_email_operator_id
          OUTER APPLY (SELECT MAX(x.step_id) AS last FROM msdb.dbo.sysjobsteps x WHERE x.job_id = j.job_id) m
        WHERE {Of(null)} ORDER BY j.name
        """;

    /// <summary>The run history of a plan's subplans, a row per task, newest first.</summary>
    public static string History(string plan) => $"""
        SELECT TOP (500) j.name AS subplan, CONVERT(varchar(19), msdb.dbo.agent_datetime(h.run_date, h.run_time), 120) AS ran, CASE h.step_id WHEN 0 THEN '(' + j.name + ')' ELSE h.step_name END AS task,
          CASE h.run_status WHEN 1 THEN 'SUCCEEDED' WHEN 0 THEN 'FAILED' WHEN 3 THEN 'CANCELED' ELSE 'RUNNING' END AS outcome, h.message
        FROM msdb.dbo.sysjobhistory h JOIN msdb.dbo.sysjobs j ON j.job_id = h.job_id
        WHERE {Of(plan)} ORDER BY h.instance_id DESC
        """;

    /// <summary>The text report of a subplan's last run (the Agent writes it in UTF-16).</summary>
    public static string ReportQuery(string file) => $"SELECT BulkColumn AS report FROM OPENROWSET(BULK {L(file)}, SINGLE_NCLOB) AS r;";
}
