using Dude.App.Localization;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Always On availability groups in the SQL Server administration tab: the groups of the server with the local replica's
/// role and health, a wizard that prepares databases, makes the mirroring endpoint and creates a group (replicas,
/// listener), the dashboard of a group (replica roles, synchronization health, estimated data loss and recovery time),
/// databases added and removed, and the failover script (planned or forced) for the replica that takes over.
/// </summary>
public static partial class MsCategories
{
    private const string HadrState = """
        SELECT CAST(SERVERPROPERTY('IsHadrEnabled') AS int) AS hadr_enabled,
          CASE CAST(SERVERPROPERTY('HadrManagerStatus') AS int) WHEN 0 THEN 'NOT STARTED' WHEN 1 THEN 'RUNNING' WHEN 2 THEN 'FAILED' ELSE '' END AS manager,
          (SELECT COUNT(*) FROM sys.availability_groups) AS groups, (SELECT COUNT(*) FROM sys.database_mirroring_endpoints) AS endpoints,
          CAST(SERVERPROPERTY('MachineName') AS nvarchar(128)) AS machine
        """;

    private const string Endpoints = """
        SELECT e.name, e.state_desc AS state, e.role_desc AS role, t.port, e.connection_auth_desc AS authentication,
          ISNULL(c.name, '') AS certificate, e.encryption_algorithm_desc AS encryption
        FROM sys.database_mirroring_endpoints e JOIN sys.tcp_endpoints t ON t.endpoint_id = e.endpoint_id
        LEFT JOIN sys.certificates c ON c.certificate_id = e.certificate_id ORDER BY e.name
        """;

    private static IEnumerable<MsCategory> Availability() =>
    [
        new("availability-groups", false, """
            SELECT ag.name, ISNULL(rs.role_desc, '') AS role, ISNULL(gs.synchronization_health_desc, '') AS health, UPPER(ag.cluster_type_desc) AS cluster_type,
              (SELECT COUNT(*) FROM sys.availability_replicas r WHERE r.group_id = ag.group_id) AS replicas,
              (SELECT COUNT(*) FROM sys.availability_databases_cluster d WHERE d.group_id = ag.group_id) AS databases,
              ISNULL((SELECT STRING_AGG(l.dns_name, ', ') FROM sys.availability_group_listeners l WHERE l.group_id = ag.group_id), '') AS listeners
            FROM sys.availability_groups ag
            LEFT JOIN sys.dm_hadr_availability_group_states gs ON gs.group_id = ag.group_id
            LEFT JOIN sys.dm_hadr_availability_replica_states rs ON rs.group_id = ag.group_id AND rs.is_local = 1
            ORDER BY ag.name
            """)
        {
            New = AvailabilityGroup,
            Actions =
            [
                new("Ms.A.Dashboard") { Query = (_, r) => Dashboard(r.Name) },
                new("Ms.A.AddDatabase") { Form = (vm, r) => GroupDatabases(vm, r.Name, true) },
                new("Ms.A.RemoveDatabase") { Form = (vm, r) => GroupDatabases(vm, r.Name, false) },
                new("Ms.A.Failover") { Form = Failover },
                Drop with { Run = (_, r) => [$"DROP AVAILABILITY GROUP {Q(r.Name)};"] },
            ],
            Tools = [new MsTool("Ms.A.HadrState") { Query = _ => HadrState }, new MsTool("Ms.A.Endpoints") { Query = _ => Endpoints }],
        },
    ];

    /// <summary>
    /// The dashboard of a group: each replica's role, modes and health, and each of its databases' synchronization, queues,
    /// estimated data loss (seconds of commits the replica lacks against the primary) and estimated recovery time (the redo
    /// queue over the redo rate).
    /// </summary>
    internal static string Dashboard(string group) => $"""
        SELECT ar.replica_server_name AS replica, ISNULL(rs.role_desc, '') AS role, ar.availability_mode_desc AS availability_mode, ar.failover_mode_desc AS failover_mode,
          ISNULL(rs.connected_state_desc, '') AS connected, ISNULL(rs.synchronization_health_desc, '') AS replica_health,
          ISNULL(DB_NAME(ds.database_id), '') AS database_name, ISNULL(ds.synchronization_state_desc, '') AS synchronization,
          ISNULL(ds.synchronization_health_desc, '') AS database_health, ISNULL(ds.log_send_queue_size, 0) AS log_send_queue_kb, ISNULL(ds.redo_queue_size, 0) AS redo_queue_kb,
          ISNULL(DATEDIFF(SECOND, ds.last_commit_time, (SELECT p.last_commit_time FROM sys.dm_hadr_database_replica_states p
            JOIN sys.dm_hadr_availability_replica_states prs ON prs.replica_id = p.replica_id
            WHERE p.group_database_id = ds.group_database_id AND prs.role = 1)), 0) AS estimated_data_loss_s,
          CASE WHEN ISNULL(ds.redo_rate, 0) > 0 THEN ds.redo_queue_size / ds.redo_rate ELSE 0 END AS estimated_recovery_s
        FROM sys.availability_replicas ar
        LEFT JOIN sys.dm_hadr_availability_replica_states rs ON rs.replica_id = ar.replica_id
        LEFT JOIN sys.dm_hadr_database_replica_states ds ON ds.replica_id = ar.replica_id
        WHERE ar.group_id = (SELECT group_id FROM sys.availability_groups WHERE name = {S(group)})
        ORDER BY ar.replica_server_name, database_name;
        """;

    /// <summary>Full recovery and a full backup: what a database needs before it joins a group.</summary>
    private static IEnumerable<string> Prepare(IEnumerable<string> databases, string folder) =>
        databases.SelectMany(d => new[]
        {
            $"ALTER DATABASE {Q(d)} SET RECOVERY FULL;",
            $"BACKUP DATABASE {Q(d)} TO DISK = {S(folder.TrimEnd('/', '\\') + Separator(folder) + d + "_ag.bak")} WITH INIT;",
        });

    /// <summary>The cluster types a group can have, the usual one of the system first (WSFC on Windows, none elsewhere).</summary>
    internal static string[] ClusterTypes(bool windows) => windows ? ["WSFC", "NONE", "EXTERNAL"] : ["NONE", "EXTERNAL", "WSFC"];

    /// <summary>The New Availability Group wizard: databases, endpoint, this replica and others, listener.</summary>
    private static async Task<MsTask> AvailabilityGroup(MsAdminViewModel vm)
    {
        var server = await vm.TableAsync("""
            SELECT @@SERVERNAME, CAST(SERVERPROPERTY('MachineName') AS nvarchar(128)), CAST(ISNULL(SERVERPROPERTY('InstanceDefaultBackupPath'), SERVERPROPERTY('InstanceDefaultDataPath')) AS nvarchar(4000)),
              (SELECT COUNT(*) FROM sys.database_mirroring_endpoints), (SELECT COUNT(*) FROM master.sys.symmetric_keys WHERE name = '##MS_DatabaseMasterKey##')
            """, "master").ConfigureAwait(true);
        var (name, machine, folder) = (server.Rows[0][0], server.Rows[0][1], server.Rows[0][2]);
        var hasEndpoint = server.Rows[0][3] != "0";
        var hasMasterKey = server.Rows[0][4] != "0";
        var databases = await vm.NamesAsync("""
            SELECT d.name FROM sys.databases d WHERE d.database_id > 4 AND d.state = 0 AND d.source_database_id IS NULL AND d.replica_id IS NULL ORDER BY d.name
            """, "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            var chosen = t.Ticked("databases").Select(i => i.Name).ToList();
            if (t["name"].Length == 0 || chosen.Count == 0)
            {
                return [];
            }

            List<string> statements = [];
            if (t.On("prepare"))
            {
                statements.AddRange(Prepare(chosen, t["folder"]));
            }

            if (t.On("endpoint"))
            {
                if (!hasMasterKey && t["master_key"].Length > 0)
                {
                    statements.Add($"CREATE MASTER KEY ENCRYPTION BY PASSWORD = {S(t["master_key"])};");
                }

                statements.Add($"IF CERT_ID({S(t["certificate"])}) IS NULL CREATE CERTIFICATE {Q(t["certificate"])} WITH SUBJECT = N'DUDE availability group endpoint';");
                statements.Add($"CREATE ENDPOINT {Q(t["endpoint_name"])} STATE = STARTED AS TCP (LISTENER_PORT = {Number(t["port"], 5022)}) "
                    + $"FOR DATABASE_MIRRORING (ROLE = ALL, AUTHENTICATION = CERTIFICATE {Q(t["certificate"])}, ENCRYPTION = REQUIRED ALGORITHM AES);");
            }

            var settings = $"AVAILABILITY_MODE = {t["mode"]}, FAILOVER_MODE = {t["failover"]}, SEEDING_MODE = {t["seeding"]}, SECONDARY_ROLE (ALLOW_CONNECTIONS = {t["readable"]})";
            var replicas = new List<string> { $"N'{name.Replace("'", "''", StringComparison.Ordinal)}' WITH (ENDPOINT_URL = {S(t["url"])}, {settings})" };
            foreach (var line in t["replicas"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var url = parts.Length > 1 ? parts[1] : $"tcp://{parts[0]}:{Number(t["port"], 5022)}";
                replicas.Add($"{S(parts[0])} WITH (ENDPOINT_URL = {S(url)}, {settings})");
            }

            var listener = string.Empty;
            if (t["listener"].Length > 0)
            {
                var ips = t["listener_ip"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var ip, var mask] ? $"({S(ip)}, {S(mask)})" : $"({S(l)})");
                listener = $" LISTENER {S(t["listener"])} (WITH IP ({string.Join(", ", ips)}), PORT = {Number(t["listener_port"], 1433)})";
            }

            statements.Add($"CREATE AVAILABILITY GROUP {Q(t["name"])} WITH (CLUSTER_TYPE = {t["cluster"]}) FOR DATABASE {string.Join(", ", chosen.Select(Q))} "
                + $"REPLICA ON {string.Join(", ", replicas)}{listener};");
            return statements;
        },
        Text("name", "DataSource.Name"),
        Choice("cluster", "CLUSTER_TYPE", ClusterTypes(OperatingSystem.IsWindows())),
        Items("databases", "Explorer.Databases", databases),
        Check("prepare", "Ms.F.AgPrepare", true),
        Text("folder", "Ms.F.BackupFolder", folder).When(t => t.On("prepare")),
        Check("endpoint", "Ms.F.AgEndpoint", !hasEndpoint),
        Text("endpoint_name", "ENDPOINT", "dude_hadr").When(t => t.On("endpoint")),
        Text("port", "LISTENER_PORT", "5022").When(t => t.On("endpoint")),
        Text("certificate", "CERTIFICATE", "dude_hadr_cert").When(t => t.On("endpoint")),
        Secret("master_key", "MASTER KEY").When(t => t.On("endpoint") && !hasMasterKey),
        Text("url", "ENDPOINT_URL", $"tcp://{machine}:5022"),
        Choice("mode", "AVAILABILITY_MODE", ["ASYNCHRONOUS_COMMIT", "SYNCHRONOUS_COMMIT"]),
        Choice("failover", "FAILOVER_MODE", ["MANUAL", "AUTOMATIC", "EXTERNAL"]),
        Choice("seeding", "SEEDING_MODE", ["AUTOMATIC", "MANUAL"]),
        Choice("readable", "ALLOW_CONNECTIONS", ["NO", "READ_ONLY", "ALL"]),
        Lines("replicas", "Ms.F.AgReplicas"),
        Text("listener", "LISTENER"),
        Lines("listener_ip", "Ms.F.ListenerIp").When(t => t["listener"].Length > 0),
        Text("listener_port", "PORT", "1433").When(t => t["listener"].Length > 0))
        {
            Hint = Loc.Instance["Ms.H.AvailabilityGroup"],
        };
    }

    /// <summary>Adds databases to a group (prepared first) or removes some of its databases.</summary>
    private static async Task<MsTask> GroupDatabases(MsAdminViewModel vm, string group, bool add)
    {
        var databases = await vm.NamesAsync(add
            ? "SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 AND source_database_id IS NULL AND replica_id IS NULL ORDER BY name"
            : $"SELECT d.database_name FROM sys.availability_databases_cluster d JOIN sys.availability_groups g ON g.group_id = d.group_id WHERE g.name = {S(group)} ORDER BY 1", "master").ConfigureAwait(true);
        var folder = await vm.ValueAsync("SELECT CAST(ISNULL(SERVERPROPERTY('InstanceDefaultBackupPath'), SERVERPROPERTY('InstanceDefaultDataPath')) AS nvarchar(4000))", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            var chosen = t.Ticked("databases").Select(i => i.Name).ToList();
            return add
                ? [.. t.On("prepare") ? Prepare(chosen, folder) : [], .. chosen.Select(d => $"ALTER AVAILABILITY GROUP {Q(group)} ADD DATABASE {Q(d)};")]
                : [.. chosen.Select(d => $"ALTER AVAILABILITY GROUP {Q(group)} REMOVE DATABASE {Q(d)};")];
        },
        Items("databases", "Explorer.Databases", databases), Check("prepare", "Ms.F.AgPrepare", true).When(_ => add));
    }

    /// <summary>
    /// The failover of a group to a replica: planned (no data loss, the target synchronized) or forced. With a cluster
    /// manager (WSFC) the target runs it alone; without one (NONE, EXTERNAL) the primary steps down first. Each statement
    /// runs on another server, so the form gives a script for a console in SQLCMD mode.
    /// </summary>
    private static async Task<MsTask> Failover(MsAdminViewModel vm, MsRow row)
    {
        var info = await vm.TableAsync($"""
            SELECT ar.replica_server_name, ISNULL(rs.role_desc, ''), UPPER(ag.cluster_type_desc) FROM sys.availability_replicas ar
            JOIN sys.availability_groups ag ON ag.group_id = ar.group_id
            LEFT JOIN sys.dm_hadr_availability_replica_states rs ON rs.replica_id = ar.replica_id
            WHERE ag.name = {S(row.Name)} ORDER BY ar.replica_server_name
            """, "master").ConfigureAwait(true);
        var primary = info.Rows.FirstOrDefault(r => r[1] == "PRIMARY")?[0] ?? string.Empty;
        var databases = await vm.NamesAsync($"SELECT d.database_name FROM sys.availability_databases_cluster d JOIN sys.availability_groups g ON g.group_id = d.group_id WHERE g.name = {S(row.Name)} ORDER BY 1", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t => FailoverScript(row.Name, info.Rows.FirstOrDefault()?[2] ?? "NONE", primary, t["target"], t["kind"] == "FORCE_FAILOVER_ALLOW_DATA_LOSS", databases),
            Choice("target", "Ms.F.FailoverTarget", info.Rows.Select(r => r[0]).Where(r => r != primary)),
            Choice("kind", "Properties.Kind", ["FAILOVER", "FORCE_FAILOVER_ALLOW_DATA_LOSS"]))
        {
            Hint = Loc.Instance["Ms.H.Failover"],
            ScriptOnly = true,
        };
    }

    /// <summary>The statements of a failover, each after the :CONNECT of the replica it runs on.</summary>
    internal static IReadOnlyList<string> FailoverScript(string group, string clusterType, string primary, string target, bool forced, IReadOnlyList<string> databases)
    {
        if (target.Length == 0)
        {
            return [];
        }

        var name = Q(group);
        if (clusterType == "WSFC")
        {
            return [$":CONNECT {target}\nALTER AVAILABILITY GROUP {name} {(forced ? "FORCE_FAILOVER_ALLOW_DATA_LOSS" : "FAILOVER")};"];
        }

        List<string> statements = [];
        if (!forced && primary.Length > 0)
        {
            statements.Add($":CONNECT {primary}\nALTER AVAILABILITY GROUP {name} SET (ROLE = SECONDARY);");
        }

        statements.Add($":CONNECT {target}\nALTER AVAILABILITY GROUP {name} FORCE_FAILOVER_ALLOW_DATA_LOSS;");
        if (!forced && primary.Length > 0)
        {
            // The old primary is now a secondary: its databases resume taking the new primary's log.
            statements.AddRange(databases.Select(d => $":CONNECT {primary}\nALTER DATABASE {Q(d)} SET HADR RESUME;"));
        }

        return statements;
    }
}
