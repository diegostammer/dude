using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Dude.Tools.SqlServer;

/// <summary>An event of a session, with a predicate and the actions (global fields) it collects.</summary>
public sealed record XeEventSpec(string Name, IReadOnlyList<string> Actions, string Predicate = "");

/// <summary>What CREATE EVENT SESSION makes: the events and where they go.</summary>
public sealed record XeSessionSpec(string Name, IReadOnlyList<XeEventSpec> Events)
{
    /// <summary>Keeps the latest events in memory (what the live viewer reads).</summary>
    public bool RingBuffer { get; init; } = true;

    /// <summary>Writes the events to .xel files on the server (no file when empty).</summary>
    public string FilePath { get; init; } = string.Empty;

    public long MaxFileMb { get; init; } = 100;

    /// <summary>How long events may wait in memory before they reach the targets.</summary>
    public long MaxDispatchLatencySeconds { get; init; } = 1;

    public bool StartWithServer { get; init; }

    public bool TrackCausality { get; init; }
}

/// <summary>A session of the server, running or not.</summary>
public sealed record XeSessionRow(string Name, bool Running, bool StartWithServer, long Events, string Targets);

/// <summary>An event read from a target: its name, when it fired, and its fields and actions by name.</summary>
public sealed record XeEvent(string Name, DateTimeOffset Timestamp, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>The event's number in its session (the event_sequence action), to read a ring buffer again without doubles.</summary>
    public long Sequence => Fields.TryGetValue("event_sequence", out var s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>A field or action, or the name and time of the event; empty when the event has none of that name.</summary>
    public string this[string column] => column switch
    {
        ExtendedEvents.NameColumn => Name,
        ExtendedEvents.TimestampColumn => Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
        _ => Fields.TryGetValue(column, out var value) ? value : string.Empty,
    };
}

/// <summary>A template: the events a kind of session or Profiler trace collects.</summary>
public sealed record XeTemplate(string Key, IReadOnlyList<string> Events, IReadOnlyList<string> Actions);

/// <summary>A filter of a Profiler trace on what every event collects.</summary>
public sealed record TraceFilters
{
    public string Database { get; init; } = string.Empty;

    public string Application { get; init; } = string.Empty;

    public string Login { get; init; } = string.Empty;

    /// <summary>Completed events that took at least this long (ms); 0 keeps all.</summary>
    public long MinDurationMs { get; init; }
}

/// <summary>Extended Events and the Profiler built on them: sessions, templates, reading targets, saving and replaying traces.</summary>
public static partial class ExtendedEvents
{
    public const string NameColumn = "name";

    public const string TimestampColumn = "timestamp";

    /// <summary>The global fields most sessions collect.</summary>
    public static readonly IReadOnlyList<string> CommonActions =
        ["sqlserver.client_app_name", "sqlserver.client_hostname", "sqlserver.database_name", "sqlserver.server_principal_name", "sqlserver.session_id"];

    /// <summary>The templates of the new session dialog and of Profiler traces (as SSMS's XEvent Profiler and Profiler offer).</summary>
    public static readonly IReadOnlyList<XeTemplate> Templates =
    [
        new("Standard", ["sqlserver.sql_batch_completed", "sqlserver.rpc_completed", "sqlserver.login", "sqlserver.logout", "sqlserver.attention"], CommonActions),
        new("TSQL", ["sqlserver.sql_batch_starting", "sqlserver.rpc_starting", "sqlserver.login", "sqlserver.logout"], CommonActions),
        new("Duration", ["sqlserver.sql_batch_completed", "sqlserver.rpc_completed"], CommonActions),
        new("Tuning", ["sqlserver.sql_batch_completed", "sqlserver.rpc_completed", "sqlserver.sql_statement_completed", "sqlserver.sp_statement_completed"], CommonActions),
        new("Locks", ["sqlserver.xml_deadlock_report", "sqlserver.lock_escalation", "sqlserver.sql_batch_completed"], CommonActions),
        new("Errors", ["sqlserver.error_reported", "sqlserver.attention"], CommonActions),
        new("QueryPlans", ["sqlserver.query_post_execution_showplan", "sqlserver.sql_batch_completed"], CommonActions),
    ];

    /// <summary>The quick sessions of the XEvent Profiler: a template's events in a session of a fixed name.</summary>
    public static string QuickSessionName(string template) => "DUDE_QuickSession" + template;

    [GeneratedRegex("^[A-Za-z0-9_]+\\.[A-Za-z0-9_]+$")]
    private static partial Regex QualifiedName();

    private static string Qualified(string name) =>
        QualifiedName().IsMatch(name) ? name : throw new ArgumentException($"\"{name}\" is not a package.name of an event or action.", nameof(name));

    /// <summary>The script that makes a session.</summary>
    public static string Create(XeSessionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Events.Count == 0)
        {
            throw new ArgumentException("A session needs an event.", nameof(spec));
        }

        if (!spec.RingBuffer && spec.FilePath.Length == 0)
        {
            throw new ArgumentException("A session needs a target.", nameof(spec));
        }

        var sql = new StringBuilder($"CREATE EVENT SESSION {TSql.Name(spec.Name)} ON SERVER");
        var first = true;
        foreach (var e in spec.Events)
        {
            sql.Append(first ? "\n" : ",\n").Append("ADD EVENT ").Append(Qualified(e.Name));
            first = false;
            var actions = e.Actions.Select(Qualified).Prepend("package0.event_sequence").Distinct(StringComparer.Ordinal).ToList();
            sql.Append(" (ACTION (").Append(string.Join(", ", actions)).Append(')');
            var predicate = e.Predicate.Trim();
            if (predicate.Length > 0)
            {
                sql.Append(" WHERE (").Append(predicate).Append(')');
            }

            sql.Append(')');
        }

        if (spec.RingBuffer)
        {
            sql.Append("\nADD TARGET package0.ring_buffer (SET max_events_limit = 10000)");
        }

        if (spec.FilePath.Length > 0)
        {
            sql.Append(spec.RingBuffer ? "," : string.Empty)
                .Append(CultureInfo.InvariantCulture, $"\nADD TARGET package0.event_file (SET filename = {TSql.Literal(spec.FilePath)}, max_file_size = {spec.MaxFileMb})");
        }

        sql.Append(CultureInfo.InvariantCulture,
            $"\nWITH (MAX_DISPATCH_LATENCY = {spec.MaxDispatchLatencySeconds} SECONDS, STARTUP_STATE = {(spec.StartWithServer ? "ON" : "OFF")}, TRACK_CAUSALITY = {(spec.TrackCausality ? "ON" : "OFF")})");
        return sql.ToString();
    }

    /// <summary>A template's events in a session, every event with the template's actions and a predicate.</summary>
    public static XeSessionSpec FromTemplate(string name, XeTemplate template, string predicate = "")
    {
        ArgumentNullException.ThrowIfNull(template);
        return new XeSessionSpec(name, [.. template.Events.Select(e => new XeEventSpec(e, template.Actions, predicate))]);
    }

    /// <summary>A Profiler trace: a template's events in a ring buffer, filtered on what every event collects (and the completed ones on duration).</summary>
    public static XeSessionSpec Trace(string name, XeTemplate template, TraceFilters filters)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(filters);
        var parts = new List<string>();
        void Equal(string action, string value)
        {
            if (value.Length > 0)
            {
                parts.Add($"{action} = {TSql.Literal(value)}");
            }
        }

        Equal("sqlserver.database_name", filters.Database);
        Equal("sqlserver.client_app_name", filters.Application);
        Equal("sqlserver.server_principal_name", filters.Login);
        var duration = filters.MinDurationMs > 0 ? string.Create(CultureInfo.InvariantCulture, $"duration >= {filters.MinDurationMs * 1000}") : null;
        return new XeSessionSpec(name, [.. template.Events.Select(e => new XeEventSpec(e, template.Actions,
            string.Join(" AND ", duration is not null && e.EndsWith("_completed", StringComparison.Ordinal) ? [.. parts, duration] : parts)))]);
    }

    public static string Drop(string session) => $"DROP EVENT SESSION {TSql.Name(session)} ON SERVER";

    public static string Start(string session) => $"ALTER EVENT SESSION {TSql.Name(session)} ON SERVER STATE = START";

    public static string Stop(string session) => $"ALTER EVENT SESSION {TSql.Name(session)} ON SERVER STATE = STOP";

    /// <summary>The sessions with whether they run, their event count and targets.</summary>
    public const string SessionsQuery = """
        SELECT s.name, CASE WHEN r.name IS NULL THEN 0 ELSE 1 END, s.startup_state,
          (SELECT COUNT(*) FROM sys.server_event_session_events e WHERE e.event_session_id = s.event_session_id),
          (SELECT STRING_AGG(t.name, ', ') WITHIN GROUP (ORDER BY t.name) FROM sys.server_event_session_targets t WHERE t.event_session_id = s.event_session_id)
        FROM sys.server_event_sessions s
        LEFT JOIN sys.dm_xe_sessions r ON r.name = s.name
        ORDER BY s.name
        """;

    public static XeSessionRow Session(object?[] r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return new XeSessionRow(TSql.Text(r[0]) ?? string.Empty, TSql.Flag(r[1]), TSql.Flag(r[2]), TSql.Number(r[3]) ?? 0, TSql.Text(r[4]) ?? string.Empty);
    }

    /// <summary>The events (or actions) the server offers, with their descriptions; private and internal ones left out.</summary>
    public static string CatalogQuery(string objectType) => $"""
        SELECT p.name + N'.' + o.name, o.description
        FROM sys.dm_xe_objects o
        JOIN sys.dm_xe_packages p ON p.guid = o.package_guid
        WHERE o.object_type = {TSql.Literal(objectType)} AND (p.capabilities IS NULL OR p.capabilities & 1 = 0) AND (o.capabilities IS NULL OR o.capabilities & 1 = 0)
        ORDER BY 1
        """;

    /// <summary>The events in a running session's ring buffer.</summary>
    public static string RingBufferQuery(string session) => $"""
        SELECT CAST(t.target_data AS nvarchar(max))
        FROM sys.dm_xe_session_targets t
        JOIN sys.dm_xe_sessions s ON s.address = t.event_session_address
        WHERE s.name = {TSql.Literal(session)} AND t.target_name = N'ring_buffer'
        """;

    /// <summary>The .xel file pattern of a session's event_file target (the server adds the rollover number to the name).</summary>
    public static string FileTargetQuery(string session) => $"""
        SELECT CAST(f.value AS nvarchar(4000))
        FROM sys.server_event_session_fields f
        JOIN sys.server_event_sessions s ON s.event_session_id = f.event_session_id
        JOIN sys.server_event_session_targets t ON t.event_session_id = f.event_session_id AND t.target_id = f.object_id
        WHERE s.name = {TSql.Literal(session)} AND t.name = N'event_file' AND f.name = N'filename'
        """;

    /// <summary>The files a filename of an event_file target makes: name_0_123.xel.</summary>
    public static string FilePattern(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var stem = fileName.EndsWith(".xel", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
        return stem.Contains('*', StringComparison.Ordinal) ? stem + ".xel" : stem + "*.xel";
    }

    /// <summary>The events of .xel files on the server, after the file and offset read last (all when null).</summary>
    public static string FileQuery(string pattern, string? lastFile = null, long? lastOffset = null) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT CAST(event_data AS nvarchar(max)), file_name, file_offset
        FROM sys.fn_xe_file_target_read_file({TSql.Literal(pattern)}, NULL, {TSql.Literal(lastFile)}, {(lastOffset is { } o ? o.ToString(CultureInfo.InvariantCulture) : "NULL")})
        """);

    /// <summary>The events of a ring buffer's XML, or of one event's XML (as event files give them).</summary>
    public static IReadOnlyList<XeEvent> Parse(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return [];
        }

        var root = XElement.Parse(xml);
        return [.. (root.Name.LocalName == "event" ? [root] : root.Elements("event")).Select(Event)];
    }

    private static XeEvent Event(XElement e)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in e.Elements().Where(f => f.Name.LocalName is "data" or "action"))
        {
            var name = (string?)field.Attribute("name") ?? string.Empty;
            var text = field.Element("text")?.Value;
            var value = field.Element("value");
            fields[name] = !string.IsNullOrEmpty(text) ? text
                : value?.Elements().FirstOrDefault() is { } inner ? inner.ToString(SaveOptions.DisableFormatting)
                : value?.Value ?? string.Empty;
        }

        var stamp = DateTimeOffset.TryParse((string?)e.Attribute("timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : default;
        return new XeEvent((string?)e.Attribute("name") ?? string.Empty, stamp, fields);
    }

    /// <summary>The statements a trace's events ran, in order, to run again: batches, RPC calls and statements.</summary>
    public static IReadOnlyList<string> Replayable(IEnumerable<XeEvent> events) =>
        [.. events.OrderBy(e => e.Timestamp).ThenBy(e => e.Sequence)
            .Select(e => e.Name switch
            {
                "sql_batch_completed" or "sql_batch_starting" => e["batch_text"],
                "rpc_completed" or "rpc_starting" => e["statement"],
                _ => string.Empty,
            })
            .Where(text => text.Trim().Length > 0)];

    /// <summary>A table made for a trace's events (every column text) and their rows inserted.</summary>
    public static IReadOnlyList<string> SaveToTable(string table, IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);
        var name = Quoted(table.Split('.'), ".");
        var statements = new List<string> { $"CREATE TABLE {name} ({string.Join(", ", columns.Select(c => TSql.Name(c) + " nvarchar(max) NULL"))})" };
        var insert = $"INSERT INTO {name} ({Quoted(columns, ", ")}) VALUES\n";
        foreach (var chunk in rows.Chunk(100))
        {
            statements.Add(insert + string.Join(",\n", chunk.Select(Values)));
        }

        return statements;
    }

    private static string Quoted(IEnumerable<string> names, string separator) => string.Join(separator, names.Select(TSql.Name));

    private static string Values(IReadOnlyList<string> row) => "(" + string.Join(", ", row.Select(TSql.Literal)) + ")";

    /// <summary>The performance counters a trace is correlated with (rates per second, or current values).</summary>
    public static readonly IReadOnlyList<string> Counters =
        ["Batch Requests/sec", "SQL Compilations/sec", "Transactions/sec", "Lock Waits/sec", "User Connections", "Processes blocked"];

    public static readonly string CountersQuery = $"""
        SELECT RTRIM(counter_name), SUM(cntr_value), MAX(cntr_type)
        FROM sys.dm_os_performance_counters
        WHERE RTRIM(counter_name) IN ({string.Join(", ", Counters.Select(TSql.Literal))}) AND RTRIM(instance_name) IN (N'', N'_Total')
        GROUP BY RTRIM(counter_name)
        """;

    /// <summary>A sample of the counters: their raw values and whether each counts up (a rate) or is a value now.</summary>
    public static IReadOnlyDictionary<string, (long Value, bool Cumulative)> Sample(IEnumerable<object?[]> rows) =>
        rows.ToDictionary(r => TSql.Text(r[0]) ?? string.Empty, r => (TSql.Number(r[1]) ?? 0, TSql.Number(r[2]) == 272696576));

    /// <summary>The counters between two samples: rates per second for those that count up, the later value of the others.</summary>
    public static IReadOnlyDictionary<string, double> Rates(IReadOnlyDictionary<string, (long Value, bool Cumulative)> before, IReadOnlyDictionary<string, (long Value, bool Cumulative)> now, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(now);
        var seconds = Math.Max(elapsed.TotalSeconds, 0.001);
        return now.ToDictionary(c => c.Key, c => !c.Value.Cumulative ? c.Value.Value
            : before.TryGetValue(c.Key, out var b) && c.Value.Value >= b.Value ? (c.Value.Value - b.Value) / seconds : 0);
    }
}
