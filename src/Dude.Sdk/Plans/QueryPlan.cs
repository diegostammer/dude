namespace Dude.Sdk.Plans;

/// <summary>One operation of an execution plan, with estimates and (after EXPLAIN ANALYZE) measurements.</summary>
public sealed class PlanNode(string operation)
{
    /// <summary>Operation name, e.g. "Seq Scan", "Hash Join".</summary>
    public string Operation { get; } = operation;

    /// <summary>Table, index or CTE the node reads, when any.</summary>
    public string? Relation { get; init; }

    public string? Index { get; init; }

    public double? StartupCost { get; init; }

    public double? TotalCost { get; init; }

    public double? EstimatedRows { get; init; }

    public double? ActualRows { get; init; }

    /// <summary>Time to first row in milliseconds (per loop).</summary>
    public double? ActualStartupMs { get; init; }

    /// <summary>Time to last row in milliseconds (per loop).</summary>
    public double? ActualTotalMs { get; init; }

    public long? Loops { get; init; }

    /// <summary>Every other property the engine reported (filters, buffers, sort keys, …).</summary>
    public Dictionary<string, string> Details { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<PlanNode> Children { get; } = [];

    /// <summary>Milliseconds spent in this node alone: its total time (× loops) minus its children's.</summary>
    public double? ExclusiveMs
    {
        get
        {
            if (ActualTotalMs is null)
            {
                return null;
            }

            var own = ActualTotalMs.Value * (Loops ?? 1);
            var children = Children.Sum(c => (c.ActualTotalMs ?? 0) * (c.Loops ?? 1));
            return Math.Max(0, own - children);
        }
    }

    /// <summary>Cost spent in this node alone: its total cost minus its children's.</summary>
    public double? ExclusiveCost =>
        TotalCost is null ? null : Math.Max(0, TotalCost.Value - Children.Sum(c => c.TotalCost ?? 0));

    /// <summary>Actual rows divided by estimated rows; far from 1 means the planner guessed badly.</summary>
    public double? EstimateRatio =>
        ActualRows is null || EstimatedRows is null or 0 ? null : ActualRows.Value * (Loops ?? 1) / EstimatedRows.Value;

    public IEnumerable<PlanNode> Descendants()
    {
        yield return this;
        foreach (var node in Children.SelectMany(c => c.Descendants()))
        {
            yield return node;
        }
    }
}

/// <summary>A query plan: the node tree plus the engine's raw output (text, JSON or XML) for copying.</summary>
public sealed record QueryPlan(PlanNode Root, string RawText, string RawFormat)
{
    /// <summary>True when the plan came from executing the query (EXPLAIN ANALYZE).</summary>
    public bool Analyzed { get; init; }

    public double? PlanningMs { get; init; }

    public double? ExecutionMs { get; init; }
}

/// <summary>What to explain.</summary>
public sealed record ExplainOptions
{
    /// <summary>Execute the statement to measure it. Data-changing statements are rolled back by the driver.</summary>
    public bool Analyze { get; init; }

    public bool Buffers { get; init; }

    public bool Verbose { get; init; }

    public bool Settings { get; init; }

    /// <summary>
    /// The plan format to ask the engine for, by its own name (e.g. MySQL's "traditional", "json" or "tree"); null picks
    /// the richest one the server supports. Engines with one format ignore it.
    /// </summary>
    public string? Format { get; init; }
}

/// <summary>Produces execution plans.</summary>
public interface IPlanProvider
{
    Task<QueryPlan> ExplainAsync(string sql, ExplainOptions options, CancellationToken cancellationToken = default);
}
