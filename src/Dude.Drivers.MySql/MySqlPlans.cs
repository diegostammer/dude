using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dude.Sdk;
using Dude.Sdk.Plans;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>
/// Execution plans: EXPLAIN in the traditional table, FORMAT=JSON (MySQL 5.6.5+, MariaDB 10.1+) and FORMAT=TREE
/// (MySQL 8.0.16+); measured plans with EXPLAIN ANALYZE (MySQL 8.0.18+) or ANALYZE FORMAT=JSON (MariaDB 10.1+).
/// </summary>
public sealed partial class MySqlSession : IPlanProvider
{
    public const string Traditional = "traditional";
    public const string Json = "json";
    public const string Tree = "tree";

    public Task<QueryPlan> ExplainAsync(string sql, ExplainOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(options);
        var (explain, format) = ExplainStatement(Server, sql.Trim().TrimEnd(';'), options);
        return LockedAsync(async () =>
        {
            // ANALYZE executes the statement: run it in a transaction (or under a savepoint) and roll it back.
            var nested = TransactionStatus != TransactionStatus.Idle;
            if (options.Analyze)
            {
                await RunSilentAsync(nested ? "SAVEPOINT dude_explain" : "START TRANSACTION", cancellationToken).ConfigureAwait(false);
            }

            async Task UndoAsync()
            {
                if (options.Analyze && IsOpen)
                {
                    await RunSilentAsync(nested ? "ROLLBACK TO SAVEPOINT dude_explain" : "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
                }
            }

            (IReadOnlyList<string> Columns, List<object?[]> Rows) rows;
            try
            {
                rows = await ExplainRowsAsync(explain, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                await UndoAsync().ConfigureAwait(false);
                throw e.Rethrow();
            }

            await UndoAsync().ConfigureAwait(false);
            return format switch
            {
                Json => ParseJsonPlan(Str(rows.Rows[0][0])!, options.Analyze),
                Tree => ParseTreePlan(Str(rows.Rows[0][0])!),
                _ => ParseTablePlan(rows.Columns, rows.Rows),
            };
        });
    }

    /// <summary>The EXPLAIN statement for the options and what the server supports, and the format its output is in.</summary>
    internal static (string Sql, string Format) ExplainStatement(ServerProfile server, string sql, ExplainOptions options)
    {
        if (options.Analyze)
        {
            if (!server.Supports("explain-analyze"))
            {
                throw new NotSupportedException($"{server.DisplayName} cannot measure plans: EXPLAIN ANALYZE needs MySQL 8.0.18 or MariaDB 10.1.");
            }

            return server.Product == "MariaDB" ? ($"ANALYZE FORMAT=JSON {sql}", Json) : ($"EXPLAIN ANALYZE {sql}", Tree);
        }

        var format = options.Format?.ToLowerInvariant() ?? (server.Supports("explain-json") ? Json : Traditional);
        return format switch
        {
            Json when server.Supports("explain-json") => ($"EXPLAIN FORMAT=JSON {sql}", Json),
            Tree when server.Supports("explain-tree") => ($"EXPLAIN FORMAT=TREE {sql}", Tree),

            // Before MySQL 5.7 the filtered column needs EXTENDED; from 5.7 the format is named, as explain_format may be TREE
            // (MySQL 9's default). MariaDB has no FORMAT=TRADITIONAL.
            Traditional => (server.Product == "MariaDB" ? $"EXPLAIN {sql}" : server.AtLeast(5, 7) ? $"EXPLAIN FORMAT=TRADITIONAL {sql}" : $"EXPLAIN EXTENDED {sql}", Traditional),
            _ => throw new NotSupportedException($"{server.DisplayName} has no '{options.Format}' plan format."),
        };
    }

    private async Task<(IReadOnlyList<string> Columns, List<object?[]> Rows)> ExplainRowsAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, _connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return (columns, rows);
    }

    /// <summary>Words for MySQL's access types, used as the operation of a table read.</summary>
    private static readonly Dictionary<string, string> AccessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["all"] = "Full table scan",
        ["index"] = "Full index scan",
        ["range"] = "Index range scan",
        ["ref"] = "Index lookup",
        ["eq_ref"] = "Unique index lookup",
        ["ref_or_null"] = "Index lookup with nulls",
        ["const"] = "Single row",
        ["system"] = "Single row",
        ["fulltext"] = "Full-text search",
        ["index_merge"] = "Index merge",
        ["unique_subquery"] = "Subquery index lookup",
        ["index_subquery"] = "Subquery index lookup",
        ["hash"] = "Hash lookup",
    };

    /// <summary>The words for an access type; unknown types as they are, none as "Table".</summary>
    internal static string AccessName(string? type) => type is null ? "Table" : AccessNames.GetValueOrDefault(type) ?? type;

    /// <summary>The traditional EXPLAIN table: one node per row under a root, the row's columns as details.</summary>
    internal static QueryPlan ParseTablePlan(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows)
    {
        var root = new PlanNode("Query");
        var raw = new StringBuilder(string.Join('\t', columns)).Append('\n');
        foreach (var row in rows)
        {
            var values = columns.Select((c, i) => (Column: c.ToLowerInvariant(), Value: Text(row[i]))).ToDictionary(v => v.Column, v => v.Value, StringComparer.Ordinal);
            raw.Append(string.Join('\t', values.Values.Select(v => v ?? "NULL"))).Append('\n');
            var node = new PlanNode(AccessName(values.GetValueOrDefault("type")))
            {
                Relation = values.GetValueOrDefault("table"),
                Index = values.GetValueOrDefault("key"),
                EstimatedRows = Number(values.GetValueOrDefault("rows")),
                ActualRows = Number(values.GetValueOrDefault("r_rows")),
            };
            foreach (var (column, value) in values.Where(v => v.Value is not null && v.Key is not ("table" or "key" or "rows" or "r_rows")))
            {
                node.Details[column] = value!;
            }

            root.Children.Add(node);
        }

        return new QueryPlan(root, raw.ToString(), "text") { Analyzed = columns.Contains("r_rows", StringComparer.OrdinalIgnoreCase) };
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    /// EXPLAIN FORMAT=JSON (MySQL and MariaDB) and MariaDB's ANALYZE FORMAT=JSON: query blocks, operations (sorting,
    /// grouping, unions, temporary tables) and table reads, with costs, estimates and (analyzed) measurements.
    /// </summary>
    public static QueryPlan ParseJsonPlan(string json, bool analyzed)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var top = document.RootElement;
        if (top.TryGetProperty("query_plan", out var tree))
        {
            return new QueryPlan(IteratorNode(tree), json, "json") { Analyzed = analyzed };
        }

        var block = top.GetProperty("query_block");
        var root = JsonNode("query_block", block);
        var total = block.TryGetProperty("r_total_time_ms", out var time) && time.ValueKind == JsonValueKind.Number ? time.GetDouble() : (double?)null;
        var planning = top.TryGetProperty("query_optimization", out var optimization) && optimization.TryGetProperty("r_total_time_ms", out var planned) ? planned.GetDouble() : (double?)null;
        return new QueryPlan(root, json, "json") { Analyzed = analyzed, ExecutionMs = total, PlanningMs = planning };
    }

    /// <summary>Keys whose objects are measurements of their parent, not operations of their own.</summary>
    private static readonly HashSet<string> CostKeys = new(StringComparer.Ordinal) { "cost_info" };

    private static readonly HashSet<string> TableKeys = new(StringComparer.Ordinal)
    {
        "table_name", "access_type", "key", "rows_examined_per_scan", "rows", "r_rows", "r_loops", "r_total_time_ms", "r_table_time_ms",
    };

    private static PlanNode JsonNode(string key, JsonElement element)
    {
        double? Num(JsonElement owner, string name) => owner.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String => Number(v.GetString()),
            _ => null,
        } : null;
        string? Property(string name) => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        var isTable = key == "table";
        var cost = element.TryGetProperty("cost_info", out var info) ? info : default;
        var loops = Num(element, "r_loops");
        var totalMs = Num(element, "r_total_time_ms") ?? Num(element, "r_table_time_ms");
        var node = new PlanNode(isTable ? AccessName(Property("access_type")) : key == "query_block" ? $"Query block #{Num(element, "select_id")}" : Humanize(key))
        {
            Relation = Property("table_name"),
            Index = Property("key"),
            EstimatedRows = Num(element, "rows_examined_per_scan") ?? Num(element, "rows"),
            ActualRows = Num(element, "r_rows"),
            Loops = loops is { } l ? (long)l : null,
            ActualTotalMs = totalMs is { } ms && loops is > 0 ? ms / loops.Value : totalMs,
            TotalCost = cost.ValueKind == JsonValueKind.Object ? Num(cost, "prefix_cost") ?? Num(cost, "query_cost") ?? Num(cost, "sort_cost") : Num(element, "cost"),
        };

        if (isTable && Property("access_type") is { } access)
        {
            node.Details["access_type"] = access; // the engine's own word, for colouring by cost
        }

        foreach (var property in element.EnumerateObject())
        {
            var value = property.Value;
            if (CostKeys.Contains(property.Name))
            {
                foreach (var part in value.EnumerateObject())
                {
                    node.Details[part.Name] = Scalar(part.Value);
                }
            }
            else if (value.ValueKind == JsonValueKind.Object)
            {
                node.Children.Add(JsonNode(property.Name, value));
            }
            else if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.Object))
            {
                var holder = property.Name == "nested_loop" ? new PlanNode("Nested loop") : node;
                foreach (var item in value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Object))
                {
                    // Items wrap one operation ({"table": {…}}, {"query_block": {…}}) or are one themselves.
                    var objects = item.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).ToList();
                    if (objects.Count == 1 && !item.TryGetProperty("select_id", out _))
                    {
                        holder.Children.Add(JsonNode(objects[0].Name, objects[0].Value));
                    }
                    else
                    {
                        holder.Children.Add(JsonNode(property.Name, item));
                    }
                }

                if (holder != node)
                {
                    node.Children.Add(holder);
                }
            }
            else if (!(isTable && TableKeys.Contains(property.Name)) && property.Name is not ("select_id" or "r_total_time_ms" or "r_loops" or "cost"))
            {
                node.Details[property.Name] = Scalar(value);
            }
        }

        return node;
    }

    /// <summary>Keys of a version 2 node read into the node itself rather than its details.</summary>
    private static readonly HashSet<string> IteratorKeys = new(StringComparer.Ordinal)
    {
        "operation", "inputs", "alias", "table_name", "index_name", "estimated_rows", "estimated_total_cost", "estimated_first_row_cost",
        "actual_rows", "actual_loops", "actual_first_row_ms", "actual_last_row_ms",
    };

    /// <summary>
    /// A node of MySQL's JSON format version 2 (explain_json_format_version = 2, MySQL 9's default): the iterator tree of
    /// the TREE format, each node with its operation text, estimates, measurements and inputs.
    /// </summary>
    private static PlanNode IteratorNode(JsonElement element)
    {
        double? Num(string name) => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        string? Text(string name) => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        var loops = Num("actual_loops");
        var node = new PlanNode(Text("operation") ?? "Operation")
        {
            Relation = Text("alias") ?? Text("table_name"),
            Index = Text("index_name"),
            EstimatedRows = Num("estimated_rows"),
            TotalCost = Num("estimated_total_cost"),
            StartupCost = Num("estimated_first_row_cost"),
            ActualRows = Num("actual_rows"),
            ActualStartupMs = Num("actual_first_row_ms"),
            ActualTotalMs = Num("actual_last_row_ms"),
            Loops = loops is { } l ? (long)l : null,
        };
        foreach (var property in element.EnumerateObject().Where(p => !IteratorKeys.Contains(p.Name)))
        {
            node.Details[property.Name] = Scalar(property.Value);
        }

        if (element.TryGetProperty("inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Array)
        {
            node.Children.AddRange(inputs.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(IteratorNode));
        }

        return node;
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText())),
        _ => value.GetRawText(),
    };

    /// <summary>"ordering_operation" → "Ordering operation".</summary>
    private static string Humanize(string key)
    {
        var words = key.Replace('_', ' ').Replace('-', ' ');
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>
    /// EXPLAIN FORMAT=TREE and EXPLAIN ANALYZE (MySQL 8): one "-> operation  (cost=… rows=…) (actual time=a..b rows=… loops=…)"
    /// line per node, indented four spaces per level.
    /// </summary>
    public static QueryPlan ParseTreePlan(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var stack = new List<(int Depth, PlanNode Node)>();
        PlanNode? root = null;
        var analyzed = false;

        // A line without an arrow continues the previous one (long conditions wrap onto their own lines).
        var lines = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Contains("-> ", StringComparison.Ordinal) || lines.Count == 0)
            {
                lines.Add(line.TrimEnd('\r'));
            }
            else if (line.Trim().Length > 0)
            {
                lines[^1] = lines[^1].TrimEnd() + " " + line.Trim();
            }
        }

        foreach (var line in lines)
        {
            var arrow = line.IndexOf("-> ", StringComparison.Ordinal);
            if (arrow < 0)
            {
                continue;
            }

            var node = TreeNode(line[(arrow + 3)..].TrimEnd());
            analyzed |= node.ActualTotalMs is not null || node.Details.ContainsKey("never_executed");
            var depth = arrow;
            while (stack.Count > 0 && stack[^1].Depth >= depth)
            {
                stack.RemoveAt(stack.Count - 1);
            }

            if (stack.Count == 0)
            {
                if (root is null)
                {
                    root = node;
                }
                else
                {
                    // Several top-level lines: keep them under one root.
                    if (root.Operation != "Query")
                    {
                        var query = new PlanNode("Query");
                        query.Children.Add(root);
                        root = query;
                    }

                    root.Children.Add(node);
                }
            }
            else
            {
                stack[^1].Node.Children.Add(node);
            }

            stack.Add((depth, node));
        }

        root ??= new PlanNode("Query");
        return new QueryPlan(root, text, "text") { Analyzed = analyzed, ExecutionMs = analyzed ? root.ActualTotalMs : null };
    }

    /// <summary>One line of a tree plan: the operation, what it reads (table, index), its condition, and the estimates and measurements in parentheses.</summary>
    internal static PlanNode TreeNode(string line)
    {
        var description = line;
        double? cost = null, rows = null, actualFirst = null, actualLast = null, actualRows = null, loops = null;
        var never = false;
        foreach (Match match in TreeMeasures().Matches(line))
        {
            var body = match.Groups[1].Value;
            if (body.StartsWith("cost=", StringComparison.Ordinal) || body.StartsWith("rows=", StringComparison.Ordinal))
            {
                cost = Measure(body, "cost", last: true);
                rows = Measure(body, "rows");
            }
            else if (body.StartsWith("actual time=", StringComparison.Ordinal))
            {
                actualFirst = Measure(body, "actual time");
                actualLast = Measure(body, "actual time", last: true);
                actualRows = Measure(body, " rows");
                loops = Measure(body, "loops");
            }
            else
            {
                // The pattern matches nothing else.
                never = true;
            }

            description = description.Replace(match.Value, string.Empty, StringComparison.Ordinal);
        }

        description = description.Trim();
        var (operation, relation, index, condition) = SplitOperation(description);
        var node = new PlanNode(operation)
        {
            Relation = relation,
            Index = index,
            TotalCost = cost,
            EstimatedRows = rows,
            ActualStartupMs = actualFirst,
            ActualTotalMs = actualLast,
            ActualRows = actualRows,
            Loops = loops is { } l ? (long)l : null,
        };
        node.Details["description"] = description;
        if (condition is not null)
        {
            node.Details["condition"] = condition;
        }

        if (never)
        {
            node.Details["never_executed"] = "true";
        }

        return node;
    }

    /// <summary>"Table scan on t" → ("Table scan", "t"); "Index lookup on c using idx (a=b)" → (…, "c", "idx", "(a=b)"); "Filter: (x > 1)" → ("Filter", condition).</summary>
    internal static (string Operation, string? Relation, string? Index, string? Condition) SplitOperation(string description)
    {
        var colon = description.IndexOf(": ", StringComparison.Ordinal);
        var on = TreeTarget().Match(description);
        if (on.Success && (colon < 0 || on.Index < colon))
        {
            var rest = on.Groups[4].Value.Trim();
            return (description[..on.Index], on.Groups[1].Value, on.Groups[3].Success ? on.Groups[3].Value : null, rest.Length == 0 ? null : rest);
        }

        if (colon > 0)
        {
            return (description[..colon], null, null, description[(colon + 2)..]);
        }

        var parenthesis = description.IndexOf(" (", StringComparison.Ordinal);
        return parenthesis > 0 ? (description[..parenthesis], null, null, description[(parenthesis + 1)..]) : (description, null, null, null);
    }

    /// <summary>The number after "name=" in a measurement; with <paramref name="last"/>, the second of "a..b" when there are two.</summary>
    private static double? Measure(string body, string name, bool last = false)
    {
        var at = body.IndexOf(name + "=", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var value = body[(at + name.Length + 1)..];
        var end = value.IndexOfAny([' ', ')']);
        value = end < 0 ? value : value[..end];
        var range = value.Split("..");
        return Number(last ? range[^1] : range[0]);
    }

    [GeneratedRegex(@"\(((?:cost|rows|actual time)=[^()]*|never executed)\)")]
    private static partial Regex TreeMeasures();

    [GeneratedRegex(@" on (`[^`]+`|[^\s(]+)( using (`[^`]+`|[^\s(]+))?(.*)$")]
    private static partial Regex TreeTarget();
}
