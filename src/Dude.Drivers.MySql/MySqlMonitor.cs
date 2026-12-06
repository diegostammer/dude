using System.Globalization;
using Dude.Sdk.Monitoring;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>
/// Server monitoring: the process list (performance_schema from MySQL 8.0.22, information_schema before), InnoDB
/// transactions and lock waits (performance_schema.data_locks from 8.0, information_schema.INNODB_LOCKS before), status
/// counters and variables, and KILL.
/// </summary>
public sealed partial class MySqlSession : IServerMonitor
{
    public Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerSession>>(async () =>
    {
        var source = Has("performance-processlist") ? "performance_schema.processlist" : "information_schema.PROCESSLIST";
        var threads = await QueryAsync($"SELECT ID, USER, HOST, DB, COMMAND, TIME, STATE, INFO FROM {source} ORDER BY ID", cancellationToken).ConfigureAwait(false);
        var transactions = Has("innodb-transactions")
            ? (await QueryAsync("SELECT trx_mysql_thread_id, trx_started FROM information_schema.INNODB_TRX", cancellationToken, true).ConfigureAwait(false))
                .GroupBy(r => Long(r[0])!.Value).ToDictionary(g => g.Key, g => g.First()[1])
            : [];
        var waits = await QueryAsync(LockWaitsQuery(), cancellationToken, true).ConfigureAwait(false);
        var programs = Has("performance-schema")
            ? (await QueryAsync("SELECT PROCESSLIST_ID, ATTR_VALUE FROM performance_schema.session_connect_attrs WHERE ATTR_NAME = 'program_name'", cancellationToken, true).ConfigureAwait(false))
                .GroupBy(r => Long(r[0])!.Value).ToDictionary(g => g.Key, g => Str(g.First()[1]))
            : [];
        var now = DateTimeOffset.UtcNow;
        var current = long.Parse(SessionId, CultureInfo.InvariantCulture);
        return [.. threads.Where(t => Str(t[4]) != "Daemon").Select(t => SessionFrom(t, now, current, transactions, waits, programs))];
    });

    /// <summary>Pairs of (waiting thread, blocking thread) from InnoDB's lock waits; empty when the server cannot tell.</summary>
    internal string LockWaitsQuery() => Has("data-locks")
        ? "SELECT r.trx_mysql_thread_id, b.trx_mysql_thread_id FROM performance_schema.data_lock_waits w " +
          "JOIN information_schema.INNODB_TRX r ON r.trx_id = w.REQUESTING_ENGINE_TRANSACTION_ID JOIN information_schema.INNODB_TRX b ON b.trx_id = w.BLOCKING_ENGINE_TRANSACTION_ID"
        : Has("innodb-lock-waits")
            ? "SELECT r.trx_mysql_thread_id, b.trx_mysql_thread_id FROM information_schema.INNODB_LOCK_WAITS w " +
              "JOIN information_schema.INNODB_TRX r ON r.trx_id = w.requesting_trx_id JOIN information_schema.INNODB_TRX b ON b.trx_id = w.blocking_trx_id"
            : "SELECT 0, 0 FROM DUAL WHERE 1 = 0";

    /// <summary>
    /// A process list row (ID, USER, HOST, DB, COMMAND, TIME, STATE, INFO) as a session: sleeping threads are idle (in
    /// transaction when InnoDB has one open for them), running ones active, waiting on what their state says.
    /// </summary>
    internal static ServerSession SessionFrom(object?[] t, DateTimeOffset now, long current, IReadOnlyDictionary<long, object?> transactions,
        IReadOnlyList<object?[]> waits, IReadOnlyDictionary<long, string?> programs)
    {
        var id = Long(t[0])!.Value;
        var command = Str(t[4]) ?? string.Empty;
        var seconds = Long(t[5]) ?? 0;
        var inTransaction = transactions.TryGetValue(id, out var started);
        var state = command switch
        {
            "Sleep" => inTransaction ? "idle in transaction" : "idle",
            "Query" or "Execute" => "active",
            _ => command.ToLowerInvariant(),
        };
        return new ServerSession(id.ToString(CultureInfo.InvariantCulture))
        {
            User = Str(t[1]),
            ClientAddress = Str(t[2]),
            Database = Str(t[3]),
            Application = programs.GetValueOrDefault(id),
            State = state,
            Query = Str(t[7]),
            QueryStart = state == "active" ? now.AddSeconds(-seconds) : null,
            TransactionStart = started switch
            {
                DateTime begun => new DateTimeOffset(DateTime.SpecifyKind(begun, DateTimeKind.Utc)),
                MySqlDateTime { IsValidDateTime: true } begun => new DateTimeOffset(DateTime.SpecifyKind(begun.GetDateTime(), DateTimeKind.Utc)),
                _ => null,
            },
            WaitEvent = state == "active" && Str(t[6]) is { Length: > 0 } waiting ? waiting : null,
            BlockedBy = [.. waits.Where(w => Long(w[0]) == id).Select(w => Text(w[1])!).Distinct(StringComparer.Ordinal)],
            IsCurrent = id == current,
        };
    }

    public Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerLock>>(async () =>
    {
        var modern = Has("data-locks");
        var sql = modern
            ? "SELECT t.PROCESSLIST_ID, l.LOCK_TYPE, l.LOCK_MODE, l.LOCK_STATUS, l.OBJECT_SCHEMA, l.OBJECT_NAME, t.PROCESSLIST_INFO " +
              "FROM performance_schema.data_locks l JOIN performance_schema.threads t ON t.THREAD_ID = l.THREAD_ID " +
              "WHERE t.PROCESSLIST_ID <> CONNECTION_ID() ORDER BY l.LOCK_STATUS, t.PROCESSLIST_ID"
            : Has("innodb-lock-waits")
                ? "SELECT t.trx_mysql_thread_id, l.lock_type, l.lock_mode, CASE WHEN w.requested_lock_id IS NULL THEN 'GRANTED' ELSE 'WAITING' END, " +
                  "NULL, l.lock_table, t.trx_query FROM information_schema.INNODB_LOCKS l JOIN information_schema.INNODB_TRX t ON t.trx_id = l.lock_trx_id " +
                  "LEFT JOIN information_schema.INNODB_LOCK_WAITS w ON w.requested_lock_id = l.lock_id " +
                  "WHERE t.trx_mysql_thread_id <> CONNECTION_ID() ORDER BY 4, 1"
                : null;
        return sql is null ? [] : (IReadOnlyList<ServerLock>)[.. (await QueryAsync(sql, cancellationToken, true).ConfigureAwait(false)).Select(LockFrom)];
    });

    /// <summary>
    /// A lock row (thread, type, mode, GRANTED/WAITING, schema, table, query). Before MySQL 8 the table comes as one
    /// "`schema`.`table`" text with no separate schema.
    /// </summary>
    internal static ServerLock LockFrom(object?[] r)
    {
        var schema = Str(r[4]);
        var table = Str(r[5]);
        if (schema is null && table is not null)
        {
            var parts = table.Split("`.`", 2);
            schema = parts.Length == 2 ? parts[0].Trim('`') : null;
            table = parts[^1].Trim('`');
        }

        return new ServerLock(Text(r[0])!, Str(r[1])!.ToLowerInvariant(), Str(r[2])!, Str(r[3]) == "GRANTED")
        {
            Database = schema,
            Relation = table is null ? null : schema is null ? table : $"{schema}.{table}",
            Query = Str(r[6]),
        };
    }

    public Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerMetric>>(async () =>
    {
        var status = Status(await QueryAsync("SHOW GLOBAL STATUS", cancellationToken).ConfigureAwait(false));
        var server = (await QueryAsync(
            "SELECT @@max_connections, (SELECT SUM(DATA_LENGTH + INDEX_LENGTH) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE())",
            cancellationToken).ConfigureAwait(false))[0];
        return Metrics(status, Long(server[0]) ?? 0, Long(server[1]));
    });

    /// <summary>The rows of SHOW GLOBAL STATUS by name; a counter without a value (NULL in performance_schema) reads as empty.</summary>
    internal static Dictionary<string, string> Status(IEnumerable<object?[]> rows)
    {
        var status = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            status[Str(r[0])!] = Str(r[1]) ?? string.Empty;
        }

        return status;
    }

    /// <summary>The counters worth a dashboard, from SHOW GLOBAL STATUS (missing counters read as 0).</summary>
    internal static IReadOnlyList<ServerMetric> Metrics(IReadOnlyDictionary<string, string> status, long maxConnections, long? databaseSize)
    {
        double S(string name) => status.TryGetValue(name, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
        var requests = S("Innodb_buffer_pool_read_requests");
        var metrics = new List<ServerMetric>
        {
            new("Server connections", S("Threads_connected")) { Group = "Connections" },
            new("Max connections", maxConnections) { Group = "Connections" },
            new("Active sessions", S("Threads_running")) { Group = "Connections" },
            new("Most connections at once", S("Max_used_connections")) { Group = "Connections" },
            new("Aborted connections", S("Aborted_connects")) { Group = "Connections" },
            new("Statements", S("Questions")) { Group = "Statements" },
            new("Slow queries", S("Slow_queries")) { Group = "Statements" },
            new("Selects", S("Com_select")) { Group = "Statements" },
            new("Inserts", S("Com_insert")) { Group = "Statements" },
            new("Updates", S("Com_update")) { Group = "Statements" },
            new("Deletes", S("Com_delete")) { Group = "Statements" },
            new("Commits", S("Com_commit")) { Group = "Transactions" },
            new("Rollbacks", S("Com_rollback")) { Group = "Transactions" },
            new("Row lock waits", S("Innodb_row_lock_waits")) { Group = "Locks" },
            new("Rows read", S("Innodb_rows_read")) { Group = "Rows" },
            new("Rows inserted", S("Innodb_rows_inserted")) { Group = "Rows" },
            new("Rows updated", S("Innodb_rows_updated")) { Group = "Rows" },
            new("Rows deleted", S("Innodb_rows_deleted")) { Group = "Rows" },
            new("Buffer pool hit ratio", requests == 0 ? 100 : Math.Round((requests - S("Innodb_buffer_pool_reads")) * 100 / requests, 2), "%") { Group = "I/O" },
            new("Temporary tables on disk", S("Created_tmp_disk_tables")) { Group = "I/O" },
            new("Bytes received", S("Bytes_received"), "B") { Group = "Network" },
            new("Bytes sent", S("Bytes_sent"), "B") { Group = "Network" },
            new("Uptime", S("Uptime"), "s") { Group = "Server" },
        };
        if (databaseSize is { } size)
        {
            metrics.Add(new ServerMetric("Database size", size, "B") { Group = "Storage" });
        }

        return metrics;
    }

    public Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default) => KillAsync("KILL QUERY", sessionId, cancellationToken);

    public Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default) => KillAsync("KILL CONNECTION", sessionId, cancellationToken);

    private Task<bool> KillAsync(string statement, string sessionId, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var id = long.Parse(sessionId, CultureInfo.InvariantCulture);
        try
        {
            await RunSilentAsync(string.Create(CultureInfo.InvariantCulture, $"{statement} {id}"), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MySqlException e) when (e.Number == UnknownThread)
        {
            return false;
        }
    });

    /// <summary>System or status variables: every global value, plus the session's where it differs (or exists only there).</summary>
    public Task<IReadOnlyList<ServerVariable>> ListVariablesAsync(VariableKind kind, CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerVariable>>(async () =>
    {
        var what = kind == VariableKind.Status ? "STATUS" : "VARIABLES";
        var global = await QueryAsync($"SHOW GLOBAL {what}", cancellationToken).ConfigureAwait(false);
        var session = await QueryAsync($"SHOW SESSION {what}", cancellationToken).ConfigureAwait(false);
        return Variables(global, session);
    });

    /// <summary>Merges SHOW GLOBAL and SHOW SESSION rows; each variable is grouped by the word before its first underscore.</summary>
    internal static IReadOnlyList<ServerVariable> Variables(IReadOnlyList<object?[]> global, IReadOnlyList<object?[]> session)
    {
        static string Category(string name) => name.IndexOf('_', StringComparison.Ordinal) is > 0 and var at ? name[..at].ToLowerInvariant() : name.ToLowerInvariant();
        var globals = global.ToDictionary(r => Str(r[0])!, r => Str(r[1]) ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        var result = globals.Select(g => new ServerVariable(g.Key, g.Value) { Category = Category(g.Key) }).ToList();
        foreach (var r in session)
        {
            var name = Str(r[0])!;
            var value = Str(r[1]) ?? string.Empty;
            if (!globals.TryGetValue(name, out var globalValue) || globalValue != value)
            {
                result.Add(new ServerVariable(name, value, "session") { Category = Category(name) });
            }
        }

        return [.. result.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Scope, StringComparer.Ordinal)];
    }
}
