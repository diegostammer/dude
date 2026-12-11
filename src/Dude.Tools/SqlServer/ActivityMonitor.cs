using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>A session of the processes pane: who, where, doing what, waiting on what, blocked by whom.</summary>
public sealed record ProcessRow(int Session, string Login, string Database, string State, string Command, string Application)
{
    public long WaitMs { get; init; }

    public string WaitType { get; init; } = string.Empty;

    public string WaitResource { get; init; } = string.Empty;

    /// <summary>The session that blocks this one (0 for none).</summary>
    public int BlockedBy { get; init; }

    /// <summary>The session blocks others and is blocked by none.</summary>
    public bool HeadBlocker { get; init; }

    public long MemoryKb { get; init; }

    public string Host { get; init; } = string.Empty;

    /// <summary>The session runs a request (its live plan can be asked for).</summary>
    public bool Active { get; init; }
}

/// <summary>A wait category of the resource waits pane: over the last interval, since the server started, and the tasks waiting now.</summary>
public sealed record WaitRow(string Category, double WaitMsPerSecond, long RecentWaitMs, long CumulativeWaitMs, long Waiters);

/// <summary>A database file of the data file I/O pane, over the last interval.</summary>
public sealed record FileIoRow(string Database, string File, double ReadMbPerSecond, double WriteMbPerSecond, double ResponseMs);

/// <summary>A cached plan of the recent expensive queries pane, over the last interval.</summary>
public sealed record ExpensiveRow(string Query, string Database, double ExecutionsPerMinute, double CpuMsPerSecond, double PhysicalReadsPerSecond,
    double LogicalWritesPerSecond, double LogicalReadsPerSecond, double AverageDurationMs, long PlanCount, string PlanHandle);

/// <summary>Cumulative counters read at one moment; two of them make the rates the panes show.</summary>
public sealed record ActivitySample(DateTime At, double CpuPercent, long WaitingTasks, long IoBytes, long BatchRequests)
{
    public IReadOnlyDictionary<string, (long Ms, long Waiting)> Waits { get; init; } = new Dictionary<string, (long, long)>();

    public IReadOnlyDictionary<string, (string Database, string File, long Read, long Written, long Stall, long Ios)> Files { get; init; } =
        new Dictionary<string, (string, string, long, long, long, long)>();

    public IReadOnlyDictionary<string, (string Query, string Database, long Executions, long Cpu, long PhysicalReads, long LogicalWrites, long LogicalReads, long Elapsed, long Plans)> Queries { get; init; } =
        new Dictionary<string, (string, string, long, long, long, long, long, long, long)>();
}

/// <summary>
/// Activity Monitor in T-SQL: an overview (processor time, waiting tasks, database I/O, batch requests), processes with
/// their blocking, resource waits by category, data file I/O and recent expensive queries, read from the dynamic
/// management views; rates come from two samples. A process is killed, and a query's cached or live plan read.
/// </summary>
public static class ActivityMonitor
{
    /// <summary>The overview counters: the SQL Server process's CPU from the scheduler monitor, waiting tasks, file bytes, batches.</summary>
    public const string OverviewQuery = """
        SELECT
          COALESCE((SELECT TOP (1) x.record.value('(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]', 'int')
            FROM (SELECT CONVERT(xml, record) AS record, [timestamp] FROM sys.dm_os_ring_buffers
              WHERE ring_buffer_type = N'RING_BUFFER_SCHEDULER_MONITOR' AND record LIKE N'%<SystemHealth>%') x ORDER BY x.[timestamp] DESC), 0),
          (SELECT COUNT(*) FROM sys.dm_os_waiting_tasks t JOIN sys.dm_exec_sessions s ON s.session_id = t.session_id WHERE s.is_user_process = 1),
          (SELECT SUM(num_of_bytes_read + num_of_bytes_written) FROM sys.dm_io_virtual_file_stats(NULL, NULL)),
          (SELECT cntr_value FROM sys.dm_os_performance_counters WHERE counter_name = N'Batch Requests/sec' AND object_name LIKE N'%SQL Statistics%')
        """;

    /// <summary>The user sessions with their request, wait, blocker and memory.</summary>
    public const string ProcessesQuery = """
        SELECT s.session_id, s.login_name, COALESCE(DB_NAME(COALESCE(r.database_id, s.database_id)), N''), COALESCE(t.task_state, r.status, s.status),
          COALESCE(r.command, N''), COALESCE(s.program_name, N''), COALESCE(w.wait_duration_ms, r.wait_time, 0), COALESCE(w.wait_type, r.wait_type, N''),
          COALESCE(w.resource_description, r.wait_resource, N''), COALESCE(r.blocking_session_id, 0),
          CASE WHEN EXISTS (SELECT 1 FROM sys.dm_exec_requests b WHERE b.blocking_session_id = s.session_id)
            AND COALESCE(r.blocking_session_id, 0) = 0 THEN 1 ELSE 0 END,
          s.memory_usage * 8, COALESCE(s.host_name, N''), CASE WHEN r.session_id IS NULL THEN 0 ELSE 1 END
        FROM sys.dm_exec_sessions s
        LEFT JOIN sys.dm_exec_requests r ON r.session_id = s.session_id
        OUTER APPLY (SELECT TOP (1) task_state FROM sys.dm_os_tasks ot WHERE ot.session_id = s.session_id) t
        OUTER APPLY (SELECT TOP (1) wt.wait_duration_ms, wt.wait_type, wt.resource_description FROM sys.dm_os_waiting_tasks wt
          WHERE wt.session_id = s.session_id ORDER BY wt.wait_duration_ms DESC) w
        WHERE s.is_user_process = 1
        ORDER BY s.session_id
        """;

    /// <summary>Wait statistics with the tasks waiting now, without the waits of idle background work.</summary>
    public const string WaitsQuery = """
        SELECT s.wait_type, s.wait_time_ms, (SELECT COUNT(*) FROM sys.dm_os_waiting_tasks t WHERE t.wait_type = s.wait_type) FROM sys.dm_os_wait_stats s
        WHERE s.wait_type NOT IN (N'BROKER_EVENTHANDLER', N'BROKER_RECEIVE_WAITFOR', N'BROKER_TASK_STOP', N'BROKER_TO_FLUSH',
          N'BROKER_TRANSMITTER', N'CHECKPOINT_QUEUE', N'CLR_AUTO_EVENT', N'CLR_MANUAL_EVENT', N'DIRTY_PAGE_POLL', N'DISPATCHER_QUEUE_SEMAPHORE',
          N'FT_IFTS_SCHEDULER_IDLE_WAIT', N'HADR_FILESTREAM_IOMGR_IOCOMPLETION', N'LAZYWRITER_SLEEP', N'LOGMGR_QUEUE', N'ONDEMAND_TASK_QUEUE',
          N'REQUEST_FOR_DEADLOCK_SEARCH', N'RESOURCE_QUEUE', N'SLEEP_TASK', N'SLEEP_SYSTEMTASK', N'SP_SERVER_DIAGNOSTICS_SLEEP',
          N'SQLTRACE_BUFFER_FLUSH', N'SQLTRACE_INCREMENTAL_FLUSH_SLEEP', N'WAITFOR', N'XE_DISPATCHER_WAIT', N'XE_TIMER_EVENT',
          N'XE_DISPATCHER_JOIN', N'QDS_PERSIST_TASK_MAIN_LOOP_SLEEP', N'QDS_ASYNC_QUEUE', N'QDS_CLEANUP_STALE_QUERIES_TASK_MAIN_LOOP_SLEEP',
          N'SOS_WORK_DISPATCHER', N'PWAIT_EXTENSIBILITY_CLEANUP_TASK', N'SLEEP_DBSTARTUP', N'SLEEP_DCOMSTARTUP', N'SLEEP_MASTERDBREADY',
          N'SLEEP_MASTERMDREADY', N'SLEEP_MASTERUPGRADED', N'SLEEP_MSDBSTARTUP', N'SLEEP_TEMPDBSTARTUP', N'SNI_HTTP_ACCEPT',
          N'HADR_WORK_QUEUE', N'HADR_TIMER_TASK', N'HADR_CLUSAPI_CALL', N'PARALLEL_REDO_DRAIN_WORKER', N'PARALLEL_REDO_LOG_CACHE',
          N'PARALLEL_REDO_TRAN_LIST', N'PARALLEL_REDO_WORKER_SYNC', N'PARALLEL_REDO_WORKER_WAIT_WORK', N'PREEMPTIVE_OS_FLUSHFILEBUFFERS',
          N'PREEMPTIVE_XE_GETTARGETSTATE', N'CXCONSUMER', N'VDI_CLIENT_OTHER', N'SOS_WORKER_MIGRATION', N'PVS_PREALLOCATE')
        """;

    /// <summary>Bytes, stalls and I/Os of every database file.</summary>
    public const string FilesQuery = """
        SELECT CONCAT(f.database_id, N':', f.file_id), DB_NAME(f.database_id), m.physical_name, f.num_of_bytes_read, f.num_of_bytes_written,
          f.io_stall, f.num_of_reads + f.num_of_writes
        FROM sys.dm_io_virtual_file_stats(NULL, NULL) f
        JOIN sys.master_files m ON m.database_id = f.database_id AND m.file_id = f.file_id
        """;

    /// <summary>The cached plans that used the most processor time, with their totals.</summary>
    public const string QueriesQuery = """
        SELECT TOP (50) CONVERT(nvarchar(130), q.plan_handle, 1),
          SUBSTRING(t.text, q.statement_start_offset / 2 + 1, (CASE q.statement_end_offset WHEN -1 THEN DATALENGTH(t.text) ELSE q.statement_end_offset END - q.statement_start_offset) / 2 + 1),
          COALESCE(DB_NAME(t.dbid), N''), q.execution_count, q.total_worker_time / 1000, q.total_physical_reads, q.total_logical_writes,
          q.total_logical_reads, q.total_elapsed_time / 1000,
          (SELECT COUNT(*) FROM sys.dm_exec_query_stats p WHERE p.query_hash = q.query_hash)
        FROM sys.dm_exec_query_stats q
        CROSS APPLY sys.dm_exec_sql_text(q.plan_handle) t
        ORDER BY q.total_worker_time DESC
        """;

    /// <summary>The cached plan of a plan handle (0x… as the queries pane shows it).</summary>
    public static string PlanQuery(string planHandle) =>
        $"SELECT query_plan FROM sys.dm_exec_query_plan({Handle(planHandle)})";

    /// <summary>
    /// The live plan of what a session runs now, with its per-operator counts so far (lightweight profiling, on by default
    /// from SQL Server 2019), or else the plan the request runs.
    /// </summary>
    public static string LivePlanQuery(int session) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT COALESCE((SELECT TOP (1) CONVERT(nvarchar(max), query_plan) FROM sys.dm_exec_query_statistics_xml({session})),
          (SELECT TOP (1) p.query_plan FROM sys.dm_exec_requests r CROSS APPLY sys.dm_exec_text_query_plan(r.plan_handle, r.statement_start_offset, r.statement_end_offset) p
           WHERE r.session_id = {session}))
        """);

    public static string Kill(int session) => string.Create(CultureInfo.InvariantCulture, $"KILL {session}");

    private static string Handle(string planHandle) =>
        planHandle.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && planHandle.Length > 2 && planHandle[2..].All(char.IsAsciiHexDigit)
            ? planHandle
            : throw new ArgumentException("A plan handle is 0x followed by hexadecimal digits.", nameof(planHandle));

    public static ProcessRow Process(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new ProcessRow((int)TSql.Number(r[0])!.Value, TSql.Text(r[1]) ?? string.Empty, TSql.Text(r[2]) ?? string.Empty, TSql.Text(r[3]) ?? string.Empty,
            TSql.Text(r[4]) ?? string.Empty, TSql.Text(r[5]) ?? string.Empty)
        {
            WaitMs = TSql.Number(r[6]) ?? 0,
            WaitType = TSql.Text(r[7]) ?? string.Empty,
            WaitResource = TSql.Text(r[8]) ?? string.Empty,
            BlockedBy = (int)(TSql.Number(r[9]) ?? 0),
            HeadBlocker = TSql.Flag(r[10]),
            MemoryKb = TSql.Number(r[11]) ?? 0,
            Host = TSql.Text(r[12]) ?? string.Empty,
            Active = TSql.Flag(r[13]),
        };
    }

    /// <summary>A sample from the overview row and the rows of the waits, files and queries queries.</summary>
    public static ActivitySample Sample(DateTime at, object?[] overview, IEnumerable<object?[]> waits, IEnumerable<object?[]> files, IEnumerable<object?[]> queries)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return new ActivitySample(at, TSql.Number(overview[0]) ?? 0, TSql.Number(overview[1]) ?? 0, TSql.Number(overview[2]) ?? 0, TSql.Number(overview[3]) ?? 0)
        {
            Waits = waits.GroupBy(w => WaitCategory(TSql.Text(w[0])!))
                .ToDictionary(g => g.Key, g => (g.Sum(w => TSql.Number(w[1]) ?? 0), g.Sum(w => TSql.Number(w[2]) ?? 0))),
            Files = files.ToDictionary(f => TSql.Text(f[0])!, f => (TSql.Text(f[1]) ?? string.Empty, TSql.Text(f[2]) ?? string.Empty,
                TSql.Number(f[3]) ?? 0, TSql.Number(f[4]) ?? 0, TSql.Number(f[5]) ?? 0, TSql.Number(f[6]) ?? 0)),
            Queries = queries.GroupBy(q => TSql.Text(q[0])!).ToDictionary(g => g.Key, g =>
            {
                var q = g.First();
                return (TSql.Text(q[1]) ?? string.Empty, TSql.Text(q[2]) ?? string.Empty, TSql.Number(q[3]) ?? 0, TSql.Number(q[4]) ?? 0, TSql.Number(q[5]) ?? 0,
                    TSql.Number(q[6]) ?? 0, TSql.Number(q[7]) ?? 0, TSql.Number(q[8]) ?? 0, TSql.Number(q[9]) ?? 0);
            }),
        };
    }

    private static readonly Dictionary<string, string> Categories = new(StringComparer.Ordinal)
    {
        ["SOS_SCHEDULER_YIELD"] = "Cpu",
        ["THREADPOOL"] = "Cpu",
        ["CXPACKET"] = "Parallelism",
        ["CXSYNC_PORT"] = "Parallelism",
        ["CXSYNC_CONSUMER"] = "Parallelism",
        ["EXCHANGE"] = "Parallelism",
        ["ASYNC_NETWORK_IO"] = "Network",
        ["NET_WAITFOR_PACKET"] = "Network",
        ["WRITELOG"] = "Logging",
        ["LOGBUFFER"] = "Logging",
        ["LOG_RATE_GOVERNOR"] = "Logging",
        ["RESOURCE_SEMAPHORE"] = "Memory",
        ["CMEMTHREAD"] = "Memory",
        ["RESOURCE_SEMAPHORE_QUERY_COMPILE"] = "Memory",
        ["ASYNC_IO_COMPLETION"] = "DiskIo",
        ["IO_COMPLETION"] = "DiskIo",
        ["BACKUPIO"] = "DiskIo",
    };

    private static readonly (string Prefix, string Category)[] Prefixes =
        [("LCK_", "Lock"), ("PAGEIOLATCH_", "BufferIo"), ("PAGELATCH_", "BufferLatch"), ("LATCH_", "Latch"), ("PREEMPTIVE_", "Preemptive"), ("HADR_", "Replication")];

    /// <summary>The category a wait type belongs to, as the resource waits pane groups them (a key: Cpu, Lock, BufferIo…).</summary>
    public static string WaitCategory(string waitType)
    {
        ArgumentNullException.ThrowIfNull(waitType);
        return Categories.TryGetValue(waitType, out var category) ? category
            : Prefixes.FirstOrDefault(p => waitType.StartsWith(p.Prefix, StringComparison.Ordinal)).Category ?? "Other";
    }

    /// <summary>Processor time, waiting tasks, database I/O (MB/s) and batch requests per second between two samples.</summary>
    public static (double Cpu, double WaitingTasks, double IoMbPerSecond, double BatchesPerSecond) Overview(ActivitySample before, ActivitySample now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var seconds = Seconds(before, now);
        return (now.CpuPercent, now.WaitingTasks, Math.Max(0, now.IoBytes - before.IoBytes) / 1048576d / seconds, Math.Max(0, now.BatchRequests - before.BatchRequests) / seconds);
    }

    /// <summary>The wait categories between two samples, the busiest first.</summary>
    public static IReadOnlyList<WaitRow> Waits(ActivitySample before, ActivitySample now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var seconds = Seconds(before, now);
        return [.. now.Waits.Select(w =>
        {
            var recent = Math.Max(0, w.Value.Ms - (before.Waits.TryGetValue(w.Key, out var old) ? old.Ms : 0));
            return new WaitRow(w.Key, recent / seconds, recent, w.Value.Ms, w.Value.Waiting);
        }).OrderByDescending(w => w.RecentWaitMs).ThenByDescending(w => w.CumulativeWaitMs)];
    }

    /// <summary>The database files between two samples, the busiest first.</summary>
    public static IReadOnlyList<FileIoRow> Files(ActivitySample before, ActivitySample now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var seconds = Seconds(before, now);
        return [.. now.Files.Select(f =>
        {
            var old = before.Files.TryGetValue(f.Key, out var was) ? was : (f.Value.Database, f.Value.File, f.Value.Read, f.Value.Written, f.Value.Stall, f.Value.Ios);
            var ios = f.Value.Ios - old.Ios;
            return new FileIoRow(f.Value.Database, f.Value.File, (f.Value.Read - old.Read) / 1048576d / seconds, (f.Value.Written - old.Written) / 1048576d / seconds,
                ios > 0 ? (f.Value.Stall - old.Stall) / (double)ios : 0);
        }).OrderByDescending(f => f.ReadMbPerSecond + f.WriteMbPerSecond).ThenBy(f => f.Database, StringComparer.Ordinal).ThenBy(f => f.File, StringComparer.Ordinal)];
    }

    /// <summary>The cached plans between two samples (a plan new since the first counts from zero), the most processor time first.</summary>
    public static IReadOnlyList<ExpensiveRow> Queries(ActivitySample before, ActivitySample now)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var seconds = Seconds(before, now);
        return [.. now.Queries.Select(q =>
        {
            var v = q.Value;
            var (executions, cpu, physical, writes, logical) = before.Queries.TryGetValue(q.Key, out var old)
                ? (v.Executions - old.Executions, v.Cpu - old.Cpu, v.PhysicalReads - old.PhysicalReads, v.LogicalWrites - old.LogicalWrites, v.LogicalReads - old.LogicalReads)
                : (v.Executions, v.Cpu, v.PhysicalReads, v.LogicalWrites, v.LogicalReads);
            return new ExpensiveRow(v.Query, v.Database, executions * 60 / seconds, cpu / seconds, physical / seconds, writes / seconds, logical / seconds,
                v.Executions > 0 ? v.Elapsed / (double)v.Executions : 0, v.Plans, q.Key);
        }).OrderByDescending(q => q.CpuMsPerSecond).ThenByDescending(q => q.AverageDurationMs)];
    }

    private static double Seconds(ActivitySample before, ActivitySample now) => Math.Max(0.001, (now.At - before.At).TotalSeconds);
}
