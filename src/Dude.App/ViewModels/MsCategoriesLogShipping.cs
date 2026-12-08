using System.Globalization;
using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Transaction log shipping, set up from a database's row like the database properties' page: the primary (its backup
/// folder and the share the secondaries read, how long backups are kept, how often the log is backed up, the alert
/// threshold and compression), a secondary on this or another SQL Server data source (its database, initialized from a
/// full backup or not, the folder the copies go to, the copy and restore schedules, the restore delay and mode, the
/// alert threshold) and an optional monitor server. The statements run on each server in the documented order. The
/// log-shipping category lists the primary and secondary databases on this server with their last backup, copy and
/// restore, runs their jobs, shows their history and the monitor's report, and removes them.
/// </summary>
public static partial class MsCategories
{
    /// <summary>The restore modes of a secondary database (sp_add_log_shipping_secondary_database's 0 and 1).</summary>
    private static readonly string[] RestoreModes = ["NORECOVERY", "STANDBY"];

    /// <summary>Backup compression: the server's default (2), always (1), never (0).</summary>
    private static readonly string[] Compressions = ["DEFAULT", "COMPRESSION", "NO_COMPRESSION"];

    private static IEnumerable<MsCategory> LogShipping() =>
    [
        new("log-shipping", false, """
            SELECT p.primary_database AS name, 'PRIMARY' AS role,
              ISNULL(STUFF((SELECT N', ' + s.secondary_server + N'.' + s.secondary_database FROM msdb.dbo.log_shipping_primary_secondaries s
                WHERE s.primary_id = p.primary_id FOR XML PATH(''), TYPE).value('.', 'nvarchar(max)'), 1, 2, N''), N'') AS partner,
              ISNULL(m.last_backup_file, N'') AS last_file, ISNULL(CONVERT(varchar(19), m.last_backup_date, 120), '') AS last_date,
              p.backup_directory AS folder, ISNULL(p.monitor_server, N'') AS monitor
            FROM msdb.dbo.log_shipping_primary_databases p LEFT JOIN msdb.dbo.log_shipping_monitor_primary m ON m.primary_id = p.primary_id
            UNION ALL
            SELECT d.secondary_database, 'SECONDARY', s.primary_server + N'.' + s.primary_database,
              ISNULL(ms.last_restored_file, N''), ISNULL(CONVERT(varchar(19), ms.last_restored_date, 120), ''), s.backup_destination_directory, ISNULL(s.monitor_server, N'')
            FROM msdb.dbo.log_shipping_secondary_databases d JOIN msdb.dbo.log_shipping_secondary s ON s.secondary_id = d.secondary_id
              LEFT JOIN msdb.dbo.log_shipping_monitor_secondary ms ON ms.secondary_id = d.secondary_id AND ms.secondary_database = d.secondary_database
            ORDER BY 1
            """)
        {
            Actions =
            [
                new("Agent.Start") { Run = (_, r) => [ShipNow(r)] },
                new("Agent.History") { Query = (_, r) => ShippingHistory(r) },
                new("Ms.A.RemoveLogShipping") { Run = (_, r) => RemoveShipping(r) },
            ],
            Tools = [new MsTool("Ms.A.ShippingReport") { Query = _ => "EXEC master.dbo.sp_help_log_shipping_monitor;" }],
        },
    ];

    /// <summary>The jobs of a row: the backup job of a primary, the copy and restore jobs of a secondary.</summary>
    private static string ShippingJobs(MsRow row) => row["role"] == "PRIMARY"
        ? $"SELECT backup_job_id FROM msdb.dbo.log_shipping_primary_databases WHERE primary_database = {S(row.Name)}"
        : $"""
            SELECT s.copy_job_id FROM msdb.dbo.log_shipping_secondary s JOIN msdb.dbo.log_shipping_secondary_databases d ON d.secondary_id = s.secondary_id WHERE d.secondary_database = {S(row.Name)}
            UNION ALL SELECT s.restore_job_id FROM msdb.dbo.log_shipping_secondary s JOIN msdb.dbo.log_shipping_secondary_databases d ON d.secondary_id = s.secondary_id WHERE d.secondary_database = {S(row.Name)}
            """;

    /// <summary>Ships now: a primary's log backed up; a secondary's backups copied, then (the copy done) restored.</summary>
    internal static string ShipNow(MsRow row) => row["role"] == "PRIMARY"
        ? $"DECLARE @job uniqueidentifier = ({ShippingJobs(row)}); EXEC msdb.dbo.sp_start_job @job_id = @job;"
        : $"""
            DECLARE @copy uniqueidentifier, @restore uniqueidentifier, @waited int = 0;
            SELECT @copy = s.copy_job_id, @restore = s.restore_job_id FROM msdb.dbo.log_shipping_secondary s
              JOIN msdb.dbo.log_shipping_secondary_databases d ON d.secondary_id = s.secondary_id WHERE d.secondary_database = {S(row.Name)};
            EXEC msdb.dbo.sp_start_job @job_id = @copy;
            WAITFOR DELAY '00:00:01';
            WHILE @waited < 300 AND EXISTS (SELECT 1 FROM msdb.dbo.sysjobactivity a WHERE a.job_id = @copy AND a.start_execution_date IS NOT NULL AND a.stop_execution_date IS NULL
              AND a.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions))
            BEGIN
              WAITFOR DELAY '00:00:01';
              SET @waited += 1;
            END;
            EXEC msdb.dbo.sp_start_job @job_id = @restore;
            """;

    /// <summary>The history of a row's jobs, newest first.</summary>
    private static string ShippingHistory(MsRow row) => $"""
        SELECT TOP (200) j.name AS job, CONVERT(varchar(19), msdb.dbo.agent_datetime(h.run_date, h.run_time), 120) AS ran,
          CASE h.run_status WHEN 1 THEN 'SUCCEEDED' WHEN 0 THEN 'FAILED' WHEN 3 THEN 'CANCELED' ELSE 'RUNNING' END AS outcome, h.message
        FROM msdb.dbo.sysjobhistory h JOIN msdb.dbo.sysjobs j ON j.job_id = h.job_id
        WHERE h.step_id = 0 AND j.job_id IN ({ShippingJobs(row)}) ORDER BY h.instance_id DESC
        """;

    /// <summary>
    /// Log shipping removed from this server: a primary's secondaries forgotten and the primary database's configuration
    /// and backup job deleted; a secondary database's configuration deleted (with the copy and restore jobs when it was
    /// the primary's last secondary here). The other server's side is removed from its own tab.
    /// </summary>
    internal static IReadOnlyList<string> RemoveShipping(MsRow row)
    {
        if (row["role"] == "SECONDARY")
        {
            return [$"EXEC master.dbo.sp_delete_log_shipping_secondary_database @secondary_database = {S(row.Name)};"];
        }

        var secondaries = row["partner"].Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('.', 2)).Where(p => p.Length == 2);
        return
        [
            .. secondaries.Select(p => $"EXEC master.dbo.sp_delete_log_shipping_primary_secondary @primary_database = {S(row.Name)}, @secondary_server = {S(p[0])}, @secondary_database = {S(p[1])};"),
            $"EXEC master.dbo.sp_delete_log_shipping_primary_database @database = {S(row.Name)};",
        ];
    }

    /// <summary>What log shipping runs, server by server, in order.</summary>
    internal sealed record ShippingScript(IReadOnlyList<string> Primary, IReadOnlyList<string> Monitor, IReadOnlyList<string> Secondary, IReadOnlyList<string> PrimaryLast)
    {
        /// <summary>The statements as the form shows them: each server's part under its data source's name.</summary>
        public IEnumerable<string> Lines(string primary, string monitor, string secondary) =>
        [
            $"-- {primary}", .. Primary,
            .. Monitor.Count > 0 ? [$"-- {monitor}", .. Monitor] : Array.Empty<string>(),
            $"-- {secondary}", .. Secondary,
            $"-- {primary}", .. PrimaryLast,
        ];
    }

    /// <summary>A whole number of minutes from a field (the default when it is not one).</summary>
    private static int Minutes(MsTask t, string key, int fallback) =>
        int.TryParse(t[key], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes > 0 ? minutes : fallback;

    /// <summary>An Agent schedule every so many minutes, attached to a job held in a variable.</summary>
    private static string EveryMinutes(string name, string job, int minutes) => string.Create(CultureInfo.InvariantCulture, $"""
        DECLARE @schedule_{job} int;
        EXEC msdb.dbo.sp_add_schedule @schedule_name = {S(name)}, @enabled = 1, @freq_type = 4, @freq_interval = 1, @freq_subday_type = 4, @freq_subday_interval = {minutes}, @schedule_id = @schedule_{job} OUTPUT;
        EXEC msdb.dbo.sp_attach_schedule @job_id = @{job}, @schedule_id = @schedule_{job};
        EXEC msdb.dbo.sp_update_job @job_id = @{job}, @enabled = 1;
        """);

    /// <summary>
    /// The statements of a log shipping setup. <paramref name="files"/> are the primary database's files (logical name
    /// and type), moved on the secondary to its default folders under the secondary database's name; the server names are
    /// as each server knows itself (@@SERVERNAME).
    /// </summary>
    internal static ShippingScript ShippingStatements(MsTask t, string database, IReadOnlyList<(string Name, string Type)> files, string primary, string secondary, string? monitor)
    {
        var folder = t["backup_folder"];
        var share = t["share"].Length > 0 ? t["share"] : folder;
        var target = t["secondary_db"];
        var initial = MaintenancePlans.Join(folder, database + "_logship_init.bak");
        var standby = t["mode"] == "STANDBY";
        var compression = Array.IndexOf(Compressions, t["compression"]) switch { 1 => 1, 2 => 0, _ => 2 };
        var monitorArguments = monitor is null ? string.Empty
            : $", @monitor_server = {S(monitor)}, @monitor_server_security_mode = {(t["monitor_login"].Length > 0 ? $"0, @monitor_server_login = {S(t["monitor_login"])}, @monitor_server_password = {S(t["monitor_password"])}" : "1")}";
        List<string> first =
        [
            $"IF DATABASEPROPERTYEX({S(database)}, 'Recovery') = 'SIMPLE' ALTER DATABASE {Q(database)} SET RECOVERY FULL;",
            $"EXEC master.dbo.xp_create_subdir {S(folder)};",
        ];
        if (t.On("initialize"))
        {
            first.Add($"BACKUP DATABASE {Q(database)} TO DISK = {S(initial)} WITH INIT;");
        }

        first.Add(string.Create(CultureInfo.InvariantCulture, $"""
            DECLARE @backup uniqueidentifier, @primary_id uniqueidentifier;
            EXEC master.dbo.sp_add_log_shipping_primary_database @database = {S(database)}, @backup_directory = {S(folder)}, @backup_share = {S(share)},
              @backup_job_name = {S("LSBackup_" + database)}, @backup_retention_period = {Minutes(t, "retention", 4320)}, @backup_compression = {compression}{monitorArguments},
              @backup_threshold = {Minutes(t, "backup_alert", 60)}, @threshold_alert_enabled = 1, @history_retention_period = 5760,
              @backup_job_id = @backup OUTPUT, @primary_id = @primary_id OUTPUT, @overwrite = 1;
            {EveryMinutes("LSBackupSchedule_" + database, "backup", Minutes(t, "backup_every", 15))}
            """));

        List<string> second = [$"EXEC master.dbo.xp_create_subdir {S(t["copy_folder"])};"];
        if (t.On("initialize"))
        {
            // The restore is built on the secondary, where its default data and log folders are known.
            static string Literal(string expression) => $"N'''' + REPLACE({expression}, N'''', N'''''') + N''''";
            var moves = string.Concat(files.Select(f =>
                $" + N', MOVE ' + {Literal(S(f.Name))} + N' TO ' + {Literal($"{(f.Type == "LOG" ? "@log" : "@data")} + {S($"{target}_{f.Name}.{(f.Type == "LOG" ? "ldf" : "mdf")}")}")}"));
            var with = standby ? $"N'STANDBY = ' + {Literal(S(MaintenancePlans.Join(t["copy_folder"], target + "_undo.tuf")))}" : "N'NORECOVERY'";
            second.Add($"""
                DECLARE @data nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400)), @log nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(400));
                DECLARE @restore nvarchar(max) = N'RESTORE DATABASE ' + QUOTENAME({S(target)}) + N' FROM DISK = ' + {Literal(S(MaintenancePlans.Join(share, database + "_logship_init.bak")))} + N' WITH ' + {with}{moves};
                EXEC (@restore);
                """);
        }

        second.Add(string.Create(CultureInfo.InvariantCulture, $"""
            DECLARE @copy uniqueidentifier, @restore_job uniqueidentifier, @secondary_id uniqueidentifier;
            EXEC master.dbo.sp_add_log_shipping_secondary_primary @primary_server = {S(primary)}, @primary_database = {S(database)}, @backup_source_directory = {S(share)},
              @backup_destination_directory = {S(t["copy_folder"])}, @copy_job_name = {S("LSCopy_" + target)}, @restore_job_name = {S("LSRestore_" + target)},
              @file_retention_period = {Minutes(t, "retention", 4320)}{monitorArguments}, @overwrite = 1,
              @copy_job_id = @copy OUTPUT, @restore_job_id = @restore_job OUTPUT, @secondary_id = @secondary_id OUTPUT;
            {EveryMinutes("LSCopySchedule_" + target, "copy", Minutes(t, "copy_every", 15))}
            {EveryMinutes("LSRestoreSchedule_" + target, "restore_job", Minutes(t, "restore_every", 15))}
            EXEC master.dbo.sp_add_log_shipping_secondary_database @secondary_database = {S(target)}, @primary_server = {S(primary)}, @primary_database = {S(database)},
              @restore_delay = {(int.TryParse(t["restore_delay"], NumberStyles.None, CultureInfo.InvariantCulture, out var delay) ? delay : 0)}, @restore_mode = {(standby ? 1 : 0)},
              @disconnect_users = {(standby && t.On("disconnect") ? 1 : 0)}, @restore_threshold = {Minutes(t, "restore_alert", 45)}, @threshold_alert_enabled = 1,
              @history_retention_period = 5760, @overwrite = 1;
            """));

        return new ShippingScript(
            first,
            monitor is null ? [] : ["EXEC master.dbo.sp_add_log_shipping_alert_job;"],
            second,
            [$"EXEC master.dbo.sp_add_log_shipping_primary_secondary @primary_database = {S(database)}, @secondary_server = {S(secondary)}, @secondary_database = {S(target)}, @overwrite = 1;"]);
    }

    /// <summary>The log shipping form of a database: primary, secondary and monitor, each server's part run on it.</summary>
    private static async Task<MsTask> LogShippingForm(MsAdminViewModel vm, MsRow row)
    {
        var database = row.Name;
        var primary = await vm.ValueAsync("SELECT @@SERVERNAME").ConfigureAwait(true);
        var backups = await vm.ValueAsync("SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))").ConfigureAwait(true);
        var files = (await vm.TableAsync("SELECT name, type_desc FROM sys.database_files ORDER BY file_id", database).ConfigureAwait(true)).Rows.Select(r => (r[0], r[1])).ToList();
        var here = vm.Source.Name;
        var folder = MaintenancePlans.Join(backups, "logship");
        IReadOnlyList<string> sources = [here, .. vm.OtherSqlServers];
        string Name(string source) => source == here ? primary : source;
        return new MsTask(string.Empty, "master", t =>
        {
            if (t["backup_folder"].Length == 0 || t["secondary_db"].Length == 0 || t["copy_folder"].Length == 0
                || (t["secondary"] == here && t["secondary_db"] == database))
            {
                return [];
            }

            var monitor = t["monitor"].Length > 0 ? t["monitor"] : null;
            return ShippingStatements(t, database, files, primary, Name(t["secondary"]), monitor is null ? null : Name(monitor)).Lines(here, monitor ?? here, t["secondary"]);
        },
        [
            Text("backup_folder", "Ms.F.BackupFolder", folder),
            Text("share", "Ms.F.BackupShare", folder),
            Text("retention", "Ms.F.KeepMinutes", "4320"),
            Text("backup_every", "Ms.F.BackupEvery", "15"),
            Text("backup_alert", "Ms.F.BackupAlert", "60"),
            Choice("compression", "COMPRESSION", Compressions, "DEFAULT"),
            Choice("secondary", "Ms.F.SecondaryServer", sources, here),
            Text("secondary_db", "Ms.F.SecondaryDatabase", database + "_ls"),
            Check("initialize", "Ms.F.InitializeSecondary", true),
            Text("copy_folder", "Ms.F.CopyFolder", MaintenancePlans.Join(folder, "copy")),
            Text("copy_every", "Ms.F.CopyEvery", "15"),
            Text("restore_every", "Ms.F.RestoreEvery", "15"),
            Text("restore_delay", "Ms.F.RestoreDelay", "0"),
            Text("restore_alert", "Ms.F.RestoreAlert", "45"),
            Choice("mode", "RESTORE WITH", RestoreModes, "NORECOVERY"),
            Check("disconnect", "Ms.F.DisconnectUsers").When(t => t["mode"] == "STANDBY"),
            Choice("monitor", "Ms.F.MonitorServer", ["", .. sources]),
            Text("monitor_login", "Ms.F.MonitorLogin").When(t => t["monitor"].Length > 0),
            Secret("monitor_password", "DataSource.Password").When(t => t["monitor_login"].Length > 0 && t["monitor"].Length > 0),
        ])
        {
            Hint = Loc.Instance["Ms.H.LogShipping"],
            Execute = async admin =>
            {
                var t = admin.Task!;
                async Task<string> Resolve(string source) => source == here ? primary : await admin.ValueOnAsync(source, "SELECT @@SERVERNAME").ConfigureAwait(true);

                // The servers in order: the primary, the monitor (the primary itself, with nothing to run, when there is
                // none), the secondary, the primary again.
                var monitorSource = t["monitor"].Length > 0 ? t["monitor"] : null;
                string[] servers = [here, monitorSource ?? here, t["secondary"], here];
                var monitor = monitorSource is null ? null : await Resolve(monitorSource).ConfigureAwait(true);
                var script = ShippingStatements(t, database, files, primary, await Resolve(t["secondary"]).ConfigureAwait(true), monitor);
                IReadOnlyList<string>[] parts = [script.Primary, script.Monitor, script.Secondary, script.PrimaryLast];
                foreach (var (server, statements) in servers.Zip(parts))
                {
                    if (server == here)
                    {
                        await admin.ExecuteAsync(statements, "master").ConfigureAwait(true);
                    }
                    else
                    {
                        await admin.RunOnAsync(server, statements, "master").ConfigureAwait(true);
                    }
                }
            },
        };
    }
}
