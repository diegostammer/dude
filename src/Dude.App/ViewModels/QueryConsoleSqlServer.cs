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
    private SqlDialect WithSqlCmdMode(SqlDialect dialect) => dialect is TSqlDialect tsql && tsql.SqlCmdCommands != SqlCmdMode ? tsql.WithSqlCmdMode(SqlCmdMode) : dialect;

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
            IncludeActualPlan && !_parseOnly ? "SET STATISTICS XML ON;" : string.Empty,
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
        if (SqlServerSetChanges(sets, _appliedSets.Session == session ? _appliedSets.Sets : DefaultSqlServerSets) is { Length: > 0 } changes)
        {
            await RunQuietlyAsync(session, changes).ConfigureAwait(true);
        }

        _appliedSets = (session, sets);

        if (SqlServerRunSets() is { Length: > 0 } run)
        {
            await RunQuietlyAsync(session, run).ConfigureAwait(true);
        }
    }

    /// <summary>After a run: parse-only and plans off again (they would hide the next housekeeping query's rows).</summary>
    private async Task ResetSqlServerOptionsAsync(IDbSession session)
    {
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

        if (IncludeActualPlan)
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
            var plan = Dude.Drivers.SqlServer.SqlServerSession.ParsePlan(xml);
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
