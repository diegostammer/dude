using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>One run's client statistics (SQL Server consoles): what the client saw of it.</summary>
public sealed record ClientRunStatistics(DateTimeOffset At, int Statements, int ResultSets, long RowsReturned, long RowsAffected, int Errors, double ElapsedMs);

/// <summary>
/// The SQL Server query options of a console (its own, starting from Settings): sqlcmd mode, the SET options sent before
/// each run (NOCOUNT, XACT_ABORT, ARITHABORT, ANSI_NULLS, ANSI_WARNINGS, ROWCOUNT, TEXTSIZE, LOCK_TIMEOUT, DEADLOCK_PRIORITY,
/// STATISTICS IO and TIME; NOEXEC for one run), actual plans returned with the
/// results (SET STATISTICS XML), client statistics compared across runs, and Parse (SET PARSEONLY) without running.
/// </summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>The column of the result sets SET STATISTICS XML adds: the statement's actual plan.</summary>
    internal const string ShowplanColumn = "Microsoft SQL Server 2005 XML Showplan";

    /// <summary>How many runs the client statistics compare.</summary>
    internal const int ClientStatisticsRuns = 10;

    private readonly List<ClientRunStatistics> _clientRuns = [];

    /// <summary>How many runs the console has recorded (their numbers go on counting past the ones compared).</summary>
    private int _clientRunCount;

    /// <summary>The console talks to SQL Server or Azure SQL.</summary>
    public bool IsSqlServerConsole => Source.DriverId == "sqlserver";

    /// <summary>Opens the tuning advisor with a workload (set by the window).</summary>
    public Action<string>? OpenTuningAdvisor { get; set; }

    /// <summary>Sends the selection, or the statement at the caret, to the tuning advisor.</summary>
    public void AnalyzeInTuningAdvisor()
    {
        if (IsSqlServerConsole && (Target()?.Text ?? Text) is { Length: > 0 } sql && sql.Trim().Length > 0)
        {
            OpenTuningAdvisor?.Invoke(sql.Trim());
        }
    }

    /// <summary>sqlcmd commands (:setvar, :r, $(name), !!) are run by the console; off, the text goes to the server as it is.</summary>
    [ObservableProperty] public partial bool SqlCmdMode { get; set; }

    [ObservableProperty] public partial bool SetNoCount { get; set; }

    [ObservableProperty] public partial bool SetXactAbort { get; set; }

    [ObservableProperty] public partial bool SetArithAbort { get; set; } = true;

    [ObservableProperty] public partial bool SetNoExec { get; set; }

    [ObservableProperty] public partial bool SetAnsiNulls { get; set; } = true;

    [ObservableProperty] public partial bool SetAnsiWarnings { get; set; } = true;

    /// <summary>SET DEADLOCK_PRIORITY of the console's session.</summary>
    [ObservableProperty] public partial string DeadlockPriority { get; set; } = "NORMAL";

    /// <summary>SET LOCK_TIMEOUT in milliseconds (-1: wait for ever).</summary>
    [ObservableProperty] public partial int LockTimeout { get; set; } = -1;

    public IReadOnlyList<string> DeadlockPriorities { get; } = ["LOW", "NORMAL", "HIGH"];

    [ObservableProperty] public partial bool StatisticsIo { get; set; }

    [ObservableProperty] public partial bool StatisticsTime { get; set; }

    /// <summary>Each statement's actual plan comes with its results, as a plan tab.</summary>
    [ObservableProperty] public partial bool IncludeActualPlan { get; set; }

    /// <summary>Each run's client statistics are kept and shown beside the earlier runs'.</summary>
    [ObservableProperty] public partial bool ClientStatistics { get; set; }

    /// <summary>Live query statistics: while a run lasts, the rows each operator of its plan has made so far (sys.dm_exec_query_profiles).</summary>
    [ObservableProperty] public partial bool LiveStatistics { get; set; }

    /// <summary>How often live statistics are read while a statement runs.</summary>
    internal static TimeSpan LiveStatisticsInterval { get; set; } = TimeSpan.FromMilliseconds(400);

    private CancellationTokenSource? _liveCancel;

    private Task _livePoll = Task.CompletedTask;

    /// <summary>SET ROWCOUNT: statements stop after this many rows (0: no limit).</summary>
    [ObservableProperty] public partial int RowCountLimit { get; set; }

    /// <summary>SET TEXTSIZE: bytes of text and binary values returned (0: the server's default).</summary>
    [ObservableProperty] public partial int TextSize { get; set; }

    /// <summary>The runs the client statistics compare, newest first.</summary>
    public IReadOnlyList<ClientRunStatistics> ClientRuns => _clientRuns;

    /// <summary>The next run only parses (SET PARSEONLY).</summary>
    private bool _parseOnly;

    /// <summary>The session and the SET options last sent to it (sent again only when they change or the session is new).</summary>
    private (IDbSession? Session, string[] Sets) _appliedSets = (null, []);

    /// <summary>The session's own options before the console sets any (what a new session starts with): only the console's changes are sent.</summary>
    internal static readonly string[] DefaultSqlServerSets =
    [
        "SET NOCOUNT OFF", "SET XACT_ABORT OFF", "SET ARITHABORT ON", "SET ANSI_NULLS ON", "SET ANSI_WARNINGS ON", "SET ROWCOUNT 0",
        "SET TEXTSIZE -1", "SET LOCK_TIMEOUT -1", "SET DEADLOCK_PRIORITY NORMAL", "SET STATISTICS IO OFF", "SET STATISTICS TIME OFF",
    ];

    partial void OnSqlCmdModeChanged(bool value) => OnPropertyChanged(nameof(Dialect));

    /// <summary>The T-SQL dialect with sqlcmd mode as the console has it; other dialects as they are.</summary>
    partial void OnBatchSeparatorChanged(string value)
    {
        OnPropertyChanged(nameof(Dialect));
        Analyze();
    }

    private SqlDialect WithSqlCmdMode(SqlDialect dialect)
    {
        if (dialect is not TSqlDialect tsql)
        {
            return dialect;
        }

        // The console's own batch separator (instead of GO) bounds the batches completion and analysis read.
        var separator = BatchSeparator.Trim();
        tsql = separator.Length > 0 && !separator.Equals(tsql.BatchSeparator, StringComparison.OrdinalIgnoreCase) ? tsql.WithBatchSeparator(separator) : tsql;
        return tsql.SqlCmdCommands != SqlCmdMode ? tsql.WithSqlCmdMode(SqlCmdMode) : tsql;
    }

    /// <summary>The SET statements that put a session in the console's options, one per option in the order of <see cref="DefaultSqlServerSets"/>.</summary>
    internal string[] SqlServerSets()
    {
        static string On(bool on) => on ? "ON" : "OFF";
        return
        [
            $"SET NOCOUNT {On(SetNoCount)}",
            $"SET XACT_ABORT {On(SetXactAbort)}",
            $"SET ARITHABORT {On(SetArithAbort)}",
            $"SET ANSI_NULLS {On(SetAnsiNulls)}",
            $"SET ANSI_WARNINGS {On(SetAnsiWarnings)}",
            string.Create(CultureInfo.InvariantCulture, $"SET ROWCOUNT {Math.Max(0, RowCountLimit)}"),
            string.Create(CultureInfo.InvariantCulture, $"SET TEXTSIZE {(TextSize > 0 ? TextSize : -1)}"),
            string.Create(CultureInfo.InvariantCulture, $"SET LOCK_TIMEOUT {Math.Max(-1, LockTimeout)}"),
            $"SET DEADLOCK_PRIORITY {(DeadlockPriorities.Contains(DeadlockPriority) ? DeadlockPriority : "NORMAL")}",
            $"SET STATISTICS IO {On(StatisticsIo)}",
            $"SET STATISTICS TIME {On(StatisticsTime)}",
        ];
    }

    /// <summary>
    /// The SET statements to send to a session whose options are <paramref name="before"/>: only those the console changes, so
    /// what the data source sets (its lock timeout, language, a statement after connecting) stays until the user changes it here.
    /// </summary>
    internal static string SqlServerSetChanges(string[] sets, string[] before) =>
        string.Concat(sets.Where((set, i) => set != before[i]).Select(set => set + ";\n"));

    /// <summary>The SET statements of this run only: plans, parse only and no execution (switched off again after it).</summary>
    internal string SqlServerRunSets() =>
        string.Concat(
            (IncludeActualPlan || LiveStatistics) && !_parseOnly ? "SET STATISTICS XML ON;" : string.Empty,
            SetNoExec && !_parseOnly ? "SET NOEXEC ON;" : string.Empty,
            _parseOnly ? "SET PARSEONLY ON;" : string.Empty);

    /// <summary>Sends the console's SET options (a SQL Server console only); a server error goes to the output.</summary>
    private async Task ApplySqlServerOptionsAsync(IDbSession session)
    {
        if (!IsSqlServerConsole)
        {
            return;
        }

        var sets = SqlServerSets();
        var changes = SqlServerSetChanges(sets, _appliedSets.Session == session ? _appliedSets.Sets : DefaultSqlServerSets);
        if (changes.Length > 0)
        {
            await RunQuietlyAsync(session, changes).ConfigureAwait(true);
        }

        _appliedSets = (session, sets);

        var run = SqlServerRunSets();
        if (run.Length > 0)
        {
            await RunQuietlyAsync(session, run).ConfigureAwait(true);
        }

        if (LiveStatistics && !_parseOnly && await SessionIdAsync(session).ConfigureAwait(true) is { } id)
        {
            _liveCancel = new CancellationTokenSource();
            // The poll ends with the run, or earlier when its connection fails: either way its error is only observed.
            _livePoll = PollLiveStatisticsAsync(id, _liveCancel.Token).ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Ends the reading of live statistics (when a run ends, however it ends).</summary>
    private void StopLiveStatistics()
    {
        _liveCancel?.Cancel();
        _liveCancel?.Dispose();
        _liveCancel = null;
    }

    /// <summary>The server's id of the console's session (@@SPID), or null when it cannot be read.</summary>
    private static async Task<int?> SessionIdAsync(IDbSession session)
    {
        int? id = null;
        await foreach (var e in session.ExecuteAsync("SELECT @@SPID", new ExecutionOptions { SavepointOnError = false, MaxRows = 1 }).ConfigureAwait(true))
        {
            if (e is RowsChunk { Rows: [[var value, ..], ..] })
            {
                id = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
        }

        return id;
    }

    /// <summary>The operators of the session's running statement: rows so far, rows estimated, elapsed time (summed over threads).</summary>
    internal static string LiveStatisticsQuery(int session) => string.Create(CultureInfo.InvariantCulture,
        $"SELECT node_id, MAX(physical_operator_name), SUM(row_count), SUM(estimate_row_count), MAX(elapsed_time_ms) FROM sys.dm_exec_query_profiles WHERE session_id = {session} GROUP BY node_id ORDER BY node_id");

    /// <summary>Reads the running statement's live statistics from a connection of its own until the run ends, keeping the last ones in a tab.</summary>
    private async Task PollLiveStatisticsAsync(int session, CancellationToken token)
    {
        var monitor = await Services.Connections.OpenAsync(Source, Services.DataSources, cancellationToken: token).ConfigureAwait(true);
        var reading = ReadLiveStatisticsAsync(monitor.Session, session, token);
        await Task.WhenAny(reading).ConfigureAwait(true); // however the reading ends, the connection is closed first
        await monitor.DisposeAsync().ConfigureAwait(true);
        await reading.ConfigureAwait(true);
    }

    /// <summary>Reads the live statistics on the monitoring session until the run ends.</summary>
    private async Task ReadLiveStatisticsAsync(IDbSession monitor, int session, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var rows = new List<object?[]>();
            await foreach (var e in monitor.ExecuteAsync(LiveStatisticsQuery(session), new ExecutionOptions { SavepointOnError = false }, token).ConfigureAwait(true))
            {
                if (e is RowsChunk chunk)
                {
                    rows.AddRange(chunk.Rows);
                }
            }

            if (rows.Count > 0)
            {
                ShowLiveStatistics(rows);
            }

            await Task.WhenAny(Task.Delay(LiveStatisticsInterval, token)).ConfigureAwait(true); // a run that ends while waiting ends the loop
        }
    }

    /// <summary>Shows one reading of live statistics: per operator its rows so far against the estimate.</summary>
    internal void ShowLiveStatistics(IReadOnlyList<object?[]> rows)
    {
        ColumnInfo Column(int ordinal, string key, string type) => new() { Ordinal = ordinal, Name = Loc.Instance[key], TypeName = type };
        var tab = new ResultTabViewModel(Loc.Instance["Console.LiveStatistics"],
        [
            Column(0, "Console.LiveNode", "int"), Column(1, "Console.LiveOperator", "text"), Column(2, "Console.LiveRows", "bigint"),
            Column(3, "Console.LiveEstimate", "bigint"), Column(4, "Console.LiveProgress", "numeric"), Column(5, "Console.LiveElapsed", "bigint"),
        ], string.Empty);
        foreach (var r in rows)
        {
            var (made, estimate) = (Convert.ToDouble(r[2], CultureInfo.InvariantCulture), Convert.ToDouble(r[3], CultureInfo.InvariantCulture));
            tab.Rows.Add([r[0], r[1], r[2], r[3], estimate > 0 ? Math.Round(Math.Min(100, made * 100 / estimate), 1) : null, r[4]]);
        }

        foreach (var old in Results.Where(t => t.Title == tab.Title).ToList())
        {
            Results.Remove(old);
        }

        Results.Add(tab);
        tab.Refresh();
    }

    /// <summary>After a run: parse-only and plans off again (they would hide the next housekeeping query's rows).</summary>
    private async Task ResetSqlServerOptionsAsync(IDbSession session)
    {
        StopLiveStatistics();
        await _livePoll.ConfigureAwait(true);
        if (!IsSqlServerConsole || !session.IsOpen)
        {
            return;
        }

        // NOEXEC and PARSEONLY stop everything after them, their own OFF included: each goes in a batch of its own.
        if (_parseOnly)
        {
            await RunQuietlyAsync(session, "SET PARSEONLY OFF;").ConfigureAwait(true);
        }

        if (SetNoExec)
        {
            await RunQuietlyAsync(session, "SET NOEXEC OFF;").ConfigureAwait(true);
        }

        if (IncludeActualPlan || LiveStatistics)
        {
            await RunQuietlyAsync(session, "SET STATISTICS XML OFF;").ConfigureAwait(true);
        }
    }

    private async Task RunQuietlyAsync(IDbSession session, string sql)
    {
        await foreach (var e in session.ExecuteAsync(sql, new ExecutionOptions { SavepointOnError = false }).ConfigureAwait(true))
        {
            if (e is RequestCompleted { Error: { } error })
            {
                Output.Add(error.Text);
            }
        }
    }

    /// <summary>Checks the script's syntax on the server without running it (SET PARSEONLY).</summary>
    [RelayCommand]
    public async Task ParseAsync()
    {
        if (!IsSqlServerConsole || IsRunning || Text.Trim().Length == 0)
        {
            return;
        }

        // Every batch is checked: an error does not stop the others or ask what to do.
        (_parseOnly, var policy) = (true, OnError);
        OnError = Core.Execution.ErrorPolicy.Continue;
        var before = Log.Count;
        try
        {
            await ExecuteAsync(Text).ConfigureAwait(true);
        }
        finally
        {
            (_parseOnly, OnError) = (false, policy);
        }

        Output.Add(Loc.Instance[Log.Skip(before).Any(r => r.Failed) ? "Console.ParseFailed" : "Console.ParseOk"]);
        OutputRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A result set of SET STATISTICS XML: the statement's actual plan, shown as a plan tab instead of a grid.</summary>
    internal static bool IsShowplan(IReadOnlyList<ColumnInfo> columns) => columns is [{ Name: ShowplanColumn }];

    /// <summary>The plan tab of a showplan result (the console shows it in place of the one-cell grid).</summary>
    internal static ResultTabViewModel? PlanTab(ResultTabViewModel showplan)
    {
        if (showplan.Rows.FirstOrDefault()?[0] is not string xml)
        {
            return null;
        }

        try
        {
            var plan = Dude.Drivers.SqlServer.SqlServerSession.ParseShowplan(xml);
            return new ResultTabViewModel(Loc.Instance["Plan.AnalyzeTitle"], new PlanViewModel(plan), showplan.Sql);
        }
        catch (Exception e) when (e is System.Xml.XmlException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Records a run's client statistics and shows the comparison tab.</summary>
    internal void RecordClientStatistics(ClientRunStatistics run)
    {
        _clientRuns.Insert(0, run);
        _clientRunCount++;
        if (_clientRuns.Count > ClientStatisticsRuns)
        {
            _clientRuns.RemoveAt(_clientRuns.Count - 1);
        }

        var columns = new List<ColumnInfo> { new() { Ordinal = 0, Name = Loc.Instance["Console.ClientStatistic"], TypeName = "text" } };
        columns.AddRange(_clientRuns.Select((r, i) => new ColumnInfo
        {
            Ordinal = i + 1,
            Name = Loc.Instance.Format("Console.ClientRun", _clientRunCount - i, r.At.ToLocalTime().ToString("T", CultureInfo.CurrentCulture)),
            TypeName = "numeric",
        }));
        columns.Add(new ColumnInfo { Ordinal = columns.Count, Name = Loc.Instance["Console.ClientAverage"], TypeName = "numeric" });
        var tab = new ResultTabViewModel(Loc.Instance["Console.ClientStatistics"], columns, string.Empty);
        void Row(string key, Func<ClientRunStatistics, double> value) =>
            tab.Rows.Add([Loc.Instance[key], .. _clientRuns.Select(r => (object?)value(r)), Math.Round(_clientRuns.Average(value), 2)]);
        Row("Console.ClientStatements", r => r.Statements);
        Row("Console.ClientResultSets", r => r.ResultSets);
        Row("Console.ClientRowsReturned", r => r.RowsReturned);
        Row("Console.ClientRowsAffected", r => r.RowsAffected);
        Row("Console.ClientErrors", r => r.Errors);
        Row("Console.ClientElapsed", r => Math.Round(r.ElapsedMs, 2));
        foreach (var old in Results.Where(r => r.Title == tab.Title).ToList())
        {
            Results.Remove(old);
        }

        Results.Add(tab);
        tab.Refresh();
    }
}
