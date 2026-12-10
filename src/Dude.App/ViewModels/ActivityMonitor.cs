using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A wait category in words with its numbers.</summary>
public sealed record WaitListRow(WaitRow Row)
{
    public string Category => Loc.Instance["Activity.Wait." + Row.Category];

    public string Rate => Row.WaitMsPerSecond.ToString("0.#", CultureInfo.CurrentCulture);

    public long Recent => Row.RecentWaitMs;

    public long Cumulative => Row.CumulativeWaitMs;

    public long Waiters => Row.Waiters;
}

/// <summary>A database file's I/O with rounded rates.</summary>
public sealed record FileIoListRow(FileIoRow Row)
{
    public string Database => Row.Database;

    public string File => Row.File;

    public string Read => Row.ReadMbPerSecond.ToString("0.###", CultureInfo.CurrentCulture);

    public string Written => Row.WriteMbPerSecond.ToString("0.###", CultureInfo.CurrentCulture);

    public string Response => Row.ResponseMs.ToString("0.#", CultureInfo.CurrentCulture);
}

/// <summary>An expensive query with rounded rates.</summary>
public sealed record ExpensiveListRow(ExpensiveRow Row)
{
    public string Query => Row.Query.ReplaceLineEndings(" ").Trim();

    public string Database => Row.Database;

    public string Executions => Row.ExecutionsPerMinute.ToString("0.#", CultureInfo.CurrentCulture);

    public string Cpu => Row.CpuMsPerSecond.ToString("0.#", CultureInfo.CurrentCulture);

    public string PhysicalReads => Row.PhysicalReadsPerSecond.ToString("0.#", CultureInfo.CurrentCulture);

    public string LogicalWrites => Row.LogicalWritesPerSecond.ToString("0.#", CultureInfo.CurrentCulture);

    public string LogicalReads => Row.LogicalReadsPerSecond.ToString("0.#", CultureInfo.CurrentCulture);

    public string Duration => Row.AverageDurationMs.ToString("0.#", CultureInfo.CurrentCulture);

    public long Plans => Row.PlanCount;
}

/// <summary>
/// Activity Monitor of a SQL Server: charts of processor time, waiting tasks, database I/O and batch requests; the
/// processes (filtered, sorted, killed, their live plan shown), resource waits by category, data file I/O and the
/// recent expensive queries with their cached plans. It refreshes on its own every few seconds while shown.
/// </summary>
public sealed partial class ActivityMonitorViewModel : SqlServerToolDocument, IAutoRefreshing
{
    public const string KindName = "activity-monitor";

    private readonly DispatcherTimer _timer;
    private ActivitySample? _last;
    private List<ProcessRow> _processes = [];
    private bool _shown;

    public ActivityMonitorViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Activity.Title")
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Interval.Seconds) };
        _timer.Tick += (_, _) => Tick();
    }

    public IReadOnlyList<MetricTile> Tiles { get; } =
    [
        new("cpu", Loc.Instance["Activity.Cpu"]),
        new("waiting", Loc.Instance["Activity.Waiting"]),
        new("io", Loc.Instance["Activity.Io"]),
        new("batches", Loc.Instance["Activity.Batches"]),
    ];

    [ObservableProperty]
    public partial RefreshInterval Interval { get; set; } = MonitorDocument.Intervals[3];

    [ObservableProperty]
    public partial bool AutoRefresh { get; set; } = true;

    partial void OnIntervalChanged(RefreshInterval value) => _timer.Interval = TimeSpan.FromSeconds(value.Seconds);

    partial void OnAutoRefreshChanged(bool value) => _timer.IsEnabled = value && _shown;

    public void EndAutoRefresh() => AutoRefresh = false;

    /// <summary>The tab is on screen (it refreshes) or not (it rests).</summary>
    public void Shown(bool shown)
    {
        _shown = shown;
        _timer.IsEnabled = AutoRefresh && shown;
    }

    /// <summary>A refresh of the timer, skipped while one runs.</summary>
    internal void Tick()
    {
        if (!IsBusy)
        {
            _ = RefreshAsync();
        }
    }

    public ObservableCollection<ProcessRow> Processes { get; } = [];

    [ObservableProperty]
    public partial string ProcessFilter { get; set; } = string.Empty;

    partial void OnProcessFilterChanged(string value) => ShowProcesses();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProcess))]
    public partial ProcessRow? SelectedProcess { get; set; }

    public bool HasProcess => SelectedProcess is not null;

    public ObservableCollection<WaitListRow> Waits { get; } = [];

    public ObservableCollection<FileIoListRow> Files { get; } = [];

    public ObservableCollection<ExpensiveListRow> Queries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuery))]
    public partial ExpensiveListRow? SelectedQuery { get; set; }

    public bool HasQuery => SelectedQuery is not null;

    protected override async Task LoadAsync()
    {
        var overview = (await QueryAsync(ActivityMonitor.OverviewQuery).ConfigureAwait(true))[0];
        _processes = [.. (await QueryAsync(ActivityMonitor.ProcessesQuery).ConfigureAwait(true)).Select(ActivityMonitor.Process)];
        var sample = ActivityMonitor.Sample(DateTime.UtcNow, overview, await QueryAsync(ActivityMonitor.WaitsQuery).ConfigureAwait(true),
            await QueryAsync(ActivityMonitor.FilesQuery).ConfigureAwait(true), await QueryAsync(ActivityMonitor.QueriesQuery).ConfigureAwait(true));
        var before = _last ?? sample;
        _last = sample;

        var (cpu, waiting, io, batches) = ActivityMonitor.Overview(before, sample);
        Tiles[0].Add(cpu, cpu.ToString("0", CultureInfo.CurrentCulture) + " %");
        Tiles[1].Add(waiting, waiting.ToString("0", CultureInfo.CurrentCulture));
        Tiles[2].Add(io, io.ToString("0.##", CultureInfo.CurrentCulture) + " MB/s");
        Tiles[3].Add(batches, batches.ToString("0.#", CultureInfo.CurrentCulture) + "/s");
        ShowProcesses();
        Replace(Waits, ActivityMonitor.Waits(before, sample).Select(w => new WaitListRow(w)));
        Replace(Files, ActivityMonitor.Files(before, sample).Select(f => new FileIoListRow(f)));
        var keep = SelectedQuery?.Row.PlanHandle;
        Replace(Queries, ActivityMonitor.Queries(before, sample).Select(q => new ExpensiveListRow(q)));
        SelectedQuery = Queries.FirstOrDefault(q => q.Row.PlanHandle == keep);
        Status = Loc.Instance.Format("Monitor.Updated", DateTime.Now.ToString("T", CultureInfo.CurrentCulture));
    }

    private static void Replace<T>(ObservableCollection<T> list, IEnumerable<T> items)
    {
        list.Clear();
        foreach (var item in items)
        {
            list.Add(item);
        }
    }

    private void ShowProcesses()
    {
        var keep = SelectedProcess?.Session;
        Replace(Processes, _processes.Where(p => ProcessFilter.Length == 0 || new[] { p.Login, p.Database, p.State, p.Command, p.Application, p.WaitType, p.Host }
            .Any(text => text.Contains(ProcessFilter, StringComparison.CurrentCultureIgnoreCase)) || p.Session.ToString(CultureInfo.InvariantCulture) == ProcessFilter));
        SelectedProcess = Processes.FirstOrDefault(p => p.Session == keep);
    }

    /// <summary>Ends the selected process after asking (its open transaction is rolled back).</summary>
    [RelayCommand]
    public async Task Kill()
    {
        if (SelectedProcess is not { } process
            || (Confirm is { } confirm && !await confirm(Loc.Instance["Monitor.Terminate"], Loc.Instance.Format("Monitor.TerminateConfirm", process.Session, process.Login)).ConfigureAwait(true)))
        {
            return;
        }

        if (await TryAsync(() => QueryAsync(ActivityMonitor.Kill(process.Session))).ConfigureAwait(true))
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Opens what the selected process runs now as a plan with its live counts, following the query until it ends.</summary>
    [RelayCommand]
    public Task LivePlan()
    {
        if (SelectedProcess is not { } process)
        {
            return Task.CompletedTask;
        }

        var sql = ActivityMonitor.LivePlanQuery(process.Session);
        return ShowPlanAsync(sql, xml => new SqlPlanViewModel(Loc.Instance.Format("Activity.LivePlanTitle", process.Session), xml, () => PlanAsync(sql)));
    }

    /// <summary>Opens the cached plan of the selected query.</summary>
    [RelayCommand]
    public Task ShowPlan() => SelectedQuery is not { } query ? Task.CompletedTask
        : ShowPlanAsync(ActivityMonitor.PlanQuery(query.Row.PlanHandle), xml => new SqlPlanViewModel(Loc.Instance["Plan.Title"], xml));

    private async Task<string?> PlanAsync(string sql) => (await QueryAsync(sql).ConfigureAwait(true)).FirstOrDefault()?[0] as string;

    private Task ShowPlanAsync(string sql, Func<string, SqlPlanViewModel> tab) => TryAsync(async () =>
    {
        var xml = await PlanAsync(sql).ConfigureAwait(true) ?? throw new InvalidOperationException(Loc.Instance["Activity.NoPlan"]);
        OpenDocument?.Invoke(tab(xml));
        Status = null;
        StatusIsError = false;
    });

    /// <summary>Copies the selected query's text.</summary>
    [RelayCommand]
    public void CopyQuery()
    {
        if (SelectedQuery is { } query)
        {
            Copy?.Invoke(query.Row.Query);
        }
    }
}
