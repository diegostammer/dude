using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.App.ViewModels;

/// <summary>Where a workload comes from: a script (typed or opened from a file), the plan cache, Query Store or a trace table.</summary>
public sealed record WorkloadSource(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The tuning advisor of a SQL Server data source: a workload from a script or file, the plan cache, Query Store or a
/// trace table is analyzed in a database for the indexes and statistics it misses, with their estimated improvement,
/// a statement cost report, an index usage report and the recommendations' script; and a statement is run with each
/// query hint within a time budget to recommend the fastest.
/// </summary>
public sealed partial class TuningAdvisorViewModel : SqlServerToolDocument
{
    public const string KindName = "sqlserver-tuning";

    private TuningReport? _report;

    public TuningAdvisorViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Tuning.Title")
    {
        Sources = [.. new[] { "Script", "PlanCache", "QueryStore", "TraceTable" }.Select(k => new WorkloadSource(k, Loc.Instance["Tuning.Source." + k]))];
        WorkloadSource = Sources[0];
    }

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    public IReadOnlyList<WorkloadSource> Sources { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScript), nameof(IsTraceTable), nameof(IsTop))]
    public partial WorkloadSource WorkloadSource { get; set; }

    public bool IsScript => WorkloadSource.Key == "Script";

    public bool IsTraceTable => WorkloadSource.Key == "TraceTable";

    public bool IsTop => WorkloadSource.Key is "PlanCache" or "QueryStore";

    [ObservableProperty]
    public partial string Workload { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TraceTable { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Top { get; set; } = "20";

    [ObservableProperty]
    public partial bool RecommendIndexes { get; set; } = true;

    [ObservableProperty]
    public partial bool RecommendStatistics { get; set; } = true;

    [ObservableProperty]
    public partial string Budget { get; set; } = "120";

    [ObservableProperty]
    public partial TextTable Recommendations { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial TextTable Statements { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial string Summary { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasReport { get; private set; }

    [ObservableProperty]
    public partial string HintStatement { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string HintBudget { get; set; } = "30";

    [ObservableProperty]
    public partial TextTable HintTrials { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial string HintAdvice { get; private set; } = string.Empty;

    /// <summary>A statement sent from a console: the workload, and the statement to try hints on.</summary>
    public void Analyze(string sql, string? database)
    {
        WorkloadSource = Sources[0];
        Workload = sql;
        HintStatement = sql;
        if (database is { Length: > 0 })
        {
            Database = database;
        }
    }

    protected override async Task LoadAsync()
    {
        var databases = (await QueryAsync("SELECT name FROM sys.databases WHERE state = 0 ORDER BY name").ConfigureAwait(true)).Select(r => TSql.Text(r[0])!).ToList();
        var wanted = Database; // a console may have asked for one before the list was there
        SqlAgentViewModel.Sync(Databases, databases);
        Database = null;
        Database = wanted ?? Databases.Where(d => d == Source.Database).Append("master").First();
        Status = Loc.Instance["Tuning.Ready"];
    }

    private static TimeSpan Seconds(string text, int fallback) =>
        TimeSpan.FromSeconds(int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var seconds) && seconds > 0 ? seconds : fallback);

    /// <summary>Puts a script file's text in the workload.</summary>
    [RelayCommand]
    public async Task OpenWorkloadFile()
    {
        if (PickFiles is { } pick && await pick(Loc.Instance["Tuning.OpenFile"], false).ConfigureAwait(true) is [var file, ..])
        {
            await TryAsync(async () =>
            {
                Workload = await File.ReadAllTextAsync(file).ConfigureAwait(true);
                WorkloadSource = Sources[0];
            }).ConfigureAwait(true);
        }
    }

    /// <summary>The workload's statements, from where it comes.</summary>
    private async Task<IReadOnlyList<string>> WorkloadAsync()
    {
        var top = Math.Clamp(int.TryParse(Top, NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) ? n : 20, 1, 1000);
        return WorkloadSource.Key switch
        {
            "PlanCache" => [.. (await TableAsync(SqlServerReports.InDatabase(Database!, TuningAdvisor.PlanCacheQuery(top))).ConfigureAwait(true)).Rows.Select(r => TuningAdvisor.FromPlanCache(r[0], r[1]))],
            "QueryStore" => [.. (await TableAsync(SqlServerReports.InDatabase(Database!, TuningAdvisor.QueryStoreQuery(top))).ConfigureAwait(true)).Rows.Select(r => r[0])],
            "TraceTable" => [.. (await TableAsync(SqlServerReports.InDatabase(Database!, TuningAdvisor.TraceTableQuery(TraceTable.Trim()))).ConfigureAwait(true)).Rows.Select(r => r[0])],
            _ => TuningAdvisor.Split(Workload),
        };
    }

    private Task<T> WithConnectionAsync<T>(Func<SqlConnection, Task<T>> work) =>
        SqlServerTools.WithConnectionAsync(Services, Source, Database, async connectionString =>
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            return await work(connection).ConfigureAwait(false);
        });

    private static string Percent(double value) => value.ToString("P1", CultureInfo.CurrentCulture);

    private static string Cost(double value) => value.ToString("0.####", CultureInfo.CurrentCulture);

    /// <summary>Analyzes the workload and shows the recommendations and the reports.</summary>
    [RelayCommand]
    public Task Analyze() => TryAsync(async () =>
    {
        var workload = await WorkloadAsync().ConfigureAwait(true);
        if (workload.Count == 0)
        {
            throw new InvalidOperationException(Loc.Instance["Tuning.NoWorkload"]);
        }

        var (indexes, statistics, budget) = (RecommendIndexes, RecommendStatistics, Seconds(Budget, 120));
        var report = await WithConnectionAsync(c => TuningAdvisor.AnalyzeAsync(c, workload, indexes, statistics, budget)).ConfigureAwait(true);
        _report = report;
        Recommendations = new TextTable(["recommendation", "table", "impact", "definition"],
        [
            .. report.Indexes.Select(i => new[] { i.Name, $"{i.Schema}.{i.Table}", i.Impact.ToString("0.#", CultureInfo.CurrentCulture), i.Create }),
            .. report.Statistics.Select(s => new[] { s.Name, $"{s.Schema}.{s.Table}", string.Empty, s.Create }),
        ]);
        Statements = new TextTable(["statement", "cost_before", "cost_after", "improvement", "uses", "text"],
        [
            .. report.Statements.Select(s => s.Error is { } error
                ? [s.Number.ToString(CultureInfo.CurrentCulture), string.Empty, string.Empty, string.Empty, error, s.Text]
                : new[] { s.Number.ToString(CultureInfo.CurrentCulture), Cost(s.Before), Cost(s.After), Percent(s.Improvement), string.Join(", ", s.Uses), s.Text }),
        ]);
        var analyzed = report.Statements.Count(s => s.Error is null);
        Summary = Loc.Instance.Format("Tuning.Analyzed", analyzed, workload.Count, Percent(report.Improvement));
        HasReport = true;
        Status = report.OutOfTime ? Loc.Instance.Format("Tuning.OutOfTime", report.Statements.Count, workload.Count) : Summary;
        StatusIsError = false;
    });

    /// <summary>Saves the summary, the statement cost and index usage reports and the script as text.</summary>
    [RelayCommand]
    public Task SaveReport() => _report is { } report
        ? SaveTextAsync(Loc.Instance["Tuning.SaveReport"], "tuning-report.txt", report.Summary)
        : Task.CompletedTask;

    /// <summary>Opens the recommendations' script in a console, to run them.</summary>
    [RelayCommand]
    public void OpenRecommendations()
    {
        if (_report is { } report)
        {
            OpenConsole?.Invoke($"USE {TSql.Name(Database!)};\nGO\n{report.Script}");
        }
    }

    private static string Ms(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>What the hints tried say: the fastest hint, that none beats the statement, or why the statement failed.</summary>
    internal static string Advice(HintReport report) => report switch
    {
        { Best: { } best, Baseline: { } baseline } => Loc.Instance.Format("Tuning.HintBest", best.Hint, Ms(best.Milliseconds), Ms(baseline.Milliseconds)),
        { Baseline: { } baseline } => Loc.Instance.Format("Tuning.HintNone", Ms(baseline.Milliseconds)),
        _ => report.Trials.FirstOrDefault()?.Error ?? string.Empty,
    };

    /// <summary>Runs the statement with each hint within the budget and says which is fastest.</summary>
    [RelayCommand]
    public Task FindHints() => TryAsync(async () =>
    {
        var statement = HintStatement.Trim();
        if (statement.Length == 0)
        {
            throw new InvalidOperationException(Loc.Instance["Tuning.NoWorkload"]);
        }

        var budget = Seconds(HintBudget, 30);
        var report = await WithConnectionAsync(c => TuningAdvisor.RecommendHintsAsync(c, statement, budget)).ConfigureAwait(true);
        HintTrials = new TextTable(["hint", "ms", "error"],
        [
            .. report.Trials.Select(t => new[] { t.Hint.Length == 0 ? Loc.Instance["Tuning.NoHint"] : t.Hint, t.Error is null ? Ms(t.Milliseconds) : string.Empty, t.Error ?? string.Empty }),
        ]);
        HintAdvice = Advice(report);
        Status = report.OutOfTime ? Loc.Instance.Format("Tuning.HintOutOfTime", report.Trials.Count, TuningAdvisor.Hints.Count) : HintAdvice;
        StatusIsError = false;
    });
}
