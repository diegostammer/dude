using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Dude.App.Localization;
using Dude.Core.History;
using Dude.Sdk.Plans;

namespace Dude.App.ViewModels;

/// <summary>One operation of an execution plan as the plan tree shows it.</summary>
public sealed class PlanRowViewModel
{
    public PlanRowViewModel(PlanNode node, double total, bool byTime)
    {
        Node = node;
        Children = [.. node.Children.Select(c => new PlanRowViewModel(c, total, byTime))];
        var own = byTime ? node.ExclusiveMs : node.ExclusiveCost;
        Share = total > 0 && own is { } part ? part / total : 0;
    }

    public PlanNode Node { get; }

    public IReadOnlyList<PlanRowViewModel> Children { get; }

    public string Operation => Node.Relation is { } relation
        ? $"{Node.Operation} · {relation}{(Node.Index is { } index ? " · " + index : string.Empty)}"
        : Node.Operation;

    public string Cost => Node.TotalCost is { } total ? string.Format(CultureInfo.CurrentCulture, "{0:0.##}..{1:0.##}", Node.StartupCost ?? 0, total) : string.Empty;

    public string Rows => Node.ActualRows is { } actual
        ? string.Format(CultureInfo.CurrentCulture, "{0:0} / {1:0}", Node.EstimatedRows ?? 0, actual * (Node.Loops ?? 1))
        : string.Format(CultureInfo.CurrentCulture, "{0:0}", Node.EstimatedRows ?? 0);

    public string Time => Node.ActualTotalMs is { } ms ? string.Format(CultureInfo.CurrentCulture, "{0:0.###} ms", ms * (Node.Loops ?? 1)) : string.Empty;

    /// <summary>Part of the plan's time (or cost, without measurements) spent in this node alone.</summary>
    public double Share { get; }

    /// <summary>A node taking a quarter or more of the plan, or whose row estimate is off by 10× or more.</summary>
    public bool IsExpensive => Share >= 0.25 || Node.EstimateRatio is > 10 or < 0.1;

    public string ShareText => string.Format(CultureInfo.CurrentCulture, "{0:0}%", Share * 100);

    public IEnumerable<PlanRowViewModel> Descendants() => Children.SelectMany(c => c.Descendants()).Prepend(this);
}

/// <summary>An execution plan in a console result tab: the tree, the selected node's details and the raw output.</summary>
public sealed partial class PlanViewModel : ObservableObject
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public PlanViewModel(QueryPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Plan = plan;
        var byTime = plan.Analyzed && plan.Root.ActualTotalMs is not null;
        var total = byTime ? plan.Root.Descendants().Sum(n => n.ExclusiveMs ?? 0) : plan.Root.Descendants().Sum(n => n.ExclusiveCost ?? 0);
        Roots = [new PlanRowViewModel(plan.Root, total, byTime)];
        SelectedRow = Roots[0];
        RawText = plan.RawFormat == "json" ? Pretty(plan.RawText) : plan.RawText;
    }

    public QueryPlan Plan { get; }

    public IReadOnlyList<PlanRowViewModel> Roots { get; }

    [ObservableProperty]
    public partial PlanRowViewModel? SelectedRow { get; set; }

    /// <summary>The engine's own output, indented.</summary>
    public string RawText { get; }

    /// <summary>Planning and execution time of an analysed plan.</summary>
    public string Summary => Loc.Instance.Format(Plan.Analyzed ? "Plan.SummaryAnalyzed" : "Plan.Summary", Plan.Root.TotalCost ?? 0, Plan.PlanningMs ?? 0, Plan.ExecutionMs ?? 0);

    /// <summary>The selected node's properties: the measured ones first, then everything else the engine reported.</summary>
    public IReadOnlyList<PropertyRow> Details => SelectedRow is not { } row ? [] :
    [
        new(Loc.Instance["Plan.Operation"], row.Operation),
        new(Loc.Instance["Plan.Cost"], row.Cost),
        new(Loc.Instance["Plan.Rows"], row.Rows),
        new(Loc.Instance["Plan.Time"], row.Time),
        new(Loc.Instance["Plan.Share"], row.ShareText),
        .. row.Node.Details.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new PropertyRow(d.Key, d.Value)),
    ];

    partial void OnSelectedRowChanged(PlanRowViewModel? value) => OnPropertyChanged(nameof(Details));

    private static string Pretty(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, Indented);
        }
        catch (JsonException)
        {
            return json;
        }
    }
}

/// <summary>One statement of the console's run log.</summary>
public sealed record ConsoleLogRow(DateTimeOffset At, RunStatus Status, double Milliseconds, long Rows, string Sql, int Offset)
{
    public bool Failed => Status is RunStatus.Failed or RunStatus.Blocked;

    public string Text => string.Format(CultureInfo.CurrentCulture, "{0:HH:mm:ss}  {1,-9}  {2,8:0} ms  {3,6}  {4}", At, Status, Milliseconds, Rows, FirstLine(Sql));

    internal static string FirstLine(string sql)
    {
        var line = sql.Split('\n')[0].Trim();
        return line.Length > 120 ? line[..120] + "…" : line;
    }
}

/// <summary>What became of a data-changing statement of the console's session.</summary>
public enum ChangeState
{
    Pending,
    Committed,
    RolledBack,
    Failed,
}

/// <summary>One data-changing statement in the console's transaction log.</summary>
public sealed partial class TransactionLogRow(DateTimeOffset at, string sql, ChangeState state) : ObservableObject
{
    public DateTimeOffset At => at;

    public string Sql => ConsoleLogRow.FirstLine(sql);

    [ObservableProperty]
    public partial ChangeState State { get; set; } = state;

    public string StateText => Loc.Instance["Console.Change." + State];

    partial void OnStateChanged(ChangeState value) => OnPropertyChanged(nameof(StateText));
}

/// <summary>A script variable (@set) shown in the Variables tab.</summary>
public sealed record VariableRow(string Name, string Value);

/// <summary>One statement in the console's outline.</summary>
public sealed record OutlineItem(int Line, int Start, int End, string Label)
{
    public string Text => string.Format(CultureInfo.CurrentCulture, "{0,4}  {1}", Line, Label);
}

/// <summary>A dangerous statement marked in the editor while typing.</summary>
public sealed record DangerMark(int Start, int Length, string Message);

/// <summary>Converters that pick the colour class of a change state.</summary>
public static class ChangeStateIs
{
    public static readonly Avalonia.Data.Converters.FuncValueConverter<ChangeState, bool> Pending = new(s => s == ChangeState.Pending);

    public static readonly Avalonia.Data.Converters.FuncValueConverter<ChangeState, bool> Committed = new(s => s == ChangeState.Committed);

    public static readonly Avalonia.Data.Converters.FuncValueConverter<ChangeState, bool> Bad = new(s => s is ChangeState.Failed or ChangeState.RolledBack);
}
