using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>A database's Query Store settings (sys.database_query_store_options).</summary>
public sealed class QueryStoreOptions : Observable
{
    private string _mode = "OFF";
    private string _actual = "OFF";
    private string _captureMode = "AUTO";
    private long _maxStorageMb = 1000;
    private long _currentStorageMb;
    private long _staleQueryDays = 30;
    private long _flushSeconds = 900;
    private long _intervalMinutes = 60;
    private long _maxPlansPerQuery = 200;
    private string _sizeCleanup = "AUTO";
    private bool _waitStats = true;

    /// <summary>OFF, READ_ONLY or READ_WRITE: what the store is asked to do.</summary>
    public string Mode { get => _mode; set => Set(ref _mode, value); }

    /// <summary>What it does (READ_ONLY when it ran out of space, ERROR…).</summary>
    public string Actual { get => _actual; set => Set(ref _actual, value); }

    /// <summary>ALL, AUTO, NONE or CUSTOM.</summary>
    public string CaptureMode { get => _captureMode; set => Set(ref _captureMode, value); }

    public long MaxStorageMb { get => _maxStorageMb; set => Set(ref _maxStorageMb, value); }

    public long CurrentStorageMb { get => _currentStorageMb; set => Set(ref _currentStorageMb, value); }

    public long StaleQueryDays { get => _staleQueryDays; set => Set(ref _staleQueryDays, value); }

    public long FlushSeconds { get => _flushSeconds; set => Set(ref _flushSeconds, value); }

    /// <summary>The length of a statistics interval: 1, 5, 10, 15, 30, 60 or 1440 minutes.</summary>
    public long IntervalMinutes { get => _intervalMinutes; set => Set(ref _intervalMinutes, value); }

    public long MaxPlansPerQuery { get => _maxPlansPerQuery; set => Set(ref _maxPlansPerQuery, value); }

    /// <summary>AUTO or OFF.</summary>
    public string SizeCleanup { get => _sizeCleanup; set => Set(ref _sizeCleanup, value); }

    public bool WaitStats { get => _waitStats; set => Set(ref _waitStats, value); }
}

/// <summary>What a Query Store report measures (the stem of the runtime statistics' columns).</summary>
public enum QueryStoreMetric
{
    Duration,
    Cpu,
    LogicalReads,
    LogicalWrites,
    PhysicalReads,
    Memory,
    Rows,
}

/// <summary>A query of a Query Store report and its numbers for the report's metric (times in ms, memory in KB).</summary>
public sealed record QueryStoreRow(long QueryId, string Text, string Object, long Plans, long Executions, double Total, double Average, double Max, double StdDev)
{
    /// <summary>For the regressed queries: the average in the earlier period.</summary>
    public double Before { get; init; }
}

/// <summary>A plan of a query, with its use and whether it is forced.</summary>
public sealed record QueryStorePlan(long PlanId, bool Forced, long Executions, double AverageDurationMs, DateTimeOffset LastRun)
{
    public long ForceFailures { get; init; }

    public string ForceFailureReason { get; init; } = string.Empty;
}

/// <summary>A statistics interval of a query (tracked) or of the whole database (overall).</summary>
public sealed record QueryStoreInterval(DateTimeOffset Start, long PlanId, long Executions, double DurationMs, double CpuMs, double LogicalReads, double PhysicalReads, double MemoryKb);

/// <summary>A wait category over the period.</summary>
public sealed record QueryStoreWait(string Category, double WaitMs, long Queries);

/// <summary>A forced plan and how forcing went.</summary>
public sealed record QueryStoreForced(long QueryId, string Text, long PlanId, long Failures, string FailureReason, DateTimeOffset LastRun);

/// <summary>
/// Query Store in T-SQL: a database's settings read and changed, its data cleared and flushed; the standard reports
/// (regressed, overall consumption, top consumers, forced plans, high variation, waits, a tracked query) over a period;
/// a query's plans, forced and unforced; and its hints (SQL Server 2022).
/// </summary>
public static class QueryStore
{
    public static readonly IReadOnlyList<string> Modes = ["OFF", "READ_ONLY", "READ_WRITE"];

    public static readonly IReadOnlyList<string> CaptureModes = ["ALL", "AUTO", "NONE"];

    public static readonly IReadOnlyList<long> IntervalLengths = [1, 5, 10, 15, 30, 60, 1440];

    public static readonly IReadOnlyList<string> CleanupModes = ["AUTO", "OFF"];

    public const string OptionsQuery = """
        SELECT desired_state_desc, actual_state_desc, query_capture_mode_desc, max_storage_size_mb, current_storage_size_mb, stale_query_threshold_days,
          flush_interval_seconds, interval_length_minutes, max_plans_per_query, size_based_cleanup_mode_desc, wait_stats_capture_mode_desc
        FROM sys.database_query_store_options
        """;

    public static QueryStoreOptions Options(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new QueryStoreOptions
        {
            Mode = TSql.Text(r[0]) ?? "OFF",
            Actual = TSql.Text(r[1]) ?? "OFF",
            CaptureMode = TSql.Text(r[2]) ?? "AUTO",
            MaxStorageMb = TSql.Number(r[3]) ?? 0,
            CurrentStorageMb = TSql.Number(r[4]) ?? 0,
            StaleQueryDays = TSql.Number(r[5]) ?? 0,
            FlushSeconds = TSql.Number(r[6]) ?? 0,
            IntervalMinutes = TSql.Number(r[7]) ?? 0,
            MaxPlansPerQuery = TSql.Number(r[8]) ?? 0,
            SizeCleanup = TSql.Text(r[9]) ?? "AUTO",
            WaitStats = TSql.Text(r[10]) == "ON",
        };
    }

    /// <summary>Turns the store off, or on with every setting.</summary>
    public static string Save(string database, QueryStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var db = TSql.Name(database);
        return options.Mode == "OFF"
            ? $"ALTER DATABASE {db} SET QUERY_STORE = OFF"
            : string.Create(CultureInfo.InvariantCulture, $"""
                ALTER DATABASE {db} SET QUERY_STORE = ON (OPERATION_MODE = {Keyword(options.Mode, Modes)}, QUERY_CAPTURE_MODE = {Keyword(options.CaptureMode, CaptureModes)},
                  MAX_STORAGE_SIZE_MB = {options.MaxStorageMb}, CLEANUP_POLICY = (STALE_QUERY_THRESHOLD_DAYS = {options.StaleQueryDays}),
                  DATA_FLUSH_INTERVAL_SECONDS = {options.FlushSeconds}, INTERVAL_LENGTH_MINUTES = {options.IntervalMinutes},
                  MAX_PLANS_PER_QUERY = {options.MaxPlansPerQuery}, SIZE_BASED_CLEANUP_MODE = {Keyword(options.SizeCleanup, CleanupModes)},
                  WAIT_STATS_CAPTURE_MODE = {(options.WaitStats ? "ON" : "OFF")})
                """);
    }

    private static string Keyword(string value, IReadOnlyList<string> allowed) =>
        allowed.Contains(value) ? value : throw new ArgumentException($"\"{value}\" is not one of {string.Join(", ", allowed)}.", nameof(value));

    /// <summary>Removes everything the store recorded.</summary>
    public static string Clear(string database) => $"ALTER DATABASE {TSql.Name(database)} SET QUERY_STORE CLEAR";

    /// <summary>Writes what the store holds in memory to disk (the reports read the disk).</summary>
    public const string Flush = "EXEC sys.sp_query_store_flush_db";

    private static string Stem(QueryStoreMetric metric) => metric switch
    {
        QueryStoreMetric.Duration => "duration",
        QueryStoreMetric.Cpu => "cpu_time",
        QueryStoreMetric.LogicalReads => "logical_io_reads",
        QueryStoreMetric.LogicalWrites => "logical_io_writes",
        QueryStoreMetric.PhysicalReads => "physical_io_reads",
        QueryStoreMetric.Memory => "query_max_used_memory",
        _ => "rowcount",
    };

    /// <summary>Microseconds become milliseconds; 8 KB pages of memory become KB.</summary>
    private static string Scale(QueryStoreMetric metric) => metric switch
    {
        QueryStoreMetric.Duration or QueryStoreMetric.Cpu => " / 1000.0",
        QueryStoreMetric.Memory => " * 8.0",
        _ => " * 1.0",
    };

    /// <summary>
    /// The filter of a replica's statistics (a replica group of sys.query_store_replicas); none for all replicas. The
    /// column is compared as an expression: SQL Server 2022 lets the wait statistics not yet flushed to disk through a
    /// plain replica_group_id = n whatever their replica.
    /// </summary>
    private static string OnReplica(long? replica, string alias) => replica is { } id ? string.Create(CultureInfo.InvariantCulture, $" AND {alias}.replica_group_id + 0 = {id}") : string.Empty;

    /// <summary>
    /// The replica roles whose statistics the database's Query Store keeps (SQL Server 2022 and later): the primary, and
    /// readable secondaries once Query Store for secondary replicas is on. SQL Server fills sys.query_store_replicas
    /// late or not at all, so the roles come from the statistics too, named as Microsoft's "Query Store for secondary
    /// replicas" names replica_group_id (1 primary, 2 secondary, 3 geo secondary, 4 geo HA secondary, else a named
    /// replica); replica_name is only set for Azure SQL Hyperscale named replicas.
    /// </summary>
    public const string ReplicasQuery = """
        IF COL_LENGTH(N'sys.query_store_runtime_stats', N'replica_group_id') IS NULL
          SELECT CAST(NULL AS bigint), CAST(NULL AS varchar(30)) WHERE 1 = 0;
        ELSE
          EXEC (N'WITH g AS (SELECT replica_group_id, replica_name FROM sys.query_store_replicas
              UNION SELECT DISTINCT replica_group_id, NULL FROM sys.query_store_runtime_stats)
            SELECT replica_group_id, MAX(COALESCE(replica_name, CASE replica_group_id WHEN 1 THEN ''PRIMARY'' WHEN 2 THEN ''SECONDARY'' WHEN 3 THEN ''GEO SECONDARY''
              WHEN 4 THEN ''GEO HA SECONDARY'' ELSE CONCAT(''NAMED REPLICA '', replica_group_id) END))
            FROM g GROUP BY replica_group_id ORDER BY replica_group_id');
        """;

    private static string Since(DateTimeOffset from) => $"'{from.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}'";

    /// <summary>The per-query numbers of a metric over the intervals that end after <paramref name="from"/> (and start before <paramref name="to"/>), SQL expressions both.</summary>
    private static string Aggregate(QueryStoreMetric metric, string from, string? to = null, long? replica = null)
    {
        var m = Stem(metric);
        var scale = Scale(metric);
        return $"""
            SELECT p.query_id, COUNT(DISTINCT p.plan_id) AS plans, SUM(rs.count_executions) AS executions,
              SUM(rs.avg_{m} * rs.count_executions){scale} AS total, SUM(rs.avg_{m} * rs.count_executions){scale} / NULLIF(SUM(rs.count_executions), 0) AS average,
              MAX(rs.max_{m}){scale} AS maximum,
              SQRT(ABS(SUM((SQUARE(rs.stdev_{m}) + SQUARE(rs.avg_{m})) * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0)
                - SQUARE(SUM(rs.avg_{m} * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0)))){scale} AS deviation
            FROM sys.query_store_runtime_stats rs
            JOIN sys.query_store_runtime_stats_interval i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
            JOIN sys.query_store_plan p ON p.plan_id = rs.plan_id
            WHERE i.end_time > {from}{(to is { } end ? $" AND i.start_time < {end}" : string.Empty)}{OnReplica(replica, "rs")}
            GROUP BY p.query_id
            """;
    }

    private const string QueryColumns = "a.query_id, t.query_sql_text, COALESCE(OBJECT_SCHEMA_NAME(q.object_id) + N'.' + OBJECT_NAME(q.object_id), N''), a.plans, a.executions, a.total, a.average, a.maximum, a.deviation";

    private const string QueryJoins = """
        JOIN sys.query_store_query q ON q.query_id = a.query_id
        JOIN sys.query_store_query_text t ON t.query_text_id = q.query_text_id
        """;

    /// <summary>The queries that used the most of a metric since <paramref name="from"/>.</summary>
    public static string TopQuery(QueryStoreMetric metric, DateTimeOffset from, int top = 25, long? replica = null) => string.Create(CultureInfo.InvariantCulture, $"""
        WITH a AS ({Aggregate(metric, Since(from), replica: replica)})
        SELECT TOP ({top}) {QueryColumns}
        FROM a {QueryJoins}
        ORDER BY a.total DESC, a.query_id
        """);

    /// <summary>The queries whose numbers vary the most since <paramref name="from"/> (standard deviation over every execution, across intervals and plans).</summary>
    public static string VariationQuery(QueryStoreMetric metric, DateTimeOffset from, int top = 25, long? replica = null) => string.Create(CultureInfo.InvariantCulture, $"""
        WITH a AS ({Aggregate(metric, Since(from), replica: replica)})
        SELECT TOP ({top}) {QueryColumns}
        FROM a {QueryJoins}
        WHERE a.deviation > 0
        ORDER BY a.deviation DESC, a.query_id
        """);

    /// <summary>The queries whose average in the latest statistics interval is above their average earlier in the period since <paramref name="from"/>.</summary>
    public static string RegressedQuery(QueryStoreMetric metric, DateTimeOffset from, int top = 25, long? replica = null) => string.Create(CultureInfo.InvariantCulture, $"""
        DECLARE @recent datetimeoffset = (SELECT MAX(start_time) FROM sys.query_store_runtime_stats_interval);
        WITH a AS ({Aggregate(metric, "@recent", replica: replica)}), b AS ({Aggregate(metric, Since(from), "@recent", replica)})
        SELECT TOP ({top}) {QueryColumns}, b.average
        FROM a JOIN b ON b.query_id = a.query_id {QueryJoins}
        WHERE a.average > b.average
        ORDER BY a.average - b.average DESC, a.query_id
        """);

    public static QueryStoreRow Row(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new QueryStoreRow(TSql.Number(r[0]) ?? 0, TSql.Text(r[1]) ?? string.Empty, TSql.Text(r[2]) ?? string.Empty, TSql.Number(r[3]) ?? 0, TSql.Number(r[4]) ?? 0,
            Real(r[5]), Real(r[6]), Real(r[7]), Real(r[8]))
        {
            Before = r.Length > 9 ? Real(r[9]) : 0,
        };
    }

    private static double Real(object? value) => value is null or DBNull ? 0 : Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static DateTimeOffset? Time(object? value) => value switch
    {
        DateTimeOffset offset => offset,
        DateTime time => new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
        _ => null,
    };

    /// <summary>The whole database per interval since <paramref name="from"/>.</summary>
    public static string OverallQuery(DateTimeOffset from, long? replica = null) => $"""
        SELECT i.start_time, COUNT(DISTINCT rs.plan_id), SUM(rs.count_executions), SUM(rs.avg_duration * rs.count_executions) / 1000.0,
          SUM(rs.avg_cpu_time * rs.count_executions) / 1000.0, SUM(rs.avg_logical_io_reads * rs.count_executions), SUM(rs.avg_physical_io_reads * rs.count_executions),
          SUM(rs.avg_query_max_used_memory * rs.count_executions) * 8.0
        FROM sys.query_store_runtime_stats rs
        JOIN sys.query_store_runtime_stats_interval i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
        WHERE i.end_time > {Since(from)}{OnReplica(replica, "rs")}
        GROUP BY i.start_time
        ORDER BY i.start_time
        """;

    /// <summary>A query per interval and plan since <paramref name="from"/>.</summary>
    public static string TrackedQuery(long queryId, DateTimeOffset from, long? replica = null) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT i.start_time, rs.plan_id, SUM(rs.count_executions), SUM(rs.avg_duration * rs.count_executions) / 1000.0 / NULLIF(SUM(rs.count_executions), 0),
          SUM(rs.avg_cpu_time * rs.count_executions) / 1000.0 / NULLIF(SUM(rs.count_executions), 0),
          SUM(rs.avg_logical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0),
          SUM(rs.avg_physical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0),
          SUM(rs.avg_query_max_used_memory * rs.count_executions) * 8.0 / NULLIF(SUM(rs.count_executions), 0)
        FROM sys.query_store_runtime_stats rs
        JOIN sys.query_store_runtime_stats_interval i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
        JOIN sys.query_store_plan p ON p.plan_id = rs.plan_id
        WHERE p.query_id = {queryId} AND i.end_time > {Since(from)}{OnReplica(replica, "rs")}
        GROUP BY i.start_time, rs.plan_id
        ORDER BY i.start_time, rs.plan_id
        """);

    /// <summary>An interval row of the overall or tracked query (the overall one counts plans where the tracked one names its plan).</summary>
    public static QueryStoreInterval Interval(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new QueryStoreInterval(Time(r[0]) ?? default, TSql.Number(r[1]) ?? 0, TSql.Number(r[2]) ?? 0, Real(r[3]), Real(r[4]), Real(r[5]), Real(r[6]), Real(r[7]));
    }

    /// <summary>The wait categories of the queries since <paramref name="from"/> (SQL Server 2017 and later).</summary>
    public static string WaitsQuery(DateTimeOffset from, long? replica = null) => $"""
        SELECT w.wait_category_desc, SUM(w.total_query_wait_time_ms), COUNT(DISTINCT p.query_id)
        FROM sys.query_store_wait_stats w
        JOIN sys.query_store_runtime_stats_interval i ON i.runtime_stats_interval_id = w.runtime_stats_interval_id
        JOIN sys.query_store_plan p ON p.plan_id = w.plan_id
        WHERE i.end_time > {Since(from)}{OnReplica(replica, "w")}
        GROUP BY w.wait_category_desc
        ORDER BY 2 DESC, 1
        """;

    public static QueryStoreWait Wait(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new QueryStoreWait(TSql.Text(r[0]) ?? string.Empty, Real(r[1]), TSql.Number(r[2]) ?? 0);
    }

    /// <summary>The plans forced on their queries.</summary>
    public const string ForcedQuery = """
        SELECT p.query_id, t.query_sql_text, p.plan_id, p.force_failure_count, COALESCE(NULLIF(p.last_force_failure_reason_desc, N'NONE'), N''), p.last_execution_time
        FROM sys.query_store_plan p
        JOIN sys.query_store_query q ON q.query_id = p.query_id
        JOIN sys.query_store_query_text t ON t.query_text_id = q.query_text_id
        WHERE p.is_forced_plan = 1
        ORDER BY p.query_id, p.plan_id
        """;

    public static QueryStoreForced Forced(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new QueryStoreForced(TSql.Number(r[0]) ?? 0, TSql.Text(r[1]) ?? string.Empty, TSql.Number(r[2]) ?? 0, TSql.Number(r[3]) ?? 0, TSql.Text(r[4]) ?? string.Empty, Time(r[5]) ?? default);
    }

    /// <summary>The plans of a query with their executions and average duration.</summary>
    public static string PlansQuery(long queryId) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT p.plan_id, p.is_forced_plan, COALESCE(SUM(rs.count_executions), 0), COALESCE(SUM(rs.avg_duration * rs.count_executions) / 1000.0 / NULLIF(SUM(rs.count_executions), 0), 0),
          p.last_execution_time, p.force_failure_count, COALESCE(NULLIF(p.last_force_failure_reason_desc, N'NONE'), N'')
        FROM sys.query_store_plan p
        LEFT JOIN sys.query_store_runtime_stats rs ON rs.plan_id = p.plan_id
        WHERE p.query_id = {queryId}
        GROUP BY p.plan_id, p.is_forced_plan, p.last_execution_time, p.force_failure_count, p.last_force_failure_reason_desc
        ORDER BY p.plan_id
        """);

    public static QueryStorePlan Plan(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new QueryStorePlan(TSql.Number(r[0]) ?? 0, TSql.Flag(r[1]), TSql.Number(r[2]) ?? 0, Real(r[3]), Time(r[4]) ?? default)
        {
            ForceFailures = TSql.Number(r[5]) ?? 0,
            ForceFailureReason = TSql.Text(r[6]) ?? string.Empty,
        };
    }

    /// <summary>The showplan XML of a plan.</summary>
    public static string PlanXmlQuery(long planId) => string.Create(CultureInfo.InvariantCulture, $"SELECT query_plan FROM sys.query_store_plan WHERE plan_id = {planId}");

    public static string Force(long queryId, long planId) =>
        string.Create(CultureInfo.InvariantCulture, $"EXEC sys.sp_query_store_force_plan @query_id = {queryId}, @plan_id = {planId}");

    public static string Unforce(long queryId, long planId) =>
        string.Create(CultureInfo.InvariantCulture, $"EXEC sys.sp_query_store_unforce_plan @query_id = {queryId}, @plan_id = {planId}");

    /// <summary>The hints Query Store adds to a query (SQL Server 2022 and later).</summary>
    public static string HintsQuery(long queryId) =>
        string.Create(CultureInfo.InvariantCulture, $"SELECT query_hint_text FROM sys.query_store_query_hints WHERE query_id = {queryId}");

    /// <summary>Sets a query's hints (OPTION (…), as a query would end with them), or clears them when there are none.</summary>
    public static string SetHints(long queryId, string hints)
    {
        ArgumentNullException.ThrowIfNull(hints);
        return hints.Trim().Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"EXEC sys.sp_query_store_clear_hints @query_id = {queryId}")
            : string.Create(CultureInfo.InvariantCulture, $"EXEC sys.sp_query_store_set_hints @query_id = {queryId}, @query_hints = {TSql.Literal(hints.Trim())}");
    }
}
