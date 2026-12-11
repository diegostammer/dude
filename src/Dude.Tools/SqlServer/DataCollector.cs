using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>The data collector's settings (msdb.dbo.syscollector_config_store).</summary>
public sealed record CollectorConfig(bool Enabled, string? WarehouseServer, string? WarehouseDatabase, string? CacheDirectory, int CacheWindow)
{
    /// <summary>Uploads have somewhere to go.</summary>
    public bool HasWarehouse => WarehouseServer is { Length: > 0 } && WarehouseDatabase is { Length: > 0 };

    public static CollectorConfig From(IEnumerable<object?[]> rows)
    {
        var values = rows.ToDictionary(r => TSql.Text(r[0]) ?? string.Empty, r => TSql.Text(r[1]), StringComparer.Ordinal);
        string? Value(string name) => values.TryGetValue(name, out var value) && value is { Length: > 0 } ? value : null;
        return new CollectorConfig(Value("CollectorEnabled") == "1", Value("MDWInstance"), Value("MDWDatabase"), Value("CacheDirectory"),
            int.TryParse(Value("CacheWindow"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var window) ? window : 1);
    }
}

/// <summary>A collection set: what it collects, whether it runs, cached (0) or not (1), and how long its data is kept.</summary>
public sealed record CollectionSet(int Id, string Name, bool IsRunning, int Mode, int RetentionDays, bool IsSystem, string Description)
{
    public bool IsCached => Mode == 0;
}

/// <summary>
/// The data collector and its management data warehouse (MDW): the warehouse made from the server's own instmdw.sql
/// (sp_syscollector_get_instmdw) and chosen, the collector enabled, collection sets started, stopped, run and uploaded
/// through msdb's sp_syscollector_* procedures, and the warehouse's reports (server activity, disk usage, query
/// statistics) read from its snapshots.* tables.
/// </summary>
public static class DataCollector
{
    public const string ConfigQuery = "SELECT parameter_name, CAST(parameter_value AS nvarchar(4000)) FROM msdb.dbo.syscollector_config_store";

    public const string SetsQuery = """
        SELECT collection_set_id, name, is_running, collection_mode, days_until_expiration, is_system, ISNULL(description, N'')
        FROM msdb.dbo.syscollector_collection_sets ORDER BY name
        """;

    /// <summary>The server's warehouse script, uploaded from its Install folder the first time.</summary>
    public const string ScriptQuery = "EXEC msdb.dbo.sp_syscollector_get_instmdw";

    public const string ServerNameQuery = "SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(256))";

    public const string Enable = "EXEC msdb.dbo.sp_syscollector_enable_collector;";

    public const string Disable = "EXEC msdb.dbo.sp_syscollector_disable_collector;";

    /// <summary>The report windows, in hours: the last hour, day, week and 30 days.</summary>
    public static IReadOnlyList<int> Windows { get; } = [1, 24, 168, 720];

    /// <summary>The latest runs of a collection set (msdb.dbo.syscollector_execution_log); state 0 running, 1 finished, 2 failed, 3 warning.</summary>
    public static string LogQuery(int set) => $"""
        SELECT TOP (50) start_time AS started, finish_time AS finished, status AS state, ISNULL(failure_message, N'') AS message
        FROM msdb.dbo.syscollector_execution_log WHERE collection_set_id = {set} AND ISNULL(parent_log_id, 0) = 0 ORDER BY log_id DESC
        """;

    /// <summary>Whether a database holds a warehouse (its core.snapshots view).</summary>
    public static string IsWarehouseQuery(string database) => $"SELECT CASE WHEN OBJECT_ID({TSql.Literal(database + ".core.snapshots")}) IS NOT NULL THEN 1 ELSE 0 END";

    public static string CreateDatabase(string database) => $"IF DB_ID({TSql.Literal(database)}) IS NULL CREATE DATABASE {TSql.Name(database)};";

    /// <summary>
    /// The batches that make <paramref name="database"/> a warehouse: the server's instmdw.sql run in it, its scripting
    /// variable filled in as Setup fills it ($(TARGETPROCESS), the server's process); SQL Agent tokens are left for Agent.
    /// </summary>
    public static IReadOnlyList<string> Install(string database, string script) =>
        ["USE " + TSql.Name(database), .. TSqlt.Batches(script.Replace("$(TARGETPROCESS)", "sqlservr", StringComparison.Ordinal)), "USE master"];

    /// <summary>Points the collector at a warehouse and sets its cache.</summary>
    public static IReadOnlyList<string> Configure(string server, string database, string? cacheDirectory, int cacheWindow) =>
    [
        $"EXEC msdb.dbo.sp_syscollector_set_warehouse_instance_name @instance_name = {TSql.Literal(server)};",
        $"EXEC msdb.dbo.sp_syscollector_set_warehouse_database_name @database_name = {TSql.Literal(database)};",
        $"EXEC msdb.dbo.sp_syscollector_set_cache_directory @cache_directory = {TSql.Literal(cacheDirectory is { Length: > 0 } ? cacheDirectory : null)};",
        $"EXEC msdb.dbo.sp_syscollector_set_cache_window @cache_window = {cacheWindow.ToString(CultureInfo.InvariantCulture)};",
    ];

    public static string Start(int set) => $"EXEC msdb.dbo.sp_syscollector_start_collection_set @collection_set_id = {set};";

    public static string Stop(int set) => $"EXEC msdb.dbo.sp_syscollector_stop_collection_set @collection_set_id = {set};";

    /// <summary>Collects (and uploads) once now.</summary>
    public static string Run(int set) => $"EXEC msdb.dbo.sp_syscollector_run_collection_set @collection_set_id = {set};";

    /// <summary>Uploads what a running cached set collected.</summary>
    public static string Upload(int set) => $"EXEC msdb.dbo.sp_syscollector_upload_collection_set @collection_set_id = {set};";

    /// <summary>Changes how a set collects (cached 0, non-cached 1) and how long the warehouse keeps its data.</summary>
    public static string Update(int set, int mode, int retentionDays) =>
        $"EXEC msdb.dbo.sp_syscollector_update_collection_set @collection_set_id = {set}, @collection_mode = {mode}, @days_until_expiration = {retentionDays};";

    public static CollectionSet Set(object?[] row) => new(Convert.ToInt32(row[0], CultureInfo.InvariantCulture), TSql.Text(row[1]) ?? string.Empty, TSql.Flag(row[2]),
        Convert.ToInt32(row[3], CultureInfo.InvariantCulture), Convert.ToInt32(row[4], CultureInfo.InvariantCulture), TSql.Flag(row[5]), TSql.Text(row[6]) ?? string.Empty);

    private static string Since(string column, int hours) => $"{column} >= DATEADD(hour, -{hours.ToString(CultureInfo.InvariantCulture)}, SYSDATETIMEOFFSET())";

    /// <summary>Server activity: the waits that grew most in the window (the counters are cumulative).</summary>
    public static string WaitsQuery(string database, int hours) => $"""
        SELECT TOP (25) s.instance_name AS instance, w.wait_type, MAX(w.wait_time_ms) - MIN(w.wait_time_ms) AS wait_ms,
            MAX(w.signal_wait_time_ms) - MIN(w.signal_wait_time_ms) AS signal_wait_ms, MAX(w.waiting_tasks_count) - MIN(w.waiting_tasks_count) AS waiting_tasks
        FROM {TSql.Name(database)}.snapshots.os_wait_stats w JOIN {TSql.Name(database)}.core.snapshots s ON s.snapshot_id = w.snapshot_id
        WHERE {Since("w.collection_time", hours)}
        GROUP BY s.instance_name, w.wait_type HAVING MAX(w.wait_time_ms) - MIN(w.wait_time_ms) > 0
        ORDER BY wait_ms DESC
        """;

    /// <summary>Server activity: the performance counters' average and peak in the window.</summary>
    public static string CountersQuery(string database, int hours) => $"""
        SELECT s.instance_name AS instance, i.path AS counter, CAST(AVG(v.formatted_value) AS decimal(18, 2)) AS average, CAST(MAX(v.formatted_value) AS decimal(18, 2)) AS maximum
        FROM {TSql.Name(database)}.snapshots.performance_counter_values v
        JOIN {TSql.Name(database)}.snapshots.performance_counter_instances i ON i.performance_counter_id = v.performance_counter_instance_id
        JOIN {TSql.Name(database)}.core.snapshots s ON s.snapshot_id = v.snapshot_id
        WHERE {Since("v.collection_time", hours)}
        GROUP BY s.instance_name, i.path ORDER BY s.instance_name, i.path
        """;

    /// <summary>Disk usage: each database's latest size in the window (pages of 8 KB) and how much it grew since the window began.</summary>
    public static string DiskQuery(string database, int hours) => $"""
        WITH d AS (
            SELECT s.instance_name, u.database_name, u.dbsize * 8 / 1024.0 AS data_mb, u.logsize * 8 / 1024.0 AS log_mb, u.usedpages * 8 / 1024.0 AS used_mb,
                ROW_NUMBER() OVER (PARTITION BY s.instance_name, u.database_name ORDER BY u.collection_time DESC) AS newest,
                ROW_NUMBER() OVER (PARTITION BY s.instance_name, u.database_name ORDER BY u.collection_time) AS oldest
            FROM {TSql.Name(database)}.snapshots.disk_usage u JOIN {TSql.Name(database)}.core.snapshots s ON s.snapshot_id = u.snapshot_id
            WHERE {Since("u.collection_time", hours)})
        SELECT n.instance_name AS instance, n.database_name AS [database], CAST(n.data_mb AS decimal(18, 2)) AS data_mb, CAST(n.log_mb AS decimal(18, 2)) AS log_mb,
            CAST(n.used_mb AS decimal(18, 2)) AS used_mb, CAST(n.data_mb + n.log_mb - o.data_mb - o.log_mb AS decimal(18, 2)) AS growth_mb
        FROM d n JOIN d o ON o.instance_name = n.instance_name AND o.database_name = n.database_name AND o.oldest = 1
        WHERE n.newest = 1 ORDER BY n.instance_name, n.database_name
        """;

    /// <summary>Query statistics: the statements that used the most CPU in the window, with their text.</summary>
    public static string QueriesQuery(string database, int hours) => $"""
        WITH q AS (
            SELECT TOP (25) s.instance_name, s.source_id, q.sql_handle, q.statement_start_offset, q.statement_end_offset,
                SUM(q.snapshot_execution_count) AS executions, SUM(q.snapshot_worker_time) / 1000 AS total_cpu_ms, SUM(q.snapshot_elapsed_time) / 1000 AS total_duration_ms,
                SUM(q.snapshot_logical_reads) AS total_reads, SUM(q.snapshot_physical_reads) AS physical_reads
            FROM {TSql.Name(database)}.snapshots.query_stats q JOIN {TSql.Name(database)}.core.snapshots s ON s.snapshot_id = q.snapshot_id
            WHERE {Since("q.collection_time", hours)}
            GROUP BY s.instance_name, s.source_id, q.sql_handle, q.statement_start_offset, q.statement_end_offset
            ORDER BY total_cpu_ms DESC)
        SELECT q.instance_name AS instance,
            ISNULL(SUBSTRING(t.sql_text, q.statement_start_offset / 2 + 1,
                CASE WHEN q.statement_end_offset = -1 THEN 4000 ELSE (q.statement_end_offset - q.statement_start_offset) / 2 + 1 END), N'') AS query,
            q.executions, q.total_cpu_ms, q.total_duration_ms, q.total_reads, q.physical_reads
        FROM q LEFT JOIN {TSql.Name(database)}.snapshots.notable_query_text t ON t.sql_handle = q.sql_handle AND t.source_id = q.source_id
        ORDER BY q.total_cpu_ms DESC
        """;
}
