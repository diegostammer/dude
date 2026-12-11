using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>The reports of the Query Store tab.</summary>
public enum QueryStoreReport
{
    Regressed,
    Overall,
    Top,
    Forced,
    Variation,
    Waits,
    Tracked,
}

/// <summary>
/// Query Store of a SQL Server database: its settings; the regressed, overall, top consuming, forced, high variation,
/// waits and tracked query reports over a period, with times local or in UTC; a query's plans shown, compared, forced
/// and unforced; and its hints.
/// </summary>
public sealed partial class QueryStoreViewModel : SqlServerToolDocument
{
    public const string KindName = "query-store";

    private bool _loading;
    private long? _query;
    private Choice<long?> _replica = new(null, Loc.Instance["QueryStore.AllReplicas"]);

    public QueryStoreViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "QueryStore.Title")
    {
        // A selection that empties (a new report, the tab hidden) keeps the query; a row without one clears it.
        SelectedRows.CollectionChanged += (_, _) =>
        {
            if (SelectedRows.OfType<string[]>().FirstOrDefault() is { } row)
            {
                _ = SelectQueryAsync(QueryIdOf(row));
            }
        };
    }

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    [ObservableProperty]
    public partial QueryStoreOptions? Options { get; set; }

    public static IReadOnlyList<string> Modes => QueryStore.Modes;

    public static IReadOnlyList<string> CaptureModes => QueryStore.CaptureModes;

    public static IReadOnlyList<long> IntervalLengths => QueryStore.IntervalLengths;

    public static IReadOnlyList<string> CleanupModes => QueryStore.CleanupModes;

    public static IReadOnlyList<Choice<QueryStoreReport>> Reports { get; } =
        [.. Enum.GetValues<QueryStoreReport>().Select(r => new Choice<QueryStoreReport>(r, Loc.Instance["QueryStore.Report." + r]))];

    public static IReadOnlyList<Choice<QueryStoreMetric>> Metrics { get; } =
        [.. Enum.GetValues<QueryStoreMetric>().Select(m => new Choice<QueryStoreMetric>(m, Loc.Instance["QueryStore.Metric." + m]))];

    public static IReadOnlyList<Choice<int>> Periods { get; } = [.. new[] { 1, 6, 24, 168, 720 }.Select(h => new Choice<int>(h, Loc.Instance.Format("QueryStore.Hours", h)))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTracked), nameof(HasMetric))]
    public partial Choice<QueryStoreReport> Report { get; set; } = Reports[2];

    [ObservableProperty]
    public partial Choice<QueryStoreMetric> Metric { get; set; } = Metrics[0];

    [ObservableProperty]
    public partial Choice<int> Period { get; set; } = Periods[2];

    /// <summary>Times in UTC instead of the local time zone.</summary>
    [ObservableProperty]
    public partial bool Utc { get; set; }

    /// <summary>The query the tracked query report follows.</summary>
    [ObservableProperty]
    public partial decimal? TrackedId { get; set; }

    public bool IsTracked => Report.Value == QueryStoreReport.Tracked;

    /// <summary>The report ranks its queries by a metric.</summary>
    public bool HasMetric => Report.Value is QueryStoreReport.Regressed or QueryStoreReport.Top or QueryStoreReport.Variation;

    [ObservableProperty]
    public partial TextTable Table { get; set; } = TextTable.Empty;

    /// <summary>The report rows the user selected (the grid fills it).</summary>
    public ObservableCollection<object> SelectedRows { get; } = [];

    /// <summary>The plans of the selected query.</summary>
    [ObservableProperty]
    public partial TextTable PlanTable { get; set; } = TextTable.Empty;

    public ObservableCollection<object> SelectedPlans { get; } = [];

    private List<QueryStorePlan> _plans = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuery), nameof(CanSetHints))]
    public partial long? SelectedQuery { get; private set; }

    public bool HasQuery => SelectedQuery is not null;

    /// <summary>The server keeps Query Store hints (SQL Server 2022 and later).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSetHints))]
    public partial bool HintsAvailable { get; private set; }

    /// <summary>A query is selected on a server that keeps hints.</summary>
    public bool CanSetHints => HasQuery && HintsAvailable;

    /// <summary>The selected query's Query Store hints (OPTION (…)).</summary>
    [ObservableProperty]
    public partial string Hints { get; set; } = string.Empty;

    partial void OnDatabaseChanged(string? value) => Reload(options: true);

    partial void OnReportChanged(Choice<QueryStoreReport> value) => Reload();

    partial void OnMetricChanged(Choice<QueryStoreMetric> value) => Reload();

    partial void OnPeriodChanged(Choice<int> value) => Reload();

    partial void OnUtcChanged(bool value) => Reload();

    partial void OnTrackedIdChanged(decimal? value) => Reload();

    /// <summary>The replica roles the database's statistics come from (all, the primary, the readable secondaries).</summary>
    public ObservableCollection<Choice<long?>> Replicas { get; } = [];

    /// <summary>
    /// The replica whose statistics the reports show (value null: all of them). The drop-down's null while its list is
    /// refilled is ignored: there is always a replica chosen.
    /// </summary>
    public Choice<long?>? Replica
    {
        get => _replica;
        set
        {
            if (value is not null && SetProperty(ref _replica, value))
            {
                Reload();
            }
        }
    }

    /// <summary>Whether the database's Query Store has statistics of more than one replica (else there is nothing to choose).</summary>
    public bool HasReplicas => Replicas.Count > 1;

    /// <summary>The replicas of the database's Query Store (none before SQL Server 2022), all of them first.</summary>
    private async Task LoadReplicasAsync()
    {
        var rows = await QueryAsync(In(QueryStore.ReplicasQuery)).ConfigureAwait(true);
        var chosen = _replica.Value;
        Replicas.Clear();
        Replicas.Add(new Choice<long?>(null, Loc.Instance["QueryStore.AllReplicas"]));
        foreach (var r in rows.Count > 1 ? rows : [])
        {
            Replicas.Add(new Choice<long?>(TSql.Number(r[0]), TSql.Text(r[1])!));
        }

        _replica = Replicas.FirstOrDefault(c => Nullable.Equals(c.Value, chosen)) ?? Replicas[0];
        OnPropertyChanged(nameof(Replica));
        OnPropertyChanged(nameof(HasReplicas));
    }

    private void Reload(bool options = false)
    {
        if (!_loading && Database is not null)
        {
            _ = TryAsync(async () =>
            {
                if (options)
                {
                    await LoadOptionsAsync().ConfigureAwait(true);
                }

                await LoadReportAsync().ConfigureAwait(true);
            }, Loc.Instance.Format("Monitor.Updated", DateTime.Now.ToString("T", CultureInfo.CurrentCulture)));
        }
    }

    protected override async Task LoadAsync()
    {
        _loading = true;
        try
        {
            SqlAgentViewModel.Sync(Databases, (await QueryAsync("SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 ORDER BY name").ConfigureAwait(true))
                .Select(r => TSql.Text(r[0])!));
            HintsAvailable = TSql.Number((await QueryAsync("SELECT CONVERT(int, SERVERPROPERTY('ProductMajorVersion'))").ConfigureAwait(true))[0][0]) >= 16;
            Database ??= Databases.FirstOrDefault(d => d == Source.Database) ?? Databases.FirstOrDefault();
        }
        finally
        {
            _loading = false;
        }

        if (Database is not null)
        {
            await LoadOptionsAsync().ConfigureAwait(true);
            await LoadReportAsync().ConfigureAwait(true);
        }

        Status = Loc.Instance.Format("Monitor.Updated", DateTime.Now.ToString("T", CultureInfo.CurrentCulture));
    }

    private string In(string sql) => $"USE {TSql.Name(Database!)};\n{sql}";

    private async Task LoadOptionsAsync()
    {
        Options = QueryStore.Options((await QueryAsync(In(QueryStore.OptionsQuery)).ConfigureAwait(true))[0]);
        var loading = _loading;
        _loading = true;
        try
        {
            await LoadReplicasAsync().ConfigureAwait(true);
        }
        finally
        {
            _loading = loading;
        }
    }

    private string Time(DateTimeOffset t) => Utc ? t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) : t.LocalDateTime.ToString("G", CultureInfo.CurrentCulture);

    private static string N(double value) => value.ToString("#,0.##", CultureInfo.CurrentCulture);

    private static string N(long value) => value.ToString("#,0", CultureInfo.CurrentCulture);

    /// <summary>A query's text on one line, cut short enough to leave room for its numbers.</summary>
    private static string Text(string sql)
    {
        var line = sql.ReplaceLineEndings(" ").Trim();
        return line.Length > 100 ? line[..100] + "…" : line;
    }

    private static string[] Headers(params string[] keys) => [.. keys.Select(k => Loc.Instance[k])];

    private async Task LoadReportAsync()
    {
        var from = DateTimeOffset.UtcNow.AddHours(-Period.Value);
        var metric = Metric.Value;
        var replica = _replica.Value;
        string[] ranked = ["QueryStore.QueryId", "Monitor.Query", "QueryStore.Object", "QueryStore.PlanCount", "QueryStore.Executions", "QueryStore.Total",
            "QueryStore.Average", "QueryStore.Maximum", "QueryStore.StdDev"];
        string[] Ranked(QueryStoreRow r) => [N(r.QueryId), Text(r.Text), r.Object, N(r.Plans), N(r.Executions), N(r.Total), N(r.Average), N(r.Max), N(r.StdDev)];
        string[] intervals = ["QueryStore.Start", "QueryStore.PlanId", "QueryStore.Executions", "QueryStore.Metric.Duration", "QueryStore.Metric.Cpu",
            "QueryStore.Metric.LogicalReads", "QueryStore.Metric.PhysicalReads", "QueryStore.Metric.Memory"];
        string[] Interval(QueryStoreInterval i) => [Time(i.Start), N(i.PlanId), N(i.Executions), N(i.DurationMs), N(i.CpuMs), N(i.LogicalReads), N(i.PhysicalReads), N(i.MemoryKb)];
        Table = Report.Value switch
        {
            QueryStoreReport.Top => new TextTable(Headers(ranked), [.. (await QueryAsync(In(QueryStore.TopQuery(metric, from, replica: replica))).ConfigureAwait(true)).Select(r => Ranked(QueryStore.Row(r)))]),
            QueryStoreReport.Variation => new TextTable(Headers(ranked),
                [.. (await QueryAsync(In(QueryStore.VariationQuery(metric, from, replica: replica))).ConfigureAwait(true)).Select(r => Ranked(QueryStore.Row(r)))]),
            QueryStoreReport.Regressed => new TextTable(Headers([.. ranked, "QueryStore.Before"]),
                [.. (await QueryAsync(In(QueryStore.RegressedQuery(metric, from, replica: replica))).ConfigureAwait(true))
                    .Select(r => QueryStore.Row(r)).Select(r => (string[])[.. Ranked(r), N(r.Before)])]),
            QueryStoreReport.Overall => new TextTable(Headers([.. intervals.Select(c => c == "QueryStore.PlanId" ? "QueryStore.PlanCount" : c)]),
                [.. (await QueryAsync(In(QueryStore.OverallQuery(from, replica))).ConfigureAwait(true)).Select(r => Interval(QueryStore.Interval(r)))]),
            QueryStoreReport.Forced => new TextTable(Headers("QueryStore.QueryId", "Monitor.Query", "QueryStore.PlanId", "QueryStore.Failures", "QueryStore.FailureReason", "QueryStore.LastRun"),
                [.. (await QueryAsync(In(QueryStore.ForcedQuery)).ConfigureAwait(true)).Select(QueryStore.Forced)
                    .Select(f => (string[])[N(f.QueryId), Text(f.Text), N(f.PlanId), N(f.Failures), f.FailureReason, Time(f.LastRun)])]),
            QueryStoreReport.Waits => new TextTable(Headers("Activity.Category", "QueryStore.WaitTime", "QueryStore.Queries"),
                [.. (await QueryAsync(In(QueryStore.WaitsQuery(from, replica))).ConfigureAwait(true)).Select(QueryStore.Wait).Select(w => (string[])[w.Category, N(w.WaitMs), N(w.Queries)])]),
            _ => TrackedId is { } tracked
                ? new TextTable(Headers(intervals), [.. (await QueryAsync(In(QueryStore.TrackedQuery((long)tracked, from, replica))).ConfigureAwait(true)).Select(r => Interval(QueryStore.Interval(r)))])
                : new TextTable(Headers(intervals), []),
        };
        if (IsTracked && TrackedId is { } id)
        {
            await SelectQueryAsync((long)id).ConfigureAwait(true);
        }
    }

    /// <summary>The query id of a report row: its first column, in the reports that list queries.</summary>
    private long? QueryIdOf(string[] row) =>
        Report.Value is QueryStoreReport.Overall or QueryStoreReport.Waits or QueryStoreReport.Tracked
            ? null
            : long.Parse(row[0], NumberStyles.AllowThousands, CultureInfo.CurrentCulture);

    private async Task SelectQueryAsync(long? query)
    {
        if (query == _query)
        {
            return;
        }

        _query = query;
        SelectedQuery = query;
        if (query is not { } id)
        {
            _plans = [];
            PlanTable = TextTable.Empty;
            Hints = string.Empty;
            return;
        }

        await TryAsync(async () =>
        {
            _plans = [.. (await QueryAsync(In(QueryStore.PlansQuery(id))).ConfigureAwait(true)).Select(QueryStore.Plan)];
            PlanTable = new TextTable(Headers("QueryStore.PlanId", "QueryStore.Forced", "QueryStore.Executions", "QueryStore.Metric.Duration", "QueryStore.LastRun", "QueryStore.Failures"),
                [.. _plans.Select(p => (string[])[N(p.PlanId), Loc.Instance[p.Forced ? "Common.Yes" : "Common.No"], N(p.Executions), N(p.AverageDurationMs), Time(p.LastRun), N(p.ForceFailures)])]);
            Hints = HintsAvailable
                ? (await QueryAsync(In(QueryStore.HintsQuery(id))).ConfigureAwait(true)).Select(r => TSql.Text(r[0])).FirstOrDefault() ?? string.Empty
                : string.Empty;
        }).ConfigureAwait(true);
    }

    private IEnumerable<QueryStorePlan> ChosenPlans() =>
        SelectedPlans.OfType<string[]>().Select(row => _plans.First(p => N(p.PlanId) == row[0]));

    /// <summary>Saves the settings (turning the store on or off).</summary>
    [RelayCommand]
    public Task SaveOptions() => Database is not { } database || Options is not { } options ? Task.CompletedTask
        : TryAsync(async () =>
        {
            await QueryAsync(QueryStore.Save(database, options)).ConfigureAwait(true);
            await LoadOptionsAsync().ConfigureAwait(true);
        }, Loc.Instance["QueryStore.Saved"]);

    /// <summary>Removes what the store recorded, after asking.</summary>
    [RelayCommand]
    public async Task ClearData()
    {
        if (Database is not { } database
            || (Confirm is { } confirm && !await confirm(Loc.Instance["QueryStore.Clear"], Loc.Instance.Format("QueryStore.ClearConfirm", database)).ConfigureAwait(true)))
        {
            return;
        }

        await TryAsync(async () =>
        {
            await QueryAsync(QueryStore.Clear(database)).ConfigureAwait(true);
            await LoadReportAsync().ConfigureAwait(true);
        }, Loc.Instance["QueryStore.Cleared"]).ConfigureAwait(true);
    }

    /// <summary>Opens the selected plan, or the first two selected plans compared.</summary>
    [RelayCommand]
    public Task ShowPlans() => SelectedQuery is not { } query || ChosenPlans().Take(2).ToList() is not { Count: > 0 } plans ? Task.CompletedTask
        : TryAsync(async () =>
        {
            async Task<string> Xml(QueryStorePlan plan) =>
                (await QueryAsync(In(QueryStore.PlanXmlQuery(plan.PlanId))).ConfigureAwait(true)).FirstOrDefault()?[0] as string
                ?? throw new InvalidOperationException(Loc.Instance["Activity.NoPlan"]);
            var tab = new SqlPlanViewModel(Loc.Instance.Format("QueryStore.PlanTitle", query, plans[0].PlanId), await Xml(plans[0]).ConfigureAwait(true));
            if (plans.Count > 1)
            {
                tab.CompareWith(Loc.Instance.Format("QueryStore.PlanTitle", query, plans[1].PlanId), await Xml(plans[1]).ConfigureAwait(true));
            }

            OpenDocument?.Invoke(tab);
        });

    [RelayCommand]
    public Task ForcePlan() => Forcing(force: true);

    [RelayCommand]
    public Task UnforcePlan() => Forcing(force: false);

    private Task Forcing(bool force) => SelectedQuery is not { } query || ChosenPlans().FirstOrDefault() is not { } plan ? Task.CompletedTask
        : TryAsync(async () =>
        {
            await QueryAsync(In(force ? QueryStore.Force(query, plan.PlanId) : QueryStore.Unforce(query, plan.PlanId))).ConfigureAwait(true);
            _query = null;
            await SelectQueryAsync(query).ConfigureAwait(true);
        }, Loc.Instance.Format(force ? "QueryStore.ForcedDone" : "QueryStore.UnforcedDone", plan.PlanId, query));

    /// <summary>Follows the selected query in the tracked query report.</summary>
    [RelayCommand]
    public void TrackQuery()
    {
        if (SelectedQuery is { } query)
        {
            _loading = true;
            TrackedId = query;
            _loading = false;
            Report = Reports.Single(r => r.Value == QueryStoreReport.Tracked);
        }
    }

    /// <summary>Sets the selected query's hints, or clears them when the text is empty.</summary>
    [RelayCommand]
    public Task SaveHints() => SelectedQuery is not { } query || !HintsAvailable ? Task.CompletedTask
        : TryAsync(() => QueryAsync(In(QueryStore.SetHints(query, Hints))), Loc.Instance.Format("QueryStore.HintsSaved", query));
}
