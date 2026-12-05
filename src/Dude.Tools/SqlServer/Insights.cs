using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dude.Tools.SqlServer;

/// <summary>
/// A widget of an insights dashboard: a T-SQL query shown as a count (the first value), a bar chart (labels in the
/// first column, values in the first number column) or a table, with an optional details query and hex colours.
/// </summary>
public sealed record InsightWidget
{
    public string Name { get; init; } = string.Empty;

    /// <summary>count, bar or table.</summary>
    public string Type { get; init; } = "table";

    public string Query { get; init; } = string.Empty;

    /// <summary>A query whose rows the details panel shows (empty: none).</summary>
    public string Details { get; init; } = string.Empty;

    /// <summary>The query runs in the database picked on the dashboard (false: in master).</summary>
    public bool Database { get; init; }

    /// <summary>Colours as hex (#RGB, #RRGGBB or #AARRGGBB): the count's, or the bars' in turn.</summary>
    public IReadOnlyList<string> Colors { get; init; } = [];
}

/// <summary>A tab of an insights dashboard and its widgets.</summary>
public sealed record InsightTab
{
    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<InsightWidget> Widgets { get; init; } = [];

    public override string ToString() => Name;
}

/// <summary>A bar of a bar widget: its label, value, length (0–1 of the longest) and colour.</summary>
public sealed record InsightBar(string Label, double Value, string Text, double Length, string? Color);

/// <summary>
/// Insights dashboards: their JSON settings, the built-in tabs (sessions, Query Store's slowest queries, space per
/// table), hex colours, and the bars of a chart widget.
/// </summary>
public static class Insights
{
    /// <summary>The widget types.</summary>
    public static IReadOnlyList<string> Types { get; } = ["count", "bar", "table"];

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>The user sessions, and who they are.</summary>
    public const string SessionsQuery = "SELECT COUNT(*) AS sessions FROM sys.dm_exec_sessions WHERE is_user_process = 1;";

    public const string SessionsDetails = """
        SELECT session_id, login_name, host_name, program_name, status, DB_NAME(database_id) AS [database], last_request_end_time
        FROM sys.dm_exec_sessions WHERE is_user_process = 1 ORDER BY session_id;
        """;

    /// <summary>The queries that took longest in all, as Query Store recorded them.</summary>
    public const string SlowQueriesQuery = """
        SELECT TOP (10) q.query_id, CAST(SUM(s.count_executions * s.avg_duration) / 1000.0 AS decimal(19, 1)) AS total_ms,
          SUM(s.count_executions) AS executions, LEFT(t.query_sql_text, 200) AS query
        FROM sys.query_store_query_text t
        JOIN sys.query_store_query q ON q.query_text_id = t.query_text_id
        JOIN sys.query_store_plan p ON p.query_id = q.query_id
        JOIN sys.query_store_runtime_stats s ON s.plan_id = p.plan_id
        GROUP BY q.query_id, t.query_sql_text
        ORDER BY total_ms DESC;
        """;

    public const string SlowQueriesDetails = """
        SELECT TOP (50) q.query_id, p.plan_id, t.query_sql_text AS query, SUM(s.count_executions) AS executions,
          CAST(AVG(s.avg_duration) / 1000.0 AS decimal(19, 2)) AS avg_ms, CAST(MAX(s.max_duration) / 1000.0 AS decimal(19, 2)) AS max_ms,
          CAST(AVG(s.avg_cpu_time) / 1000.0 AS decimal(19, 2)) AS avg_cpu_ms, CAST(AVG(s.avg_logical_io_reads) AS decimal(19, 0)) AS avg_reads
        FROM sys.query_store_query_text t
        JOIN sys.query_store_query q ON q.query_text_id = t.query_text_id
        JOIN sys.query_store_plan p ON p.query_id = q.query_id
        JOIN sys.query_store_runtime_stats s ON s.plan_id = p.plan_id
        GROUP BY q.query_id, p.plan_id, t.query_sql_text
        ORDER BY SUM(s.count_executions * s.avg_duration) DESC;
        """;

    /// <summary>The space the largest tables use, in MB.</summary>
    public const string TableSpaceQuery = """
        SELECT TOP (15) s.name + N'.' + t.name AS [table], CAST(SUM(a.used_pages) * 8 / 1024.0 AS decimal(19, 2)) AS used_mb
        FROM sys.tables t
        JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.partitions p ON p.object_id = t.object_id
        JOIN sys.allocation_units a ON a.container_id = p.partition_id
        GROUP BY s.name, t.name
        ORDER BY used_mb DESC, [table];
        """;

    public const string TableSpaceDetails = """
        SELECT s.name + N'.' + t.name AS [table], ISNULL(i.name, N'(heap)') AS [index], i.type_desc AS kind,
          SUM(p.rows) AS [rows], CAST(SUM(a.total_pages) * 8 / 1024.0 AS decimal(19, 2)) AS reserved_mb,
          CAST(SUM(a.used_pages) * 8 / 1024.0 AS decimal(19, 2)) AS used_mb
        FROM sys.tables t
        JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.indexes i ON i.object_id = t.object_id
        JOIN sys.partitions p ON p.object_id = i.object_id AND p.index_id = i.index_id
        JOIN sys.allocation_units a ON a.container_id = p.partition_id
        GROUP BY s.name, t.name, i.name, i.type_desc
        ORDER BY used_mb DESC, [table], [index];
        """;

    /// <summary>
    /// The built-in dashboards: the server's sessions, and a database's slowest queries and space per table.
    /// <paramref name="text"/> names them in the user's language (keys server, database, sessions, slow-queries, table-space).
    /// </summary>
    public static IReadOnlyList<InsightTab> Default(Func<string, string> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return
        [
            new InsightTab
            {
                Name = text("server"),
                Widgets = [new InsightWidget { Name = text("sessions"), Type = "count", Query = SessionsQuery, Details = SessionsDetails, Colors = ["#2E7D32"] }],
            },
            new InsightTab
            {
                Name = text("database"),
                Widgets =
                [
                    new InsightWidget { Name = text("slow-queries"), Type = "table", Query = SlowQueriesQuery, Details = SlowQueriesDetails, Database = true },
                    new InsightWidget { Name = text("table-space"), Type = "bar", Query = TableSpaceQuery, Details = TableSpaceDetails, Database = true, Colors = ["#E8743B", "#3B82F6"] },
                ],
            },
        ];
    }

    /// <summary>The dashboards as JSON settings.</summary>
    public static string Serialize(IReadOnlyList<InsightTab> tabs) => JsonSerializer.Serialize(tabs, Json);

    /// <summary>
    /// Dashboards from JSON settings; a FormatException says what is wrong (not JSON, a widget without a query, an
    /// unknown type, a colour that is not hex).
    /// </summary>
    public static IReadOnlyList<InsightTab> Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        List<InsightTab>? tabs;
        try
        {
            tabs = JsonSerializer.Deserialize<List<InsightTab>>(json, Json);
        }
        catch (JsonException e)
        {
            throw new FormatException(e.Message, e);
        }

        if (tabs is null)
        {
            throw new FormatException("The settings hold no dashboards.");
        }

        foreach (var tab in tabs)
        {
            foreach (var widget in tab.Widgets)
            {
                if (string.IsNullOrWhiteSpace(widget.Query))
                {
                    throw new FormatException($"The widget \"{widget.Name}\" of \"{tab.Name}\" has no query.");
                }

                if (!Types.Contains(widget.Type))
                {
                    throw new FormatException($"The widget \"{widget.Name}\" has the type \"{widget.Type}\"; it must be count, bar or table.");
                }

                if (widget.Colors.FirstOrDefault(c => Color(c) is null) is { } bad)
                {
                    throw new FormatException($"The widget \"{widget.Name}\" has the colour \"{bad}\", which is not hex (#RGB, #RRGGBB or #AARRGGBB).");
                }
            }
        }

        return tabs;
    }

    /// <summary>A hex colour as #RRGGBB or #AARRGGBB (#RGB widened; the # may be left out); null when the text is not one.</summary>
    public static string? Color(string? text)
    {
        var hex = text?.Trim().TrimStart('#') ?? string.Empty;
        if (hex.Length is not (3 or 6 or 8) || !hex.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        if (hex.Length == 3)
        {
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        }

        return "#" + hex.ToUpperInvariant();
    }

    /// <summary>
    /// The bars of a chart: the label from the first column, the value from the first column after it that holds
    /// numbers, and the colour from a column named color when its cell is hex, else the widget's colours in turn.
    /// </summary>
    public static IReadOnlyList<InsightBar> Bars(IReadOnlyList<string> columns, IReadOnlyList<string?[]> rows, IReadOnlyList<string> colors)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(colors);
        var valueColumn = Enumerable.Range(1, Math.Max(0, columns.Count - 1)).FirstOrDefault(c => rows.Any(r => Number(r[c]) is not null), -1);
        if (valueColumn < 0)
        {
            return [];
        }

        var colorColumn = columns.ToList().FindIndex(c => c.Equals("color", StringComparison.OrdinalIgnoreCase));
        var values = rows.Select(r => Number(r[valueColumn]) ?? 0).ToList();
        var top = values.Count == 0 ? 0 : values.Max(Math.Abs);
        return
        [
            .. rows.Select((row, i) => new InsightBar(
                row[0] ?? string.Empty,
                values[i],
                row[valueColumn] ?? string.Empty,
                top == 0 ? 0 : Math.Abs(values[i]) / top,
                (colorColumn >= 0 ? Color(row[colorColumn]) : null) ?? (colors.Count > 0 ? Color(colors[i % colors.Count]) : null))),
        ];
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value
        : double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ? value
        : null;
}
