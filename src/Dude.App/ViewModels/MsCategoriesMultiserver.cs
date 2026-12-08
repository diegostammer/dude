using System.Globalization;
using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Multiserver administration (SQL Server Agent master and target servers) in the administration tab. On a master: its
/// target servers with their status (normal, resync pending, suspected offline), last poll, polling interval, local
/// time and the instructions they have not downloaded yet or failed on; a target resynchronized, its clock synchronized,
/// its polling interval set, asked to enlist again, or defected from here; the instructions posted to the targets; and
/// multiserver jobs made, given their targets, started and stopped, posted again and dropped, with each target's last
/// outcome. Making a server a master sets up its MSXOperator and the logins its targets' Agents connect with, and can
/// enlist other SQL Server data sources as its targets at once; on a target, this server is enlisted into a master or
/// defected from it. SQL Server on Linux has no multiserver administration (its Agent does not answer an enlistment).
/// </summary>
public static partial class MsCategories
{
    /// <summary>The registry value of a target server's encryption of its channel to the master (0 none, 1 no certificate validation, 2 full).</summary>
    private const string MsxEncryption = "MsxEncryptChannelOptions";

    /// <summary>The target servers of this master, by the name they enlisted with.</summary>
    private const string TargetServersQuery = "SELECT server_name FROM msdb.dbo.systargetservers ORDER BY server_name";

    private static IEnumerable<MsCategory> Multiserver() =>
    [
        new("msx-targets", false, """
            SELECT ts.server_name AS name, ts.location,
              CASE ts.status WHEN 1 THEN 'NORMAL' WHEN 2 THEN 'RESYNC PENDING' WHEN 4 THEN 'SUSPECTED OFFLINE' ELSE CAST(ts.status AS varchar(11)) END AS status,
              ts.poll_interval, ISNULL(CONVERT(varchar(19), ts.last_poll_date, 120), '') AS last_poll, ISNULL(CONVERT(varchar(19), ts.local_time_at_last_poll, 120), '') AS local_time,
              (SELECT COUNT(*) FROM msdb.dbo.sysdownloadlist d WHERE d.target_server = ts.server_name AND d.status = 0) AS unread,
              ISNULL((SELECT TOP (1) d.error_message FROM msdb.dbo.sysdownloadlist d WHERE d.target_server = ts.server_name AND d.error_message IS NOT NULL ORDER BY d.instance_id DESC), '') AS error,
              CONVERT(varchar(19), ts.enlist_date, 120) AS enlisted, ISNULL(ts.enlisted_by_nt_user, '') AS enlisted_by
            FROM msdb.dbo.systargetservers ts ORDER BY 1
            """)
        {
            Actions =
            [
                new("Ms.A.Instructions") { Query = (_, r) => $"EXEC msdb.dbo.sp_help_downloadlist @target_server = {S(r.Name)};" },
                new("Ms.A.Resync") { Run = (_, r) => [$"EXEC msdb.dbo.sp_resync_targetserver @server_name = {S(r.Name)};"] },
                new("Ms.A.SyncTime") { Run = (_, r) => [ServerOperation("SYNC-TIME", r.Name)] },
                new("Ms.A.ReEnlist") { Run = (_, r) => [ServerOperation("RE-ENLIST", r.Name)] },
                new("Ms.A.PollInterval") { Form = (_, r) => Task.FromResult(PollIntervalForm(r)) },
                new("Ms.A.DefectTarget") { Form = (_, r) => Task.FromResult(DefectTargetForm(r.Name)) },
            ],
            Tools =
            [
                new MsTool("Ms.A.MakeMaster") { Form = MakeMasterForm },
                new MsTool("Ms.A.Enlist") { Form = EnlistForm },
                new MsTool("Ms.A.Defect") { Form = _ => Task.FromResult(DefectForm()) },
                new MsTool("Ms.A.AllInstructions") { Query = _ => "EXEC msdb.dbo.sp_help_downloadlist;" },
            ],
        },
        new("msx-jobs", false, """
            SELECT j.name, CASE j.enabled WHEN 1 THEN 'ENABLED' ELSE 'DISABLED' END AS state,
              ISNULL(STUFF((SELECT N', ' + ts.server_name FROM msdb.dbo.sysjobservers js JOIN msdb.dbo.systargetservers ts ON ts.server_id = js.server_id
                WHERE js.job_id = j.job_id ORDER BY ts.server_name FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''), N'') AS targets,
              (SELECT COUNT(*) FROM msdb.dbo.sysjobservers js WHERE js.job_id = j.job_id AND js.server_id <> 0 AND js.last_run_outcome = 1) AS succeeded,
              (SELECT COUNT(*) FROM msdb.dbo.sysjobservers js WHERE js.job_id = j.job_id AND js.server_id <> 0 AND js.last_run_outcome = 0) AS failed,
              (SELECT COUNT(*) FROM msdb.dbo.sysdownloadlist d WHERE d.object_id = j.job_id AND d.status = 0) AS pending
            FROM msdb.dbo.sysjobs j WHERE EXISTS (SELECT 1 FROM msdb.dbo.sysjobservers js WHERE js.job_id = j.job_id AND js.server_id <> 0) ORDER BY 1
            """)
        {
            New = MultiserverJobForm,
            Actions =
            [
                new("Ms.A.Targets") { Form = JobTargetsForm },
                new("Agent.Start") { Run = (_, r) => [$"EXEC msdb.dbo.sp_start_job @job_name = {S(r.Name)};"] },
                new("Agent.Stop") { Run = (_, r) => [$"EXEC msdb.dbo.sp_stop_job @job_name = {S(r.Name)};"] },
                new("Ms.A.Outcomes") { Query = (_, r) => Outcomes(r.Name) },
                new("Ms.A.Instructions") { Query = (_, r) => $"EXEC msdb.dbo.sp_help_downloadlist @job_name = {S(r.Name)};" },
                new("Ms.A.PostAgain") { Run = (_, r) => [PostJob(r.Name)] },
                new("Design.Action.enable") { When = r => r["state"] == "DISABLED", Run = (_, r) => [$"EXEC msdb.dbo.sp_update_job @job_name = {S(r.Name)}, @enabled = 1;"] },
                new("Design.Action.disable") { When = r => r["state"] == "ENABLED", Run = (_, r) => [$"EXEC msdb.dbo.sp_update_job @job_name = {S(r.Name)}, @enabled = 0;"] },
                Drop with { Run = (_, r) => [$"EXEC msdb.dbo.sp_delete_job @job_name = {S(r.Name)};"] },
            ],
        },
    ];

    /// <summary>An instruction about a target server posted for it to download (SYNC-TIME, RE-ENLIST, SET-POLL).</summary>
    internal static string ServerOperation(string operation, string target, int? value = null) =>
        $"EXEC msdb.dbo.sp_post_msx_operation @operation = {S(operation)}, @object_type = N'SERVER', @specific_target_server = {S(target)}"
        + (value is { } v ? string.Create(CultureInfo.InvariantCulture, $", @value = {v}") : string.Empty) + ";";

    /// <summary>A multiserver job posted again to all its targets (its steps and schedules included).</summary>
    internal static string PostJob(string job) => $"""
        DECLARE @job uniqueidentifier = (SELECT job_id FROM msdb.dbo.sysjobs WHERE name = {S(job)});
        EXEC msdb.dbo.sp_post_msx_operation @operation = N'INSERT', @object_type = N'JOB', @job_id = @job;
        """;

    /// <summary>Each target's last run of a multiserver job, as the targets reported it to the master.</summary>
    internal static string Outcomes(string job) => $"EXEC msdb.dbo.sp_help_jobserver @job_name = {S(job)}, @show_last_run_details = 1;";

    /// <summary>The polling interval of a target: 10 seconds to 8 hours.</summary>
    private static MsTask PollIntervalForm(MsRow row) =>
        new(string.Empty, "msdb", t => int.TryParse(t["interval"], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 10 and <= 28800
            ? [ServerOperation("SET-POLL", row.Name, seconds)] : [],
        [Text("interval", "Ms.F.PollInterval", row["poll_interval"])]);

    /// <summary>A target removed from this master: its instructions cleared, and told to defect, unless not wanted.</summary>
    private static MsTask DefectTargetForm(string target) =>
        new(string.Empty, "msdb", t => [$"EXEC msdb.dbo.sp_delete_targetserver @server_name = {S(target)}, @clear_downloadlist = {(t.On("clear") ? 1 : 0)}, @post_defection = {(t.On("post") ? 1 : 0)};"],
        [Check("clear", "Ms.F.ClearInstructions", true), Check("post", "Ms.F.PostDefection", true)])
        {
            Hint = Loc.Instance["Ms.H.DefectTarget"],
        };

    /// <summary>This server defected from its master (forced: without the master being told, when it cannot be reached).</summary>
    private static MsTask DefectForm() =>
        new(string.Empty, "msdb", t => [t.On("forced") ? "EXEC msdb.dbo.sp_msx_defect @forced_defection = 1;" : "EXEC msdb.dbo.sp_msx_defect;"],
        [Check("forced", "Ms.F.ForcedDefection")]);

    /// <summary>The fields of an enlistment: the master's name, this target's location and the channel's encryption.</summary>
    private static MsField[] EnlistFields(string master) =>
    [
        Text("msx", "Ms.F.MasterServer", master),
        Text("location", "Ms.F.Location"),
        Choice("encryption", MsxEncryption, ["", "0", "1", "2"]),
    ];

    /// <summary>
    /// What a target runs to enlist: the channel's encryption written to its Agent's registry key first (when chosen;
    /// the Agent reads it when it starts), then sp_msx_enlist.
    /// </summary>
    internal static IReadOnlyList<string> EnlistStatements(MsTask t)
    {
        if (t["msx"].Length == 0)
        {
            return [];
        }

        var encryption = t["encryption"].Length > 0
            ? [$"EXEC master.dbo.xp_instance_regwrite N'HKEY_LOCAL_MACHINE', {S(AgentKey)}, N'{MsxEncryption}', N'REG_DWORD', {t["encryption"]};"]
            : Array.Empty<string>();
        var location = t["location"].Length > 0 ? $", @location = {S(t["location"])}" : string.Empty;
        return [.. encryption, $"EXEC msdb.dbo.sp_msx_enlist @msx_server_name = {S(t["msx"])}{location};"];
    }

    /// <summary>This server enlisted as a target of a master; the form starts from the master it has, if any.</summary>
    private static async Task<MsTask> EnlistForm(MsAdminViewModel vm)
    {
        var properties = await vm.TableAsync("EXEC msdb.dbo.sp_get_sqlagent_properties;", "msdb").ConfigureAwait(true);
        var master = properties.Rows[0][properties.Columns.ToList().IndexOf("msx_server_name")];
        return new MsTask(string.Empty, "msdb", EnlistStatements, EnlistFields(master)) { Hint = Loc.Instance["Ms.H.Enlist"] };
    }

    /// <summary>
    /// This server made a master: its MSXOperator (the operator multiserver jobs notify) made or changed, the Windows
    /// logins of the targets' Agent services given a msdb user in TargetServersRole, and other SQL Server data sources
    /// enlisted as targets (each runs the enlistment on its own connection).
    /// </summary>
    private static async Task<MsTask> MakeMasterForm(MsAdminViewModel vm)
    {
        var name = await vm.ValueAsync("SELECT @@SERVERNAME").ConfigureAwait(true);
        var op = await vm.TableAsync("SELECT email_address, pager_address, netsend_address FROM msdb.dbo.sysoperators WHERE name = N'MSXOperator'", "msdb").ConfigureAwait(true);
        string Address(int column) => op.Rows.Count > 0 ? op.Rows[0][column] : string.Empty;
        var sources = vm.OtherSqlServers;
        return new MsTask(string.Empty, "msdb", t =>
        {
            var master = MasterStatements(t);
            var targets = t.Ticked("targets").Select(i => i.Name).ToList();
            var enlist = EnlistStatements(t);
            return [.. master, .. enlist.Count == 0 ? [] : targets.SelectMany(s => enlist.Prepend($"-- {s}"))];
        },
        [
            Text("email", "Agent.EmailAddress", Address(0)),
            Text("pager", "Agent.PagerAddress", Address(1)),
            Text("netsend", "Ms.F.NetSendAddress", Address(2)),
            Lines("logins", "Ms.F.TargetLogins"),
            Items("targets", "Ms.F.EnlistTargets", sources),
            .. EnlistFields(name),
        ])
        {
            Hint = Loc.Instance["Ms.H.MakeMaster"],
            Execute = async admin =>
            {
                var t = admin.Task!;
                await admin.ExecuteAsync(MasterStatements(t), "msdb").ConfigureAwait(true);
                foreach (var target in t.Ticked("targets").Select(i => i.Name).ToList())
                {
                    await admin.RunOnAsync(target, EnlistStatements(t), "msdb").ConfigureAwait(true);
                }
            },
        };
    }

    /// <summary>
    /// What the master runs: MSXOperator made, or changed while the server has no targets yet (a master's MSXOperator
    /// cannot be changed), and each target Agent's login put in TargetServersRole.
    /// </summary>
    internal static IReadOnlyList<string> MasterStatements(MsTask t)
    {
        var addresses = $"@email_address = {S(t["email"])}, @pager_address = {S(t["pager"])}, @netsend_address = {S(t["netsend"])}";
        List<string> statements =
        [
            $"IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'MSXOperator') EXEC msdb.dbo.sp_add_operator @name = N'MSXOperator', {addresses};"
            + $" ELSE IF NOT EXISTS (SELECT 1 FROM msdb.dbo.systargetservers) EXEC msdb.dbo.sp_update_operator @name = N'MSXOperator', {addresses};",
        ];
        foreach (var login in t["logins"].Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            statements.Add($"IF SUSER_ID({S(login)}) IS NULL CREATE LOGIN {Q(login)} FROM WINDOWS;");
            statements.Add($"IF USER_ID({S(login)}) IS NULL CREATE USER {Q(login)} FOR LOGIN {Q(login)};");
            statements.Add($"ALTER ROLE TargetServersRole ADD MEMBER {Q(login)};");
        }

        return statements;
    }

    /// <summary>A new multiserver job: one Transact-SQL step, its schedule, and the targets it runs on.</summary>
    private static async Task<MsTask> MultiserverJobForm(MsAdminViewModel vm)
    {
        var targets = await vm.NamesAsync(TargetServersQuery, "msdb").ConfigureAwait(true);
        return new MsTask(string.Empty, "msdb", t =>
        {
            if (t["name"].Length == 0 || t["command"].Trim().Length == 0 || !t.Ticked("targets").Any())
            {
                return [];
            }

            var job = new JobDefinition { Name = t["name"], Description = t["description"] };
            job.Steps.Add(new JobStep { Name = t["name"], Command = t["command"], Database = t["database"].Length > 0 ? t["database"] : "master" });
            if (t["schedule"] != "ON DEMAND")
            {
                job.Schedules.Add(new JobSchedule
                {
                    Name = t["name"],
                    Frequency = t["schedule"] switch { "ONCE" => ScheduleFrequency.Once, "WEEKLY" => ScheduleFrequency.Weekly, _ => ScheduleFrequency.Daily },
                    StartTime = TimeSpan.TryParse(t["at"], CultureInfo.InvariantCulture, out var at) ? at : TimeSpan.FromHours(2),
                });
            }

            job.TargetServers.AddRange(t.Ticked("targets").Select(i => i.Name));
            return [SqlAgent.SaveJob(job)];
        },
        [
            Text("name", "DataSource.Name"),
            Text("description", "Agent.Description"),
            Text("database", "Agent.Database", "master"),
            Lines("command", "Agent.Command"),
            Items("targets", "Ms.F.TargetServers", targets),
            Choice("schedule", "Ms.F.Schedule", MaintenancePlans.Schedules, "ON DEMAND"),
            Text("at", "Ms.F.At", "02:00").When(t => t["schedule"] != "ON DEMAND"),
        ]);
    }

    /// <summary>The targets a multiserver job runs on: those ticked added, those not removed (each told to delete it).</summary>
    private static async Task<MsTask> JobTargetsForm(MsAdminViewModel vm, MsRow row)
    {
        var targets = await vm.NamesAsync(TargetServersQuery, "msdb").ConfigureAwait(true);
        var current = row["targets"].Split(", ", StringSplitOptions.RemoveEmptyEntries);
        return new MsTask(string.Empty, "msdb", t =>
        {
            var ticked = t.Ticked("targets").Select(i => i.Name).ToHashSet();
            return
            [
                .. ticked.Except(current).Order(StringComparer.Ordinal).Select(s => $"EXEC msdb.dbo.sp_add_jobserver @job_name = {S(row.Name)}, @server_name = {S(s)};"),
                .. current.Where(s => !ticked.Contains(s)).Select(s => $"EXEC msdb.dbo.sp_delete_jobserver @job_name = {S(row.Name)}, @server_name = {S(s)};"),
            ];
        },
        [Items("targets", "Ms.F.TargetServers", targets, current)]);
    }
}
