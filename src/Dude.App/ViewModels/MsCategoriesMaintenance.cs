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
        new("agent", false, """
            SELECT N'SQL Server Agent' AS name,
              CASE WHEN EXISTS (SELECT 1 FROM sys.dm_exec_sessions WHERE program_name LIKE N'SQLAgent%') THEN 'RUNNING' ELSE 'STOPPED' END AS state,
              (SELECT host_platform FROM sys.dm_os_host_info) AS platform
            """)
        {
            Actions = [new("Properties.Title") { Form = AgentProperties }],
        },
        new("maintenance-plans", false, MaintenancePlans.PlansQuery)
        {
            New = vm => Subplan(vm, null, null),
            Actions =
            [
                new("Ms.A.DesignPlan") { Opens = "maintenance-designer" },
                new("Ms.A.AddSubplan") { Form = (vm, r) => Subplan(vm, r.Name, null) },
                new("Agent.Start") { Run = (_, r) => [MaintenancePlans.ForEachJob(r.Name, drop: false)] },
                new("Agent.History") { Query = (_, r) => MaintenancePlans.History(r.Name) },
                Drop with { Run = (_, r) => [MaintenancePlans.ForEachJob(r.Name, drop: true)] },
            ],
            Tools = [new MsTool("Ms.A.PlanDesigner") { Opens = "maintenance-designer" }],
        },
        new("maintenance-subplans", false, MaintenancePlans.SubplansQuery)
        {
            Actions =
            [
                new("Ms.A.EditSubplan") { When = r => r["flow"] == "LIST", Form = (vm, r) => Subplan(vm, r["plan"], r) }, // arrows stay the designer's
                new("Ms.A.DesignPlan") { Opens = "maintenance-designer", OpensName = r => r["plan"] },
                new("Agent.Start") { Run = (_, r) => [$"EXEC msdb.dbo.sp_start_job @job_name = {S(r.Name)};"] },
                new("Ms.A.Report") { When = r => r["report"].Length > 0, Query = (_, r) => MaintenancePlans.ReportQuery(r["report"]) },
                new("Ms.A.Outcomes") { When = r => r["targets"].Length > 0, Query = (_, r) => Outcomes(r.Name) },
                Drop with { Run = (_, r) => [MaintenancePlans.Drop(r.Name)] },
            ],
        },
    ];

    /// <summary>The Agent's registry path, where its settings and the alert system's live on Windows.</summary>
    private const string AgentKey = @"SOFTWARE\Microsoft\MSSQLServer\SQLServerAgent";

    /// <summary>
    /// The Agent's properties: restarts, its error log, the alert system (mail profile, pager address templates, token
    /// replacement, fail-safe operator and how it is notified), event forwarding, the job system's shutdown time-out, the
    /// job history limits and a purge of old history, the idle CPU condition and the connection (local host alias, login
    /// time-out). Each changed one is written with the Agent's procedures; on Linux the server keeps these in mssql-conf
    /// instead, which the form's hint says.
    /// </summary>
    private static async Task<MsTask> AgentProperties(MsAdminViewModel vm, MsRow row)
    {
        var properties = await vm.TableAsync("EXEC msdb.dbo.sp_get_sqlagent_properties;", "msdb").ConfigureAwait(true);
        var alerts = await vm.TableAsync("EXEC master.dbo.sp_MSgetalertinfo;", "master").ConfigureAwait(true);
        var profiles = await vm.NamesAsync("SELECT name FROM msdb.dbo.sysmail_profile ORDER BY name", "msdb").ConfigureAwait(true);
        var operators = await vm.NamesAsync("SELECT name FROM msdb.dbo.sysoperators ORDER BY name", "msdb").ConfigureAwait(true);
        var profile = await vm.ValueAsync($"""
            DECLARE @profile nvarchar(255);
            EXEC master.dbo.xp_instance_regread N'HKEY_LOCAL_MACHINE', {S(AgentKey)}, N'DatabaseMailProfile', @profile OUTPUT, N'no_output';
            SELECT ISNULL(@profile, N'');
            """, "master").ConfigureAwait(true);
        return AgentForm(properties, alerts, profiles, operators, profile, row["platform"] == "Linux");
    }

    /// <summary>
    /// The Agent's properties form from what the server said: sp_get_sqlagent_properties, sp_MSgetalertinfo, the mail
    /// profiles, the operators and the alert mail profile. On Linux the server refuses the procedures (they write the
    /// registry), so the form only shows the settings.
    /// </summary>
    internal static MsTask AgentForm(TextTable properties, TextTable alerts, IReadOnlyList<string> profiles, IReadOnlyList<string> operators, string profile, bool linux)
    {
        static string Of(TextTable table, string column) => table.Rows[0][table.Columns.ToList().IndexOf(column)];
        string P(string column) => Of(properties, column);
        var level = Number(P("errorlogging_level"), 7);
        var method = Number(Of(alerts, "AlertNotificationMethod"), 0);
        var maxRows = Number(P("jobhistory_max_rows"), -1);
        string A(string column) => Of(alerts, column);
        return new MsTask(string.Empty, "msdb", t =>
        {
            if (linux)
            {
                return [];
            }

            int Flag(string key) => t.On(key) ? 1 : 0;
            var set = new List<string>();
            void Set(string key, string parameter, string value)
            {
                if (Changed(t, key))
                {
                    set.Add($"@{parameter} = {value}");
                }
            }

            Set("restart_server", "sqlserver_restart", $"{Flag("restart_server")}");
            Set("restart_agent", "monitor_autostart", $"{Flag("restart_agent")}");
            Set("error_log", "errorlog_file", S(t["error_log"]));
            Set("oem_log", "oem_errorlog", $"{Flag("oem_log")}");
            Set("net_send", "error_recipient", S(t["net_send"]));
            if (Changed(t, "log_errors") || Changed(t, "log_warnings") || Changed(t, "log_information"))
            {
                set.Add($"@errorlogging_level = {Flag("log_errors") | (Flag("log_warnings") * 2) | (Flag("log_information") * 4)}");
            }

            if (Changed(t, "mail_profile"))
            {
                set.Add($"@use_databasemail = {(t["mail_profile"].Length > 0 ? 1 : 0)}");
                set.Add($"@databasemail_profile = {S(t["mail_profile"])}");
            }

            Set("limit_history", "jobhistory_max_rows", t.On("limit_history") ? $"{Number(t["history_rows"], 1000)}" : "-1");
            if (t.On("limit_history"))
            {
                Set("history_rows", "jobhistory_max_rows", $"{Number(t["history_rows"], 1000)}");
                Set("history_rows_per_job", "jobhistory_max_rows_per_job", $"{Number(t["history_rows_per_job"], 100)}");
            }

            Set("idle_cpu", "cpu_poller_enabled", $"{Flag("idle_cpu")}");
            Set("idle_percent", "idle_cpu_percent", $"{Number(t["idle_percent"], 10)}");
            Set("idle_seconds", "idle_cpu_duration", $"{Number(t["idle_seconds"], 600)}");
            Set("shutdown_timeout", "job_shutdown_timeout", $"{Number(t["shutdown_timeout"], 15)}");
            Set("replace_tokens", "alert_replace_runtime_tokens", $"{Flag("replace_tokens")}");
            Set("local_host", "local_host_server", S(t["local_host"]));
            Set("login_timeout", "login_timeout", $"{Number(t["login_timeout"], 30)}");

            // The alert system's settings: the fail-safe operator and how it is told, event forwarding, pager templates.
            var alert = new List<string>();
            void Alert(string[] keys, string text)
            {
                if (keys.Any(k => Changed(t, k)))
                {
                    alert.Add(text);
                }
            }

            Alert(["failsafe", "failsafe_email", "failsafe_pager", "failsafe_netsend"], $"@failsafeoperator = {S(t["failsafe"])}, @notificationmethod = {Flag("failsafe_email") | (Flag("failsafe_pager") * 2) | (Flag("failsafe_netsend") * 4)}");
            Alert(["forward", "forward_server", "forward_severity", "forward_all"], t.On("forward")
                ? $"@forwardingserver = {S(t["forward_server"])}, @forwardingseverity = {Number(t["forward_severity"], 1)}, @forwardalways = {Flag("forward_all")}"
                : "@forwardingserver = N''");
            Alert(["pager_to"], $"@pagertotemplate = {S(t["pager_to"])}");
            Alert(["pager_cc"], $"@pagercctemplate = {S(t["pager_cc"])}");
            Alert(["pager_subject"], $"@pagersubjecttemplate = {S(t["pager_subject"])}");
            Alert(["pager_body"], $"@pagersendsubjectonly = {1 - Flag("pager_body")}");
            var purge = Number(t["purge_days"], 0);
            return
            [
                .. set.Count > 0 ? new[] { $"EXEC msdb.dbo.sp_set_sqlagent_properties {string.Join(", ", set.Distinct())};" } : [],
                .. alert.Count > 0 ? new[] { $"EXEC master.dbo.sp_MSsetalertinfo {string.Join(", ", alert)};" } : [],
                .. purge > 0 ? new[] { $"DECLARE @oldest datetime = DATEADD(day, -{purge}, GETDATE()); EXEC msdb.dbo.sp_purge_jobhistory @oldest_date = @oldest;" } : [],
            ];
        },
        [
            Check("restart_server", "Ms.F.RestartServer", P("sqlserver_restart") == "1"),
            Check("restart_agent", "Ms.F.RestartAgent", P("monitor_autostart") == "1"),
            Text("error_log", "Ms.F.ErrorLogFile", P("errorlog_file")),
            Check("log_errors", "Ms.F.LogErrors", (level & 1) != 0),
            Check("log_warnings", "Ms.F.LogWarnings", (level & 2) != 0),
            Check("log_information", "Ms.F.LogInformation", (level & 4) != 0),
            Check("oem_log", "Ms.F.OemErrorLog", P("oem_errorlog") == "1"),
            Text("net_send", "Ms.F.NetSendRecipient", P("error_recipient")),
            Choice("mail_profile", "Ms.F.MailProfile", ["", .. profiles], profile),
            Text("pager_to", "Ms.F.PagerTo", A("AlertPagerToTemplate")),
            Text("pager_cc", "Ms.F.PagerCc", A("AlertPagerCCTemplate")),
            Text("pager_subject", "Ms.F.PagerSubject", A("AlertPagerSubjectTemplate")),
            Check("pager_body", "Ms.F.PagerBody", A("AlertPagerSendSubjectOnly") != "1"),
            Check("replace_tokens", "Ms.F.ReplaceTokens", P("alert_replace_runtime_tokens") == "1"),
            Choice("failsafe", "Ms.F.FailSafeOperator", ["", .. operators], Of(alerts, "AlertFailSafeOperator")),
            Check("failsafe_email", "Ms.F.FailSafeEmail", (method & 1) != 0).When(t => t["failsafe"].Length > 0),
            Check("failsafe_pager", "Ms.F.FailSafePager", (method & 2) != 0).When(t => t["failsafe"].Length > 0),
            Check("failsafe_netsend", "Ms.F.FailSafeNetSend", (method & 4) != 0).When(t => t["failsafe"].Length > 0),
            Check("forward", "Ms.F.Forward", A("AlertForwardingServer").Length > 0),
            Text("forward_server", "Ms.F.ForwardServer", A("AlertForwardingServer")).When(t => t.On("forward")),
            Check("forward_all", "Ms.F.ForwardAll", A("AlertForwardAlways") == "1").When(t => t.On("forward")),
            Text("forward_severity", "Ms.F.ForwardSeverity", A("AlertForwardingSeverity")).When(t => t.On("forward")),
            Text("shutdown_timeout", "Ms.F.ShutdownTimeout", P("job_shutdown_timeout")),
            Check("limit_history", "Ms.F.LimitHistory", maxRows > 0),
            Text("history_rows", "Ms.F.HistoryRows", maxRows > 0 ? $"{maxRows}" : "1000").When(t => t.On("limit_history")),
            Text("history_rows_per_job", "Ms.F.HistoryRowsPerJob", P("jobhistory_max_rows_per_job")).When(t => t.On("limit_history")),
            Text("purge_days", "Ms.F.PurgeHistoryDays"),
            Check("idle_cpu", "Ms.F.IdleCpu", P("cpu_poller_enabled") == "1"),
            Text("idle_percent", "Ms.F.IdlePercent", P("idle_cpu_percent")).When(t => t.On("idle_cpu")),
            Text("idle_seconds", "Ms.F.IdleSeconds", P("idle_cpu_duration")).When(t => t.On("idle_cpu")),
            Text("local_host", "Ms.F.LocalHostAlias", P("local_host_server")),
            Text("login_timeout", "Ms.F.LoginTimeout", P("login_timeout")),
        ])
        {
            Hint = linux ? Loc.Instance["Ms.H.AgentLinux"] : string.Empty,
        };
    }

    /// <summary>
    /// The form of a subplan: a new plan (plan null: the wizard), a subplan added to a plan, or a subplan changed (its
    /// job made again).
    /// </summary>
    private static async Task<MsTask> Subplan(MsAdminViewModel vm, string? plan, MsRow? row)
    {
        var databases = await vm.NamesAsync("SELECT name FROM sys.databases WHERE name <> N'tempdb' AND state = 0 ORDER BY name").ConfigureAwait(true);
        var operators = await vm.NamesAsync("SELECT name FROM msdb.dbo.sysoperators ORDER BY name").ConfigureAwait(true);
        var targets = await vm.NamesAsync(TargetServersQuery).ConfigureAwait(true);
        var steps = row is null ? [] : (await vm.TableAsync($"""
            SELECT s.step_name, s.command, s.on_fail_action FROM msdb.dbo.sysjobsteps s JOIN msdb.dbo.sysjobs j ON j.job_id = s.job_id
            WHERE j.name = {S(row.Name)} ORDER BY s.step_id
            """, "msdb").ConfigureAwait(true)).Rows;
        var tasks = steps.Select(s => s[0]).ToList();
        var chosen = steps.Count == 0 ? [] : MaintenancePlans.DatabasesOf(steps[0][1]);
        var (schedule, time) = MaintenancePlans.ScheduleOf(row?["schedule"] ?? string.Empty);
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
                Targets = [.. t.Ticked("targets").Select(i => i.Name)],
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
            Choice("schedule", "Ms.F.Schedule", MaintenancePlans.Schedules, schedule),
            Text("at", "Ms.F.At", time).When(t => t["schedule"] != "ON DEMAND"),
            Text("backups", "Ms.F.BackupFolder", "/var/opt/mssql/data/backups").When(t => t.Ticked("tasks").Any(i => i.Name.StartsWith("BACKUP", StringComparison.Ordinal))),
            Text("keep", "Ms.F.KeepDays", "28").When(t => t.Ticked("tasks").Any(i => i.Name.EndsWith("CLEANUP", StringComparison.Ordinal))),
            Text("reports", "Ms.F.ReportFolder", row is null ? "/var/opt/mssql/log/maintenance" : MaintenancePlans.FolderOf(row["report"])),
            Choice("operator", "Agent.EmailOperator", ["", .. operators], row?["operator"] ?? string.Empty),
            Check("email_failure", "Ms.F.EmailOnFailure").When(t => t["operator"].Length > 0),
            .. targets.Count > 0 ? [Items("targets", "Ms.F.TargetServers", targets, row?["targets"].Split(", ", StringSplitOptions.RemoveEmptyEntries))] : Array.Empty<MsField>(),
        ])
        {
            Hint = Loc.Instance["Ms.H.MaintenancePlan"],
        };
    }
}
