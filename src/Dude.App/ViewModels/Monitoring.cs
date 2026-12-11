using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Monitoring;

namespace Dude.App.ViewModels;

/// <summary>A tab about one data source: it wears the data source's colour and icon, and follows its edits.</summary>
public abstract partial class SourceDocument : DudeDocument, IDataSourceDocument
{
    protected SourceDocument(AppServices services, DataSource source, string kind, string id, string title)
        : base(kind, id, title)
    {
        Services = services;
        Source = source;
    }

    protected AppServices Services { get; }

    public DataSource Source { get; private set; }

    public string Color => DataSourceLook.Color(Services, Source);

    /// <summary>A tab per data source: a second backup or monitor of another data source opens its own tab.</summary>
    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    public override string? TabColor => Color;

    public override string? TabIcon => DataSourceLook.Icon(Services, Source);

    public SqlDialect Dialect => Services.Drivers.Get(Source.DriverId).Dialect;

    /// <summary>The tab's title for a data source (monitors name it; DDL tabs keep the object's name).</summary>
    protected virtual string? TitleFor(DataSource source) => null;

    public void SourceChanged(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Source = source;
        if (TitleFor(source) is { } title)
        {
            SetDefaultTitle(title);
        }

        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(Color));
        NotifyTabLook();
    }
}

/// <summary>An object's DDL in a read-only tab, with copy and "open in console".</summary>
public sealed partial class DefinitionDocumentViewModel : SourceDocument
{
    public const string KindName = "ddl";

    public DefinitionDocumentViewModel(AppServices services, DataSource source, string name, string text, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Ddl.Title", name))
    {
        Name = name;
        Text = text;
    }

    public override string ObjectKey => Id!;

    /// <summary>The object the DDL is of.</summary>
    public string Name { get; private set; }

    [ObservableProperty]
    public partial string Text { get; private set; }

    /// <summary>Raised to put the DDL on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>Raised to open a console with the DDL on the data source.</summary>
    public event EventHandler<string>? ConsoleRequested;

    /// <summary>Reads the DDL from the server again; null for a tab restored from an earlier session.</summary>
    public Func<Task<string?>>? Fetch { get; set; }

    public bool CanReload => Fetch is not null;

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>Reads the DDL again; when the server's differs from the tab's, warns that the shown DDL was outdated.</summary>
    [RelayCommand]
    public async Task ReloadAsync()
    {
        if (Fetch is null || await Fetch().ConfigureAwait(true) is not { } fresh)
        {
            return;
        }

        Status = fresh == Text ? Loc.Instance["Ddl.Unchanged"] : Loc.Instance["Ddl.Changed"];
        Text = fresh;
    }

    [RelayCommand]
    public void Copy() => CopyRequested?.Invoke(this, Text);

    [RelayCommand]
    public void OpenInConsole() => ConsoleRequested?.Invoke(this, Text);

    public override Dictionary<string, string> CaptureState() => new() { ["name"] = Name, ["text"] = Text };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Name = state.GetValueOrDefault("name", Name);
        Text = state.GetValueOrDefault("text", Text);
        SetDefaultTitle(Loc.Instance.Format("Ddl.Title", Name));
    }
}

/// <summary>An auto-refresh interval to pick.</summary>
public sealed record RefreshInterval(int Seconds)
{
    public string Label => Loc.Instance.Format("Monitor.Seconds", Seconds);

    public override string ToString() => Label;
}

/// <summary>
/// A live view of a server on its own connection: refreshes on demand or every few seconds while auto-refresh is on.
/// Nothing connects until the tab is first shown.
/// </summary>
public abstract partial class MonitorDocument : SourceDocument, IAutoRefreshing
{
    private readonly DispatcherTimer _timer;
    private Connection? _connection;
    private bool _started;

    protected MonitorDocument(AppServices services, DataSource source, string kind, string? id, string title)
        : base(services, source, kind, id ?? $"{kind}:{source.Id:N}", title)
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Interval.Seconds) };
        _timer.Tick += async (_, _) => await RefreshAsync().ConfigureAwait(true);
    }

    /// <summary>One tab per data source and kind.</summary>
    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    public static IReadOnlyList<RefreshInterval> Intervals { get; } = [new(1), new(2), new(5), new(10), new(30), new(60)];

    [ObservableProperty]
    public partial RefreshInterval Interval { get; set; } = Intervals[2];

    [ObservableProperty]
    public partial bool AutoRefresh { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>How many times the view was loaded (auto-refresh counts up).</summary>
    [ObservableProperty]
    public partial int Refreshes { get; set; }

    partial void OnIntervalChanged(RefreshInterval value) => _timer.Interval = TimeSpan.FromSeconds(value.Seconds);

    partial void OnAutoRefreshChanged(bool value) => _timer.IsEnabled = value;

    public void EndAutoRefresh() => AutoRefresh = false;

    /// <summary>Loads the first time the tab is shown.</summary>
    public void EnsureStarted()
    {
        if (!_started)
        {
            _started = true;
            _ = RefreshAsync();
        }
    }

    protected async Task<IServerMonitor> MonitorAsync() =>
        await SessionAsync().ConfigureAwait(true) as IServerMonitor ?? throw new NotSupportedException(Loc.Instance["Monitor.NotSupported"]);

    /// <summary>The view's own session (opened again when it was lost).</summary>
    protected async Task<Sdk.Sessions.IDbSession> SessionAsync()
    {
        if (_connection is not { IsStale: false } open || !open.Session.IsOpen)
        {
            _connection = await Services.Connections.OpenAsync(Source, Services.DataSources).ConfigureAwait(true);
        }

        return _connection.Session;
    }

    /// <summary>Reads the server again (skipped while a refresh runs).</summary>
    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await LoadAsync(await MonitorAsync().ConfigureAwait(true)).ConfigureAwait(true);
            Refreshes++;
            Status = Loc.Instance.Format("Monitor.Updated", DateTime.Now.ToString("T", CultureInfo.CurrentCulture));
            StatusIsError = false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract Task LoadAsync(IServerMonitor monitor);

    /// <summary>Stops refreshing and gives the connection back (the tab was closed).</summary>
    public async ValueTask CloseConnectionAsync()
    {
        AutoRefresh = false;
        _started = false;
        if (_connection is { } connection)
        {
            _connection = null;
            await connection.DisposeAsync().ConfigureAwait(true);
        }
    }

    public override Dictionary<string, string> CaptureState() => new()
    {
        ["interval"] = Interval.Seconds.ToString(CultureInfo.InvariantCulture),
        ["autoRefresh"] = AutoRefresh ? "true" : "false",
    };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue("interval", out var seconds) && Intervals.FirstOrDefault(i => i.Seconds.ToString(CultureInfo.InvariantCulture) == seconds) is { } interval)
        {
            Interval = interval;
        }

        AutoRefresh = state.GetValueOrDefault("autoRefresh") == "true";
    }
}

/// <summary>A server session as a row: who, where, what it runs, and where it sits in a blocking chain.</summary>
public sealed record SessionRow(ServerSession Session, int Level, string Chain, bool IsBlocking)
{
    public string Id => Session.Id;

    public string User => Session.User ?? string.Empty;

    public string Database => Session.Database ?? string.Empty;

    public string Application => Session.Application ?? string.Empty;

    public string Client => Session.ClientAddress ?? string.Empty;

    public string State => Session.State ?? string.Empty;

    public string Wait => Session.WaitEvent ?? string.Empty;

    public string BlockedBy => string.Join(", ", Session.BlockedBy);

    public bool IsBlocked => Session.BlockedBy.Count > 0;

    /// <summary>Indent of the row: sessions waiting for another show under it.</summary>
    public Avalonia.Thickness Indent => new(Level * 14, 0, 0, 0);

    public string Started => Session.QueryStart?.ToLocalTime().ToString("T", CultureInfo.CurrentCulture) ?? string.Empty;

    /// <summary>The query on one line.</summary>
    public string Query => string.Join(' ', (Session.Query ?? string.Empty).Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}

/// <summary>A lock held or awaited, as a row.</summary>
public sealed record LockRow(ServerLock Lock)
{
    public string SessionId => Lock.SessionId;

    public string LockType => Lock.LockType;

    public string Mode => Lock.Mode;

    public string Granted => Lock.Granted ? Loc.Instance["Common.Yes"] : Loc.Instance["Common.No"];

    public string Relation => Lock.Relation ?? string.Empty;

    public string Database => Lock.Database ?? string.Empty;

    public string Query => string.Join(' ', (Lock.Query ?? string.Empty).Split((char[])['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}

/// <summary>Sessions of a server with their blocking chains, cancel and terminate, and the locks they hold or wait for.</summary>
public sealed partial class SessionsDocumentViewModel : MonitorDocument
{
    public const string KindName = "sessions";

    public SessionsDocumentViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id, Loc.Instance.Format("Monitor.SessionsTitle", source.Name))
    {
    }

    public ObservableCollection<SessionRow> Sessions { get; } = [];

    public ObservableCollection<LockRow> Locks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(CancelQueryCommand), nameof(TerminateCommand))]
    public partial SessionRow? SelectedSession { get; set; }

    public bool HasSelection => SelectedSession is not null;

    /// <summary>The server tells more about a session (MySQL: thread, metadata locks, client attributes).</summary>
    public bool HasDetails => Source.DriverId == "mysql";

    /// <summary>The selected session's thread, one property per row.</summary>
    [ObservableProperty]
    public partial TextTable Thread { get; private set; } = TextTable.Empty;

    /// <summary>The metadata locks the selected session holds or waits for.</summary>
    [ObservableProperty]
    public partial TextTable MetadataLocks { get; private set; } = TextTable.Empty;

    /// <summary>The attributes the selected session's client sent when it connected.</summary>
    [ObservableProperty]
    public partial TextTable Attributes { get; private set; } = TextTable.Empty;

    /// <summary>The session the details were read for.</summary>
    private string? _detailsFor;

    partial void OnSelectedSessionChanged(SessionRow? value)
    {
        // Another session picked: read again (the list too), unless a read is running, which restores the selection itself.
        if (HasDetails && value is not null && value.Id != _detailsFor && !IsBusy)
        {
            _ = RefreshAsync();
        }
    }

    /// <summary>Reads the details of one session (by its thread id); each part is empty when the server cannot tell.</summary>
    private async Task DetailsAsync(string? id)
    {
        _detailsFor = id;
        if (id is null || !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var thread))
        {
            Thread = MetadataLocks = Attributes = TextTable.Empty;
            return;
        }

        var session = await SessionAsync().ConfigureAwait(true);
        async Task<TextTable> Read(string sql)
        {
            try
            {
                return await MySqlQueries.TableAsync(session, sql).ConfigureAwait(true);
            }
            catch (InvalidOperationException)
            {
                return TextTable.Empty; // performance_schema off or without the table
            }
        }

        var threads = await Read($"SELECT * FROM performance_schema.threads WHERE PROCESSLIST_ID = {thread}").ConfigureAwait(true);
        Thread = threads.Rows.Count == 0
            ? TextTable.Empty
            : new TextTable([Loc.Instance["Monitor.Property"], Loc.Instance["Monitor.Value"]], [.. threads.Columns.Select((c, i) => new[] { c, threads.Rows[0][i] })]);
        MetadataLocks = await Read($"""
            SELECT m.OBJECT_TYPE, m.OBJECT_SCHEMA, m.OBJECT_NAME, m.LOCK_TYPE, m.LOCK_DURATION, m.LOCK_STATUS
            FROM performance_schema.metadata_locks m JOIN performance_schema.threads t ON t.THREAD_ID = m.OWNER_THREAD_ID
            WHERE t.PROCESSLIST_ID = {thread} ORDER BY m.OBJECT_TYPE, m.OBJECT_SCHEMA, m.OBJECT_NAME
            """).ConfigureAwait(true);
        Attributes = await Read($"SELECT ATTR_NAME, ATTR_VALUE FROM performance_schema.session_connect_attrs WHERE PROCESSLIST_ID = {thread} ORDER BY ORDINAL_POSITION").ConfigureAwait(true);
    }

    /// <summary>Asks before cancelling or ending a session (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    protected override string TitleFor(DataSource source) => Loc.Instance.Format("Monitor.SessionsTitle", source.Name);

    protected override async Task LoadAsync(IServerMonitor monitor)
    {
        var sessions = await monitor.ListSessionsAsync().ConfigureAwait(true);
        var locks = await monitor.ListLocksAsync().ConfigureAwait(true);
        var selected = SelectedSession?.Id;
        Sessions.Clear();
        foreach (var row in Arrange(sessions))
        {
            Sessions.Add(row);
        }

        Locks.Clear();
        foreach (var item in locks)
        {
            Locks.Add(new LockRow(item));
        }

        SelectedSession = Sessions.FirstOrDefault(s => s.Id == selected);
        if (HasDetails)
        {
            await DetailsAsync(SelectedSession?.Id).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Sessions in blocking order: each session that blocks others is followed by those waiting for it, indented;
    /// a row's chain reads "waiting → blocker → its blocker".
    /// </summary>
    internal static IReadOnlyList<SessionRow> Arrange(IReadOnlyList<ServerSession> sessions)
    {
        var byId = sessions.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var blocking = sessions.SelectMany(s => s.BlockedBy).ToHashSet(StringComparer.Ordinal);
        var result = new List<SessionRow>();
        var placed = new HashSet<string>(StringComparer.Ordinal);

        string Chain(ServerSession session)
        {
            var ids = new List<string> { session.Id };
            for (var current = session; current.BlockedBy.Count > 0 && !ids.Contains(current.BlockedBy[0]);)
            {
                ids.Add(current.BlockedBy[0]);
                if (!byId.TryGetValue(current.BlockedBy[0], out var next))
                {
                    break;
                }

                current = next;
            }

            return ids.Count > 1 ? string.Join(" → ", ids) : string.Empty;
        }

        void Place(ServerSession session, int level)
        {
            if (!placed.Add(session.Id))
            {
                return;
            }

            result.Add(new SessionRow(session, level, Chain(session), blocking.Contains(session.Id)));
            foreach (var waiting in sessions.Where(s => s.BlockedBy.Contains(session.Id)))
            {
                Place(waiting, level + 1);
            }
        }

        // Sessions that wait for nobody known come first, in server order; a cycle (a deadlock in progress) is placed as found.
        foreach (var session in sessions.Where(s => !s.BlockedBy.Any(byId.ContainsKey)).Concat(sessions))
        {
            Place(session, 0);
        }

        return result;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    public Task CancelQuery() => SignalAsync("Monitor.CancelQuery", "Monitor.CancelConfirm", (m, id) => m.CancelQueryAsync(id));

    [RelayCommand(CanExecute = nameof(HasSelection))]
    public Task Terminate() => SignalAsync("Monitor.Terminate", "Monitor.TerminateConfirm", (m, id) => m.TerminateAsync(id));

    private async Task SignalAsync(string titleKey, string questionKey, Func<IServerMonitor, string, Task<bool>> signal)
    {
        if (SelectedSession is not { } row)
        {
            return;
        }

        var title = Loc.Instance[titleKey];
        if (Confirm is { } ask && !await ask(title, Loc.Instance.Format(questionKey, row.Id, row.User)).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            var done = await signal(await MonitorAsync().ConfigureAwait(true), row.Id).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
            Status = Loc.Instance.Format(done ? "Monitor.Signalled" : "Monitor.NotSignalled", row.Id);
            StatusIsError = !done;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
    }
}

/// <summary>A headline number of the dashboard, with its recent values for a small chart.</summary>
public sealed partial class MetricTile(string metric, string title) : ObservableObject
{
    /// <summary>Most values kept for the chart.</summary>
    public const int HistoryLength = 60;

    /// <summary>The driver's metric name this tile shows.</summary>
    public string Metric => metric;

    public string Title => title;

    [ObservableProperty]
    public partial string Value { get; set; } = "–";

    [ObservableProperty]
    public partial IReadOnlyList<double> History { get; set; } = [];

    /// <summary>More about the value (totals, per-second rates), shown when the pointer rests on the tile.</summary>
    [ObservableProperty]
    public partial string? Detail { get; set; }

    public void Add(double value, string text)
    {
        Value = text;
        History = [.. History.TakeLast(HistoryLength - 1), value];
    }
}

/// <summary>One counter of the "All metrics" list.</summary>
public sealed record MetricRow(string Group, string Name, string Value);

/// <summary>A server's health at a glance: connections, cache hit ratio, deadlocks, longest transaction, size and uptime, with charts.</summary>
public sealed partial class ServerDashboardViewModel : MonitorDocument
{
    public const string KindName = "dashboard";

    public ServerDashboardViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id, Loc.Instance.Format("Monitor.DashboardTitle", source.Name))
    {
        Tiles =
        [
            new("Server connections", Loc.Instance["Monitor.Connections"]),
            new("Active sessions", Loc.Instance["Monitor.ActiveSessions"]),
            new("Cache hit ratio", Loc.Instance["Monitor.CacheHit"]),
            new("Deadlocks", Loc.Instance["Monitor.Deadlocks"]),
            new("Longest transaction", Loc.Instance["Monitor.LongestTransaction"]),
            new("Database size", Loc.Instance["Monitor.DatabaseSize"]),
            new("Uptime", Loc.Instance["Monitor.Uptime"]),
        ];
    }

    public IReadOnlyList<MetricTile> Tiles { get; }

    public ObservableCollection<MetricRow> Metrics { get; } = [];

    protected override string TitleFor(DataSource source) => Loc.Instance.Format("Monitor.DashboardTitle", source.Name);

    protected override async Task LoadAsync(IServerMonitor monitor)
    {
        var metrics = await monitor.ReadMetricsAsync().ConfigureAwait(true);
        var byName = metrics.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var tile in Tiles)
        {
            if (byName.TryGetValue(tile.Metric, out var metric))
            {
                var text = Format(metric);
                if (tile.Metric == "Server connections" && byName.TryGetValue("Max connections", out var max))
                {
                    text += " / " + Format(max);
                }

                tile.Add(metric.Value, text);
            }
        }

        Metrics.Clear();
        foreach (var metric in metrics.OrderBy(m => m.Group, StringComparer.Ordinal))
        {
            Metrics.Add(new MetricRow(metric.Group, metric.Name, Format(metric)));
        }
    }

    /// <summary>A value in its unit: "98.5 %", "7.9 MB", "1:02:03" for seconds over a minute.</summary>
    internal static string Format(ServerMetric metric) => metric.Unit switch
    {
        "%" => $"{metric.Value.ToString("0.##", CultureInfo.CurrentCulture)} %",
        "B" => PropertiesToolViewModel.FormatBytes(metric.Value),
        "s" when metric.Value >= 60 => TimeSpan.FromSeconds(Math.Round(metric.Value)).ToString("g", CultureInfo.CurrentCulture),
        "s" => $"{metric.Value.ToString("0.#", CultureInfo.CurrentCulture)} s",
        "" => metric.Value.ToString("N0", CultureInfo.CurrentCulture),
        _ => $"{metric.Value.ToString("0.##", CultureInfo.CurrentCulture)} {metric.Unit}",
    };
}
