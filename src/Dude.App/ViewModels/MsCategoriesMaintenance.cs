using System.Globalization;
using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Maintenance plans in the SQL Server administration tab: the wizard that makes a plan's first subplan, subplans added
/// and changed (tasks, their order, what a failure does, schedule, report and email), the plan or one subplan run, the
/// runs' history and a subplan's last text report.
/// </summary>
public static partial class MsCategories
{
    private static IEnumerable<MsCategory> Maintenance() =>
    [
        new("maintenance-plans", false, MaintenancePlans.PlansQuery)
        {
            New = vm => Subplan(vm, null, null),
            Actions =
            [
                new("Ms.A.AddSubplan") { Form = (vm, r) => Subplan(vm, r.Name, null) },
                new("Agent.Start") { Run = (_, r) => [MaintenancePlans.ForEachJob(r.Name, drop: false)] },
                new("Agent.History") { Query = (_, r) => MaintenancePlans.History(r.Name) },
                Drop with { Run = (_, r) => [MaintenancePlans.ForEachJob(r.Name, drop: true)] },
            ],
        },
        new("maintenance-subplans", false, MaintenancePlans.SubplansQuery)
        {
            Actions =
            [
                new("Ms.A.EditSubplan") { Form = (vm, r) => Subplan(vm, r["plan"], r) },
                new("Agent.Start") { Run = (_, r) => [$"EXEC msdb.dbo.sp_start_job @job_name = {S(r.Name)};"] },
                new("Ms.A.Report") { When = r => r["report"].Length > 0, Query = (_, r) => MaintenancePlans.ReportQuery(r["report"]) },
                Drop with { Run = (_, r) => [MaintenancePlans.Drop(r.Name)] },
            ],
        },
    ];

    /// <summary>
    /// The form of a subplan: a new plan (plan null: the wizard), a subplan added to a plan, or a subplan changed (its
    /// job made again).
    /// </summary>
    private static async Task<MsTask> Subplan(MsAdminViewModel vm, string? plan, MsRow? row)
    {
        var databases = await vm.NamesAsync("SELECT name FROM sys.databases WHERE name <> N'tempdb' AND state = 0 ORDER BY name").ConfigureAwait(true);
        var operators = await vm.NamesAsync("SELECT name FROM msdb.dbo.sysoperators ORDER BY name").ConfigureAwait(true);
        var steps = row is null ? [] : (await vm.TableAsync($"""
            SELECT s.step_name, s.command, s.on_fail_action FROM msdb.dbo.sysjobsteps s JOIN msdb.dbo.sysjobs j ON j.job_id = s.job_id
            WHERE j.name = {S(row.Name)} ORDER BY s.step_id
            """, "msdb").ConfigureAwait(true)).Rows;
        var tasks = steps.Select(s => s[0]).ToList();
        var chosen = steps.Count == 0 ? [] : MaintenancePlans.DatabasesOf(steps[0][1]);
        var schedule = row?["schedule"].Split(' ') ?? [];
        var subplanName = row is null ? "Subplan_1" : row.Name[(plan!.Length + 1)..];
        return new MsTask(string.Empty, "msdb", t =>
        {
            var name = plan ?? t["plan"];
            var ticked = t.Ticked("tasks").Select(i => i.Name).ToHashSet();
            var order = t["order"].Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Concat(MaintenancePlans.Tasks).Where(ticked.Contains).Distinct().ToList();
            if (name.Length == 0 || t["subplan"].Length == 0 || order.Count == 0 || !t.Ticked("databases").Any())
            {
                return [];
            }

            var subplan = new MaintenanceSubplan
            {
                Plan = name,
                Name = t["subplan"],
                Tasks = order,
                Databases = [.. t.Ticked("databases").Select(i => i.Name)],
                StopOnFailure = t["on_failure"] == "STOP",
                Schedule = t["schedule"],
                At = TimeSpan.TryParse(t["at"], CultureInfo.InvariantCulture, out var at) ? at : TimeSpan.Zero,
                BackupFolder = t["backups"],
                KeepDays = Number(t["keep"], 28),
                ReportFolder = t["reports"],
                Operator = t["operator"],
                EmailOnFailure = t.On("email_failure"),
            };

            // A renamed subplan's old job goes.
            return [.. row is not null && row.Name != subplan.Job ? [MaintenancePlans.Drop(row.Name)] : Array.Empty<string>(), .. MaintenancePlans.Create(subplan)];
        },
        [
            .. plan is null ? [Text("plan", "DataSource.Name")] : Array.Empty<MsField>(),
            Text("subplan", "Ms.F.Subplan", subplanName),
            Items("databases", "Explorer.Databases", databases, chosen),
            Items("tasks", "Ms.F.Tasks", MaintenancePlans.Tasks, tasks),
            Lines("order", "Ms.F.TaskOrder", string.Join('\n', tasks.Count > 0 ? tasks : MaintenancePlans.Tasks)),
            Choice("on_failure", "Ms.F.OnFailure", ["CONTINUE", "STOP"], steps.Any(s => s[2] == "2" && s != steps[^1]) ? "STOP" : "CONTINUE"),
            Choice("schedule", "Ms.F.Schedule", MaintenancePlans.Schedules, schedule.Length > 0 && MaintenancePlans.Schedules.Contains(schedule[0]) ? schedule[0] : "ON DEMAND"),
            Text("at", "Ms.F.At", schedule.Length > 1 ? schedule[1] : "02:00").When(t => t["schedule"] != "ON DEMAND"),
            Text("backups", "Ms.F.BackupFolder", "/var/opt/mssql/data/backups").When(t => t.Ticked("tasks").Any(i => i.Name.StartsWith("BACKUP", StringComparison.Ordinal))),
            Text("keep", "Ms.F.KeepDays", "28").When(t => t.Ticked("tasks").Any(i => i.Name.EndsWith("CLEANUP", StringComparison.Ordinal))),
            Text("reports", "Ms.F.ReportFolder", row is null ? "/var/opt/mssql/log/maintenance" : Path.GetDirectoryName(row["report"])?.Replace('\\', '/') ?? string.Empty),
            Choice("operator", "Agent.EmailOperator", ["", .. operators], row?["operator"] ?? string.Empty),
            Check("email_failure", "Ms.F.EmailOnFailure").When(t => t["operator"].Length > 0),
        ])
        {
            Hint = Loc.Instance["Ms.H.MaintenancePlan"],
        };
    }
}
