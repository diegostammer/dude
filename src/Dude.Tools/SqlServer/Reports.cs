using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;

namespace Dude.Tools.SqlServer;

/// <summary>Where a report runs: on the server, or in a database (its queries run after USE).</summary>
public enum ReportScope
{
    Server,
    Database,
}

/// <summary>A part of a report: a titled query. Its columns are named by keys the app shows translated.</summary>
public sealed record ReportSection(string Key, string Sql);

/// <summary>One of the standard reports (as SSMS offers on a server or a database), or the Performance Dashboard.</summary>
public sealed record StandardReport(string Key, ReportScope Scope, IReadOnlyList<ReportSection> Sections);

/// <summary>A section of a report that ran: its columns and rows, or the error it gave.</summary>
public sealed record ReportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows, string? Error = null);

/// <summary>The standard reports of a SQL Server and its databases, and a report written out as HTML or CSV.</summary>
public static class SqlServerReports
{
    private const string Blocking = """
        SELECT r.session_id AS session, r.blocking_session_id AS blocked_by, r.wait_type, r.wait_time AS wait_ms, DB_NAME(r.database_id) AS [database],
          LEFT(t.text, 4000) AS query
        FROM sys.dm_exec_requests r OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) t
        WHERE r.blocking_session_id <> 0
        ORDER BY r.wait_time DESC
        """;

    private const string TopCpu = """
        SELECT TOP (25) LEFT(t.text, 4000) AS query, s.execution_count AS executions,
          s.total_worker_time / s.execution_count / 1000 AS avg_cpu_ms, s.total_worker_time / 1000 AS total_cpu_ms,
          s.total_logical_reads / s.execution_count AS avg_reads
        FROM sys.dm_exec_query_stats s CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t
        ORDER BY s.total_worker_time / s.execution_count DESC
        """;

    /// <summary>The standard reports: the server's, the Performance Dashboard, then a database's.</summary>
    public static readonly IReadOnlyList<StandardReport> Standard =
    [
        new("dashboard", ReportScope.Server,
        [
            new("server", """
                SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ProductVersion')) AS version, CONVERT(nvarchar(128), SERVERPROPERTY('Edition')) AS edition,
                  i.sqlserver_start_time AS started, i.cpu_count AS cpus, i.physical_memory_kb / 1024 AS memory_mb
                FROM sys.dm_os_sys_info i
                """),
            new("databases", """
                SELECT d.name AS [database], d.state_desc AS state, d.recovery_model_desc AS recovery,
                  CONVERT(decimal(18, 2), SUM(f.size) * 8 / 1024.0) AS size_mb
                FROM sys.databases d JOIN sys.master_files f ON f.database_id = d.database_id
                GROUP BY d.name, d.state_desc, d.recovery_model_desc
                ORDER BY d.name
                """),
        ]),
        new("memory", ReportScope.Server,
        [
            new("clerks", """
                SELECT TOP (20) type, CONVERT(decimal(18, 2), SUM(pages_kb) / 1024.0) AS memory_mb
                FROM sys.dm_os_memory_clerks GROUP BY type ORDER BY SUM(pages_kb) DESC
                """),
        ]),
        new("blocking", ReportScope.Server, [new("blocking", Blocking)]),
        new("top-cpu", ReportScope.Server, [new("queries", TopCpu)]),
        new("top-io", ReportScope.Server,
        [
            new("queries", """
                SELECT TOP (25) LEFT(t.text, 4000) AS query, s.execution_count AS executions, s.total_logical_reads AS total_reads,
                  s.total_logical_writes AS total_writes, s.total_logical_reads / s.execution_count AS avg_reads
                FROM sys.dm_exec_query_stats s CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t
                ORDER BY s.total_logical_reads + s.total_logical_writes DESC
                """),
        ]),
        new("schema-changes", ReportScope.Server,
        [
            new("changes", """
                DECLARE @path nvarchar(260) = (SELECT path FROM sys.traces WHERE is_default = 1);
                IF @path IS NULL
                  SELECT CAST(NULL AS datetime) AS time, CAST(NULL AS sysname) AS [database], CAST(NULL AS sysname) AS object, CAST(NULL AS sysname) AS event,
                    CAST(NULL AS sysname) AS login WHERE 1 = 0;
                ELSE
                  SELECT TOP (200) t.StartTime AS time, t.DatabaseName AS [database], t.ObjectName AS object, e.name AS event, t.LoginName AS login
                  FROM sys.fn_trace_gettable(@path, DEFAULT) t JOIN sys.trace_events e ON e.trace_event_id = t.EventClass
                  WHERE t.EventClass IN (46, 47, 164) AND t.ObjectType <> 21587 AND t.DatabaseName <> N'tempdb'
                  ORDER BY t.StartTime DESC;
                """),
        ]),
        new("logins", ReportScope.Server,
        [
            new("logins", """
                SELECT login_name AS login, COUNT(*) AS sessions, SUM(cpu_time) AS total_cpu_ms, SUM(logical_reads) AS total_reads
                FROM sys.dm_exec_sessions WHERE is_user_process = 1 GROUP BY login_name ORDER BY COUNT(*) DESC, login_name
                """),
        ]),
        new("performance", ReportScope.Server,
        [
            new("cpu", """
                DECLARE @now bigint = (SELECT ms_ticks FROM sys.dm_os_sys_info);
                SELECT TOP (30) DATEADD(ms, -1 * (@now - [timestamp]), GETDATE()) AS time,
                  record.value('(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]', 'int') AS sql_cpu,
                  100 - record.value('(./Record/SchedulerMonitorEvent/SystemHealth/SystemIdle)[1]', 'int')
                    - record.value('(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]', 'int') AS other_cpu
                FROM (SELECT [timestamp], CONVERT(xml, record) AS record FROM sys.dm_os_ring_buffers
                      WHERE ring_buffer_type = N'RING_BUFFER_SCHEDULER_MONITOR' AND record LIKE N'%<SystemHealth>%') r
                ORDER BY [timestamp] DESC
                """),
            new("waits", """
                SELECT TOP (15) wait_type, waiting_tasks_count AS waiting_tasks, wait_time_ms AS wait_ms
                FROM sys.dm_os_wait_stats
                WHERE wait_time_ms > 0 AND wait_type NOT LIKE N'SLEEP%' AND wait_type NOT LIKE N'%QUEUE%' AND wait_type NOT LIKE N'XE%'
                  AND wait_type NOT LIKE N'BROKER%' AND wait_type NOT LIKE N'HADR%' AND wait_type NOT LIKE N'%IDLE%' AND wait_type NOT LIKE N'SOS_WORK_DISPATCHER'
                  AND wait_type NOT IN (N'CHECKPOINT_QUEUE', N'DIRTY_PAGE_POLL', N'SP_SERVER_DIAGNOSTICS_SLEEP', N'WAITFOR', N'PWAIT_EXTENSIBILITY_CLEANUP_TASK')
                ORDER BY wait_time_ms DESC
                """),
            new("io", """
                SELECT TOP (25) DB_NAME(s.database_id) AS [database], f.name AS [file],
                  CONVERT(decimal(18, 2), s.num_of_bytes_read / 1048576.0) AS read_mb, CONVERT(decimal(18, 2), s.num_of_bytes_written / 1048576.0) AS write_mb,
                  s.io_stall_read_ms AS read_stall_ms, s.io_stall_write_ms AS write_stall_ms
                FROM sys.dm_io_virtual_file_stats(NULL, NULL) s JOIN sys.master_files f ON f.database_id = s.database_id AND f.file_id = s.file_id
                ORDER BY s.io_stall_read_ms + s.io_stall_write_ms DESC
                """),
            new("queries", TopCpu),
            new("missing", """
                SELECT TOP (25) d.statement AS [table], d.equality_columns AS equality, d.inequality_columns AS inequality, d.included_columns AS included,
                  CONVERT(decimal(18, 2), g.avg_total_user_cost * g.avg_user_impact * (g.user_seeks + g.user_scans)) AS improvement
                FROM sys.dm_db_missing_index_details d
                JOIN sys.dm_db_missing_index_groups i ON i.index_handle = d.index_handle
                JOIN sys.dm_db_missing_index_group_stats g ON g.group_handle = i.index_group_handle
                ORDER BY improvement DESC
                """),
            new("blocking", Blocking),
        ]),
        new("disk-usage", ReportScope.Database,
        [
            new("files", """
                SELECT name AS [file], type_desc AS type, CONVERT(decimal(18, 2), size * 8 / 1024.0) AS size_mb,
                  CONVERT(decimal(18, 2), FILEPROPERTY(name, 'SpaceUsed') * 8 / 1024.0) AS used_mb
                FROM sys.database_files ORDER BY file_id
                """),
        ]),
        new("tables", ReportScope.Database,
        [
            new("tables", """
                SELECT s.name AS [schema], t.name AS [table], SUM(CASE WHEN p.index_id IN (0, 1) THEN p.row_count ELSE 0 END) AS rows,
                  SUM(p.reserved_page_count) * 8 AS reserved_kb,
                  SUM(CASE WHEN p.index_id IN (0, 1) THEN p.in_row_data_page_count + p.lob_used_page_count + p.row_overflow_used_page_count ELSE 0 END) * 8 AS data_kb,
                  SUM(CASE WHEN p.index_id > 1 THEN p.used_page_count ELSE 0 END) * 8 AS index_kb
                FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.dm_db_partition_stats p ON p.object_id = t.object_id
                WHERE t.is_ms_shipped = 0
                GROUP BY s.name, t.name
                ORDER BY SUM(p.reserved_page_count) DESC, s.name, t.name
                """),
        ]),
        new("index-usage", ReportScope.Database,
        [
            new("indexes", """
                SELECT OBJECT_SCHEMA_NAME(i.object_id) + N'.' + OBJECT_NAME(i.object_id) AS [table], COALESCE(i.name, N'HEAP') AS [index],
                  COALESCE(u.user_seeks, 0) AS seeks, COALESCE(u.user_scans, 0) AS scans, COALESCE(u.user_lookups, 0) AS lookups,
                  COALESCE(u.user_updates, 0) AS updates,
                  (SELECT MAX(v) FROM (VALUES (u.last_user_seek), (u.last_user_scan), (u.last_user_lookup), (u.last_user_update)) x(v)) AS last_used
                FROM sys.indexes i
                LEFT JOIN sys.dm_db_index_usage_stats u ON u.database_id = DB_ID() AND u.object_id = i.object_id AND u.index_id = i.index_id
                WHERE OBJECTPROPERTY(i.object_id, 'IsUserTable') = 1
                ORDER BY [table], i.index_id
                """),
        ]),
        new("index-physical", ReportScope.Database,
        [
            new("fragmentation", """
                SELECT OBJECT_SCHEMA_NAME(s.object_id) + N'.' + OBJECT_NAME(s.object_id) AS [table], COALESCE(i.name, N'HEAP') AS [index],
                  s.index_type_desc AS type, CONVERT(decimal(5, 2), s.avg_fragmentation_in_percent) AS fragmentation, s.page_count AS pages
                FROM sys.dm_db_index_physical_stats(DB_ID(), NULL, NULL, NULL, 'LIMITED') s
                JOIN sys.indexes i ON i.object_id = s.object_id AND i.index_id = s.index_id
                WHERE OBJECTPROPERTY(s.object_id, 'IsMsShipped') = 0
                ORDER BY s.avg_fragmentation_in_percent DESC, [table]
                """),
        ]),
        new("backups", ReportScope.Database,
        [
            new("backups", """
                SELECT TOP (100) CASE b.type WHEN 'D' THEN N'FULL' WHEN 'I' THEN N'DIFFERENTIAL' WHEN 'L' THEN N'LOG' ELSE b.type END AS type,
                  b.backup_start_date AS started, b.backup_finish_date AS finished, CONVERT(decimal(18, 2), b.backup_size / 1048576.0) AS size_mb,
                  m.physical_device_name AS [file]
                FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily m ON m.media_set_id = b.media_set_id
                WHERE b.database_name = DB_NAME()
                ORDER BY b.backup_start_date DESC
                """),
        ]),
        new("users", ReportScope.Database,
        [
            new("sessions", """
                SELECT login_name AS login, host_name AS host, program_name AS program, COUNT(*) AS sessions
                FROM sys.dm_exec_sessions WHERE database_id = DB_ID() AND is_user_process = 1
                GROUP BY login_name, host_name, program_name ORDER BY COUNT(*) DESC, login_name
                """),
        ]),
        new("transactions", ReportScope.Database,
        [
            new("transactions", """
                SELECT TOP (25) t.transaction_id AS [transaction], s.session_id AS session, s.login_name AS login, a.transaction_begin_time AS started,
                  DATEDIFF(second, a.transaction_begin_time, GETDATE()) AS duration_s
                FROM sys.dm_tran_database_transactions t
                JOIN sys.dm_tran_active_transactions a ON a.transaction_id = t.transaction_id
                JOIN sys.dm_tran_session_transactions st ON st.transaction_id = t.transaction_id
                JOIN sys.dm_exec_sessions s ON s.session_id = st.session_id
                WHERE t.database_id = DB_ID()
                ORDER BY a.transaction_begin_time
                """),
        ]),
    ];

    /// <summary>A query run in a database.</summary>
    public static string InDatabase(string database, string sql) => $"USE {TSql.Name(database)};\n{sql}";

    /// <summary>A report as a standalone HTML page (to keep, share or print).</summary>
    public static string Html(string title, string subtitle, IEnumerable<ReportTable> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        static string E(string text) => WebUtility.HtmlEncode(text);
        var html = new StringBuilder()
            .Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>").Append(E(title)).Append("</title>\n<style>")
            .Append("body{font-family:system-ui,sans-serif;margin:24px;color:#1f2328}h1{font-size:20px}h2{font-size:16px;margin-top:24px}")
            .Append("table{border-collapse:collapse}th,td{border:1px solid #d0d7de;padding:4px 8px;text-align:left;vertical-align:top}")
            .Append("th{background:#f6f8fa}.muted{color:#656d76}.error{color:#cf222e}")
            .Append("@media (prefers-color-scheme:dark){body{background:#0d1117;color:#e6edf3}th{background:#161b22}th,td{border-color:#30363d}}")
            .Append("</style></head><body>\n<h1>").Append(E(title)).Append("</h1>\n<p class=\"muted\">").Append(E(subtitle)).Append("</p>\n");
        foreach (var table in tables)
        {
            html.Append("<h2>").Append(E(table.Title)).Append("</h2>\n");
            if (table.Error is { } error)
            {
                html.Append("<p class=\"error\">").Append(E(error)).Append("</p>\n");
                continue;
            }

            html.Append("<table><tr>");
            foreach (var column in table.Columns)
            {
                html.Append("<th>").Append(E(column)).Append("</th>");
            }

            html.Append("</tr>\n");
            foreach (var row in table.Rows)
            {
                html.Append("<tr>");
                foreach (var cell in row)
                {
                    html.Append("<td>").Append(E(cell)).Append("</td>");
                }

                html.Append("</tr>\n");
            }

            html.Append("</table>\n");
        }

        return html.Append("</body></html>\n").ToString();
    }

    /// <summary>A report as CSV: each section under a line with its title, sections apart by an empty line.</summary>
    public static string Csv(IEnumerable<ReportTable> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        static string Cell(string v) => v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
        static string Line(IEnumerable<string> cells) => string.Join(',', cells.Select(Cell)) + "\n";
        var csv = new StringBuilder();
        foreach (var table in tables)
        {
            if (csv.Length > 0)
            {
                csv.Append('\n');
            }

            csv.Append(Line([table.Title]));
            if (table.Error is { } error)
            {
                csv.Append(Line([error]));
                continue;
            }

            csv.Append(Line(table.Columns));
            foreach (var row in table.Rows)
            {
                csv.Append(Line(row));
            }
        }

        return csv.ToString();
    }
}

/// <summary>A parameter of a custom report: its name, prompt, data type and default value.</summary>
public sealed record RdlParameter(string Name, string Prompt, string DataType, string? Default);

/// <summary>A dataset of a custom report: its query and the values its query parameters take.</summary>
public sealed record RdlDataSet(string Name, string CommandText, IReadOnlyList<KeyValuePair<string, string>> Parameters);

/// <summary>
/// A custom report file (.rdl, as SSMS runs them from Object Explorer): its parameters and datasets. DUDE runs the
/// datasets' queries with the parameters' values (and the context SSMS passes: ServerName, DatabaseName, ObjectName,
/// ObjectTypeName) and shows their rows; the layout of the file is not drawn.
/// </summary>
public sealed record RdlReport(string Name, IReadOnlyList<RdlParameter> Parameters, IReadOnlyList<RdlDataSet> DataSets)
{
    /// <summary>The parameters SSMS fills from the Object Explorer node a report runs from.</summary>
    public static readonly IReadOnlyList<string> ContextParameters = ["ServerName", "DatabaseName", "ObjectName", "ObjectTypeName"];

    public static RdlReport Parse(string name, string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        if (root.Name.LocalName != "Report")
        {
            throw new FormatException("The file is not a report definition (RDL).");
        }

        static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);
        static IEnumerable<XElement> All(XElement e, string name) => e.Descendants().Where(c => c.Name.LocalName == name);
        var parameters = All(root, "ReportParameter").Select(p => new RdlParameter(
            (string)p.Attribute("Name")!,
            Child(p, "Prompt")?.Value ?? (string)p.Attribute("Name")!,
            Child(p, "DataType")?.Value ?? "String",
            All(p, "DefaultValue").SelectMany(d => All(d, "Value")).Select(v => v.Value).FirstOrDefault())).ToList();
        var dataSets = All(root, "DataSet").Select(d => (Name: (string)d.Attribute("Name")!, Query: Child(d, "Query")))
            .Where(d => d.Query is not null && Child(d.Query, "CommandText") is not null)
            .Select(d => new RdlDataSet(d.Name, Child(d.Query!, "CommandText")!.Value,
                [.. All(d.Query!, "QueryParameter").Select(q => new KeyValuePair<string, string>((string)q.Attribute("Name")!, Child(q, "Value")?.Value ?? string.Empty))]))
            .ToList();
        return new RdlReport(name, parameters, dataSets);
    }

    /// <summary>A dataset's query, its parameters declared with the values given (by report parameter name).</summary>
    public string Sql(RdlDataSet dataSet, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(dataSet);
        ArgumentNullException.ThrowIfNull(values);
        var declarations = dataSet.Parameters.Select(p =>
        {
            var reportParameter = p.Value.StartsWith("=Parameters!", StringComparison.OrdinalIgnoreCase) && p.Value.EndsWith(".Value", StringComparison.OrdinalIgnoreCase)
                ? p.Value["=Parameters!".Length..^".Value".Length]
                : null;
            var value = reportParameter is null ? (p.Value.StartsWith('=') ? null : p.Value) : values.GetValueOrDefault(reportParameter);
            var type = Parameters.FirstOrDefault(r => r.Name == reportParameter)?.DataType ?? "String";
            var name = p.Key.StartsWith('@') ? p.Key : "@" + p.Key;
            return $"DECLARE {name} {SqlType(type)} = {Literal(type, value)};";
        });
        return string.Join("\n", [.. declarations, dataSet.CommandText]);
    }

    private static string SqlType(string type) => type switch
    {
        "Integer" => "bigint",
        "Float" => "float",
        "Boolean" => "bit",
        "DateTime" => "datetime2",
        _ => "nvarchar(4000)",
    };

    private static string Literal(string type, string? value) => value is null ? "NULL" : type switch
    {
        "Integer" or "Float" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) => value,
        "Boolean" => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1" ? "1" : "0",
        "Integer" or "Float" => "NULL",
        _ => TSql.Literal(value),
    };
}
