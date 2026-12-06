using System.Globalization;
using Dude.App.Localization;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>
/// What a MySQL or MariaDB run cost, read on the console's own session around it: the time spent in each stage
/// (SHOW PROFILE), the session status counters that changed, and performance_schema's figures per statement.
/// </summary>
internal sealed class MySqlQueryStatistics
{
    /// <summary>Counters the statistics' own reads move, left out of the changes.</summary>
    private static readonly HashSet<string> Own = new(StringComparer.OrdinalIgnoreCase)
    {
        "Com_show_status", "Com_show_profiles", "Com_show_profile", "Com_set_option", "Com_select", "Questions", "Queries",
        "Bytes_received", "Bytes_sent", "Last_query_cost", "Last_query_partial_plans", "Uptime", "Uptime_since_flush_status",
        "Table_open_cache_hits", "Table_open_cache_misses", "Opened_table_definitions", "Opened_tables", "Handler_external_lock",
    };

    private const string ThreadEvents = """
        SELECT SQL_TEXT, ROUND(TIMER_WAIT / 1000000000, 3), ROUND(LOCK_TIME / 1000000000, 3), ROWS_SENT, ROWS_EXAMINED, ROWS_AFFECTED,
          CREATED_TMP_TABLES, CREATED_TMP_DISK_TABLES, SELECT_FULL_JOIN, SELECT_FULL_RANGE_JOIN, SELECT_RANGE, SELECT_RANGE_CHECK, SELECT_SCAN,
          SORT_MERGE_PASSES, SORT_RANGE, SORT_ROWS, SORT_SCAN, NO_INDEX_USED, NO_GOOD_INDEX_USED, EVENT_ID
        FROM performance_schema.events_statements_history
        WHERE THREAD_ID = (SELECT THREAD_ID FROM performance_schema.threads WHERE PROCESSLIST_ID = CONNECTION_ID())
        ORDER BY EVENT_ID
        """;

    /// <summary>The column of <see cref="ThreadEvents"/> with the statement's event id (after its figures).</summary>
    private const int EventId = 19;

    private readonly IReadOnlyDictionary<string, string> _status;
    private readonly long _lastProfile;
    private readonly long _lastEvent;

    private MySqlQueryStatistics(IReadOnlyDictionary<string, string> status, long lastProfile, long lastEvent) =>
        (_status, _lastProfile, _lastEvent) = (status, lastProfile, lastEvent);

    /// <summary>Notes the counters and switches profiling on before the run.</summary>
    public static async Task<MySqlQueryStatistics> BeginAsync(IDbSession session)
    {
        var status = await StatusAsync(session).ConfigureAwait(true);
        await ReadAsync(session, "SET profiling = 1").ConfigureAwait(true);
        var profiles = await ReadAsync(session, "SHOW PROFILES").ConfigureAwait(true);
        var events = await ReadAsync(session, ThreadEvents).ConfigureAwait(true);
        return new MySqlQueryStatistics(status, Last(profiles, 0), Last(events, EventId));
    }

    /// <summary>The run's statistics as result tabs (each left out when the server had nothing to say).</summary>
    public async Task<IReadOnlyList<ResultTabViewModel>> EndAsync(IDbSession session)
    {
        var tabs = new List<ResultTabViewModel>();

        // Statements first: the server keeps only the last few per session, and the reads below are statements too.
        var events = (await ReadAsync(session, ThreadEvents).ConfigureAwait(true)).Rows
            .Where(r => long.Parse(r[EventId], CultureInfo.InvariantCulture) > _lastEvent && !IsOwn(r[0])).ToList();
        var profiles = (await ReadAsync(session, "SHOW PROFILES").ConfigureAwait(true)).Rows
            .Where(r => long.Parse(r[0], CultureInfo.InvariantCulture) > _lastProfile && !IsOwn(r[2])).Select(r => r[0]).ToList();
        var stages = new List<(string Stage, double Seconds)>();
        foreach (var id in profiles)
        {
            stages.AddRange((await ReadAsync(session, $"SHOW PROFILE FOR QUERY {id}").ConfigureAwait(true)).Rows
                .Select(r => (r[0], double.Parse(r[1], CultureInfo.InvariantCulture))));
        }

        var status = await StatusAsync(session).ConfigureAwait(true);

        if (stages.Count > 0)
        {
            var total = stages.Sum(s => s.Seconds);
            var byStage = stages.GroupBy(s => s.Stage, StringComparer.Ordinal).Select(g => (g.Key, Ms: g.Sum(s => s.Seconds) * 1000)).ToList();
            tabs.Add(Tab("Console.Profile", ["Stage", "ms", "share__format__progress"],
                byStage.Select(s => new object?[] { s.Key, Math.Round(s.Ms, 3), Math.Round(s.Ms / 10 / Math.Max(total, double.Epsilon), 1) }))); // no time at all: every share is 0
        }

        if (events.Count > 0)
        {
            var slowest = events.Max(e => Number(e[1]));
            tabs.Add(Tab("Console.QueryStatistics",
                [
                    "SQL", "ms", "time__format__progress", "lock ms", "rows sent", "rows examined", "rows affected", "tmp tables", "tmp disk tables",
                    "full joins", "full range joins", "range selects", "range checks", "full scans", "sort merge passes", "range sorts", "sorted rows",
                    "scan sorts", "no index", "no good index",
                ],
                events.Select(e => new object?[] { e[0], Number(e[1]), Math.Round(Number(e[1]) * 100 / Math.Max(slowest, double.Epsilon), 1) } // all 0 ms: all 0
                    .Concat(e.Skip(2).Take(EventId - 2).Select(v => (object?)Number(v))).ToArray())));
        }

        var changed = status.Where(s => !Own.Contains(s.Key) && _status.TryGetValue(s.Key, out var was) && was != s.Value
                && double.TryParse(was, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).ToList();
        if (changed.Count > 0)
        {
            tabs.Add(Tab("Console.SessionStatus", ["Variable_name", "before", "after", "change"],
                changed.Select(s => new object?[] { s.Key, Number(_status[s.Key]), Number(s.Value), Number(s.Value) - Number(_status[s.Key]) })));
        }

        return tabs;
    }

    /// <summary>
    /// Statements the console sends by itself (the driver's warnings read and liveness probe, these statistics' reads),
    /// not the user's.
    /// </summary>
    internal static bool IsOwn(string sql) =>
        sql.StartsWith("SHOW WARNINGS", StringComparison.OrdinalIgnoreCase)
        || sql.StartsWith("SHOW PROFILE", StringComparison.OrdinalIgnoreCase)
        || sql.StartsWith("SHOW SESSION STATUS", StringComparison.OrdinalIgnoreCase)
        || sql.StartsWith("SET profiling", StringComparison.OrdinalIgnoreCase)
        || sql.StartsWith("SELECT 1 FROM information_schema.CHARACTER_SETS", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("performance_schema.events_statements_history", StringComparison.OrdinalIgnoreCase);

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static long Last(TextTable table, int column) =>
        table.Rows.Select(r => long.Parse(r[column], CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();

    private static async Task<Dictionary<string, string>> StatusAsync(IDbSession session) =>
        (await MySqlQueries.TableAsync(session, "SHOW SESSION STATUS").ConfigureAwait(true)).Rows.ToDictionary(r => r[0], r => r[1], StringComparer.OrdinalIgnoreCase);

    /// <summary>A read the server may not offer (performance_schema off, profiling compiled out): empty then.</summary>
    private static async Task<TextTable> ReadAsync(IDbSession session, string sql)
    {
        try
        {
            return await MySqlQueries.TableAsync(session, sql).ConfigureAwait(true);
        }
        catch (InvalidOperationException)
        {
            return TextTable.Empty;
        }
    }

    private static ResultTabViewModel Tab(string titleKey, IReadOnlyList<string> columns, IEnumerable<object?[]> rows)
    {
        var tab = new ResultTabViewModel(Loc.Instance[titleKey], [.. columns.Select((c, i) => new ColumnInfo { Ordinal = i, Name = c, TypeName = "text" })], string.Empty);
        foreach (var row in rows)
        {
            tab.Rows.Add(row);
        }

        tab.Refresh();
        return tab;
    }
}
