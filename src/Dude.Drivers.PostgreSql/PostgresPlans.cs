using System.Globalization;
using System.Text.Json;
using Dude.Sdk;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Plans;
using Dude.Sdk.Sessions;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>Execution plans (EXPLAIN … FORMAT JSON) and server monitoring (pg_stat_activity, pg_locks, pg_stat_database).</summary>
public sealed partial class PostgresSession : IPlanProvider, IServerMonitor
{
    private static readonly HashSet<string> KnownPlanKeys = new(StringComparer.Ordinal)
    {
        "Node Type", "Relation Name", "Index Name", "Startup Cost", "Total Cost", "Plan Rows", "Actual Rows",
        "Actual Startup Time", "Actual Total Time", "Actual Loops", "Plans",
    };

    public Task<QueryPlan> ExplainAsync(string sql, ExplainOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(options);
        var flags = new List<string> { "FORMAT JSON" };
        if (options.Analyze)
        {
            flags.Add("ANALYZE");
        }

        if (options.Buffers)
        {
            flags.Add("BUFFERS");
        }

        if (options.Verbose)
        {
            flags.Add("VERBOSE");
        }

        if (options.Settings && Server.Supports("explain-settings"))
        {
            flags.Add("SETTINGS");
        }

        var explain = $"EXPLAIN ({string.Join(", ", flags)}) {sql.Trim().TrimEnd(';')}";
        return LockedAsync(async () =>
        {
            // ANALYZE executes the statement: always run it in a transaction (or savepoint) and roll it back.
            var wrap = options.Analyze;
            var nested = TransactionStatus != TransactionStatus.Idle;
            if (wrap)
            {
                await RunSilentAsync(nested ? "SAVEPOINT dude_explain" : "BEGIN", cancellationToken).ConfigureAwait(false);
            }

            async Task UndoAsync()
            {
                if (wrap && IsOpen)
                {
                    await RunSilentAsync(nested ? "ROLLBACK TO SAVEPOINT dude_explain" : "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
                }
            }

            string json;
            try
            {
                json = await ReadPlanJsonAsync(explain, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                await UndoAsync().ConfigureAwait(false);
                throw e.Rethrow();
            }

            await UndoAsync().ConfigureAwait(false);
            return ParsePlan(json, options.Analyze);
        });
    }

    private async Task<string> ReadPlanJsonAsync(string explain, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(explain, _connection);
        return (string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Parses PostgreSQL's JSON plan output.</summary>
    public static QueryPlan ParsePlan(string json, bool analyzed)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var top = document.RootElement[0];
        return new QueryPlan(ParseNode(top.GetProperty("Plan")), json, "json")
        {
            Analyzed = analyzed,
            PlanningMs = top.TryGetProperty("Planning Time", out var planning) ? planning.GetDouble() : null,
            // Before 9.4 the execution time was called "Total Runtime" (and there was no planning time).
            ExecutionMs = top.TryGetProperty("Execution Time", out var execution) || top.TryGetProperty("Total Runtime", out execution) ? execution.GetDouble() : null,
        };
    }

    private static PlanNode ParseNode(JsonElement element)
    {
        double? Number(string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        string? Str(string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var node = new PlanNode(Str("Node Type") ?? "?")
        {
            Relation = Str("Relation Name"),
            Index = Str("Index Name"),
            StartupCost = Number("Startup Cost"),
            TotalCost = Number("Total Cost"),
            EstimatedRows = Number("Plan Rows"),
            ActualRows = Number("Actual Rows"),
            ActualStartupMs = Number("Actual Startup Time"),
            ActualTotalMs = Number("Actual Total Time"),
            Loops = Number("Actual Loops") is { } loops ? (long)loops : null,
        };
        foreach (var property in element.EnumerateObject().Where(p => !KnownPlanKeys.Contains(p.Name)))
        {
            node.Details[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString()!,
                JsonValueKind.Array => string.Join(", ", property.Value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())),
                _ => property.Value.GetRawText(),
            };
        }

        if (element.TryGetProperty("Plans", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                node.Children.Add(ParseNode(child));
            }
        }

        return node;
    }

    public Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerSession>>(async () =>
    {
        var result = new List<ServerSession>();
        foreach (var r in await QueryAsync(SessionsSql(Server), cancellationToken).ConfigureAwait(false))
        {
            result.Add(new ServerSession(Text(r[0]))
            {
                User = r[1] as string,
                Database = r[2] as string,
                ClientAddress = r[3] as string,
                Application = r[4] as string,
                State = r[5] as string,
                Query = r[6] as string,
                QueryStart = Time(r[7]),
                TransactionStart = Time(r[8]),
                BackendStart = Time(r[9]),
                WaitEvent = r[10] as string,
                BlockedBy = [.. ((int[])r[11]!).Select(p => p.ToString(CultureInfo.InvariantCulture))],
                IsCurrent = (bool)r[12]!,
            });
        }

        return result;
    });

    /// <summary>The sessions query for the server's version: wait events (9.6), blocking pids (9.6) and backend types (10) where it has them.</summary>
    internal static string SessionsSql(Dude.Sdk.Servers.ServerProfile server)
    {
        var wait = server.Supports("wait-events") ? "a.wait_event_type || ': ' || a.wait_event" : "CASE WHEN a.waiting THEN 'Lock' END";
        var (pid, state, query) = ActivityColumns(server);
        var blocked = server.Supports("blocking-pids") ? "pg_blocking_pids(a.pid)" : "'{}'::int[]";
        var clients = server.Supports("backend-type") ? "a.backend_type = 'client backend'" : "true";
        return $"SELECT {pid}, a.usename, a.datname, a.client_addr::text, a.application_name, {state}, {query}, a.query_start, a.xact_start, a.backend_start, " +
            $"{wait}, {blocked}, {pid} = pg_backend_pid() FROM pg_stat_activity a WHERE {clients} ORDER BY a.backend_start";
    }

    public Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerLock>>(async () =>
    {
        var (pid, _, query) = ActivityColumns(Server);
        var sql =
            $"SELECT l.pid, l.locktype, l.mode, l.granted, CASE WHEN c.oid IS NOT NULL THEN n.nspname || '.' || c.relname END, d.datname, {query} " +
            $"FROM pg_locks l LEFT JOIN pg_class c ON c.oid = l.relation LEFT JOIN pg_namespace n ON n.oid = c.relnamespace " +
            $"LEFT JOIN pg_database d ON d.oid = l.database LEFT JOIN pg_stat_activity a ON {pid} = l.pid " +
            $"WHERE l.pid IS NOT NULL AND l.pid <> pg_backend_pid() ORDER BY l.granted, l.pid";
        var result = new List<ServerLock>();
        foreach (var r in await QueryAsync(sql, cancellationToken).ConfigureAwait(false))
        {
            result.Add(new ServerLock(Text(r[0]), (string)r[1]!, (string)r[2]!, (bool)r[3]!) { Relation = r[4] as string, Database = r[5] as string, Query = r[6] as string });
        }

        return result;
    });

    public Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default) => LockedAsync<IReadOnlyList<ServerMetric>>(async () =>
    {
        var metrics = new List<ServerMetric>();
        var stats = (await QueryAsync(DatabaseStatsSql(Server), cancellationToken).ConfigureAwait(false))[0];
        double D(object? value) => Convert.ToDouble(value, CultureInfo.InvariantCulture);
        metrics.Add(new ServerMetric("Connections to this database", D(stats[0])) { Group = "Connections" });
        metrics.Add(new ServerMetric("Commits", D(stats[1])) { Group = "Transactions" });
        metrics.Add(new ServerMetric("Rollbacks", D(stats[2])) { Group = "Transactions" });
        metrics.Add(new ServerMetric("Cache hit ratio", CacheHitRatio(D(stats[3]), D(stats[4])), "%") { Group = "I/O" });
        metrics.Add(new ServerMetric("Blocks read from disk", D(stats[3])) { Group = "I/O" });
        metrics.Add(new ServerMetric("Rows returned", D(stats[5])) { Group = "Rows" });
        metrics.Add(new ServerMetric("Rows fetched", D(stats[6])) { Group = "Rows" });
        metrics.Add(new ServerMetric("Rows inserted", D(stats[7])) { Group = "Rows" });
        metrics.Add(new ServerMetric("Rows updated", D(stats[8])) { Group = "Rows" });
        metrics.Add(new ServerMetric("Rows deleted", D(stats[9])) { Group = "Rows" });
        metrics.Add(new ServerMetric("Deadlocks", D(stats[10])) { Group = "Transactions" });
        metrics.Add(new ServerMetric("Temporary file bytes", D(stats[11]), "B") { Group = "I/O" });
        metrics.Add(new ServerMetric("Database size", D(stats[12]), "B") { Group = "Storage" });

        var (_, state, _) = ActivityColumns(Server);
        var server = (await QueryAsync(
            "SELECT (SELECT count(*) FROM pg_stat_activity), current_setting('max_connections')::int, " +
            "extract(epoch FROM now() - pg_postmaster_start_time()), " +
            $"(SELECT count(*) FROM pg_stat_activity a WHERE {state} = 'active'), (SELECT count(*) FROM pg_stat_activity a WHERE {state} LIKE 'idle in transaction%'), " +
            "(SELECT count(*) FROM pg_locks WHERE NOT granted), " +
            "coalesce((SELECT extract(epoch FROM max(now() - xact_start)) FROM pg_stat_activity WHERE xact_start IS NOT NULL), 0)",
            cancellationToken).ConfigureAwait(false))[0];
        metrics.Add(new ServerMetric("Server connections", D(server[0])) { Group = "Connections" });
        metrics.Add(new ServerMetric("Max connections", D(server[1])) { Group = "Connections" });
        metrics.Add(new ServerMetric("Active sessions", D(server[3])) { Group = "Connections" });
        metrics.Add(new ServerMetric("Idle in transaction", D(server[4])) { Group = "Connections" });
        metrics.Add(new ServerMetric("Waiting locks", D(server[5])) { Group = "Locks" });
        metrics.Add(new ServerMetric("Longest transaction", Math.Round(D(server[6]), 1), "s") { Group = "Transactions" });
        metrics.Add(new ServerMetric("Uptime", Math.Round(D(server[2])), "s") { Group = "Server" });
        return metrics;
    });

    /// <summary>The database's counters; deadlocks and temporary file bytes arrived in 9.2.</summary>
    internal static string DatabaseStatsSql(Dude.Sdk.Servers.ServerProfile server) =>
        "SELECT numbackends, xact_commit, xact_rollback, blks_read, blks_hit, tup_returned, tup_fetched, tup_inserted, tup_updated, tup_deleted, " +
        $"{(server.AtLeast(9, 2) ? "deadlocks, temp_bytes" : "0, 0")}, pg_database_size(datname) FROM pg_stat_database WHERE datname = current_database()";

    /// <summary>The share of block reads the buffer cache served, in percent; a database that read nothing yet counts as all hits.</summary>
    internal static double CacheHitRatio(double read, double hit) => read + hit == 0 ? 100 : Math.Round(hit * 100 / (read + hit), 2);

    public Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default) => SignalAsync("pg_cancel_backend", sessionId, cancellationToken);

    public Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default) => SignalAsync("pg_terminate_backend", sessionId, cancellationToken);

    private Task<bool> SignalAsync(string function, string sessionId, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        var pid = int.Parse(sessionId, CultureInfo.InvariantCulture);
        return (bool)(await QueryAsync($"SELECT {function}($1)", cancellationToken, pid).ConfigureAwait(false))[0][0]!;
    });

    /// <summary>pg_stat_activity renamed procpid and current_query and added state in 9.2; older servers mark idle sessions in the query text.</summary>
    internal static (string Pid, string State, string Query) ActivityColumns(Dude.Sdk.Servers.ServerProfile server) => server.AtLeast(9, 2)
        ? ("a.pid", "a.state", "a.query")
        : ("a.procpid", "CASE WHEN a.current_query = '<IDLE>' THEN 'idle' WHEN a.current_query LIKE '<IDLE> in transaction%' THEN 'idle in transaction' ELSE 'active' END", "a.current_query");

    internal static DateTimeOffset? Time(object? value) => value switch
    {
        DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
        DateTimeOffset dto => dto,
        _ => null,
    };
}
