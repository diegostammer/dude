using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Dude.Sdk;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.SqlServer;

/// <summary>An index the advisor recommends: its table, key columns (equality, then inequality) and included columns.</summary>
public sealed record IndexRecommendation(string Schema, string Table, IReadOnlyList<string> Keys, IReadOnlyList<string> Include, double Impact)
{
    /// <summary>The index's name: dude_ix_ with the table and key columns, cut to fit.</summary>
    public string Name
    {
        get
        {
            var name = $"dude_ix_{Table}_{string.Join("_", Keys)}";
            return name.Length <= 120 ? name : name[..120];
        }
    }

    /// <summary>The table and key columns, which two recommendations share when they are the same index.</summary>
    public string Key => $"{Schema}.{Table}({string.Join(",", Keys)})";

    public string Create =>
        $"CREATE NONCLUSTERED INDEX {TSql.Name(Name)} ON {TSql.Name(Schema)}.{TSql.Name(Table)} ({Names(Keys)})"
        + (Include.Count > 0 ? $" INCLUDE ({Names(Include)})" : string.Empty) + ";";

    private static string Names(IEnumerable<string> columns) => string.Join(", ", columns.Select(TSql.Name));
}

/// <summary>Statistics the advisor recommends on a column the optimizer found none for.</summary>
public sealed record StatisticsRecommendation(string Schema, string Table, string Column)
{
    public string Name => $"dude_st_{Table}_{Column}";

    public string Create => $"CREATE STATISTICS {TSql.Name(Name)} ON {TSql.Name(Schema)}.{TSql.Name(Table)} ({TSql.Name(Column)});";
}

/// <summary>A statement of the workload: its estimated cost now and with the recommendations, the indexes it would use, or why it was left out.</summary>
public sealed record TunedStatement(int Number, string Text, double Before, double After, IReadOnlyList<string> Uses, string? Error = null)
{
    /// <summary>How much cheaper the recommendations make it (0–1; negative when dearer).</summary>
    public double Improvement => Before <= 0 ? 0 : 1 - (After / Before);
}

/// <summary>What the advisor found: the statements' costs, the recommended indexes and statistics, and whether the time budget ran out.</summary>
public sealed record TuningReport(IReadOnlyList<TunedStatement> Statements, IReadOnlyList<IndexRecommendation> Indexes, IReadOnlyList<StatisticsRecommendation> Statistics, bool OutOfTime)
{
    private IEnumerable<TunedStatement> Analyzed => Statements.Where(s => s.Error is null);

    /// <summary>How much cheaper the whole workload gets (0–1), by estimated cost.</summary>
    public double Improvement => Analyzed.Sum(s => s.Before) is var before and > 0 ? 1 - (Analyzed.Sum(s => s.After) / before) : 0;

    /// <summary>The recommendations as one script.</summary>
    public string Script => string.Join("\n", Indexes.Select(i => i.Create).Concat(Statistics.Select(s => s.Create)));

    /// <summary>The summary and the statements' costs as text, for a report file.</summary>
    public string Summary()
    {
        var text = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;
        text.AppendLine(culture, $"Statements analyzed: {Analyzed.Count()} of {Statements.Count}{(OutOfTime ? " (time budget reached)" : string.Empty)}");
        text.AppendLine(culture, $"Estimated improvement: {Improvement:P1}");
        text.AppendLine(culture, $"Indexes recommended: {Indexes.Count}");
        text.AppendLine(culture, $"Statistics recommended: {Statistics.Count}");
        text.AppendLine();
        text.AppendLine("Statement cost report");
        foreach (var statement in Statements)
        {
            text.AppendLine(statement.Error is { } error
                ? string.Create(culture, $"{statement.Number}\tnot analyzed: {error}")
                : string.Create(culture, $"{statement.Number}\t{statement.Before:0.####}\t{statement.After:0.####}\t{statement.Improvement:P1}\t{string.Join(", ", statement.Uses)}"));
        }

        text.AppendLine();
        text.AppendLine("Index usage report");
        foreach (var index in Indexes)
        {
            text.AppendLine(culture, $"{index.Name}\t{string.Join(", ", Statements.Where(s => s.Uses.Contains(index.Name)).Select(s => s.Number))}");
        }

        text.AppendLine();
        text.AppendLine("Recommendations");
        text.AppendLine(Script);
        return text.ToString();
    }
}

/// <summary>A query hint tried on a statement, how long the statement took with it, or the error it gave.</summary>
public sealed record HintTrial(string Hint, double Milliseconds, string? Error = null);

/// <summary>The hints tried within the time budget, and the best one when it beats the statement as it is.</summary>
public sealed record HintReport(IReadOnlyList<HintTrial> Trials, bool OutOfTime)
{
    public HintTrial? Baseline => Trials.FirstOrDefault(t => t.Hint.Length == 0 && t.Error is null);

    /// <summary>The fastest hint, when it is at least a tenth faster than no hint.</summary>
    public HintTrial? Best => Baseline is { } baseline
        ? Trials.Where(t => t.Hint.Length > 0 && t.Error is null && t.Milliseconds < baseline.Milliseconds * 0.9).MinBy(t => t.Milliseconds)
        : null;
}

/// <summary>
/// A tuning advisor for SQL Server: a workload (a script, a trace table, the plan cache or Query Store) is compiled
/// for its estimated plans; the indexes and statistics the optimizer missed are recommended, and created in a
/// transaction that is rolled back to estimate how much cheaper they make each statement. A hint advisor runs a
/// statement with each query hint in turn, within a time budget, and recommends the fastest.
/// </summary>
public static partial class TuningAdvisor
{
    private static readonly XNamespace Showplan = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    /// <summary>The hints the hint advisor tries (the first, none, is the statement as it is).</summary>
    public static IReadOnlyList<string> Hints { get; } =
    [
        string.Empty, "HASH JOIN", "MERGE JOIN", "LOOP JOIN", "FORCE ORDER", "MAXDOP 1", "RECOMPILE", "HASH GROUP", "ORDER GROUP",
        "OPTIMIZE FOR UNKNOWN", "USE HINT('DISABLE_OPTIMIZER_ROWGOAL')", "USE HINT('FORCE_LEGACY_CARDINALITY_ESTIMATION')",
    ];

    [GeneratedRegex(@"^\s*GO\s*(--.*)?$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Go();

    [GeneratedRegex(@"^\s*USE\s", RegexOptions.IgnoreCase)]
    private static partial Regex Use();

    /// <summary>The batches of a script (split at GO lines); empty ones and USE batches are left out.</summary>
    public static IReadOnlyList<string> Split(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return [.. Go().Split(script).Select(b => b.Trim()).Where(b => b.Length > 0 && !b.StartsWith("--", StringComparison.Ordinal) && !Use().IsMatch(b))];
    }

    /// <summary>
    /// A statement the server parameterized, "(@1 int,@2 varchar(8000))SELECT … @1", made one that compiles on its own:
    /// the parameters declared first. Other statements stay as they are.
    /// </summary>
    public static string Declared(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.StartsWith("(@", StringComparison.Ordinal))
        {
            return text;
        }

        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return $"DECLARE {text[1..i]};\n{text[(i + 1)..].TrimStart()}";
            }
        }

        return text;
    }

    /// <summary>
    /// The statements that took the most CPU in the database, from the plan cache: the batch (whose parameters a
    /// parameterized statement needs) and the statement.
    /// </summary>
    public static string PlanCacheQuery(int top) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT TOP ({top}) t.text AS batch,
          SUBSTRING(t.text, s.statement_start_offset / 2 + 1, (CASE s.statement_end_offset WHEN -1 THEN DATALENGTH(t.text) ELSE s.statement_end_offset END - s.statement_start_offset) / 2 + 1) AS statement
        FROM sys.dm_exec_query_stats s CROSS APPLY sys.dm_exec_sql_text(s.sql_handle) t
        CROSS APPLY sys.dm_exec_plan_attributes(s.plan_handle) a
        WHERE a.attribute = N'dbid' AND CAST(a.value AS int) = DB_ID() AND t.text NOT LIKE N'%sys.dm_exec_%' AND t.text NOT LIKE N'%SHOWPLAN%'
        ORDER BY s.total_worker_time DESC;
        """);

    /// <summary>A statement of the plan cache with the parameters of its batch, when the batch was parameterized.</summary>
    public static string FromPlanCache(string batch, string statement)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(statement);
        return Declared(batch) is var declared && declared != batch && !statement.StartsWith("(@", StringComparison.Ordinal)
            ? declared[..(declared.IndexOf(";\n", StringComparison.Ordinal) + 2)] + statement.Trim()
            : statement.Trim();
    }

    /// <summary>The queries that took longest in all, from Query Store.</summary>
    public static string QueryStoreQuery(int top) => string.Create(CultureInfo.InvariantCulture, $"""
        SELECT TOP ({top}) t.query_sql_text AS statement
        FROM sys.query_store_query_text t
        JOIN sys.query_store_query q ON q.query_text_id = t.query_text_id
        JOIN sys.query_store_plan p ON p.query_id = q.query_id
        JOIN sys.query_store_runtime_stats s ON s.plan_id = p.plan_id
        WHERE q.is_internal_query = 0 AND t.query_sql_text NOT LIKE N'%sys.%'
        GROUP BY t.query_sql_text
        ORDER BY SUM(s.count_executions * s.avg_duration) DESC;
        """);

    /// <summary>The batches and calls a trace saved to a table recorded (SQL:BatchCompleted, RPC:Completed).</summary>
    public static string TraceTableQuery(string table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var parts = table.Split('.', StringSplitOptions.TrimEntries).Select(p => TSql.Name(p.Trim('[', ']')));
        return $"SELECT CAST(TextData AS nvarchar(max)) AS statement FROM {string.Join(".", parts)} WHERE EventClass IN (10, 12) AND TextData IS NOT NULL ORDER BY RowNumber;";
    }

    /// <summary>The estimated cost of a plan: the sum of its statements' subtree costs.</summary>
    public static double Cost(XDocument plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Descendants(Showplan + "StmtSimple")
            .Sum(s => double.TryParse((string?)s.Attribute("StatementSubTreeCost"), NumberStyles.Float, CultureInfo.InvariantCulture, out var cost) ? cost : 0);
    }

    private static string Bare(string? name) => (name ?? string.Empty).Trim('[', ']');

    /// <summary>The indexes a plan says are missing.</summary>
    public static IReadOnlyList<IndexRecommendation> MissingIndexes(XDocument plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return
        [
            .. from g in plan.Descendants(Showplan + "MissingIndexGroup")
               from i in g.Elements(Showplan + "MissingIndex")
               let columns = i.Elements(Showplan + "ColumnGroup").SelectMany(c => c.Elements(Showplan + "Column").Select(col => ((string?)c.Attribute("Usage"), Bare((string?)col.Attribute("Name"))))).ToList()
               select new IndexRecommendation(
                   Bare((string?)i.Attribute("Schema")),
                   Bare((string?)i.Attribute("Table")),
                   [.. columns.Where(c => c.Item1 == "EQUALITY").Concat(columns.Where(c => c.Item1 == "INEQUALITY")).Select(c => c.Item2)],
                   [.. columns.Where(c => c.Item1 == "INCLUDE").Select(c => c.Item2)],
                   double.TryParse((string?)g.Attribute("Impact"), NumberStyles.Float, CultureInfo.InvariantCulture, out var impact) ? impact : 0),
        ];
    }

    /// <summary>The columns a plan warns have no statistics.</summary>
    public static IReadOnlyList<StatisticsRecommendation> MissingStatistics(XDocument plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return
        [
            .. plan.Descendants(Showplan + "ColumnsWithNoStatistics").Elements(Showplan + "ColumnReference")
                .Select(c => new StatisticsRecommendation(Bare((string?)c.Attribute("Schema")), Bare((string?)c.Attribute("Table")), Bare((string?)c.Attribute("Column"))))
                .Where(s => s.Table.Length > 0 && s.Column.Length > 0),
        ];
    }

    /// <summary>The recommended indexes a plan reads.</summary>
    public static IReadOnlyList<string> IndexesUsed(XDocument plan, IEnumerable<IndexRecommendation> indexes)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(indexes);
        var used = plan.Descendants(Showplan + "Object").Select(o => Bare((string?)o.Attribute("Index"))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. indexes.Select(i => i.Name).Where(used.Contains)];
    }

    /// <summary>One recommendation per index: the same keys merge, their included columns joined and the larger impact kept.</summary>
    public static IReadOnlyList<IndexRecommendation> Merge(IEnumerable<IndexRecommendation> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        return
        [
            .. indexes.GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First() with { Include = [.. g.SelectMany(i => i.Include).Distinct(StringComparer.OrdinalIgnoreCase)], Impact = g.Max(i => i.Impact) })
                .OrderByDescending(i => i.Impact),
        ];
    }

    /// <summary>A statement with a query hint: OPTION (hint) added at its end (none: as it is).</summary>
    public static string WithHint(string statement, string hint)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(hint);
        var text = statement.Trim().TrimEnd(';').TrimEnd();
        return hint.Length == 0 ? text + ";" : $"{text}\nOPTION ({hint});";
    }

    /// <summary>The estimated plans of a batch (SET SHOWPLAN_XML), in the transaction when there is one.</summary>
    internal static async Task<XDocument> PlanAsync(SqlConnection connection, SqlTransaction? transaction, string batch, CancellationToken cancellation)
    {
        await RunAsync(connection, transaction, "SET SHOWPLAN_XML ON;", cancellation).ConfigureAwait(false);
        XDocument plans;
        try
        {
            plans = await ReadPlansAsync(connection, transaction, batch, cancellation).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await RunAsync(connection, transaction, "SET SHOWPLAN_XML OFF;", CancellationToken.None).ConfigureAwait(false);
            throw e.Rethrow();
        }

        await RunAsync(connection, transaction, "SET SHOWPLAN_XML OFF;", CancellationToken.None).ConfigureAwait(false);
        return plans;
    }

    /// <summary>The plans SHOWPLAN_XML returns for a batch, one per statement.</summary>
    private static async Task<XDocument> ReadPlansAsync(SqlConnection connection, SqlTransaction? transaction, string batch, CancellationToken cancellation)
    {
        var plans = new XElement("plans");
        await using var command = new SqlCommand(batch, connection, transaction);
        await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        do
        {
            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
                plans.Add(XElement.Parse(reader.GetString(0)));
            }
        }
        while (await reader.NextResultAsync(cancellation).ConfigureAwait(false));
        return new XDocument(plans);
    }

    /// <summary>Runs a statement and reads past every row of every result.</summary>
    private static async Task DrainAsync(SqlConnection connection, SqlTransaction transaction, string sql, int timeout, CancellationToken cancellation)
    {
        await using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = timeout };
        await using var reader = await command.ExecuteReaderAsync(cancellation).ConfigureAwait(false);
        do
        {
            while (await reader.ReadAsync(cancellation).ConfigureAwait(false))
            {
            }
        }
        while (await reader.NextResultAsync(cancellation).ConfigureAwait(false));
    }

    private static async Task RunAsync(SqlConnection connection, SqlTransaction? transaction, string sql, CancellationToken cancellation)
    {
        await using var command = new SqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Analyzes a workload on an open connection to its database: each statement's estimated plan, the indexes and
    /// statistics it misses, and its cost with them (they are made in a transaction that is rolled back). Statements
    /// past the time budget are left out.
    /// </summary>
    public static async Task<TuningReport> AnalyzeAsync(SqlConnection connection, IReadOnlyList<string> workload, bool indexes, bool statistics, TimeSpan budget, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(workload);
        var clock = Stopwatch.StartNew();
        var outOfTime = false;
        var before = new List<(int Number, string Text, double Cost, string? Error)>();
        var missing = new List<IndexRecommendation>();
        var noStatistics = new List<StatisticsRecommendation>();
        for (var i = 0; i < workload.Count; i++)
        {
            if (clock.Elapsed > budget)
            {
                outOfTime = true;
                break;
            }

            var text = Declared(workload[i]);
            try
            {
                var plan = await PlanAsync(connection, null, text, cancellation).ConfigureAwait(false);
                before.Add((i + 1, text, Cost(plan), null));
                missing.AddRange(MissingIndexes(plan));
                noStatistics.AddRange(MissingStatistics(plan));
            }
            catch (SqlException e)
            {
                before.Add((i + 1, text, 0, e.Message));
            }
        }

        var recommended = indexes ? Merge(missing) : [];
        IReadOnlyList<StatisticsRecommendation> stats = statistics ? [.. noStatistics.Distinct()] : [];
        if (recommended.Count + stats.Count == 0)
        {
            return new TuningReport([.. before.Select(b => new TunedStatement(b.Number, b.Text, b.Cost, b.Cost, [], b.Error))], [], [], outOfTime);
        }

        var tuned = new List<TunedStatement>();
        await using (var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false))
        {
            try
            {
                foreach (var create in recommended.Select(r => r.Create).Concat(stats.Select(s => s.Create)))
                {
                    await RunAsync(connection, transaction, create, cancellation).ConfigureAwait(false);
                }

                foreach (var (number, text, cost, error) in before)
                {
                    if (error is not null)
                    {
                        tuned.Add(new TunedStatement(number, text, 0, 0, [], error));
                        continue;
                    }

                    var plan = await PlanAsync(connection, transaction, text, cancellation).ConfigureAwait(false);
                    tuned.Add(new TunedStatement(number, text, cost, Cost(plan), IndexesUsed(plan, recommended)));
                }
            }
            catch (Exception e)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw e.Rethrow();
            }

            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }

        return new TuningReport(tuned, recommended, stats, outOfTime);
    }

    /// <summary>
    /// Runs a statement as it is and with each hint (the best of <paramref name="runs"/> runs), discarding its rows
    /// and rolling back what it changes, until the time budget runs out.
    /// </summary>
    public static async Task<HintReport> RecommendHintsAsync(SqlConnection connection, string statement, TimeSpan budget, int runs = 3, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(statement);
        var clock = Stopwatch.StartNew();
        var trials = new List<HintTrial>();
        foreach (var hint in Hints)
        {
            if (clock.Elapsed > budget)
            {
                return new HintReport(trials, true);
            }

            var best = double.MaxValue;
            string? error = null;
            for (var run = 0; run < Math.Max(1, runs) && error is null; run++)
            {
                await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellation).ConfigureAwait(false);
                var watch = Stopwatch.StartNew();
                try
                {
                    await DrainAsync(connection, transaction, WithHint(statement, hint), Math.Max(1, (int)Math.Ceiling((budget - clock.Elapsed).TotalSeconds)), cancellation).ConfigureAwait(false);
                    best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                }
                catch (SqlException e)
                {
                    error = e.Message;
                }

                // Any other failure (cancellation) leaves through the await using, whose disposal rolls the transaction back.
                // An error that ended the transaction on the server has already rolled it back.
                if (transaction.Connection is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }

            trials.Add(error is null ? new HintTrial(hint, best) : new HintTrial(hint, 0, error));
        }

        return new HintReport(trials, false);
    }
}
