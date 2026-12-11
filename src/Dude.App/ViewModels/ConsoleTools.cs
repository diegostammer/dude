using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.History;
using Dude.Sdk.Plans;

namespace Dude.App.ViewModels;

/// <summary>One operation of an execution plan as the plan views show it (tree, diagram, table).</summary>
public sealed partial class PlanRowViewModel : ObservableObject
{
    private static readonly Avalonia.Media.Color Hot = Avalonia.Media.Color.Parse("#E5534B");

    public PlanRowViewModel(PlanNode node, double total, bool byTime, int depth = 0)
    {
        Node = node;
        Depth = depth;
        Children = [.. node.Children.Select(c => new PlanRowViewModel(c, total, byTime, depth + 1))];
        var own = byTime ? node.ExclusiveMs : node.ExclusiveCost;
        Share = total > 0 && own is { } part ? part / total : 0;
        Issues = [.. FindIssues()];
    }

    public PlanNode Node { get; }

    public int Depth { get; }

    public IReadOnlyList<PlanRowViewModel> Children { get; }

    public string Operation => Node.Relation is { } relation
        ? $"{Node.Operation} · {relation}{(Node.Index is { } index ? " · " + index : string.Empty)}"
        : Node.Operation;

    /// <summary>The operation indented by its depth, for the table and text views.</summary>
    public string IndentedOperation => new string(' ', Depth * 3) + (Depth > 0 ? "-> " : string.Empty) + Operation;

    public string Cost => Node.TotalCost is { } total ? string.Format(CultureInfo.CurrentCulture, "{0:0.##}..{1:0.##}", Node.StartupCost ?? 0, total) : string.Empty;

    public string Rows => Node.ActualRows is { } actual
        ? string.Format(CultureInfo.CurrentCulture, "{0:0} / {1:0}", Node.EstimatedRows ?? 0, actual * (Node.Loops ?? 1))
        : string.Format(CultureInfo.CurrentCulture, "{0:0}", Node.EstimatedRows ?? 0);

    public string Time => Node.ActualTotalMs is { } ms ? string.Format(CultureInfo.CurrentCulture, "{0:0.###} ms", ms * (Node.Loops ?? 1)) : string.Empty;

    /// <summary>Part of the plan's time (or cost, without measurements) spent in this node alone.</summary>
    public double Share { get; }

    /// <summary>The node reaches the plan's cost threshold, or its row estimate is off by 10× or more.</summary>
    [ObservableProperty] public partial bool IsExpensive { get; private set; }

    /// <summary>On the most expensive path from the root down.</summary>
    [ObservableProperty] public partial bool OnHeavyRoute { get; internal set; }

    /// <summary>Matches the plan's search text.</summary>
    [ObservableProperty] public partial bool IsMatch { get; internal set; }

    public string ShareText => string.Format(CultureInfo.CurrentCulture, "{0:0}%", Share * 100);

    /// <summary>The table access type MySQL and MariaDB report (const, eq_ref, ref, range, index, ALL…), or null.</summary>
    public string? AccessType => Node.Details.TryGetValue("access_type", out var access) ? access : Node.Details.TryGetValue("type", out var type) ? type : null;

    /// <summary>
    /// The access type as a colour from cheap to costly: blue for single-row lookups, green for index lookups, amber for
    /// ranges, orange for full index scans and red for full table scans; null when the engine reports none.
    /// </summary>
    public string? AccessColor => AccessType is { } type && AccessColors.TryGetValue(type, out var color) ? color : null;

    private static readonly Dictionary<string, string> AccessColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["system"] = "#1F6FEB",
        ["const"] = "#1F6FEB",
        ["eq_ref"] = "#1F6FEB",
        ["ref"] = "#2DA44E",
        ["ref_or_null"] = "#2DA44E",
        ["fulltext"] = "#2DA44E",
        ["unique_subquery"] = "#2DA44E",
        ["index_subquery"] = "#2DA44E",
        ["range"] = "#BF8700",
        ["index_merge"] = "#BF8700",
        ["index"] = "#E8743B",
        ["ALL"] = "#CF222E",
    };

    /// <summary>What a diagram box says under its operation: the table read and the index (key) used.</summary>
    public string BoxLabel => string.Join("  ·  ", new[] { Node.Relation, Node.Index is { } key ? "key " + key : null }.Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>A background as hot as the node's share of the plan.</summary>
    public Avalonia.Media.IBrush Heat => new Avalonia.Media.SolidColorBrush(Hot, Math.Clamp(Share, 0, 1) * 0.55);

    /// <summary>Problems found in this node (hotspot, estimate gap, disk sort, large scan, heap fetches, filtered rows).</summary>
    public IReadOnlyList<string> Issues { get; private set; }

    public bool HasIssues => Issues.Count > 0;

    public IEnumerable<PlanRowViewModel> Descendants() => Children.SelectMany(c => c.Descendants()).Prepend(this);

    /// <summary>Marks the node against a cost threshold in percent.</summary>
    internal void Apply(double threshold)
    {
        IsExpensive = Share * 100 >= threshold || Node.EstimateRatio is > 10 or < 0.1;
        Issues = [.. FindIssues(threshold)];
        OnPropertyChanged(nameof(Issues));
        OnPropertyChanged(nameof(HasIssues));
    }

    private IEnumerable<string> FindIssues(double threshold = 25)
    {
        var loc = Loc.Instance;
        double Detail(string key) => Node.Details.TryGetValue(key, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
        if (Share * 100 >= threshold)
        {
            yield return loc.Format("Plan.Issue.Hotspot", Share * 100);
        }

        if (Node.EstimateRatio is { } ratio and (> 10 or < 0.1))
        {
            yield return loc.Format("Plan.Issue.Estimate", ratio);
        }

        if (Node.Details.TryGetValue("Sort Space Type", out var space) && space == "Disk")
        {
            yield return loc["Plan.Issue.DiskSort"];
        }

        // Rows a scan reads: the ones it returns plus the ones its filter threw away.
        if (Node.Operation == "Seq Scan" && ((Node.ActualRows ?? Node.EstimatedRows ?? 0) + Detail("Rows Removed by Filter")) * (Node.Loops ?? 1) >= 10_000)
        {
            yield return loc["Plan.Issue.LargeScan"];
        }

        if (Detail("Heap Fetches") > 0)
        {
            yield return loc.Format("Plan.Issue.HeapFetches", Detail("Heap Fetches"));
        }

        if (Detail("Rows Removed by Filter") >= 1000)
        {
            yield return loc.Format("Plan.Issue.Filtered", Detail("Rows Removed by Filter"));
        }

        // SQL Server's own: the warnings and missing index hints of its showplans.
        if (Node.Details.TryGetValue("Warnings", out var warnings))
        {
            yield return loc.Format("Plan.Issue.Warnings", warnings);
        }

        if (Node.Details.TryGetValue("Missing indexes", out var missing))
        {
            yield return loc.Format("Plan.Issue.MissingIndex", missing);
        }
    }
}

/// <summary>Plan totals of one operation type or one relation.</summary>
public sealed record PlanStatistic(string Name, int Count, double Share)
{
    public string Text => string.Format(CultureInfo.CurrentCulture, "{0} × {1} · {2:0}%", Count, Name, Share * 100);
}

/// <summary>A problem found in a plan, with the node it is about.</summary>
public sealed record PlanIssue(PlanRowViewModel Row, string Message)
{
    public string Text => $"{Row.Operation}: {Message}";
}

/// <summary>
/// An execution plan in a console result tab: the tree, a diagram, a table, an indented text form, statistics per
/// operation and relation, detected issues, the selected node's details and the engine's raw output.
/// </summary>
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
        All = [.. Roots[0].Descendants()];
        for (var row = Roots[0]; row is not null; row = row.Children.MaxBy(c => c.Node.TotalCost ?? 0))
        {
            row.OnHeavyRoute = true;
        }

        SelectedRow = Roots[0];
        RawText = plan.RawFormat == "json" ? Pretty(plan.RawText) : plan.RawText;
        Apply();
    }

    public QueryPlan Plan { get; }

    public IReadOnlyList<PlanRowViewModel> Roots { get; }

    /// <summary>Every node, depth first.</summary>
    public IReadOnlyList<PlanRowViewModel> All { get; }

    [ObservableProperty]
    public partial PlanRowViewModel? SelectedRow { get; set; }

    /// <summary>Share of the plan (percent) from which a node is marked expensive.</summary>
    [ObservableProperty]
    public partial double Threshold { get; set; } = 25;

    /// <summary>Text to find in operations and relations; the table shows only matching nodes.</summary>
    [ObservableProperty]
    public partial string Search { get; set; } = string.Empty;

    /// <summary>Zoom of the diagram (1 = 100%).</summary>
    [ObservableProperty]
    public partial double Zoom { get; set; } = 1;

    /// <summary>The smallest and largest zoom of the diagram.</summary>
    public const double MinZoom = 0.1, MaxZoom = 2;

    [RelayCommand]
    public void ZoomIn() => Zoom = Math.Min(MaxZoom, Math.Round(Zoom + 0.1, 2));

    [RelayCommand]
    public void ZoomOut() => Zoom = Math.Max(MinZoom, Math.Round(Zoom - 0.1, 2));

    /// <summary>Zooms so the whole diagram (its size at 100%) fits the space it is shown in.</summary>
    public void Fit(double width, double height, double diagramWidth, double diagramHeight)
    {
        if (diagramWidth > 0 && diagramHeight > 0 && width > 0 && height > 0)
        {
            Zoom = Math.Clamp(Math.Min(width / diagramWidth, height / diagramHeight), MinZoom, MaxZoom);
        }
    }

    /// <summary>A property value (or operation, table, property name) to find a node by.</summary>
    [ObservableProperty]
    public partial string Find { get; set; } = string.Empty;

    /// <summary>Why the last find selected nothing (empty when it found a node).</summary>
    [ObservableProperty]
    public partial string FindStatus { get; private set; } = string.Empty;

    /// <summary>Selects the next node, after the selected one and round again, whose operation, table or properties hold the text.</summary>
    [RelayCommand]
    public void FindNext()
    {
        var text = Find.Trim();
        if (text.Length == 0)
        {
            return;
        }

        bool Holds(string? value) => value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
        var start = All.ToList().IndexOf(SelectedRow!) + 1;
        var found = All.Skip(start).Concat(All.Take(start)).FirstOrDefault(r =>
            Holds(r.Operation) || Holds(r.Node.Relation) || r.Node.Details.Any(d => Holds(d.Key) || Holds(d.Value)));
        if (found is null)
        {
            FindStatus = Loc.Instance.Format("Plan.NotFound", text);
            return;
        }

        FindStatus = string.Empty;
        SelectedRow = found;
    }

    /// <summary>The engine's own output, indented (or the format the user switched to).</summary>
    [ObservableProperty]
    public partial string RawText { get; private set; }

    /// <summary>The views of the plan the drop-down switches between (index of the tab each one shows).</summary>
    public IReadOnlyList<Choice<int>> Views { get; } =
    [
        new(1, Loc.Instance["Plan.Diagram"]), new(3, Loc.Instance["Plan.Table"]), new(0, Loc.Instance["Plan.Tree"]),
        new(4, Loc.Instance["Plan.Text"]), new(7, Loc.Instance["Plan.Raw"]),
    ];

    /// <summary>The tab shown.</summary>
    [ObservableProperty]
    public partial int ViewIndex { get; set; }

    [ObservableProperty]
    public partial Choice<int>? View { get; set; }

    partial void OnViewChanged(Choice<int>? value)
    {
        if (value is not null)
        {
            ViewIndex = value.Value;
        }
    }

    partial void OnViewIndexChanged(int value) => View = Views.FirstOrDefault(v => v.Value == value);

    /// <summary>The engine's own output formats (EXPLAIN FORMAT=…), when it has several.</summary>
    public IReadOnlyList<string> EngineFormats { get; init; } = [];

    public bool HasEngineFormats => EngineFormats.Count > 0;

    /// <summary>Explains the statement again in an output format of the engine's.</summary>
    public Func<string, Task<string>>? ExplainAs { get; init; }

    [ObservableProperty]
    public partial string? EngineFormat { get; set; }

    partial void OnEngineFormatChanged(string? value)
    {
        if (value is not null && ExplainAs is { } explain)
        {
            _ = ShowFormatAsync(explain, value);
        }
    }

    private async Task ShowFormatAsync(Func<string, Task<string>> explain, string format)
    {
        try
        {
            RawText = await explain(format).ConfigureAwait(true);
        }
        catch (InvalidOperationException e)
        {
            RawText = e.Message;
        }

        ViewIndex = 7;
    }

    /// <summary>The plan as indented text, one node per line.</summary>
    public string Text => string.Join(Environment.NewLine, All.Select(r =>
        $"{r.IndentedOperation}  (cost={r.Cost} rows={r.Rows}{(r.Time.Length > 0 ? " time=" + r.Time : string.Empty)})"));

    /// <summary>Nodes that match the search (all without one), for the table view.</summary>
    public IEnumerable<PlanRowViewModel> Visible => Search.Trim().Length == 0 ? All : All.Where(r => r.IsMatch);

    /// <summary>Totals per operation type.</summary>
    public IReadOnlyList<PlanStatistic> ByOperation => Statistics(r => r.Node.Operation);

    /// <summary>Totals per table or index read.</summary>
    public IReadOnlyList<PlanStatistic> ByRelation => Statistics(r => r.Node.Relation);

    public IReadOnlyList<PlanIssue> Issues => [.. All.SelectMany(r => r.Issues.Select(i => new PlanIssue(r, i)))];

    /// <summary>Planning and execution time of an analysed plan.</summary>
    public string Summary => Loc.Instance.Format(Plan.Analyzed ? "Plan.SummaryAnalyzed" : "Plan.Summary", Plan.Root.TotalCost ?? 0, Plan.PlanningMs ?? 0, Plan.ExecutionMs ?? 0);

    /// <summary>The selected node's properties: the measured ones first, then everything else the engine reported.</summary>
    public IReadOnlyList<PropertyRow> Details => Describe(SelectedRow!); // a plan always has a selected node (its root at first)

    private static IReadOnlyList<PropertyRow> Describe(PlanRowViewModel row) =>
    [
        new(Loc.Instance["Plan.Operation"], row.Operation),
        new(Loc.Instance["Plan.Cost"], row.Cost),
        new(Loc.Instance["Plan.Rows"], row.Rows),
        new(Loc.Instance["Plan.Time"], row.Time),
        new(Loc.Instance["Plan.Share"], row.ShareText),
        .. row.Issues.Select(i => new PropertyRow("⚠", i)),
        .. row.Node.Details.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new PropertyRow(d.Key, d.Value)),
    ];

    partial void OnSelectedRowChanged(PlanRowViewModel? oldValue, PlanRowViewModel? newValue)
    {
        // A list whose items were filtered away clears its selection; the node stays selected.
        if (newValue is null && oldValue is not null)
        {
            SelectedRow = oldValue;
            return;
        }

        OnPropertyChanged(nameof(Details));
    }

    partial void OnThresholdChanged(double value) => Apply();

    partial void OnSearchChanged(string value)
    {
        var text = value.Trim();
        foreach (var row in All)
        {
            row.IsMatch = text.Length > 0 && row.Operation.Contains(text, StringComparison.OrdinalIgnoreCase);
        }

        OnPropertyChanged(nameof(Visible));
        SelectedRow = All.FirstOrDefault(r => r.IsMatch) ?? SelectedRow;
    }

    private void Apply()
    {
        foreach (var row in All)
        {
            row.Apply(Threshold);
        }

        OnPropertyChanged(nameof(Issues));
        OnPropertyChanged(nameof(Details));
    }

    private List<PlanStatistic> Statistics(Func<PlanRowViewModel, string?> key) =>
        [.. All.Where(r => key(r) is not null).GroupBy(r => key(r)!)
            .Select(g => new PlanStatistic(g.Key, g.Count(), g.Sum(r => r.Share)))
            .OrderByDescending(s => s.Share).ThenBy(s => s.Name, StringComparer.Ordinal)];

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

/// <summary>Converters of the console's look.</summary>
public static class ConsoleLook
{
    /// <summary>The colour stripe beside the editor, or none.</summary>
    public static readonly Avalonia.Data.Converters.FuncValueConverter<bool, Avalonia.Thickness> Stripe = new(on => new Avalonia.Thickness(on ? 3 : 0, 0, 0, 0));
}

/// <summary>A data source offered as a target of "run on several data sources".</summary>
public sealed partial class TargetChoice(Dude.Core.Connections.DataSource source) : ObservableObject
{
    public Dude.Core.Connections.DataSource Source => source;

    public string Name => source.Name;

    [ObservableProperty] public partial bool IsChecked { get; set; }
}
