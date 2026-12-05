using System.Globalization;
using Dude.Sdk.Monitoring;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Server monitoring from the dynamic management views: sessions with their requests, waits and blockers, locks,
/// performance counters, KILL, and the configuration (sp_configure, database scoped configuration, session options).
/// Other sessions are visible with VIEW SERVER STATE (VIEW DATABASE STATE on Azure SQL Database).
/// </summary>
public sealed partial class SqlServerSession : IServerMonitor
{
    /// <summary>KILL of a session that is not there (6106) or of a system session (6107).</summary>
    internal const int NotActiveProcess = 6106;

    public Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerSession>>(async () =>
    {
        // sys.dm_exec_sessions has database_id from SQL Server 2012.
        var database = Server.AtLeast(11) ? "DB_NAME(COALESCE(r.database_id, s.database_id))" : "DB_NAME(r.database_id)";
        var openTransactions = Server.AtLeast(11) ? "s.open_transaction_count" : "0";
        var rows = await QueryAsync(
            $"SELECT s.session_id, s.login_name, {database}, s.host_name, s.program_name, s.status, r.status, r.command, t.text, r.start_time, s.login_time, " +
            $"r.wait_type, r.wait_resource, r.blocking_session_id, c.client_net_address, {openTransactions}, " +
            "(SELECT MIN(at.transaction_begin_time) FROM sys.dm_tran_session_transactions st JOIN sys.dm_tran_active_transactions at ON at.transaction_id = st.transaction_id " +
            "WHERE st.session_id = s.session_id) FROM sys.dm_exec_sessions s LEFT JOIN sys.dm_exec_requests r ON r.session_id = s.session_id " +
            "OUTER APPLY (SELECT TOP (1) cn.client_net_address, cn.most_recent_sql_handle FROM sys.dm_exec_connections cn WHERE cn.session_id = s.session_id) c " +
            "OUTER APPLY sys.dm_exec_sql_text(COALESCE(r.sql_handle, c.most_recent_sql_handle)) t WHERE s.is_user_process = 1 ORDER BY s.session_id",
            cancellationToken).ConfigureAwait(false);
        var current = int.Parse(SessionId, CultureInfo.InvariantCulture);
        return [.. rows.Select(r => SessionFrom(r, current))];
    });

    /// <summary>
    /// A session row: running, runnable and suspended requests are active (waiting on their wait type and resource);
    /// sleeping sessions are idle, or idle in transaction while they keep one open.
    /// </summary>
    internal static ServerSession SessionFrom(object?[] r, int current)
    {
        var id = Int(r[0])!.Value;
        var request = Str(r[6]);
        var state = request switch
        {
            "running" or "runnable" or "suspended" => "active",
            null when Int(r[15]) is > 0 => "idle in transaction",
            null => Str(r[5]) == "sleeping" ? "idle" : Str(r[5]),
            _ => request,
        };
        var wait = Str(r[11]) is { Length: > 0 } waitType ? waitType + (Str(r[12]) is { Length: > 0 } resource ? ": " + resource : string.Empty) : null;
        return new ServerSession(id.ToString(CultureInfo.InvariantCulture))
        {
            User = Str(r[1]),
            Database = Str(r[2]),
            ClientAddress = Str(r[14]) ?? Str(r[3]),
            Application = Str(r[4]),
            State = state,
            Query = Str(r[8]),
            QueryStart = Time(r[9]),
            BackendStart = Time(r[10]),
            TransactionStart = Time(r[16]),
            WaitEvent = wait,
            BlockedBy = Int(r[13]) is > 0 and var blocker ? [blocker.ToString(CultureInfo.InvariantCulture)] : [],
            IsCurrent = id == current,
        };
    }

    /// <summary>A server time (local to the server, like the DMVs report it) as a UTC offset-less moment.</summary>
    private static DateTimeOffset? Time(object? value) => value is DateTime time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null;

    public Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerLock>>(async () =>
    {
        var rows = await QueryAsync(
            "SELECT l.request_session_id, l.resource_type, l.request_mode, l.request_status, DB_NAME(l.resource_database_id), " +
            "CASE WHEN l.resource_type = 'OBJECT' THEN OBJECT_SCHEMA_NAME(l.resource_associated_entity_id, l.resource_database_id) + '.' + " +
            "OBJECT_NAME(l.resource_associated_entity_id, l.resource_database_id) WHEN l.resource_database_id = DB_ID() AND l.resource_type IN ('PAGE', 'KEY', 'RID', 'HOBT') " +
            "THEN (SELECT TOP (1) OBJECT_SCHEMA_NAME(p.object_id) + '.' + OBJECT_NAME(p.object_id) FROM sys.partitions p WHERE p.hobt_id = l.resource_associated_entity_id) END, " +
            "t.text FROM sys.dm_tran_locks l LEFT JOIN sys.dm_exec_requests r ON r.session_id = l.request_session_id " +
            "OUTER APPLY (SELECT TOP (1) cn.most_recent_sql_handle FROM sys.dm_exec_connections cn WHERE cn.session_id = l.request_session_id) c " +
            "OUTER APPLY sys.dm_exec_sql_text(COALESCE(r.sql_handle, c.most_recent_sql_handle)) t " +
            "WHERE l.request_session_id <> @@SPID AND NOT (l.resource_type = 'DATABASE' AND l.request_mode = 'S' AND l.request_status = 'GRANT') " +
            "ORDER BY l.request_status, l.request_session_id", cancellationToken, true).ConfigureAwait(false);
        return [.. rows.Select(LockFrom)];
    });

    /// <summary>A lock row (session, resource type, mode, GRANT/WAIT/CONVERT, database, object, query).</summary>
    internal static ServerLock LockFrom(object?[] r) => new(Text(r[0])!, Str(r[1])!.ToLowerInvariant(), Str(r[2])!, Str(r[3]) == "GRANT")
    {
        Database = Str(r[4]),
        Relation = Str(r[5]),
        Query = Str(r[6]),
    };

    public Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerMetric>>(async () =>
    {
        var counters = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in await QueryAsync(
            "SELECT RTRIM(counter_name), RTRIM(instance_name), cntr_value FROM sys.dm_os_performance_counters WHERE counter_name IN " +
            "('User Connections', 'Batch Requests/sec', 'SQL Compilations/sec', 'SQL Re-Compilations/sec', 'Buffer cache hit ratio', 'Buffer cache hit ratio base', " +
            "'Page life expectancy', 'Lock Waits/sec', 'Number of Deadlocks/sec', 'Transactions/sec', 'Log Flushes/sec', 'Total Server Memory (KB)', " +
            "'Target Server Memory (KB)', 'Processes blocked', 'Page reads/sec', 'Page writes/sec') AND instance_name IN ('', '_Total')",
            cancellationToken, true).ConfigureAwait(false))
        {
            counters[Str(r[0])!] = Convert.ToDouble(r[2], CultureInfo.InvariantCulture);
        }

        var server = (await QueryAsync(
            "SELECT @@MAX_CONNECTIONS, (SELECT SUM(CAST(size AS bigint)) * 8192 FROM sys.database_files), " +
            "(SELECT COUNT(*) FROM sys.dm_exec_requests WHERE session_id <> @@SPID AND status IN ('running', 'runnable', 'suspended')), " +
            "(SELECT DATEDIFF(SECOND, sqlserver_start_time, SYSDATETIME()) FROM sys.dm_os_sys_info)",
            cancellationToken, true).ConfigureAwait(false)).FirstOrDefault() ?? [null, null, null, null];
        return Metrics(counters, Int(server[0]) ?? 0, Long(server[1]), Int(server[2]) ?? 0, Long(server[3]));
    });

    /// <summary>The counters worth a dashboard, from sys.dm_os_performance_counters (missing ones read as 0; per-second counters are totals).</summary>
    internal static IReadOnlyList<ServerMetric> Metrics(IReadOnlyDictionary<string, double> counters, int maxConnections, long? databaseSize, int activeRequests, long? uptimeSeconds)
    {
        double C(string name) => counters.GetValueOrDefault(name);
        var hitBase = C("Buffer cache hit ratio base");
        var metrics = new List<ServerMetric>
        {
            new("Server connections", C("User Connections")) { Group = "Connections" },
            new("Max connections", maxConnections) { Group = "Connections" },
            new("Active sessions", activeRequests) { Group = "Connections" },
            new("Blocked sessions", C("Processes blocked")) { Group = "Locks" },
            new("Batch requests", C("Batch Requests/sec")) { Group = "Statements" },
            new("Compilations", C("SQL Compilations/sec")) { Group = "Statements" },
            new("Recompilations", C("SQL Re-Compilations/sec")) { Group = "Statements" },
            new("Transactions", C("Transactions/sec")) { Group = "Transactions" },
            new("Log flushes", C("Log Flushes/sec")) { Group = "Transactions" },
            new("Lock waits", C("Lock Waits/sec")) { Group = "Locks" },
            new("Deadlocks", C("Number of Deadlocks/sec")) { Group = "Locks" },
            new("Buffer cache hit ratio", hitBase == 0 ? 100 : Math.Round(C("Buffer cache hit ratio") * 100 / hitBase, 2), "%") { Group = "I/O" },
            new("Page life expectancy", C("Page life expectancy"), "s") { Group = "I/O" },
            new("Page reads", C("Page reads/sec")) { Group = "I/O" },
            new("Page writes", C("Page writes/sec")) { Group = "I/O" },
            new("Server memory", C("Total Server Memory (KB)") * 1024, "B") { Group = "Memory" },
            new("Target server memory", C("Target Server Memory (KB)") * 1024, "B") { Group = "Memory" },
        };
        if (uptimeSeconds is { } uptime)
        {
            metrics.Add(new ServerMetric("Uptime", uptime, "s") { Group = "Server" });
        }

        if (databaseSize is { } size)
        {
            metrics.Add(new ServerMetric("Database size", size, "B") { Group = "Storage" });
        }

        return metrics;
    }

    /// <summary>SQL Server has no statement to cancel another session's request: only KILL, which ends the session.</summary>
    public Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("SQL Server cannot cancel another session's statement; end the session instead (its open transaction is rolled back).");

    /// <summary>KILL: ends the session and rolls back its open transaction; false when the session is already gone.</summary>
    public Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        var id = int.Parse(sessionId, CultureInfo.InvariantCulture);
        try
        {
            await RunSilentAsync(string.Create(CultureInfo.InvariantCulture, $"KILL {id}"), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException e) when (e.Number == NotActiveProcess)
        {
            return false;
        }
    });

    /// <summary>
    /// Settings: the server configuration (sp_configure), the database scoped configuration (SQL Server 2016+) and this
    /// session's SET options. Status: the performance counters.
    /// </summary>
    public Task<IReadOnlyList<ServerVariable>> ListVariablesAsync(VariableKind kind, CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerVariable>>(async () =>
    {
        if (kind == VariableKind.Status)
        {
            var counters = await QueryAsync(
                "SELECT RTRIM(object_name), RTRIM(counter_name), RTRIM(instance_name), cntr_value FROM sys.dm_os_performance_counters ORDER BY 1, 2, 3",
                cancellationToken, true).ConfigureAwait(false);
            return [.. counters.Select(CounterVariable)];
        }

        var configuration = await QueryAsync(
            "SELECT name, CAST(value_in_use AS nvarchar(100)), description, is_advanced, is_dynamic, CAST(value AS nvarchar(100)) FROM sys.configurations ORDER BY name",
            cancellationToken, true).ConfigureAwait(false);
        var scoped = Has("database-scoped-configuration")
            ? await QueryAsync("SELECT name, CAST(value AS nvarchar(4000)), CAST(value_for_secondary AS nvarchar(4000)) FROM sys.database_scoped_configurations ORDER BY name",
                cancellationToken, true).ConfigureAwait(false)
            : [];
        var options = await QueryAsync("DBCC USEROPTIONS WITH NO_INFOMSGS", cancellationToken, true).ConfigureAwait(false);
        return Variables(configuration, scoped, options);
    });

    /// <summary>A performance counter as a status value named "counter [instance]", grouped by its object (without the instance prefix).</summary>
    internal static ServerVariable CounterVariable(object?[] r)
    {
        var category = Str(r[0])!;
        var colon = category.IndexOf(':', StringComparison.Ordinal);
        var instance = Str(r[2]);
        return new ServerVariable(Str(r[1]) + (string.IsNullOrEmpty(instance) ? string.Empty : $" [{instance}]"), Text(r[3])!)
        {
            Category = colon < 0 ? category : category[(colon + 1)..],
        };
    }

    /// <summary>sp_configure values (global; pending ones noted), database scoped configurations ("database") and SET options ("session").</summary>
    internal static IReadOnlyList<ServerVariable> Variables(IReadOnlyList<object?[]> configuration, IReadOnlyList<object?[]> scoped, IReadOnlyList<object?[]> options)
    {
        var result = new List<ServerVariable>();
        foreach (var r in configuration)
        {
            var pending = Str(r[5]) is { } configured && configured != Str(r[1]) ? $" (configured {configured}, applies after RECONFIGURE or a restart)" : string.Empty;
            result.Add(new ServerVariable(Str(r[0])!, Str(r[1]) ?? string.Empty)
            {
                Description = Str(r[2]) + pending + (Flag(r[4]) ? string.Empty : " Needs a restart."),
                Category = Flag(r[3]) ? "advanced" : "basic",
            });
        }

        foreach (var r in scoped)
        {
            result.Add(new ServerVariable(Str(r[0])!, Str(r[1]) ?? string.Empty, "database")
            {
                Description = Str(r[2]) is { } secondary ? "On secondary replicas: " + secondary : null,
                Category = "database scoped configuration",
            });
        }

        foreach (var r in options)
        {
            result.Add(new ServerVariable(Str(r[0])!, Str(r[1]) ?? string.Empty, "session") { Category = "set options" });
        }

        return [.. result.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Scope, StringComparer.Ordinal)];
    }
}
