using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Dude.Sdk;
using Dude.Sdk.Plans;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Execution plans as showplan XML: estimated plans with SET SHOWPLAN_XML (nothing runs), actual plans with SET
/// STATISTICS XML (the batch runs inside a transaction, or under a savepoint, that is rolled back). Every statement's
/// operator tree goes into the plan model with costs, rows, I/O, warnings and missing-index suggestions.
/// </summary>
public sealed partial class SqlServerSession : IPlanProvider
{
    /// <summary>The XML namespace of showplan documents.</summary>
    internal static readonly XNamespace Showplan = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    /// <summary>The column name SQL Server gives the plan result sets of SET STATISTICS XML.</summary>
    internal const string PlanColumn = "Microsoft SQL Server 2005 XML Showplan";

    /// <summary>
    /// The plan of a showplan XML document (a .sqlplan file, a cached or a live plan); actual when it carries run-time
    /// counts. Throws <see cref="System.Xml.XmlException"/> when the text is not XML.
    /// </summary>
    public static QueryPlan ParseShowplan(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return ParsePlans([xml.Trim()], xml.Contains("<RunTimeInformation", StringComparison.Ordinal));
    }

    public Task<QueryPlan> ExplainAsync(string sql, ExplainOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(options);
        return LockedAsync(async () =>
        {
            var documents = options.Analyze
                ? await ActualPlansAsync(sql, cancellationToken).ConfigureAwait(false)
                : await EstimatedPlansAsync(sql, cancellationToken).ConfigureAwait(false);
            return ParsePlans(documents, options.Analyze);
        });
    }

    private async Task<List<string>> EstimatedPlansAsync(string sql, CancellationToken cancellationToken)
    {
        await RunSilentAsync("SET SHOWPLAN_XML ON", cancellationToken).ConfigureAwait(false);
        List<string> documents;
        try
        {
            documents = await PlanDocumentsAsync(sql, all: true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await SwitchOffAsync("SET SHOWPLAN_XML OFF").ConfigureAwait(false);
            throw e.Rethrow();
        }

        await SwitchOffAsync("SET SHOWPLAN_XML OFF").ConfigureAwait(false);
        return documents;
    }

    /// <summary>Runs the batch with SET STATISTICS XML inside a transaction (a savepoint in an open one) and rolls its changes back.</summary>
    private async Task<List<string>> ActualPlansAsync(string sql, CancellationToken cancellationToken)
    {
        var nested = TransactionStatus != TransactionStatus.Idle;
        await RunSilentAsync(nested ? "SAVE TRANSACTION dude_explain" : "BEGIN TRANSACTION", cancellationToken).ConfigureAwait(false);
        async Task UndoAsync()
        {
            if (IsOpen)
            {
                await RunSilentAsync(
                    nested ? "IF XACT_STATE() = 1 ROLLBACK TRANSACTION dude_explain" : "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION",
                    CancellationToken.None).ConfigureAwait(false);
            }
        }

        List<string> documents;
        try
        {
            documents = await StatisticsPlansAsync(sql, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await UndoAsync().ConfigureAwait(false);
            throw e.Rethrow();
        }

        await UndoAsync().ConfigureAwait(false);
        return documents;
    }

    /// <summary>The batch's actual plans, with SET STATISTICS XML on while it runs.</summary>
    private async Task<List<string>> StatisticsPlansAsync(string sql, CancellationToken cancellationToken)
    {
        await RunSilentAsync("SET STATISTICS XML ON", cancellationToken).ConfigureAwait(false);
        List<string> documents;
        try
        {
            documents = await PlanDocumentsAsync(sql, all: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await SwitchOffAsync("SET STATISTICS XML OFF").ConfigureAwait(false);
            throw e.Rethrow();
        }

        await SwitchOffAsync("SET STATISTICS XML OFF").ConfigureAwait(false);
        return documents;
    }

    /// <summary>Switches a plan option off again; on a connection that broke there is nothing to switch, and the failure that broke it stays the one reported.</summary>
    private async Task SwitchOffAsync(string sql)
    {
        if (IsOpen)
        {
            await RunSilentAsync(sql, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The showplan documents among the batch's results: every result (<paramref name="all"/>) or those of the plan column.</summary>
    private async Task<List<string>> PlanDocumentsAsync(string sql, bool all, CancellationToken cancellationToken)
    {
        var documents = new List<string>();
        await using var command = new SqlCommand(sql, _connection) { CommandTimeout = 0 };
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        do
        {
            var isPlan = reader.FieldCount == 1 && (all || reader.GetName(0) == PlanColumn);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (isPlan && !reader.IsDBNull(0))
                {
                    documents.Add(reader.GetString(0));
                }
            }
        }
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
        return documents;
    }

    /// <summary>
    /// The plan of a batch: one statement's tree as the root, or a "Batch" root over several statements. The raw text is
    /// the showplan XML (several documents one after the other when the server sent one per statement).
    /// </summary>
    internal static QueryPlan ParsePlans(IReadOnlyList<string> documents, bool analyzed)
    {
        var statements = new List<PlanNode>();
        double? compile = null;
        double? elapsed = null;
        foreach (var document in documents)
        {
            foreach (var statement in XDocument.Parse(document).Descendants().Where(IsStatement))
            {
                statements.Add(StatementNode(statement));
                var plan = statement.Element(Showplan + "QueryPlan");
                compile = Sum(compile, Number(plan?.Attribute("CompileTime")));
                elapsed = Sum(elapsed, Number(plan?.Element(Showplan + "QueryTimeStats")?.Attribute("ElapsedTime")));
            }
        }

        if (statements.Count == 0)
        {
            throw new InvalidOperationException("The server returned no execution plan for this batch.");
        }

        var root = statements.Count == 1 ? statements[0] : new PlanNode("Batch") { TotalCost = statements.Sum(s => s.TotalCost ?? 0) };
        if (statements.Count > 1)
        {
            root.Children.AddRange(statements);
        }

        return new QueryPlan(root, string.Join("\n", documents), "xml") { Analyzed = analyzed, PlanningMs = compile, ExecutionMs = elapsed };
    }

    /// <summary>
    /// A statement element of a showplan (StmtSimple, StmtCond, StmtCursor, StmtUseDb, …): with its text, or with a plan
    /// (cached and live plans leave the text out).
    /// </summary>
    private static bool IsStatement(XElement element) =>
        element.Name.Namespace == Showplan && element.Name.LocalName.StartsWith("Stmt", StringComparison.Ordinal)
        && (element.Attribute("StatementText") is not null || element.Element(Showplan + "QueryPlan") is not null);

    private static double? Sum(double? total, double? value) => value is { } v ? (total ?? 0) + v : total;

    /// <summary>A statement: its type as the operation, its text, cost, rows and plan-level facts, and its operator tree.</summary>
    internal static PlanNode StatementNode(XElement statement)
    {
        var plan = statement.Element(Showplan + "QueryPlan");
        var node = new PlanNode((string?)statement.Attribute("StatementType") ?? statement.Name.LocalName)
        {
            TotalCost = Number(statement.Attribute("StatementSubTreeCost")),
            EstimatedRows = Number(statement.Attribute("StatementEstRows")),
        };
        var details = node.Details;
        AddIf(details, "Statement", (string?)statement.Attribute("StatementText"));
        AddIf(details, "Optimization level", (string?)statement.Attribute("StatementOptmLevel"));
        AddIf(details, "Early abort reason", (string?)statement.Attribute("StatementOptmEarlyAbortReason"));
        AddIf(details, "Cardinality estimation model", (string?)statement.Attribute("CardinalityEstimationModelVersion"));
        AddIf(details, "Query hash", (string?)statement.Attribute("QueryHash"));
        AddIf(details, "Query plan hash", (string?)statement.Attribute("QueryPlanHash"));
        if (plan is not null)
        {
            AddIf(details, "Degree of parallelism", (string?)plan.Attribute("DegreeOfParallelism"));
            AddIf(details, "Compile time (ms)", (string?)plan.Attribute("CompileTime"));
            AddIf(details, "Cached plan size (KB)", (string?)plan.Attribute("CachedPlanSize"));
            AddIf(details, "Memory grant (KB)", (string?)plan.Element(Showplan + "MemoryGrantInfo")?.Attribute("GrantedMemory"));
            AddIf(details, "Warnings", Warnings(plan.Element(Showplan + "Warnings")));
            AddIf(details, "Missing indexes", MissingIndexes(plan.Element(Showplan + "MissingIndexes")));
            if (plan.Element(Showplan + "QueryTimeStats") is { } times)
            {
                AddIf(details, "CPU time (ms)", (string?)times.Attribute("CpuTime"));
                AddIf(details, "Elapsed time (ms)", (string?)times.Attribute("ElapsedTime"));
            }

            if (plan.Element(Showplan + "RelOp") is { } relOp)
            {
                node.Children.Add(OperatorNode(relOp));
            }
        }

        return node;
    }

    /// <summary>
    /// An operator (RelOp): physical operation, the object it reads, estimates (rows over all executions), and the runtime
    /// counters of an actual plan summed over threads (rows and time per execution, as the plan model counts them).
    /// </summary>
    internal static PlanNode OperatorNode(XElement relOp)
    {
        var physical = (string?)relOp.Attribute("PhysicalOp") ?? "Operator";
        var logical = (string?)relOp.Attribute("LogicalOp");
        var target = relOp.Elements().Where(e => e.Name.LocalName is not ("OutputList" or "Warnings" or "MemoryFractions" or "RunTimeInformation" or "RunTimePartitionSummary" or "InternalInfo"))
            .Select(e => e.Elements(Showplan + "Object").FirstOrDefault()).FirstOrDefault(o => o is not null);
        var executions = 1 + (Number(relOp.Attribute("EstimateRebinds")) ?? 0) + (Number(relOp.Attribute("EstimateRewinds")) ?? 0);
        var threads = relOp.Element(Showplan + "RunTimeInformation")?.Elements(Showplan + "RunTimeCountersPerThread").ToList() ?? [];
        long? loops = threads.Count == 0 ? null : threads.Sum(t => (long?)Number(t.Attribute("ActualExecutions")) ?? 0);
        var actualRows = threads.Count == 0 ? (double?)null : threads.Sum(t => Number(t.Attribute("ActualRows")) ?? 0);
        var elapsed = threads.Select(t => Number(t.Attribute("ActualElapsedms"))).Where(v => v is not null).Max();
        var perLoop = loops is > 0 ? loops.Value : 1;
        var node = new PlanNode(physical)
        {
            Relation = target is null ? null : Name(target, "Schema", "Table"),
            Index = target is null ? null : Name(target, "Index"),
            TotalCost = Number(relOp.Attribute("EstimatedTotalSubtreeCost")),
            EstimatedRows = Number(relOp.Attribute("EstimateRows")) * executions,
            ActualRows = actualRows / perLoop,
            ActualTotalMs = elapsed / perLoop,
            Loops = loops,
        };
        var details = node.Details;
        AddIf(details, "Logical operation", logical == physical ? null : logical);
        AddIf(details, "Node", (string?)relOp.Attribute("NodeId"));
        AddIf(details, "Estimated I/O cost", (string?)relOp.Attribute("EstimateIO"));
        AddIf(details, "Estimated CPU cost", (string?)relOp.Attribute("EstimateCPU"));
        AddIf(details, "Estimated rows per execution", (string?)relOp.Attribute("EstimateRows"));
        AddIf(details, "Estimated executions", executions == 1 ? null : executions.ToString(CultureInfo.InvariantCulture));
        AddIf(details, "Estimated rows read", (string?)relOp.Attribute("EstimatedRowsRead"));
        AddIf(details, "Table cardinality", (string?)relOp.Attribute("TableCardinality"));
        AddIf(details, "Average row size", (string?)relOp.Attribute("AvgRowSize"));
        AddIf(details, "Execution mode", (string?)relOp.Attribute("EstimatedExecutionMode"));
        AddIf(details, "Parallel", (string?)relOp.Attribute("Parallel") is "1" or "true" ? "true" : null);
        AddIf(details, "Output", Columns(relOp.Element(Showplan + "OutputList")));
        AddIf(details, "Warnings", Warnings(relOp.Element(Showplan + "Warnings")));
        foreach (var operation in relOp.Elements().Where(e => e.Name.LocalName is not ("OutputList" or "Warnings" or "RunTimeInformation" or "MemoryFractions")))
        {
            AddIf(details, "Seek predicate", Scalars(operation.Element(Showplan + "SeekPredicates")));
            AddIf(details, "Predicate", Scalars(operation.Element(Showplan + "Predicate")));
            AddIf(details, "Ordered", (string?)operation.Attribute("Ordered"));
        }

        foreach (var (counter, label) in RuntimeCounters)
        {
            var values = threads.Select(t => Number(t.Attribute(counter))).Where(v => v is not null).ToList();
            AddIf(details, label, values.Count == 0 ? null : values.Sum()!.Value.ToString(CultureInfo.InvariantCulture));
        }

        node.Children.AddRange(ChildOperators(relOp).Select(OperatorNode));
        return node;
    }

    /// <summary>Per-thread runtime counters an actual plan reports, summed into the operator's details.</summary>
    private static readonly (string Counter, string Label)[] RuntimeCounters =
    [
        ("ActualCPUms", "Actual CPU (ms)"),
        ("ActualLogicalReads", "Actual logical reads"),
        ("ActualPhysicalReads", "Actual physical reads"),
        ("ActualReadAheads", "Actual read-ahead reads"),
        ("ActualScans", "Actual scans"),
        ("ActualRowsRead", "Actual rows read"),
        ("ActualLobLogicalReads", "Actual LOB logical reads"),
        ("ActualRebinds", "Actual rebinds"),
        ("ActualRewinds", "Actual rewinds"),
    ];

    /// <summary>The operators directly below one: the RelOp descendants with no other RelOp between them.</summary>
    internal static IEnumerable<XElement> ChildOperators(XElement relOp) =>
        relOp.Descendants(Showplan + "RelOp").Where(d => d.Ancestors(Showplan + "RelOp").First() == relOp);

    /// <summary>[schema].[table] or [index] of an Object element, without the brackets.</summary>
    private static string? Name(XElement target, params string[] parts)
    {
        var names = parts.Select(p => ((string?)target.Attribute(p))?.Trim('[', ']')).Where(n => !string.IsNullOrEmpty(n)).ToList();
        return names.Count == 0 ? null : string.Join('.', names);
    }

    /// <summary>The columns of an output list, as table.column.</summary>
    private static string? Columns(XElement? list)
    {
        var columns = list?.Elements(Showplan + "ColumnReference").Select(c => string.Join('.', new[] { (string?)c.Attribute("Table"), (string?)c.Attribute("Column") }
            .Where(p => !string.IsNullOrEmpty(p)).Select(p => p!.Trim('[', ']')))).ToList();
        return columns is null or { Count: 0 } ? null : string.Join(", ", columns);
    }

    /// <summary>The outermost scalar expressions under an element, as the server wrote them.</summary>
    private static string? Scalars(XElement? element)
    {
        var texts = element?.Descendants(Showplan + "ScalarOperator")
            .Where(s => s.Ancestors().TakeWhile(a => a != element).All(a => a.Name != Showplan + "ScalarOperator"))
            .Select(s => (string?)s.Attribute("ScalarString")).OfType<string>().ToList();
        return texts is null or { Count: 0 } ? null : string.Join(" AND ", texts);
    }

    /// <summary>Warnings (implicit conversions, spills, missing statistics, …) as "Name: attributes" lines.</summary>
    internal static string? Warnings(XElement? warnings)
    {
        if (warnings is null)
        {
            return null;
        }

        var lines = warnings.Attributes().Where(a => a.Value is "1" or "true").Select(a => a.Name.LocalName)
            .Concat(warnings.Elements().Select(e =>
            {
                var attributes = string.Join(", ", e.Attributes().Select(a => $"{a.Name.LocalName}={a.Value}"));
                var children = string.Join(", ", e.Descendants().Where(d => d.Attribute("Column") is not null).Select(d => ((string?)d.Attribute("Column"))!.Trim('[', ']')));
                return e.Name.LocalName + (attributes.Length > 0 ? ": " + attributes : string.Empty) + (children.Length > 0 ? " (" + children + ")" : string.Empty);
            })).ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>The optimizer's missing-index suggestions as CREATE INDEX statements with their estimated impact.</summary>
    internal static string? MissingIndexes(XElement? missing)
    {
        if (missing is null)
        {
            return null;
        }

        var statements = new List<string>();
        foreach (var group in missing.Elements(Showplan + "MissingIndexGroup"))
        {
            foreach (var index in group.Elements(Showplan + "MissingIndex"))
            {
                string Usage(string usage) => string.Join(", ", index.Elements(Showplan + "ColumnGroup").Where(g => (string?)g.Attribute("Usage") == usage)
                    .SelectMany(g => g.Elements(Showplan + "Column")).Select(c => (string)c.Attribute("Name")!));
                var keys = string.Join(", ", new[] { Usage("EQUALITY"), Usage("INEQUALITY") }.Where(u => u.Length > 0));
                var include = Usage("INCLUDE");
                var text = new StringBuilder($"CREATE NONCLUSTERED INDEX [IX_suggested] ON {index.Attribute("Schema")?.Value}.{index.Attribute("Table")?.Value} ({keys})");
                if (include.Length > 0)
                {
                    text.Append(CultureInfo.InvariantCulture, $" INCLUDE ({include})");
                }

                text.Append(CultureInfo.InvariantCulture, $"; -- impact {group.Attribute("Impact")?.Value}%");
                statements.Add(text.ToString());
            }
        }

        return statements.Count == 0 ? null : string.Join("\n", statements);
    }

    private static double? Number(XAttribute? attribute) =>
        attribute is not null && double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static void AddIf(Dictionary<string, string> details, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            details[key] = value;
        }
    }
}
