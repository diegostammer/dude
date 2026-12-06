using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.History;
using Dude.Core.Settings;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Plans;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Dude.Sql.Analysis;
using Dude.Sql.Completion;
using Dude.Sql.Editing;
using Dude.Sql.Formatting;
using Dude.Sql.Scripts;
using Dude.Tools.Export;

namespace Dude.App.ViewModels;

/// <summary>One column of a result in the field types view: name, type, size (length, or precision and scale), NULLs allowed, where it comes from.</summary>
public sealed record FieldTypeRow(string Name, string Type, string Size, string Nullable, string Source);

/// <summary>One result set of a console run.</summary>
public sealed partial class ResultTabViewModel : ObservableObject
{
    /// <summary>A result set of SET STATISTICS XML, kept out of the grids and shown as a plan instead.</summary>
    internal bool IsShowplan { get; set; }

    public ResultTabViewModel(string title, IReadOnlyList<ColumnInfo> columns, string sql)
    {
        Title = title;
        Columns = columns;
        Sql = sql;
        Magics = [.. columns.Select(c => Dude.Tools.Grid.QueryMagic.Parse(c.Name))];
    }

    /// <summary>The query magic of each column (from its alias), or null.</summary>
    public IReadOnlyList<Dude.Tools.Grid.QueryMagic?> Magics { get; }

    /// <summary>Custom enums for enum magics (enums.json in the settings folder).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Enums { get; set; }

    /// <summary>Follows a link, e-mail or goto magic for a value.</summary>
    public Action<Dude.Tools.Grid.QueryMagic, object?>? Follow { get; set; }

    /// <summary>A tab showing an execution plan instead of rows.</summary>
    public ResultTabViewModel(string title, PlanViewModel plan, string sql)
        : this(title, [], sql) => Plan = plan;

    /// <summary>The tab's name: the statement's leading comment, its table, "Result n", or what the user renamed it to.</summary>
    [ObservableProperty]
    public partial string Title { get; set; }

    /// <summary>The execution plan this tab shows, for an Explain tab.</summary>
    public PlanViewModel? Plan { get; }

    /// <summary>A pinned tab stays when the next run replaces the results.</summary>
    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    /// <summary>Text the shown rows contain in some cell (case ignored); empty shows every row.</summary>
    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    /// <summary>The tab lists its columns' names, types and sizes instead of the rows.</summary>
    [ObservableProperty]
    public partial bool ShowFieldTypes { get; set; }

    /// <summary>The tab draws its rows as a chart instead of the grid.</summary>
    [ObservableProperty]
    public partial bool ShowChart { get; set; }

    /// <summary>The chart of the rows, made the first time it is shown.</summary>
    public ResultChartViewModel? Chart { get; set; }

    /// <summary>Cell text wraps in every column and rows grow to fit (Settings › Data editor sets it for new results).</summary>
    [ObservableProperty]
    public partial bool WrapText { get; set; }

    /// <summary>Columns whose text wraps on their own.</summary>
    public HashSet<int> WrappedColumns { get; } = [];

    /// <summary>The column's text wraps (all do, or this one does).</summary>
    public bool Wraps(int ordinal) => WrapText || WrappedColumns.Contains(ordinal);

    /// <summary>Some column wraps: rows size to their content.</summary>
    public bool WrapsAny => WrapText || WrappedColumns.Count > 0;

    /// <summary>Wraps a column's text, or stops wrapping it.</summary>
    public void ToggleWrap(int ordinal)
    {
        if (!WrappedColumns.Remove(ordinal))
        {
            WrappedColumns.Add(ordinal);
        }

        OnPropertyChanged(nameof(WrappedColumns));
    }

    /// <summary>Whether <paramref name="row"/> passes <see cref="Filter"/> (masked values that are not revealed never match).</summary>
    public bool Matches(object?[] row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (Filter.Length == 0)
        {
            return true;
        }

        for (var i = 0; i < row.Length; i++)
        {
            if (!IsHidden(row, i) && ValueText(row[i]).Contains(Filter, StringComparison.CurrentCultureIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A value as the grid shows it: NULL as "NULL", bytes in hex.</summary>
    public static string ValueText(object? value) => value switch
    {
        null => "NULL",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        IFormattable f => f.ToString(null, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>The columns of the result as rows of the field types view.</summary>
    public IReadOnlyList<FieldTypeRow> FieldTypes => [.. Columns.Select(c => new FieldTypeRow(
        c.Name,
        c.TypeName,
        c.Precision is { } precision ? c.Scale is { } scale ? $"{precision},{scale}" : $"{precision}" : c.Length?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        c.IsNullable switch { true => Loc.Instance["Common.Yes"], false => Loc.Instance["Common.No"], null => string.Empty },
        c.Source is { } source ? string.Join('.', new[] { source.Schema, source.Table, source.Column }.Where(n => !string.IsNullOrEmpty(n))) : string.Empty))];

    public IReadOnlyList<ColumnInfo> Columns { get; }

    /// <summary>The statement that produced the result.</summary>
    public string Sql { get; }

    public ObservableCollection<object?[]> Rows { get; } = [];

    /// <summary>Columns whose values are hidden (sensitive names) until revealed.</summary>
    public HashSet<int> Masked { get; } = [];

    /// <summary>Raised when a masked column is revealed.</summary>
    public event EventHandler? MaskChanged;

    /// <summary>Single cells of masked columns the user revealed, by row values and column.</summary>
    public HashSet<(object?[] Row, int Column)> Revealed { get; } = [];

    /// <summary>True when a cell's value is hidden.</summary>
    public bool IsHidden(object?[] row, int column) => Masked.Contains(column) && !Revealed.Contains((row, column));

    /// <summary>Shows the values of a masked column.</summary>
    public void RevealColumn(int ordinal)
    {
        if (Masked.Remove(ordinal))
        {
            MaskChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows one masked value.</summary>
    public void RevealCell(object?[] row, int ordinal)
    {
        if (Masked.Contains(ordinal) && Revealed.Add((row, ordinal)))
        {
            MaskChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [ObservableProperty]
    public partial bool Truncated { get; set; }

    /// <summary>Run time in milliseconds.</summary>
    [ObservableProperty]
    public partial double ElapsedMilliseconds { get; set; }

    public string Summary => string.Format(CultureInfo.CurrentCulture, Loc.Instance[Truncated ? "Console.RowsTruncated" : "Console.Rows"], Rows.Count, ElapsedMilliseconds);

    /// <summary>"n columns", shown next to the row count and time.</summary>
    public string ColumnCount => Loc.Instance.Format("Console.ColumnCount", Columns.Count);

    internal void Refresh() => OnPropertyChanged(nameof(Summary));

    /// <summary>Where the rows come from, when the result can be edited (one table, its key included).</summary>
    public Dude.Tools.Editing.EditableResult? Editable { get; private set; }

    /// <summary>Pending edits of an editable result; null while read-only.</summary>
    [ObservableProperty]
    public partial Dude.Tools.Editing.EditBuffer? Buffer { get; private set; }

    /// <summary>The rows as editable grid rows (only for an editable result).</summary>
    public ObservableCollection<GridRow> GridRows { get; } = [];

    public bool HasChanges => Buffer?.HasChanges == true;

    /// <summary>Where the statement that produced this result ends in the console's text (for inline results).</summary>
    public int? StatementEnd { get; set; }

    /// <summary>Turns a finished result into an editable one when it qualifies.</summary>
    public bool MakeEditable()
    {
        if (Dude.Tools.Editing.EditableResult.Of(Columns) is not { } editable)
        {
            return false;
        }

        Editable = editable;
        var buffer = new Dude.Tools.Editing.EditBuffer(editable.Table, editable.Columns, editable.Identity) { Sources = editable.Sources };
        buffer.Load(Rows);
        buffer.Changed += (_, _) => Sync();
        Buffer = buffer;
        Sync();
        return true;
    }

    private void Sync()
    {
        var buffer = Buffer!;
        var wrappers = GridRows.ToDictionary(r => r.Row);
        GridRows.Clear();
        foreach (var row in buffer.Rows)
        {
            var wrapper = wrappers.TryGetValue(row, out var kept) ? kept : new GridRow(buffer, row);
            GridRows.Add(wrapper);
            wrapper.Refresh();
        }

        OnPropertyChanged(nameof(HasChanges));
    }
}

/// <summary>A question the running script waits on, shown above the results.</summary>
public sealed partial class ConsoleQuestion : ObservableObject
{
    private readonly TaskCompletionSource<string?> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ConsoleQuestion(string text, IReadOnlyList<string> fields, bool isError = false, string? detail = null)
    {
        Text = text;
        IsError = isError;
        Detail = detail;
        Fields = [.. fields.Select(f => new QuestionField(f))];
    }

    public string Text { get; }

    /// <summary>What the question is about (the server error, the reason a statement needs confirming), on its own line.</summary>
    public string? Detail { get; }

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public bool IsError { get; }

    /// <summary>Values to enter (parameter names); empty for yes/no questions.</summary>
    public IReadOnlyList<QuestionField> Fields { get; }

    public bool HasFields => Fields.Count > 0;

    public Task<string?> Answer => _answer.Task;

    [RelayCommand]
    public void Accept(string? choice) => _answer.TrySetResult(choice ?? "yes");

    [RelayCommand]
    public void Decline() => _answer.TrySetResult(null);
}

public sealed partial class QuestionField(string name) : ObservableObject
{
    public string Name => name;

    [ObservableProperty]
    public partial string Value { get; set; } = string.Empty;
}

/// <summary>Editor actions that only the view can perform.</summary>
public enum EditorAction
{
    Complete,
    Find,

    /// <summary>The list of live templates.</summary>
    Templates,

    /// <summary>Undo the last change.</summary>
    Undo,

    /// <summary>The snippets that wrap the selection.</summary>
    Surround,

    /// <summary>Complete the word being typed (the list when it is ambiguous).</summary>
    CompleteWord,
}

/// <summary>A change of the editor text: replace <c>Length</c> characters at <c>Start</c>, then select a range.</summary>
public sealed record ConsoleEdit(int Start, int Length, string Text, int SelectionStart, int SelectionLength);

/// <summary>
/// A query console: an editor bound to a data source with its own session. Runs the statement at the caret, the
/// selection or the whole script; streams results into tabs; explains plans; tracks the transaction, the run log and
/// the changes of the session; asks questions inline.
/// </summary>
public sealed partial class QueryConsoleViewModel : DudeDocument, IDataSourceDocument, IScriptHost
{
    public const string KindName = "console";

    private static int _opened;

    private readonly AppServices _services;
    private Func<DbObject?> _metadata;
    private readonly ScriptVariables _variables = new();
    private readonly Dictionary<int, string> _timings = [];

    /// <summary>Row filters of the results a run replaces, by statement, for the results of the same statements (Keep result filter).</summary>
    private readonly Dictionary<string, string> _keptFilters = [];
    private readonly int _number = Interlocked.Increment(ref _opened);
    private Connection? _connection;
    private ScriptRunner? _runner;
    private CancellationTokenSource? _running;
    private int _runOffset;
    private bool _followingCaret;
    private bool _syncingSession;
    private int _historyIndex = -1;

    public QueryConsoleViewModel(AppServices services, DataSource source, Func<DbObject?>? metadata = null, string? id = null)
        : base(KindName, id ?? $"{KindName}:{Guid.NewGuid():N}", DataSourceLook.Title(services, source))
    {
        _services = services;
        _commands = new ToolCommands(services);
        _metadata = metadata ?? (() => null);
        Source = source;
        SetDefaultTitle(TitleOf(source));
        TransactionMode = ConnectionTypes.TransactionModeOf(source, services.DataSources.ConnectionTypes);
        var execution = services.Settings.Current.Execution;
        MaxRows = execution.MaxRows;
        TimeoutSeconds = execution.TimeoutSeconds;
        OnError = execution.OnError;
        ResultLayout = execution.ResultLayout;
        ResolveMode = execution.ResolveMode;
        ResultsBeside = execution.ResultsBeside;
        ShowResultBar = execution.ShowResultBar;
        InlineResults = _services.Settings.Current.Editor.InlineResults;
        CommitMode = execution.CommitMode;
        Delimiter = execution.Delimiter;
        BatchSeparator = execution.BatchSeparator;
        CommandPrefix = execution.CommandPrefix;
        PsqlCommands = execution.PsqlCommands;
        StripComments = execution.StripComments;
        CaretStatement = execution.CaretStatement;
        QuestionMarkParameters = execution.QuestionMarkParameters;
        DollarParameters = execution.DollarParameters;
        ColonParameters = execution.ColonParameters;
        AtParameters = execution.AtParameters;
        ParametersInStrings = execution.ParametersInStrings;
        SingleBatch = execution.SingleBatch;
        ShowSentSql = execution.ShowSentSql;
        (ExplainBuffers, ExplainVerbose, ExplainSettings) = (source.Explain.Buffers, source.Explain.Verbose, source.Explain.Settings);
        (SqlCmdMode, IncludeActualPlan, ClientStatistics, RowCountLimit, TextSize) =
            (execution.SqlCmdMode, execution.IncludeActualPlan, execution.ClientStatistics, execution.SqlServerRowCount, execution.SqlServerTextSize);
        _variables.Changed += (_, _) => RefreshVariables();
        services.Unlocks.Changed += OnUnlocksChanged;
    }

    public DataSource Source { get; private set; }

    public override string? TabIcon => DataSourceLook.Icon(_services, Source);

    /// <summary>The data source was edited: follow its new name, colour and icon.</summary>
    public void SourceChanged(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        // An edited data source keeps the session template this console was opened with.
        source = Source.SessionTemplateName is { } template && source.SessionTemplates.FirstOrDefault(t => t.Name == template) is { } kept ? kept.ApplyTo(source) : source;
        Source = source;
        OnPropertyChanged(nameof(Source));
        RefreshStatus();
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(Watermark));
        OnPropertyChanged(nameof(WatermarkSize));
        OnPropertyChanged(nameof(WatermarkColor));
        NotifyTabLook();
    }

    /// <summary>The tab title from the console title template ({datasource}, {database}, {n}, {server}, {login}, {session}; an empty "()" goes away).</summary>
    private string TitleOf(DataSource source)
    {
        var title = _services.Settings.Current.Editor.ConsoleTitle
            .Replace("{datasource}", DataSourceLook.Title(_services, source), StringComparison.OrdinalIgnoreCase)
            .Replace("{database}", source.Database ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{n}", _number.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{server}", source.Host ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{login}", source.User ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{session}", SessionId ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("()", string.Empty, StringComparison.Ordinal)
            .Trim();
        return title.Length == 0 ? DataSourceLook.Title(_services, source) : title;
    }

    public override string ObjectKey => Id;

    /// <summary>
    /// The console's SQL dialect: its driver's, adapted to the connected server (product, version, MySQL's sql_mode)
    /// while a session is open.
    /// </summary>
    public Sdk.Dialects.SqlDialect Dialect => WithSqlCmdMode(_sessionDialect ?? _services.Drivers.DialectOf(Source.DriverId));

    private Sdk.Dialects.SqlDialect? _sessionDialect;

    /// <summary>Adapts the dialect to the session's server (null: back to the driver's).</summary>
    private void UseServer(ServerProfile? server)
    {
        _sessionDialect = server is null ? null : _services.Drivers.DialectOf(Source.DriverId).ForServer(server);
        OnPropertyChanged(nameof(Dialect));
        Analyze();
    }

    /// <summary>After SET sql_mode in a MySQL script, reads the session's new sql_mode so the editor reads text the server's way.</summary>
    private async Task FollowSqlModeAsync(Connection connection, string script, bool lost)
    {
        if (lost || !Dialect.ServerVariables || !script.Contains("sql_mode", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var mode = string.Empty;
        await foreach (var e in connection.Session.ExecuteAsync("SELECT @@SESSION.sql_mode", new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
        {
            mode = e is RowsChunk chunk ? Convert.ToString(chunk.Rows[0][0], CultureInfo.InvariantCulture)! : mode;
        }

        var server = connection.Session.Server;
        if (mode != server.Settings.GetValueOrDefault("sql_mode"))
        {
            UseServer(server with { Settings = new Dictionary<string, string>(server.Settings, StringComparer.OrdinalIgnoreCase) { ["sql_mode"] = mode } });
        }
    }

    /// <summary>
    /// After SET QUOTED_IDENTIFIER in a SQL Server script, reads the session's setting so the editor reads "…" the
    /// server's way (a name when ON, a string when OFF).
    /// </summary>
    private async Task FollowQuotedIdentifierAsync(Connection connection, string script, bool lost)
    {
        if (lost || !IsSqlServerConsole || !script.Contains("quoted_identifier", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var on = "ON";
        await foreach (var e in connection.Session.ExecuteAsync("SELECT CAST(SESSIONPROPERTY('QUOTED_IDENTIFIER') AS int)", new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
        {
            on = e is RowsChunk chunk ? (Convert.ToInt32(chunk.Rows[0][0], CultureInfo.InvariantCulture) == 1 ? "ON" : "OFF") : on;
        }

        var server = connection.Session.Server;
        UseServer(server with { Settings = new Dictionary<string, string>(server.Settings, StringComparer.OrdinalIgnoreCase) { ["quoted_identifier"] = on } });
    }

    /// <summary>A result as the mysql client prints it after \G: one "column: value" line per column, rows numbered.</summary>
    internal static string VerticalText(ResultTabViewModel result)
    {
        var width = result.Columns.Max(c => c.Name.Length);
        var text = new StringBuilder();
        var number = 0;
        foreach (var row in result.Rows)
        {
            text.Append(CultureInfo.InvariantCulture, $"*************************** {++number}. row ***************************\n");
            foreach (var column in result.Columns)
            {
                var value = row[column.Ordinal];
                text.Append(column.Name.PadLeft(width)).Append(": ").Append(Convert.ToString(value ?? "NULL", CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        return text.Append(Loc.Instance.Format("Console.RowsInSet", number)).ToString();
    }

    /// <summary>The colour of the data source, shown on the tab and the editor border.</summary>
    public string Color => DataSourceLook.Color(_services, Source);

    /// <summary>The watermark drawn behind the editor and the results: the data source's own, else its connection type's; null for none.</summary>
    public string? Watermark => WatermarkLook?.Text;

    private WatermarkLook? WatermarkLook => ConnectionTypes.WatermarkOf(Source, _services.DataSources.ConnectionTypes);

    public double WatermarkSize => WatermarkLook?.Size ?? 44;

    /// <summary>The watermark's colour: the data source's, else the type's watermark colour, else the type's colour.</summary>
    public string WatermarkColor => WatermarkLook?.Color ?? ConnectionTypes.NeutralColor;

    /// <summary>The effective safe mode of the data source (its own, its type's, or read-only).</summary>
    public SafeModeLevel SafeMode => _services.Unlocks.Effective(Source, _services.DataSources.ConnectionTypes);

    public bool IsReadOnly => SafeMode == SafeModeLevel.ReadOnly;

    /// <summary>The data source is read-only and may be unlocked for a while.</summary>
    public bool CanUnlock => IsReadOnly;

    /// <summary>"Unlocked until 14:05", while a read-only data source is unlocked.</summary>
    public string? UnlockedText => _services.Unlocks.UnlockedUntil(Source.Id) is { } until
        ? Loc.Instance.Format("Console.UnlockedUntil", until.ToLocalTime())
        : null;

    /// <summary>Asks, then lets this read-only data source take changes for a few minutes (each one confirmed).</summary>
    [RelayCommand]
    public async Task UnlockAsync(string? minutes)
    {
        var duration = TimeSpan.FromMinutes(int.Parse(minutes ?? "1", CultureInfo.InvariantCulture));
        if (await AskAsync(new ConsoleQuestion(Question_("Console.Confirm"), [], detail: Loc.Instance.Format("Console.UnlockDetail", Source.Name, duration.TotalMinutes))).ConfigureAwait(true) is not null)
        {
            _services.Unlocks.Unlock(Source.Id, duration);
            _services.History.Audit(Environment.UserName, "unlock", Source.Name, duration.ToString());
        }
    }

    [RelayCommand]
    public void Lock() => _services.Unlocks.Lock(Source.Id);

    private void OnUnlocksChanged(object? sender, Guid id)
    {
        if (id == Source.Id)
        {
            OnPropertyChanged(nameof(IsReadOnly));
            OnPropertyChanged(nameof(CanUnlock));
            OnPropertyChanged(nameof(UnlockedText));
        }
    }

    // ---- Colours: where the data source's colour shows ------------------------------------------

    private ColorAreaSettings Areas => _services.Settings.Current.ColorAreas;

    public override string? TabColor => Areas.Tabs ? Color : null;

    public bool ShowColorBorder => Areas.EditorBorder;

    /// <summary>A faint version of the colour for tinted areas, or transparent when the area is not tinted.</summary>
    private string Tint(bool on) => on ? "#18" + Color.TrimStart('#') : "#00000000";

    public string EditorTint => Tint(Areas.EditorBackground);

    public string ToolbarTint => Tint(Areas.Toolbar);

    public string ResultsTint => Tint(Areas.Results);

    /// <summary>The colour settings changed: show the colour where they now ask for it.</summary>
    public void RefreshLook()
    {
        OnPropertyChanged(nameof(VimStatus));
        CheckSpelling();
        OnPropertyChanged(nameof(ShowColorBorder));
        OnPropertyChanged(nameof(EditorTint));
        OnPropertyChanged(nameof(ToolbarTint));
        OnPropertyChanged(nameof(ResultsTint));
        OnPropertyChanged(nameof(StatusBarBrush));
        NotifyTabLook();
    }

    // ---- Explorer -----------------------------------------------------------------------------

    /// <summary>Selects an object (data source, schema or null, name) in the explorer; false when it is not there. Set by the window.</summary>
    public Func<DataSource, string?, string, bool>? RevealObject { get; set; }

    /// <summary>Finds the object named at the caret (schema.name or name) in the explorer.</summary>
    public void LookUpObject()
    {
        var start = Math.Clamp(Caret, 0, Text.Length);
        var end = start;
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '.' or '"';
        while (start > 0 && Part(Text[start - 1]))
        {
            start--;
        }

        while (end < Text.Length && Part(Text[end]))
        {
            end++;
        }

        var parts = Text[start..end].Split('.', StringSplitOptions.RemoveEmptyEntries).Select(p => Dialect.Unquote(p)).ToList();
        if (parts.Count == 0 || RevealObject?.Invoke(Source, parts.Count > 1 ? parts[^2] : null, parts[^1]) != true)
        {
            Output.Add(Loc.Instance.Format("Console.NotInExplorer", Text[start..end]));
            OutputRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [ObservableProperty] public partial string Text { get; set; } = string.Empty;
    [ObservableProperty] public partial int Caret { get; set; }
    [ObservableProperty] public partial int SelectionStart { get; set; }
    [ObservableProperty] public partial int SelectionLength { get; set; }
    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial TransactionMode TransactionMode { get; set; }
    [ObservableProperty] public partial TransactionStatus TransactionStatus { get; set; }
    [ObservableProperty] public partial IsolationLevel Isolation { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SchemaLabel))]
    public partial string? CurrentSchema { get; set; }

    /// <summary>The schema selector's caption: the schema, or "Schema" when there is none yet.</summary>
    public string SchemaLabel => CurrentSchema ?? Loc.Instance["Console.Schema"];
    [ObservableProperty] public partial ResultTabViewModel? SelectedResult { get; set; }
    [ObservableProperty] public partial ConsoleQuestion? Question { get; set; }

    /// <summary>The run options panel is open.</summary>
    [ObservableProperty] public partial bool ShowOptions { get; set; }

    /// <summary>The SQL of a result, shown in a popup with a copy button.</summary>
    [ObservableProperty] public partial string? ShownQuery { get; set; }

    // ---- Run options (defaults from Settings > Execution) -------------------------------------

    /// <summary>Maximum rows read per result (the rest are counted, not kept); 0 reads all.</summary>
    [ObservableProperty] public partial long MaxRows { get; set; }
    [ObservableProperty] public partial int TimeoutSeconds { get; set; }
    [ObservableProperty] public partial ErrorPolicy OnError { get; set; }
    [ObservableProperty] public partial ScriptCommitMode CommitMode { get; set; }

    /// <summary>Folder for relative @include and @run paths; empty uses DUDE's working folder.</summary>
    [ObservableProperty] public partial string BaseDirectory { get; set; } = string.Empty;
    [ObservableProperty] public partial string Delimiter { get; set; } = ";";
    [ObservableProperty] public partial string BatchSeparator { get; set; } = string.Empty;
    [ObservableProperty] public partial string CommandPrefix { get; set; } = "@";
    [ObservableProperty] public partial bool PsqlCommands { get; set; }
    [ObservableProperty] public partial bool StripComments { get; set; }
    [ObservableProperty] public partial CaretStatementMode CaretStatement { get; set; }
    [ObservableProperty] public partial bool QuestionMarkParameters { get; set; }
    [ObservableProperty] public partial bool DollarParameters { get; set; }
    [ObservableProperty] public partial bool ColonParameters { get; set; }
    [ObservableProperty] public partial bool AtParameters { get; set; }
    [ObservableProperty] public partial bool ParametersInStrings { get; set; }
    [ObservableProperty] public partial bool SingleBatch { get; set; }
    [ObservableProperty] public partial bool ShowSentSql { get; set; }

    /// <summary>Also print each result as aligned text in Output, like a terminal.</summary>
    [ObservableProperty] public partial bool ResultsAsText { get; set; }

    /// <summary>Runs write their rows to a file chosen at each run instead of the grid.</summary>
    [ObservableProperty] public partial bool ResultsToFile { get; set; }

    /// <summary>The bar above each result (pin, filter, export, close) is shown.</summary>
    [ObservableProperty] public partial bool ShowResultBar { get; set; } = true;

    /// <summary>Where the next runs send their results: the grid, text in Output, or a file.</summary>
    public void SetDestination(ResultDestination destination)
    {
        ResultsAsText = destination == ResultDestination.Text;
        ResultsToFile = destination == ResultDestination.File;
        Output.Add(Loc.Instance.Format("Console.DestinationSet", Loc.Instance["Console.ResultsTo" + destination]));
    }

    /// <summary>The line of the statement that runs now (the gutter turns its marker into a stop button).</summary>
    [ObservableProperty] public partial int? RunningLine { get; private set; }

    /// <summary>Where "Run to file" writes the rows instead of the grid.</summary>
    private ResultFileSink? _sink;

    private async Task<string> ResultText(ResultTabViewModel result)
    {
        var cap = _services.Settings.Current.Execution.MaxTextColumnLength;
        object?[] Shown(object?[] row) => [.. row.Select((v, i) => result.IsHidden(row, i) ? ColumnMasking.Mask : cap > 0 && v is string text && text.Length > cap ? text[..cap] : v)];
        return await RowExporter.ToTextAsync(result.Columns, result.Rows.Select(Shown), ExportOptions.For(ExportFormat.Text), Dialect).ConfigureAwait(true);
    }

    /// <summary>Runs the statement at the caret and streams all its rows into a file (the format follows the extension).</summary>
    [RelayCommand]
    public async Task RunToFileAsync()
    {
        if (IsRunning || Target() is not { } target || target.Text.Trim().Length == 0
            || SaveFile is not { } ask || await ask(Loc.Instance["Console.RunToFile"], "result.csv").ConfigureAwait(true) is not { Length: > 0 } file)
        {
            return;
        }

        _sink = new ResultFileSink(file);
        var run = ExecuteAsync(target.Text, target.Offset, keepResults: true);
        await Task.WhenAny(run).ConfigureAwait(true); // however the run ends, the file is closed first
        await _sink.FinishAsync().ConfigureAwait(true);
        _sink = null;
        await run.ConfigureAwait(true); // then its failure, if any, goes on
    }

    /// <summary>Runs the statement of an outline (structure) entry.</summary>
    [RelayCommand]
    public Task RunOutline(OutlineItem? item) =>
        item is null || ScriptSplitter.StatementAt(Text, item.Start, Dialect, CaretStatementMode.Delimiters, Split) is not { } statement
            ? Task.CompletedTask
            : ExecuteAsync(statement.Text, statement.Start);

    /// <summary>Copies and cuts in the editor, newest first (at most ten), for pasting from the stack.</summary>
    public IReadOnlyList<string> ClipboardStack => _services.ClipboardStack;

    private int _stackIndex = -1;
    private (int Start, string Text)? _stackPasted;

    /// <summary>Remembers text the user copied or cut in the editor.</summary>
    public void RememberCopy(string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        _services.ClipboardStack.Remove(text);
        _services.ClipboardStack.Insert(0, text);
        if (_services.ClipboardStack.Count > 10)
        {
            _services.ClipboardStack.RemoveAt(10);
        }
    }

    /// <summary>Pastes the newest copy; pressed again right away, replaces it with the one before, and so on.</summary>
    public void PasteFromStack()
    {
        var stack = _services.ClipboardStack;
        if (stack.Count == 0)
        {
            return;
        }

        var again = _stackPasted is { } last && SelectionStart == last.Start && SelectionLength == last.Text.Length
            && last.Start + last.Text.Length <= Text.Length && Text.Substring(last.Start, last.Text.Length) == last.Text;
        _stackIndex = again ? (_stackIndex + 1) % stack.Count : 0;
        var start = SelectionStart;
        var length = SelectionLength;
        var text = stack[_stackIndex];
        Edit(start, length, text, start, text.Length);
        _stackPasted = (start, text);
    }

    /// <summary>The name at the caret (schema.name or name), as written.</summary>
    private string? NameAtCaret()
    {
        var start = Math.Clamp(Caret, 0, Text.Length);
        var end = start;
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '.' or '"';
        while (start > 0 && Part(Text[start - 1]))
        {
            start--;
        }

        while (end < Text.Length && Part(Text[end]))
        {
            end++;
        }

        var name = Text[start..end].Trim('.');
        return name.Length == 0 ? null : name;
    }

    /// <summary>Quick action: the first rows of the table or view named at the caret.</summary>
    [RelayCommand]
    public Task SelectFirstRowsAsync() => QuickActionAsync(name => ObjectSql.FirstRows(name, 100, Dialect) + ";");

    /// <summary>Quick action: how many rows the table or view named at the caret has.</summary>
    [RelayCommand]
    public Task CountRowsAsync() => QuickActionAsync(name => $"SELECT count(*) FROM {name}");

    private Task QuickActionAsync(Func<string, string> sql)
    {
        if (NameAtCaret() is not { } name)
        {
            Output.Add(Loc.Instance["Console.NoNameAtCaret"]);
            OutputRequested?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        return ExecuteAsync(sql(name), 0, keepResults: true);
    }

    /// <summary>The path of the caret through the statement (verb, CTE or subquery, clause); a click moves there.</summary>
    [ObservableProperty] public partial IReadOnlyList<CaretCrumb> Crumbs { get; private set; } = [];

    [RelayCommand]
    public void GoToCrumb(CaretCrumb? crumb)
    {
        if (crumb is not null)
        {
            CaretRequested?.Invoke(this, (crumb.Offset, 0));
        }
    }
    [ObservableProperty] public partial bool ExplainBuffers { get; set; }
    [ObservableProperty] public partial bool ExplainVerbose { get; set; }
    [ObservableProperty] public partial bool ExplainSettings { get; set; }

    /// <summary>The console talks to MySQL or MariaDB (stage profiling and statement statistics are on offer).</summary>
    public bool IsMySqlConsole => Source.DriverId == "mysql";

    /// <summary>After each run, adds tabs with its stage profile, statement statistics and changed session counters.</summary>
    [ObservableProperty] public partial bool QueryStatistics { get; set; }

    public IReadOnlyList<TransactionMode> TransactionModes { get; } = Enum.GetValues<TransactionMode>();

    public IReadOnlyList<IsolationLevel> IsolationLevels { get; } = Enum.GetValues<IsolationLevel>();

    public IReadOnlyList<ErrorPolicy> ErrorPolicies { get; } = Enum.GetValues<ErrorPolicy>();

    public IReadOnlyList<ResultLayout> ResultLayouts { get; } = Enum.GetValues<ResultLayout>();

    /// <summary>One tab per result, or all results stacked or side by side.</summary>
    [ObservableProperty] public partial ResultLayout ResultLayout { get; set; }

    // ---- Files: save the console as a script, run a file without opening it ---------------------

    /// <summary>Opens a saved file in a tab (set by the window).</summary>
    public Action<string>? OpenFile { get; set; }

    /// <summary>Asks for a file to open (set by the window).</summary>
    public Func<string, Task<string?>>? PickFile { get; set; }

    /// <summary>Saves the console's text as a script file and opens it.</summary>
    [RelayCommand]
    public async Task SaveAsScriptAsync()
    {
        if (SaveFile is not { } ask || await ask(Loc.Instance["Console.SaveAsScript"], "script.sql").ConfigureAwait(true) is not { Length: > 0 } file)
        {
            return;
        }

        await GuardedAsync(async () =>
        {
            await File.WriteAllTextAsync(file, Text).ConfigureAwait(true);
            Output.Add(Loc.Instance.Format("Console.SavedAs", file));
            OpenFile?.Invoke(file);
        }).ConfigureAwait(true);
    }

    /// <summary>Saves the console's script as a notebook (Jupyter format): a code cell per statement, comments as text cells.</summary>
    [RelayCommand]
    public async Task ExportNotebookAsync()
    {
        if (SaveFile is not { } ask || await ask(Loc.Instance["Console.ExportNotebook"], "script.ipynb").ConfigureAwait(true) is not { Length: > 0 } file)
        {
            return;
        }

        await GuardedAsync(async () =>
        {
            await File.WriteAllTextAsync(file, NotebookExport.FromStatements(ScriptSplitter.Split(Text, Dialect, Split))).ConfigureAwait(true);
            Output.Add(Loc.Instance.Format("Console.SavedAs", file));
        }).ConfigureAwait(true);
    }

    /// <summary>Runs a script file straight from disk (it is not loaded into the editor), statement by statement.</summary>
    [RelayCommand]
    public async Task RunFileAsync()
    {
        if (PickFile is not { } pick || await pick(Loc.Instance["Console.RunFile"]).ConfigureAwait(true) is not { Length: > 0 } file)
        {
            return;
        }

        Output.Add(Loc.Instance.Format("Console.RunningFile", file, new FileInfo(file).Length / 1024.0));
        await ExecuteAsync($"{CommandPrefix}run '{file}'", 0, keepResults: true).ConfigureAwait(true);
    }

    // ---- Native client -------------------------------------------------------------------------

    private System.Diagnostics.Process? _psql;

    /// <summary>
    /// Runs the selection (or the script) through the engine's own client (psql, from Settings › Explorer) and shows
    /// what it prints in Output; the run stops at the first error.
    /// </summary>
    [RelayCommand]
    public async Task RunWithClientAsync()
    {
        var script = SelectionLength > 0 ? Text.Substring(SelectionStart, SelectionLength) : Text;
        if (IsRunning || script.Trim().Length == 0)
        {
            return;
        }

        if (!_services.Allows(Restriction.ScriptExecution))
        {
            Output.Add(PolicyGuard.Blocked(Restriction.ScriptExecution));
            return;
        }

        var file = Path.Combine(_services.Paths.Data, "tmp", $"psql-{Guid.NewGuid():N}.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, script).ConfigureAwait(true);
        var program = _services.Settings.Current.Explorer.PsqlPath;
        var info = new System.Diagnostics.ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in (string[])["-X", "--no-password", "--echo-errors", "--set", "ON_ERROR_STOP=1", $"--file={file}"])
        {
            info.ArgumentList.Add(argument);
        }

        var client = Source.WithActiveVariant(); // the active connection variant's server and user
        // Connection details go in the environment, as psql reads them there.
        info.Environment["PGHOST"] = client.Transport == Dude.Sdk.Connections.Transport.Socket && client.SocketPath is { Length: > 0 } socket ? socket : client.Host;
        info.Environment["PGPORT"] = (client.Port ?? 5432).ToString(CultureInfo.InvariantCulture);
        info.Environment["PGUSER"] = client.User ?? string.Empty;
        info.Environment["PGDATABASE"] = client.Database ?? string.Empty;
        info.Environment["PGAPPNAME"] = "DUDE psql";
        if ((_services.Secrets.Get(client.SecretKey) ?? _services.SessionSecrets.Get(client.SecretKey)) is { } password)
        {
            info.Environment["PGPASSWORD"] = password;
        }

        IsRunning = true;
        Output.Add(Loc.Instance.Format("Console.ClientStarted", program));
        OutputRequested?.Invoke(this, EventArgs.Empty);
        try
        {
            using var process = System.Diagnostics.Process.Start(info)!;
            _psql = process;
            void Line(object? sender, System.Diagnostics.DataReceivedEventArgs e)
            {
                if (e.Data is { } line)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => Output.Add(line));
                }
            }

            process.OutputDataReceived += Line;
            process.ErrorDataReceived += Line;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync().ConfigureAwait(true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Output.Add(Loc.Instance.Format("Console.ClientExited", process.ExitCode));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Output.Add(Loc.Instance.Format("Console.ClientFailed", program, e.Message));
        }
        finally
        {
            _psql = null;
            IsRunning = false;
            File.Delete(file);
        }
    }

    // ---- Compare with another tab ---------------------------------------------------------------

    /// <summary>The other open tabs with text (title and text), supplied by the window.</summary>
    public Func<IEnumerable<CompareChoice>>? OtherTexts { get; set; }

    public ObservableCollection<CompareChoice> CompareChoices { get; } = [];

    [ObservableProperty] public partial CompareChoice? CompareWith { get; set; }

    /// <summary>Lists the tabs the text can be compared with.</summary>
    public void RefreshCompareChoices()
    {
        CompareChoices.Clear();
        foreach (var choice in OtherTexts?.Invoke() ?? [])
        {
            CompareChoices.Add(choice);
        }
    }

    partial void OnCompareWithChanged(CompareChoice? value)
    {
        if (value is not null)
        {
            Comparison = LocalHistory.Compare(value.Text(), Text);
        }
    }

    // ---- INSERT values as a table -------------------------------------------------------------

    private InsertParts? _insertParts;
    private (int Start, int Length) _insertRange;

    /// <summary>The INSERT at the caret is open as a table.</summary>
    [ObservableProperty] public partial bool ShowInsertEditor { get; private set; }

    public IReadOnlyList<string> InsertColumns => _insertParts?.Columns ?? [];

    /// <summary>The rows being edited; each value is SQL (a quoted string, a number, NULL, an expression).</summary>
    public ObservableCollection<InsertRowEdit> InsertRows { get; } = [];

    [ObservableProperty] public partial InsertRowEdit? SelectedInsertRow { get; set; }

    /// <summary>Opens the values of the INSERT statement at the caret as a table.</summary>
    [RelayCommand]
    public void EditInsertValues()
    {
        if (CurrentStatement is not { } statement || InsertValues.Parse(statement.Text, Dialect) is not { } parts)
        {
            Output.Add(Loc.Instance["Console.NoInsert"]);
            OutputRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        _insertParts = parts;
        _insertRange = (statement.Start, statement.Text.Length);
        InsertRows.Clear();
        foreach (var row in parts.Rows)
        {
            InsertRows.Add(new InsertRowEdit(parts.Columns.Count, row));
        }

        OnPropertyChanged(nameof(InsertColumns));
        ShowInsertEditor = true;
    }

    [RelayCommand]
    public void AddInsertRow()
    {
        var row = new InsertRowEdit(InsertColumns.Count, []);
        InsertRows.Add(row);
        SelectedInsertRow = row;
    }

    [RelayCommand]
    public void RemoveInsertRow()
    {
        if (SelectedInsertRow is { } row)
        {
            InsertRows.Remove(row);
        }
    }

    /// <summary>Writes the rows back into the statement.</summary>
    [RelayCommand]
    public void ApplyInsertValues()
    {
        if (_insertParts is { } parts && InsertRows.Count > 0)
        {
            var text = parts.Write(InsertRows.Select(r => r.Values));
            Edit(_insertRange.Start, _insertRange.Length, text, _insertRange.Start, 0);
        }

        ShowInsertEditor = false;
    }

    [RelayCommand]
    public void CloseInsertValues() => ShowInsertEditor = false;

    // ---- Morph selection ----------------------------------------------------------------------

    [ObservableProperty] public partial bool ShowMorph { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MorphPreview))]
    public partial string MorphQuote { get; set; } = "'";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MorphPreview))]
    public partial string MorphPrefix { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MorphPreview))]
    public partial string MorphSuffix { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MorphPreview))]
    public partial string MorphDelimiter { get; set; } = ", ";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MorphPreview))]
    public partial bool MorphOnePerLine { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MorphPreview))]
    public partial bool MorphParentheses { get; set; }

    private (int Start, int Length) _morphRange;

    private MorphOptions MorphOptions => new()
    {
        Quote = MorphQuote ?? string.Empty,
        Prefix = MorphPrefix ?? string.Empty,
        Suffix = MorphSuffix ?? string.Empty,
        Delimiter = MorphDelimiter ?? string.Empty,
        OnePerLine = MorphOnePerLine,
        Parentheses = MorphParentheses,
    };

    /// <summary>What the selection becomes.</summary>
    public string MorphPreview => ShowMorph ? Morph.Apply(Text.Substring(_morphRange.Start, Math.Min(_morphRange.Length, Text.Length - _morphRange.Start)), MorphOptions) : string.Empty;

    /// <summary>Shows the morph panel for the selection (or the whole text).</summary>
    [RelayCommand]
    public void MorphSelection()
    {
        _morphRange = SelectionLength > 0 ? (SelectionStart, SelectionLength) : (0, Text.Length);
        ShowMorph = true;
        OnPropertyChanged(nameof(MorphPreview));
    }

    [RelayCommand]
    public void ApplyMorph()
    {
        var morphed = MorphPreview;
        Edit(_morphRange.Start, _morphRange.Length, morphed, _morphRange.Start, morphed.Length);
        ShowMorph = false;
    }

    [RelayCommand]
    public void CopyMorph()
    {
        CopyRequested?.Invoke(this, MorphPreview);
        ShowMorph = false;
    }

    [RelayCommand]
    public void CloseMorph() => ShowMorph = false;

    // ---- Parallel runs ------------------------------------------------------------------------

    /// <summary>Runs each statement of the selection (or the script) at once, each on a session of its own, each with its own result tab.</summary>
    [RelayCommand]
    public async Task RunParallelAsync()
    {
        var text = SelectionLength > 0 ? Text.Substring(SelectionStart, SelectionLength) : Text;
        var statements = ScriptSplitter.Split(text, Dialect, Split).Where(s => s.ClientCommand is null).ToList();
        if (IsRunning || statements.Count == 0)
        {
            return;
        }

        if (!_services.Allows(Restriction.ScriptExecution))
        {
            Output.Add(PolicyGuard.Blocked(Restriction.ScriptExecution));
            return;
        }

        IsRunning = true;
        try
        {
            var tabs = await Task.WhenAll(statements.Select((s, i) => RunAloneAsync(s.Text, i + 1))).ConfigureAwait(true);
            foreach (var tab in tabs.OfType<ResultTabViewModel>())
            {
                Results.Add(tab);
            }

            SelectedResult = Results.LastOrDefault();
        }
        finally
        {
            IsRunning = false;
        }
    }

    private async Task<ResultTabViewModel?> RunAloneAsync(string sql, int number)
    {
        var started = DateTimeOffset.Now;
        ResultTabViewModel? tab = null;
        try
        {
            await using var connection = await _services.Connections.OpenAsync(Source, _services.DataSources).ConfigureAwait(true);
            await foreach (var e in connection.Session.ExecuteAsync(_variables.Expand(sql, Dialect), new ExecutionOptions { MaxRows = Math.Max(0, MaxRows) }).ConfigureAwait(true))
            {
                switch (e)
                {
                    case ResultSetStarted set:
                        tab ??= new ResultTabViewModel(Loc.Instance.Format("Console.ParallelResult", number), set.Columns, sql);
                        break;
                    case RowsChunk chunk:
                        foreach (var row in chunk.Rows)
                        {
                            tab!.Rows.Add(row); // a session sends rows only after their result set began
                        }

                        break;
                    case RequestCompleted { Error: { } failure }:
                        Output.Add(Loc.Instance.Format("Console.ParallelFailed", number, failure.Text));
                        return null;
                }
            }

            var elapsed = (DateTimeOffset.Now - started).TotalMilliseconds;
            if (tab is not null)
            {
                tab.ElapsedMilliseconds = elapsed;
                tab.Refresh();
            }

            Output.Add(Loc.Instance.Format("Console.ParallelDone", number, elapsed));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(Loc.Instance.Format("Console.ParallelFailed", number, e.Message));
            return null;
        }

        return tab;
    }

    /// <summary>Opens a result in a document tab of its own (set by the window).</summary>
    public Action<ResultTabViewModel>? OpenResultTab { get; set; }

    /// <summary>A result left the console for a window of its own.</summary>
    public event EventHandler<ResultTabViewModel>? DetachRequested;

    /// <summary>Moves a result out of the console into a window of its own.</summary>
    [RelayCommand]
    public void DetachResult(ResultTabViewModel result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Results.Remove(result);
        DetachRequested?.Invoke(this, result);
    }

    /// <summary>Opens a result in a document tab of its own; it stays in the console too.</summary>
    [RelayCommand]
    public void OpenResultInTab(ResultTabViewModel result) => OpenResultTab?.Invoke(result);

    public IReadOnlyList<ScriptCommitMode> CommitModes { get; } = Enum.GetValues<ScriptCommitMode>();

    public IReadOnlyList<CaretStatementMode> CaretModes { get; } = Enum.GetValues<CaretStatementMode>();

    public SplitOptions Split => new()
    {
        Delimiter = Delimiter.Length == 0 ? ";" : Delimiter,
        BatchSeparator = BatchSeparator.Trim().Length == 0 ? null : BatchSeparator.Trim(),
        ClientCommandPrefix = CommandPrefix.Length == 0 ? "@" : CommandPrefix,
        PsqlCommands = PsqlCommands,
        StripComments = StripComments,
    };

    public ParameterStyle Parameters => new()
    {
        QuestionMark = QuestionMarkParameters,
        Dollar = DollarParameters,
        Colon = ColonParameters,
        At = AtParameters,
        InsideStrings = ParametersInStrings,
    };

    // ---- Results, output and panels -----------------------------------------------------------

    public ObservableCollection<ResultTabViewModel> Results { get; } = [];

    /// <summary>Messages, row counts, timings and errors of the runs.</summary>
    public ObservableCollection<string> Output { get; } = [];

    /// <summary>Every statement run in this console: status, time and rows.</summary>
    public ObservableCollection<ConsoleLogRow> Log { get; } = [];

    /// <summary>Show only failed and blocked statements in the Log tab.</summary>
    [ObservableProperty] public partial bool FailuresOnly { get; set; }

    public IEnumerable<ConsoleLogRow> VisibleLog => FailuresOnly ? Log.Where(r => r.Failed) : Log;

    /// <summary>The data-changing statements of this console's session and what became of them.</summary>
    public ObservableCollection<TransactionLogRow> TransactionLog { get; } = [];

    /// <summary>Script variables (@set, the Variables tab).</summary>
    public ObservableCollection<VariableRow> Variables { get; } = [];

    /// <summary>"name = value" typed in the Variables tab.</summary>
    [ObservableProperty] public partial string NewVariable { get; set; } = string.Empty;

    /// <summary>The statements of the script, for the Outline tab.</summary>
    public ObservableCollection<OutlineItem> Outline { get; } = [];

    [ObservableProperty] public partial OutlineItem? SelectedOutline { get; set; }

    /// <summary>The statement the caret is in (highlighted in the editor).</summary>
    [ObservableProperty] public partial ScriptStatement? CurrentStatement { get; set; }

    /// <summary>Dangerous statements of the text (marked in the editor while typing).</summary>
    [ObservableProperty] public partial IReadOnlyList<DangerMark> Dangers { get; private set; } = [];

    /// <summary>Why the statement at the caret is dangerous, shown under the editor; null when it is not.</summary>
    [ObservableProperty] public partial string? CurrentDanger { get; private set; }

    /// <summary>Bookmarked line numbers (1-based).</summary>
    public ObservableCollection<int> Bookmarks { get; } = [];

    internal AppServices Services => _services;

    /// <summary>Run time of each statement of the last run, by its start offset (drawn after the statement).</summary>
    public IReadOnlyDictionary<int, string> Timings => _timings;

    /// <summary>Schemas of the database, for the current schema drop-down.</summary>
    public ObservableCollection<string> Schemas { get; } = [];

    public bool InTransaction => TransactionStatus != TransactionStatus.Idle;

    /// <summary>The view moves the caret (and selects <c>Length</c> characters) to a position in the text.</summary>
    public event EventHandler<(int Start, int Length)>? CaretRequested;

    /// <summary>The view puts text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>The view brings the Output tab to the front.</summary>
    public event EventHandler? OutputRequested;

    /// <summary>Asks where to save a file (title, suggested name); set by the window.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    partial void OnTransactionStatusChanged(TransactionStatus value) => OnPropertyChanged(nameof(InTransaction));

    partial void OnFailuresOnlyChanged(bool value) => OnPropertyChanged(nameof(VisibleLog));

    partial void OnTextChanged(string value) => Analyze();

    partial void OnCaretChanged(int value)
    {
        FollowCaret();
        HelpCaretMoved();
    }

    partial void OnCaretStatementChanged(CaretStatementMode value) => FollowCaret();

    partial void OnTransactionModeChanged(TransactionMode value)
    {
        if (_connection is { } connection)
        {
            _ = ApplyModeAsync(connection, value);
        }
    }

    partial void OnIsolationChanged(IsolationLevel value)
    {
        // The session's isolation is never synced back, so a change always comes from the user.
        if (_connection is { } connection)
        {
            _ = ApplyIsolationAsync(connection, value);
        }
    }

    partial void OnCurrentSchemaChanged(string? value)
    {
        if (_connection is { } connection && !_syncingSession && !string.IsNullOrWhiteSpace(value) && value != connection.Session.CurrentSchema)
        {
            _ = ApplySchemaAsync(connection, value);
        }
    }

    partial void OnSelectedOutlineChanged(OutlineItem? value)
    {
        if (value is not null && !_followingCaret)
        {
            CaretRequested?.Invoke(this, (value.Start, 0));
        }
    }

    private Task ApplyModeAsync(Connection connection, TransactionMode mode) => GuardedAsync(async () =>
    {
        await connection.Session.SetTransactionModeAsync(mode).ConfigureAwait(true);
        TransactionStatus = connection.Session.TransactionStatus;
    });

    /// <summary>
    /// Runs a database action of a button or a command: a failure (no connection, a dropped one, a refused login)
    /// is shown in the Output tab instead of escaping to the dispatcher.
    /// </summary>
    private async Task GuardedAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
            OutputRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task ApplyIsolationAsync(Connection connection, IsolationLevel level)
    {
        try
        {
            await connection.Session.SetIsolationLevelAsync(level).ConfigureAwait(true);
            Output.Add(Loc.Instance.Format("Console.IsolationSet", level));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
        }
    }

    private async Task ApplySchemaAsync(Connection connection, string schema)
    {
        try
        {
            await connection.Session.SetCurrentSchemaAsync(schema).ConfigureAwait(true);
            Output.Add(Loc.Instance.Format("Console.SchemaSet", schema));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
        }

        SyncSession(connection);
    }

    /// <summary>Takes the session's schema and transaction state without applying them back.</summary>
    private void SyncSession(Connection connection)
    {
        _syncingSession = true;
        TransactionStatus = connection.Session.TransactionStatus;
        CurrentSchema = connection.Session.CurrentSchema;
        _syncingSession = false;
        RefreshStatus();
    }

    private async Task<Connection> ConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is { IsStale: false } open && open.Session.IsOpen)
        {
            open.Touch();
            return open;
        }

        _connecting = true;
        try
        {
            _connection = await _services.Connections.OpenAsync(Source, _services.DataSources, cancellationToken: cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _connecting = false;
        }

        var session = _connection.Session;
        UseServer(session.Server);
        await session.SetTransactionModeAsync(TransactionMode).ConfigureAwait(true);
        if (Isolation != IsolationLevel.Default)
        {
            await session.SetIsolationLevelAsync(Isolation).ConfigureAwait(true);
        }

        session.MessageReceived += OnServerMessage;
        _runner = new ScriptRunner(session, Dialect, _variables, _services.History, Source);
        _services.History.Audit(Environment.UserName, "connect", Source.Name, $"{Source.Host}:{Source.Port}/{Source.Database}");
        foreach (var message in _connection.StartupMessages)
        {
            Output.Add(message.Text);
        }

        if (StartSchema is { } schema)
        {
            StartSchema = null;
            await session.SetCurrentSchemaAsync(schema).ConfigureAwait(true);
        }

        await LoadSchemasAsync(session).ConfigureAwait(true);
        SyncSession(_connection);
        return _connection;
    }

    /// <summary>Schemas for the drop-down: from the explorer when it loaded them, else from the server.</summary>
    private async Task LoadSchemasAsync(IDbSession session)
    {
        var database = _metadata();
        if (database is null && session is ISchemaInspector inspector)
        {
            database = await inspector.InspectAsync(new InspectionScope { Level = IntrospectionLevel.NamesOnly }).ConfigureAwait(true);
        }

        _schemaModel = database;
        Schemas.Clear();
        foreach (var schema in (database?.Children ?? []).Where(c => c.Kind == ObjectKind.Schema).Select(c => c.Name).Order(StringComparer.Ordinal))
        {
            Schemas.Add(schema);
        }

        OnPropertyChanged(nameof(SchemaChoices));
        if (session is ISchemaInspector lister)
        {
            var databases = await lister.ListDatabasesAsync().ConfigureAwait(true);
            Databases.Clear();
            foreach (var name in databases.Select(d => d.Name).Order(StringComparer.Ordinal))
            {
                Databases.Add(name);
            }
        }
    }

    private DbObject? _schemaModel;

    // ---- Commander: data source, database and schema selectors --------------------------------

    public IReadOnlyList<DataSource> DataSourceChoices => _services.DataSources.All;

    /// <summary>The data source the console runs on; choosing another moves the console there.</summary>
    public DataSource? SelectedDataSource
    {
        get => _services.DataSources.All.FirstOrDefault(s => s.Id == Source.Id);
        set
        {
            if (value is not null && value.Id != Source.Id)
            {
                _ = MoveToAsync(value);
            }
        }
    }

    /// <summary>The databases of the server (filled when connected).</summary>
    public ObservableCollection<string> Databases { get; } = [];

    /// <summary>The database the console works in; choosing another moves the console to it.</summary>
    public string? CurrentDatabase
    {
        get => Source.Database;
        set
        {
            if (!string.IsNullOrEmpty(value) && value != Source.Database)
            {
                _ = MoveToAsync(Source with { Database = value });
            }
        }
    }

    private Task _moving = Task.CompletedTask;

    /// <summary>
    /// Moves the console (to another data source or database). Moves run one after another: a second choice made while
    /// the first is still connecting waits for it, so the console always ends where the user's last choice says.
    /// </summary>
    private Task MoveToAsync(DataSource source) => _moving = MoveAfterAsync(_moving, source);

    private async Task MoveAfterAsync(Task previous, DataSource source)
    {
        await previous.ConfigureAwait(true);
        IsBusy = true;
        try
        {
            _metadata = () => null;
            _schemaModel = null;
            _refreshedModel = null;
            await SwitchSourceAsync(source).ConfigureAwait(true);
            OnPropertyChanged(nameof(SelectedDataSource));
            OnPropertyChanged(nameof(CurrentDatabase));
            await GuardedAsync(async () => await ConnectionAsync().ConfigureAwait(true)).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Text that narrows the schema list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SchemaChoices))]
    public partial string SchemaFilter { get; set; } = string.Empty;

    /// <summary>Show how many tables and views each schema has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SchemaChoices))]
    public partial bool ShowSchemaCounts { get; set; }

    /// <summary>The schemas matching the filter (with their object counts when asked).</summary>
    public IReadOnlyList<ConsoleSchemaChoice> SchemaChoices => [.. Schemas
        .Where(s => SchemaFilter.Length == 0 || s.Contains(SchemaFilter, StringComparison.OrdinalIgnoreCase))
        .Select(s => new ConsoleSchemaChoice(s, ShowSchemaCounts ? CountObjects(s) : null))];

    private int? CountObjects(string schema) =>
        Model?.Children.FirstOrDefault(c => c.Kind == ObjectKind.Schema && c.Name == schema)?.Children
            .Count(c => c.Kind is ObjectKind.Table or ObjectKind.View);

    [RelayCommand]
    public void PickSchema(ConsoleSchemaChoice? choice)
    {
        if (choice is not null)
        {
            CurrentSchema = choice.Name;
            SchemaFilter = string.Empty;
        }
    }

    // ---- Resolve mode and layout --------------------------------------------------------------

    public IReadOnlyList<ResolveMode> ResolveModes { get; } = Enum.GetValues<ResolveMode>();

    [ObservableProperty] public partial ResolveMode ResolveMode { get; set; }

    /// <summary>The results pane is shown.</summary>
    [ObservableProperty] public partial bool ResultsVisible { get; set; } = true;

    /// <summary>The results pane fills the console (the script is hidden).</summary>
    [ObservableProperty] public partial bool ResultsMaximized { get; set; }

    /// <summary>Results to the right of the script instead of below it.</summary>
    [ObservableProperty] public partial bool ResultsBeside { get; set; }

    /// <summary>Results also show under their statements, inside the editor.</summary>
    [ObservableProperty] public partial bool InlineResults { get; set; }

    /// <summary>The view should move the keyboard focus to the results.</summary>
    public event EventHandler? FocusResultsRequested;

    [RelayCommand]
    public void ToggleResults()
    {
        ResultsVisible = !ResultsVisible;
        ResultsMaximized &= ResultsVisible;
    }

    [RelayCommand]
    public void MaximizeResults()
    {
        ResultsMaximized = !ResultsMaximized;
        ResultsVisible |= ResultsMaximized;
    }

    [RelayCommand]
    public void FocusResults()
    {
        ResultsVisible = true;
        FocusResultsRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Notices and notifications that arrive outside a request (LISTEN/NOTIFY), from any thread.</summary>
    private void OnServerMessage(object? sender, ServerMessage message) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Output.Add(message.Channel is { } channel ? Loc.Instance.Format("Console.Notification", channel, message.Text) : $"{message.Severity}: {message.Text}");
            ServerOutput.Add(new ServerOutputRow(DateTimeOffset.Now, message.Channel is null ? message.Severity.ToString() : "NOTIFY", message.Text));
        });

    /// <summary>Messages the console's sessions received (RAISE NOTICE, warnings, NOTIFY), for the Database output window.</summary>
    public ObservableCollection<ServerOutputRow> ServerOutput { get; } = [];

    // ---- Running ------------------------------------------------------------------------------

    /// <summary>The selection, or the statement at the caret, with its offset in the text; to run, with the \G that ends it.</summary>
    private (string Text, int Offset)? Target(bool run = false)
    {
        if (SelectionLength > 0)
        {
            var start = Math.Clamp(SelectionStart, 0, Text.Length);
            return (Text.Substring(start, Math.Min(SelectionLength, Text.Length - start)), start);
        }

        return ScriptSplitter.StatementAt(Text, Caret, Dialect, CaretStatement, Split) is { } statement ? (run && statement.Vertical ? statement.Text + "\\G" : statement.Text, statement.Start) : null;
    }

    /// <summary>Runs the selection, or the statement at the caret.</summary>
    [RelayCommand]
    public Task RunAsync() => ResultsToFile ? RunToFileAsync() : RunHereAsync();

    private Task RunHereAsync() => SelectionLength == 0 && _services.Settings.Current.Execution.ChooseStatement ? ChooseAndRunAsync() : RunSelectionOrStatementAsync();

    private Task RunSelectionOrStatementAsync() => Target(run: true) is { } target && target.Text.Trim().Length > 0 ? ExecuteAsync(target.Text, target.Offset) : Task.CompletedTask;

    /// <summary>Runs the selection or the statement at the caret into a new result tab, keeping the previous results.</summary>
    [RelayCommand]
    public Task RunInNewTabAsync() => Target(run: true) is { } target && target.Text.Trim().Length > 0 ? ExecuteAsync(target.Text, target.Offset, keepResults: true) : Task.CompletedTask;

    /// <summary>Runs every statement of the console.</summary>
    [RelayCommand]
    public Task RunScriptAsync() => string.IsNullOrWhiteSpace(Text) ? Task.CompletedTask : ExecuteAsync(Text);

    /// <summary>Runs the statement at the caret, then moves the caret to the next statement.</summary>
    [RelayCommand]
    public async Task RunAndAdvanceAsync()
    {
        await RunAsync().ConfigureAwait(true);
        NextStatement();
    }

    /// <summary>@export, @import and @copy (their state, e.g. an export in progress, lasts across runs like psql's settings).</summary>
    private readonly ToolCommands _commands;

    private RunOptions Options() => new()
    {
        Permission = Core.Execution.ExecutionPermissions.For(_services.Settings.Current.Permissions, Source.ConnectionType),
        SafeMode = SafeMode,
        OnError = OnError,
        CommitMode = CommitMode,
        Split = Split,
        Parameters = Parameters,
        SingleBatch = SingleBatch,
        BlockStructureChanges = Source.Restrictions.NoStructureChanges,
        BlockScripts = Source.Restrictions.NoScripts,
        BaseDirectory = BaseDirectory.Trim().Length == 0 ? null : BaseDirectory.Trim(),
        Commands = _commands,
        Origin = HistoryOrigin,
        Execution = new ExecutionOptions { MaxRows = _sink is null ? Math.Max(0, MaxRows) : 0, TimeoutSeconds = Math.Max(0, TimeoutSeconds), MaxValueLength = IncludeActualPlan && IsSqlServerConsole ? 0 : 100_000 },
    };

    public Task ExecuteAsync(string script, int offset = 0, bool keepResults = false) => ExecuteAsync(script, offset, keepResults, retried: false);

    private async Task ExecuteAsync(string script, int offset, bool keepResults, bool retried)
    {
        if (IsRunning)
        {
            return;
        }

        if (!_services.Allows(Restriction.ScriptExecution))
        {
            Output.Add(PolicyGuard.Blocked(Restriction.ScriptExecution));
            return;
        }

        if (IsGroupConsole)
        {
            await RunOnGroupAsync(script).ConfigureAwait(true);
            return;
        }

        IsRunning = true;
        IsBusy = true;
        _running = new CancellationTokenSource();
        _runOffset = offset;
        var execution = _services.Settings.Current.Execution;
        if (execution.ClearOutput)
        {
            Output.Clear();
        }

        if (!keepResults && !execution.NewResultTab)
        {
            _keptFilters.Clear();
            foreach (var old in Results.Where(r => !r.IsPinned).ToList())
            {
                if (execution.KeepResultFilter && old.Filter.Length > 0)
                {
                    _keptFilters[old.Sql] = old.Filter;
                }

                Results.Remove(old);
            }

            SelectedResult = null;
        }

        _timings.Clear();
        _serverErrors.Clear();
        RefreshProblems();
        StartProgress(script);
        _services.RecentScripts.Remember(Source.Id, Text);
        Snapshot();
        var started = DateTimeOffset.Now;
        var failed = false;
        var succeeded = 0;
        var lost = false;
        Connection? connection = null;
        try
        {
            connection = await ConnectionAsync(_running.Token).ConfigureAwait(true);
            var statistics = QueryStatistics && IsMySqlConsole ? await MySqlQueryStatistics.BeginAsync(connection.Session).ConfigureAwait(true) : null;
            await ApplySqlServerOptionsAsync(connection.Session).ConfigureAwait(true);
            var (resultSets, rowsReturned, rowsAffected) = (0, 0L, 0L);
            ResultTabViewModel? current = null;
            ScriptStatement? statement = null;
            if (IsSqlServerConsole)
            {
                _runner!.Dialect = Dialect; // sqlcmd mode may have changed since the runner was made
            }

            await foreach (var e in _runner!.RunAsync(script, Options(), this, _running.Token).ConfigureAwait(true))
            {
                switch (e)
                {
                    case StatementStarted s:
                        statement = s.Statement;
                        ProgressStatement(s.Index);
                        RunningLine = LineOf(_runOffset + s.Statement.Start);
                        if (ShowSentSql)
                        {
                            Output.Add("> " + s.SentSql);
                        }

                        break;
                    case StatementOutput { Event: ResultSetStarted set } when _sink is { } sink:
                        sink.Start(set.Columns, Dialect);
                        break;
                    case StatementOutput { Event: RowsChunk chunk } when _sink is { } sink:
                        sink.Add(chunk.Rows);
                        break;
                    case StatementOutput { Event: ResultSetCompleted } when _sink is { } sink:
                        Output.Add(Loc.Instance.Format("Console.WrittenToFile", await sink.FinishAsync().ConfigureAwait(true), sink.CurrentFile));
                        OutputRequested?.Invoke(this, EventArgs.Empty);
                        break;
                    case StatementOutput { Event: ResultSetStarted } when DiscardResults:
                        _discarded = 0;
                        break;
                    case StatementOutput { Event: RowsChunk chunk } when DiscardResults:
                        _discarded += chunk.Rows.Count; // read and dropped: nothing is kept
                        break;
                    case StatementOutput { Event: ResultSetCompleted } when DiscardResults:
                        Output.Add(Loc.Instance.Format("Console.Discarded", _discarded));
                        break;
                    case StatementOutput { Event: ResultSetStarted set }:
                        // The runner starts every statement (StatementStarted) before handing over its output.
                        current = new ResultTabViewModel(statement!.LeadingComment ?? ResultTitle(set.Columns), set.Columns, statement.Text)
                        {
                            StatementEnd = _runOffset + statement.End,
                            Enums = Enums(),
                            Follow = FollowMagic,
                            WrapText = _services.Settings.Current.DataEditor.WrapCellText,
                        };
                        if (execution.MaskSensitiveColumns)
                        {
                            current.Masked.UnionWith(set.Columns.Where(c => ColumnMasking.IsSensitive(c.Name, execution.SensitiveColumns)).Select(c => c.Ordinal));
                        }

                        if (_keptFilters.TryGetValue(current.Sql, out var kept))
                        {
                            current.Filter = kept;
                        }

                        if (IsSqlServerConsole && IsShowplan(set.Columns))
                        {
                            // SET STATISTICS XML's plan: shown as a plan tab once its row has come.
                            current.IsShowplan = true;
                            break;
                        }

                        resultSets++;
                        Results.Add(current);
                        SelectedResult ??= current;
                        CapResults(current);
                        break;
                    case StatementOutput { Event: RowsChunk chunk } when current is not null:
                        _progressRows += chunk.Rows.Count;
                        rowsReturned += current.IsShowplan ? 0 : chunk.Rows.Count;
                        foreach (var row in chunk.Rows)
                        {
                            current.Rows.Add(row);
                        }

                        break;
                    case StatementOutput { Event: ResultSetCompleted } when current is { IsShowplan: true }:
                        // A plan too long for the value limit shows as its grid instead.
                        Results.Add(PlanTab(current) ?? current);

                        current = null;
                        break;
                    case StatementOutput { Event: ResultSetCompleted done } when current is not null:
                        current.Truncated = done.Truncated;
                        if (ResultsAsText)
                        {
                            Output.Add(await ResultText(current).ConfigureAwait(true));
                        }

                        if (statement!.Vertical)
                        {
                            // The mysql client's \G: the rows vertically, in the output.
                            Output.Add(VerticalText(current));
                            OutputRequested?.Invoke(this, EventArgs.Empty);
                        }

                        if (!IsReadOnly && !Source.Restrictions.NoDataEdits && current.Magics.All(m => m is null))
                        {
                            current.MakeEditable();
                        }

                        break;
                    case StatementOutput { Event: RowsAffected affected }:
                        rowsAffected += Math.Max(0, affected.Count);
                        Output.Add(affected.CommandTag ?? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Console.Affected"], affected.Count));
                        break;
                    case StatementOutput { Event: MessageEvent message }:
                        Output.Add($"{message.Message.Severity}: {message.Message.Text}");
                        ServerOutput.Add(new ServerOutputRow(DateTimeOffset.Now, message.Message.Severity.ToString(), message.Message.Text));
                        break;
                    case StatementFinished finished:
                        if (current is not null)
                        {
                            current.ElapsedMilliseconds = finished.Elapsed.TotalMilliseconds;
                            current.Refresh();
                            current = null;
                        }

                        failed |= finished.Status is not RunStatus.Succeeded;
                        succeeded += finished.Status == RunStatus.Succeeded ? 1 : 0;
                        Finished(finished, finished.Statement!, connection, started);
                        break;
                    case ScriptMessage message:
                        Output.Add(message.Text);
                        break;
                    case StatementOutput:
                        break; // other output (transactions, the request's end) shows elsewhere
                    default: // the last kind of event a run has: its summary
                        var summary = (ScriptFinished)e;
                        Output.Add(Loc.Instance.Format(summary.Stopped ? "Console.SummaryStopped" : "Console.Summary", summary.Executed, summary.Failed, summary.Blocked, summary.Elapsed.TotalMilliseconds));
                        RecordRun(summary.Elapsed, rowsReturned + rowsAffected, summary.Failed > 0 || summary.Stopped);
                        if (IsSqlServerConsole && ClientStatistics && !_parseOnly)
                        {
                            RecordClientStatistics(new ClientRunStatistics(started, summary.Executed, resultSets, rowsReturned, rowsAffected, summary.Failed, summary.Elapsed.TotalMilliseconds));
                        }

                        SettleChanges(connection, summary.Failed == 0 && summary.Blocked == 0 && !summary.Stopped);
                        break;
                }
            }

            lost = failed && !connection.Session.IsOpen;
            if (statistics is not null && connection.Session.IsOpen)
            {
                foreach (var tab in await statistics.EndAsync(connection.Session).ConfigureAwait(true))
                {
                    Results.Add(tab);
                }
            }

            await ResetSqlServerOptionsAsync(connection.Session).ConfigureAwait(true);
            SyncSession(connection);
            await FollowSqlModeAsync(connection, script, lost).ConfigureAwait(true);
            await FollowQuotedIdentifierAsync(connection, script, lost).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Output.Add(Loc.Instance["Console.Cancelled"]);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Connection failures (unreachable server, wrong password) end the run with their message; a session that
            // broke on the way (the server ended it) is connected again below, like a statement that found it gone.
            Output.Add(e.Message);
            failed = true;
            LastRunFailed = true;
            lost = connection is { Session.IsOpen: false };
        }
        finally
        {
            StopLiveStatistics();
            Question = null;
            IsRunning = false;
            IsBusy = false;
            RunningLine = null;
            StopProgress();
            _running.Dispose();
            _running = null;
            OnPropertyChanged(nameof(Timings));
        }

        await CloseScriptConnectionsAsync().ConfigureAwait(true);
        NotifyIfLong(DateTimeOffset.Now - started, failed);

        // The connection dropped before anything ran: connect again and run once more.
        if (lost && succeeded == 0 && !retried)
        {
            Output.Add(Loc.Instance["Console.Reconnecting"]);
            await DropConnectionAsync().ConfigureAwait(true);
            await ExecuteAsync(script, offset, keepResults: true, retried: true).ConfigureAwait(true);
            return;
        }

        if (_services.Settings.Current.Execution.MergeResults && Results.Count(r => r.Plan is null) > 1)
        {
            await MergeResultsAsync().ConfigureAwait(true);
        }

        var activation = _services.Settings.Current.Execution.ActivateOutput;
        if (activation == OutputActivation.Always
            || (failed && activation != OutputActivation.Never)
            || (Results.Count == 0 && activation == OutputActivation.ErrorsAndNoResults))
        {
            OutputRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Reports a finished statement: output, log, inline time, error position and the transaction log.</summary>
    private void Finished(StatementFinished finished, ScriptStatement statement, Connection connection, DateTimeOffset started)
    {
        var at = _runOffset + statement.Start;
        var ms = finished.Elapsed.TotalMilliseconds;
        Log.Add(new ConsoleLogRow(DateTimeOffset.Now, finished.Status, ms, finished.Rows, statement.Text, at));
        OnPropertyChanged(nameof(VisibleLog));
        OnPropertyChanged(nameof(LogCounts));
        _timings[at] = finished.Status == RunStatus.Succeeded
            ? string.Format(CultureInfo.CurrentCulture, "✓ {0:0} ms", ms)
            : "✗ " + finished.Status;
        if (finished.Error is { } error)
        {
            var line = $"[{started:HH:mm:ss}] {finished.Status}: {error.Text}{(error.Code is null ? string.Empty : $" ({error.Code})")}";
            Output.Add(line);
            _outputLocations[line] = error.Position is { } where ? Math.Clamp(at + where - 1, 0, Text.Length) : at;
            if (error.Detail is { Length: > 0 } detail && finished.Status != RunStatus.Blocked)
            {
                Output.Add(Loc.Instance.Format("Console.Detail", detail));
            }

            if (error.Hint is { Length: > 0 } hint)
            {
                Output.Add(Loc.Instance.Format("Console.Hint", hint));
            }

            if (error.Position is { } position)
            {
                CaretRequested?.Invoke(this, (Math.Clamp(at + position - 1, 0, Text.Length), 0));
            }

            AddServerError(statement.Text, at, error);
        }
        else
        {
            Output.Add(string.Format(CultureInfo.CurrentCulture, Loc.Instance["Console.Done"], started, ms));
        }

        var info = StatementAnalyzer.Analyze(statement.Text, Dialect);
        if (info.Kind == StatementKind.Transaction)
        {
            SettleChanges(connection, info.Verb is not ("rollback" or "abort"));
        }
        else if (info.Modifies && finished.Status is RunStatus.Succeeded or RunStatus.Failed)
        {
            var state = finished.Status == RunStatus.Failed ? ChangeState.Failed : connection.Session.TransactionStatus == TransactionStatus.Idle ? ChangeState.Committed : ChangeState.Pending;
            TransactionLog.Add(new TransactionLogRow(DateTimeOffset.Now, statement.Text, state));
        }
    }

    /// <summary>When the session has no transaction open, pending changes were committed (or rolled back).</summary>
    private void SettleChanges(Connection connection, bool committed)
    {
        if (connection.Session.TransactionStatus != TransactionStatus.Idle)
        {
            return;
        }

        foreach (var row in TransactionLog.Where(r => r.State == ChangeState.Pending))
        {
            row.State = committed ? ChangeState.Committed : ChangeState.RolledBack;
        }
    }

    [RelayCommand]
    public Task CancelAsync() => GuardedAsync(async () =>
    {
        _psql?.Kill(entireProcessTree: true);
        Question?.Decline();
        if (_connecting || IsGroupConsole)
        {
            _running?.Cancel(); // a connection still being made, or a group's runs
        }
        else if (_connection is { } connection)
        {
            var run = _running;
            await connection.Session.CancelAsync().ConfigureAwait(true);
            EndIfStalled(run, connection);
        }
    });

    [RelayCommand]
    public Task CommitAsync() => GuardedAsync(async () =>
    {
        if (_connection is { } connection)
        {
            await connection.Session.CommitAsync().ConfigureAwait(true);
            TransactionStatus = connection.Session.TransactionStatus;
            SettleChanges(connection, committed: true);
            Output.Add(Loc.Instance["Console.Committed"]);
        }
    });

    [RelayCommand]
    public Task RollbackAsync() => GuardedAsync(async () =>
    {
        if (_connection is { } connection)
        {
            await connection.Session.RollbackAsync().ConfigureAwait(true);
            TransactionStatus = connection.Session.TransactionStatus;
            SettleChanges(connection, committed: false);
            Output.Add(Loc.Instance["Console.RolledBack"]);
        }
    });

    // ---- Several targets ----------------------------------------------------------------------

    /// <summary>The panel to run the script on several data sources is open.</summary>
    [ObservableProperty] public partial bool ShowTargets { get; set; }

    /// <summary>Every data source, the checked ones being the targets (kept while the console is open).</summary>
    public ObservableCollection<TargetChoice> Targets { get; } = [];

    partial void OnShowTargetsChanged(bool value)
    {
        var checkedIds = Targets.Where(t => t.IsChecked).Select(t => t.Source.Id).ToHashSet();
        Targets.Clear();
        foreach (var source in _services.DataSources.All.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Targets.Add(new TargetChoice(source) { IsChecked = checkedIds.Contains(source.Id) });
        }
    }

    /// <summary>Runs the whole script on each checked data source in turn, each on a connection of its own.</summary>
    [RelayCommand]
    public async Task RunOnTargetsAsync()
    {
        var targets = Targets.Where(t => t.IsChecked).Select(t => t.Source).ToList();
        if (IsRunning || targets.Count == 0 || Text.Trim().Length == 0)
        {
            return;
        }

        IsRunning = IsBusy = true;
        _running = new CancellationTokenSource();
        var collected = new TargetResults(MergeTargetResults, AddServerColumns, Text);
        try
        {
            foreach (var target in targets)
            {
                Output.Add(Loc.Instance.Format("Console.RunningOn", target.Name));
                try
                {
                    await using var connection = await _services.Connections.OpenAsync(target, _services.DataSources).ConfigureAwait(true);
                    var runner = new ScriptRunner(connection.Session, _services.Drivers.DialectOf(target.DriverId), new ScriptVariables(), _services.History, target);
                    var options = Options() with
                    {
                        SafeMode = _services.Unlocks.Effective(target, _services.DataSources.ConnectionTypes),
                        BlockStructureChanges = target.Restrictions.NoStructureChanges,
                        BlockScripts = target.Restrictions.NoScripts,
                        Origin = "several data sources",
                    };
                    await foreach (var e in runner.RunAsync(Text, options, this, _running.Token).ConfigureAwait(true))
                    {
                        if (e is StatementOutput output)
                        {
                            collected.Take(target, output.Event);
                        }
                        else if (e is StatementFinished { Error: { } error })
                        {
                            Output.Add($"{target.Name}: {error.Text}");
                        }
                        else if (e is ScriptFinished done)
                        {
                            Output.Add($"{target.Name}: " + Loc.Instance.Format(done.Stopped ? "Console.SummaryStopped" : "Console.Summary", done.Executed, done.Failed, done.Blocked, done.Elapsed.TotalMilliseconds));
                        }
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Output.Add($"{target.Name}: {e.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            Output.Add(Loc.Instance["Console.Cancelled"]);
        }
        finally
        {
            Question = null;
            IsRunning = IsBusy = false;
            _running.Dispose();
            _running = null;
        }

        ShowTargetResults(collected);
        OutputRequested?.Invoke(this, EventArgs.Empty);
    }

    // ---- Plans --------------------------------------------------------------------------------

    /// <summary>Shows the estimated plan of the selection or the statement at the caret.</summary>
    [RelayCommand]
    public Task ExplainAsync() => ExplainAsync(analyze: false);

    /// <summary>Runs the statement (rolled back afterwards) and shows its measured plan.</summary>
    [RelayCommand]
    public Task ExplainAnalyzeAsync() => ExplainAsync(analyze: true);

    /// <summary>The plan's view model; MySQL and MariaDB plans also switch to the engine's other EXPLAIN formats.</summary>
    internal static PlanViewModel PlanOf(Sdk.Plans.QueryPlan plan, IDbSession session, string sql, bool analyze)
    {
        if (analyze || session.Server.Product is not ("MySQL" or "MariaDB"))
        {
            return new PlanViewModel(plan);
        }

        var tree = session.Server.Product == "MySQL" && session.Server.Version >= new Version(8, 0, 16);
        return new PlanViewModel(plan)
        {
            EngineFormats = tree ? ["JSON", "TRADITIONAL", "TREE"] : ["JSON", "TRADITIONAL"],
            ExplainAs = async format =>
            {
                var table = await MySqlQueries.TableAsync(session, $"EXPLAIN FORMAT={format} {sql}").ConfigureAwait(true);
                return table.Columns.Count == 1 ? string.Join('\n', table.Rows.Select(r => r[0])) : MySqlQueries.Aligned(table);
            },
        };
    }

    private async Task ExplainAsync(bool analyze)
    {
        if (IsRunning || Target() is not { } target || target.Text.Trim().Length == 0)
        {
            return;
        }

        IsRunning = true;
        IsBusy = true;
        try
        {
            var connection = await ConnectionAsync().ConfigureAwait(true);
            if (connection.Session is not IPlanProvider plans)
            {
                Output.Add(Loc.Instance["Plan.NotSupported"]);
                return;
            }

            var sql = _variables.Expand(target.Text, Dialect);
            var plan = await plans.ExplainAsync(sql, new ExplainOptions { Analyze = analyze, Buffers = ExplainBuffers, Verbose = ExplainVerbose, Settings = ExplainSettings }).ConfigureAwait(true);
            var tab = new ResultTabViewModel(Loc.Instance[analyze ? "Plan.AnalyzeTitle" : "Plan.Title"], PlanOf(plan, connection.Session, sql, analyze), sql);
            foreach (var old in Results.Where(r => r.Plan is not null && !r.IsPinned).ToList())
            {
                Results.Remove(old);
            }

            Results.Add(tab);
            SelectedResult = tab;
            Output.Add(tab.Plan!.Summary);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
            OutputRequested?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>
    /// Shows a plan the user pasted as a plan tab: PostgreSQL's EXPLAIN … FORMAT JSON output, on MySQL and MariaDB
    /// EXPLAIN FORMAT=JSON, FORMAT=TREE and EXPLAIN ANALYZE output, or a SQL Server showplan (XML).
    /// </summary>
    [RelayCommand]
    public void VisualizePlan()
    {
        var text = Target()?.Text ?? Text;
        try
        {
            var pasted = SelectionLength > 0 ? text : Text;
            var plan = Source.DriverId switch
            {
                "mysql" => pasted.TrimStart().StartsWith('{')
                    ? Dude.Drivers.MySql.MySqlSession.ParseJsonPlan(pasted, pasted.Contains("\"r_total_time_ms\"", StringComparison.Ordinal))
                    : Dude.Drivers.MySql.MySqlSession.ParseTreePlan(pasted),
                "sqlserver" => Dude.Drivers.SqlServer.SqlServerSession.ParseShowplan(pasted),
                _ => Dude.Drivers.PostgreSql.PostgresSession.ParsePlan(pasted, Text.Contains("\"Actual Total Time\"", StringComparison.Ordinal)),
            };
            var tab = new ResultTabViewModel(Loc.Instance["Plan.Pasted"], new PlanViewModel(plan), string.Empty);
            Results.Add(tab);
            SelectedResult = tab;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or System.Xml.XmlException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Output.Add(Loc.Instance[Source.DriverId == "sqlserver" ? "SqlPlan.NotAPlan" : "Plan.NotAPlan"]);
            OutputRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- Editing helpers ----------------------------------------------------------------------

    /// <summary>Reformats the selection, or the whole text, with the data source's own code style or else the one from Settings.</summary>
    [RelayCommand]
    public void Format()
    {
        var options = Source.CodeStyle ?? _services.Settings.Current.CodeStyle.ToFormatOptions();
        if (SelectionLength > 0 && SelectionStart + SelectionLength <= Text.Length)
        {
            var formatted = SqlFormatter.Format(Text.Substring(SelectionStart, SelectionLength), Dialect, options).TrimEnd();
            Text = Text[..SelectionStart] + formatted + Text[(SelectionStart + SelectionLength)..];
            return;
        }

        Text = SqlFormatter.Format(Text, Dialect, options);
    }

    /// <summary>Copies the selection (or the statement at the caret) as one line.</summary>
    [RelayCommand]
    public void CopyOneLine()
    {
        if (Target() is { } target)
        {
            CopyRequested?.Invoke(this, SqlFormatter.Minify(target.Text, Dialect));
        }
    }

    /// <summary>Runs a read-only SELECT of the rows the UPDATE or DELETE at the caret would change.</summary>
    [RelayCommand]
    public Task PreviewChangesAsync()
    {
        if (Target() is { } target && SqlEditing.DmlPreview(_variables.Expand(target.Text, Dialect), Dialect) is { } preview)
        {
            return ExecuteAsync(preview, target.Offset, keepResults: true);
        }

        Output.Add(Loc.Instance["Console.NoPreview"]);
        OutputRequested?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    /// <summary>Evaluates the selected expression on the server and prints its value.</summary>
    [RelayCommand]
    public async Task EvaluateAsync()
    {
        if (IsRunning || Target() is not { } target || target.Text.Trim().Length == 0)
        {
            return;
        }

        var expression = target.Text.Trim().TrimEnd(';');
        try
        {
            var connection = await ConnectionAsync().ConfigureAwait(true);
            object? value = null;
            string? error = null;
            await foreach (var e in connection.Session.ExecuteAsync("SELECT " + _variables.Expand(expression, Dialect), new ExecutionOptions { MaxRows = 1 }).ConfigureAwait(true))
            {
                value = e is RowsChunk { Rows: [var row, ..] } ? row[0] : value;
                error = e is RequestCompleted { Error: { } failure } ? failure.Text : error;
            }

            Output.Add(error ?? $"{expression} = {(value is null ? "NULL" : Convert.ToString(value, CultureInfo.CurrentCulture))}");
            SyncSession(connection);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
        }

        OutputRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Loads the previous (older) history entry of this data source into the editor.</summary>
    [RelayCommand]
    public void HistoryPrevious() => LoadHistory(+1);

    /// <summary>Loads the next (newer) history entry of this data source into the editor.</summary>
    [RelayCommand]
    public void HistoryNext() => LoadHistory(-1);

    private void LoadHistory(int step)
    {
        var entries = _services.History.Search(new HistoryQuery { DataSourceId = Source.Id, Limit = 200 });
        var index = Math.Clamp(_historyIndex + step, -1, entries.Count - 1);
        if (index == _historyIndex)
        {
            return;
        }

        _historyIndex = index;
        Text = index < 0 ? string.Empty : entries[index].Sql;
        CaretRequested?.Invoke(this, (Text.Length, 0));
    }

    // ---- Statements: outline, navigation, dangers ---------------------------------------------

    private void Analyze()
    {
        var statements = ScriptSplitter.Split(Text, Dialect, Split);

        Outline.Clear();
        foreach (var s in statements)
        {
            Outline.Add(new OutlineItem(s.Line, s.Start, s.End, ConsoleLogRow.FirstLine(s.Text)));
        }

        Dangers = _services.Settings.Current.Editor.DangerWarnings
            ? [.. statements.Where(s => !s.IsClientCommand)
                .Select(s => (Statement: s, Info: StatementAnalyzer.Analyze(s.Text, Dialect)))
                .Where(x => x.Info.IsDangerous)
                .Select(x => new DangerMark(x.Statement.Start, x.Statement.Text.Length, Loc.Instance.Format("Console.Danger." + x.Info.Dangers[0], x.Info.Target ?? string.Empty)))]
            : [];
        CheckSpelling();
        _timings.Clear();
        OnPropertyChanged(nameof(Timings));
        _serverErrors.Clear();
        RefreshProblems();
        FollowCaret();
    }

    /// <summary>Misspelled words in the script's comments and strings (when spell checking is on).</summary>
    [ObservableProperty] public partial IReadOnlyList<Misspelling> Misspellings { get; private set; } = [];

    private readonly HashSet<string> _ignoredWords = [];

    private void CheckSpelling()
    {
        var editor = _services.Settings.Current.Editor;
        if (!editor.SpellCheck)
        {
            Misspellings = [];
            return;
        }

        var known = new HashSet<string>(editor.SpellingWords.Concat(_ignoredWords), StringComparer.Ordinal);
        Misspellings = SpellChecker.English.Check(Text, Dialect, known);
    }

    /// <summary>The misspelled word at an offset (the caret's when null).</summary>
    public Misspelling? MisspellingAt(int? offset = null)
    {
        var at = offset ?? Caret;
        return Misspellings.FirstOrDefault(m => at >= m.Start && at <= m.Start + m.Length);
    }

    public static IReadOnlyList<string> SpellingSuggestions(Misspelling word)
    {
        ArgumentNullException.ThrowIfNull(word);
        return SpellChecker.English.Suggest(word.Word);
    }

    /// <summary>Replaces a misspelled word.</summary>
    public void FixSpelling(Misspelling word, string replacement)
    {
        ArgumentNullException.ThrowIfNull(word);
        Edit(word.Start, word.Length, replacement, word.Start + replacement.Length, 0);
    }

    /// <summary>Adds a word to the user's dictionary (Settings).</summary>
    public void AddToDictionary(Misspelling word)
    {
        ArgumentNullException.ThrowIfNull(word);
        var words = _services.Settings.Current.Editor.SpellingWords;
        words.Add(word.Word.ToLowerInvariant());
        _services.Settings.Save();
        CheckSpelling();
    }

    /// <summary>Stops underlining a word in this console.</summary>
    public void IgnoreSpelling(Misspelling word)
    {
        ArgumentNullException.ThrowIfNull(word);
        _ignoredWords.Add(word.Word.ToLowerInvariant());
        CheckSpelling();
    }

    private void FollowCaret()
    {
        CurrentStatement = ScriptSplitter.StatementAt(Text, Caret, Dialect, CaretStatement, Split);
        CurrentDanger = Dangers.FirstOrDefault(d => Caret >= d.Start && Caret <= d.Start + d.Length)?.Message;
        Crumbs = CurrentStatement is { } current && current.ClientCommand is null
            ? [.. Breadcrumbs.At(Text[current.Start..Math.Min(current.End, Text.Length)], Caret - current.Start, Dialect).Select(c => new CaretCrumb(c.Label, current.Start + c.Offset))]
            : [];
        _followingCaret = true;
        SelectedOutline = Outline.LastOrDefault(o => o.Start <= Caret);
        _followingCaret = false;
    }

    /// <summary>Adds or removes a bookmark on a line.</summary>
    public void ToggleBookmark(int line)
    {
        if (Bookmarks.Contains(line))
        {
            RemoveBookmark(line);
            return;
        }

        Bookmarks.Add(line);
        BookmarksChanged(this, EventArgs.Empty);
    }

    /// <summary>The first bookmarked line after <paramref name="line"/>, wrapping around; null without bookmarks.</summary>
    public int? NextBookmark(int line) =>
        Bookmarks.Count == 0 ? null : Bookmarks.Where(b => b > line).DefaultIfEmpty(Bookmarks.Min()).Min();

    /// <summary>Moves the caret to the start of the next statement.</summary>
    [RelayCommand]
    public void NextStatement()
    {
        if (Outline.FirstOrDefault(o => o.Start > Caret) is { } next)
        {
            CaretRequested?.Invoke(this, (next.Start, 0));
        }
    }

    /// <summary>Moves the caret to the start of the previous statement.</summary>
    [RelayCommand]
    public void PreviousStatement()
    {
        if (Outline.LastOrDefault(o => o.Start < (CurrentStatement?.Start ?? Caret)) is { } previous)
        {
            CaretRequested?.Invoke(this, (previous.Start, 0));
        }
    }

    /// <summary>Selects the statement at the caret.</summary>
    [RelayCommand]
    public void SelectStatement()
    {
        if (CurrentStatement is { } statement)
        {
            CaretRequested?.Invoke(this, (statement.Start, statement.Text.Length));
        }
    }

    // ---- Vim ----------------------------------------------------------------------------------

    /// <summary>The Vim emulation of the editor (when Settings ask for it).</summary>
    public VimEngine Vim { get; } = new();

    private int _vimCaret;

    public bool VimEnabled => _services.Settings.Current.Editor.VimMode;

    /// <summary>"-- INSERT --", "-- VISUAL --" or "NORMAL" while Vim keys are on; null otherwise.</summary>
    public string? VimStatus => !VimEnabled ? null : Vim.Mode switch
    {
        VimMode.Insert => "-- INSERT --",
        VimMode.Visual => "-- VISUAL --",
        _ => "NORMAL",
    };

    /// <summary>Hands a key to Vim; true when Vim used it (the editor then ignores it).</summary>
    public bool VimKey(string key)
    {
        if (!VimEnabled)
        {
            return false;
        }

        // In visual mode the editor's caret sits at the selection's end; Vim's own caret may be at its start.
        var result = Vim.Handle(key, Text, Vim.Mode == VimMode.Visual ? _vimCaret : Caret);
        _vimCaret = result.Caret;
        OnPropertyChanged(nameof(VimStatus));
        if (!result.Handled)
        {
            return false;
        }

        if (result.Undo)
        {
            RequestEditorAction(EditorAction.Undo);
        }
        else if (result.Text != Text)
        {
            Edit(0, Text.Length, result.Text, result.Caret, 0);
        }
        else
        {
            CaretRequested?.Invoke(this, result.SelectionLength > 0 ? (result.SelectionStart, result.SelectionLength) : (result.Caret, 0));
        }

        return true;
    }

    // ---- Local history ------------------------------------------------------------------------

    /// <summary>Earlier versions of this console's text, newest first.</summary>
    public ObservableCollection<TextVersion> Versions { get; } = [];

    [ObservableProperty] public partial TextVersion? SelectedVersion { get; set; }

    /// <summary>The selected version compared with the current text (- removed, + added).</summary>
    [ObservableProperty] public partial string? Comparison { get; private set; }

    /// <summary>Keeps the current text as a version (when it changed), optionally with a label.</summary>
    public void Snapshot(string? label = null)
    {
        if (Text.Trim().Length == 0)
        {
            return;
        }

        Versions.Clear();
        foreach (var version in _services.LocalHistory.Save(Id, Text, DateTimeOffset.Now, label))
        {
            Versions.Add(version);
        }
    }

    partial void OnSelectedVersionChanged(TextVersion? value) => Comparison = value is null ? null : LocalHistory.Compare(value.Text, Text);

    [RelayCommand]
    public void RestoreVersion()
    {
        if (SelectedVersion is { } version)
        {
            Snapshot();
            Edit(0, Text.Length, version.Text, 0, 0);
        }
    }

    /// <summary>Keeps the current text as a version with a name the user gives.</summary>
    [RelayCommand]
    public async Task LabelVersionAsync()
    {
        if (AskText is { } ask && await ask(Loc.Instance["Console.VersionLabel"], string.Empty).ConfigureAwait(true) is { Length: > 0 } label)
        {
            Snapshot(label.Trim());
        }
    }

    // ---- Several carets -----------------------------------------------------------------------

    /// <summary>Carets besides the editor's own (Alt+click, Ctrl+Alt+Up/Down, select next occurrence); typing goes to all.</summary>
    public ObservableCollection<CaretRange> ExtraCarets { get; } = [];

    private CaretRange Primary => SelectionLength > 0 ? new CaretRange(SelectionStart, SelectionLength) : new CaretRange(Caret, 0);

    public void AddCaret(int offset)
    {
        var caret = new CaretRange(Math.Clamp(offset, 0, Text.Length), 0);
        if (caret != Primary && !ExtraCarets.Contains(caret))
        {
            ExtraCarets.Add(caret);
        }
    }

    /// <summary>Adds a caret on the line above (-1) or below (1) the farthest caret in that direction.</summary>
    public void AddCaretVertical(int lines)
    {
        var all = ExtraCarets.Append(Primary).Select(c => c.End).ToList();
        var from = lines < 0 ? all.Min() : all.Max();
        if (MultiCaret.Vertical(Text, from, lines) is { } caret)
        {
            AddCaret(caret.Start);
        }
    }

    /// <summary>Selects the word at the caret, then each further occurrence of it with a caret of its own.</summary>
    public void SelectNextOccurrence()
    {
        if (SelectionLength == 0)
        {
            if (SqlEditing.WordAt(Text, Caret) is { } word)
            {
                CaretRequested?.Invoke(this, (word.Start, word.Length));
            }

            return;
        }

        var selected = Text.Substring(SelectionStart, SelectionLength);
        var last = ExtraCarets.Append(Primary).Max(c => c.End);
        if (MultiCaret.NextOccurrence(Text, selected, last, ExtraCarets.Append(Primary)) is { } next)
        {
            ExtraCarets.Add(next);
        }
    }

    public void ClearCarets() => ExtraCarets.Clear();

    /// <summary>Types at every caret; false when there is only the editor's own caret.</summary>
    public bool TypeAtCarets(string typed) => ExtraCarets.Count > 0 && ApplyCarets(MultiCaret.Type(Text, ExtraCarets.Append(Primary), typed));

    /// <summary>Deletes at every caret; false when there is only the editor's own caret.</summary>
    public bool DeleteAtCarets(bool backward) => ExtraCarets.Count > 0 && ApplyCarets(MultiCaret.Delete(Text, ExtraCarets.Append(Primary), backward));

    private bool ApplyCarets((string Text, IReadOnlyList<CaretRange> Carets) result)
    {
        ExtraCarets.Clear();
        foreach (var caret in result.Carets.Take(result.Carets.Count - 1))
        {
            ExtraCarets.Add(caret);
        }

        Edit(0, Text.Length, result.Text, result.Carets[^1].Start, 0);
        return true;
    }

    // ---- Live templates -----------------------------------------------------------------------

    /// <summary>The templates of this console's dialect: the user's, then the built-in ones.</summary>
    public IReadOnlyList<SqlTemplate> Templates => SqlTemplates.All([.. _services.Settings.Current.Templates, .. SharedTemplates], Dialect.Name);

    /// <summary>Values of the automatic template variables now.</summary>
    public TemplateContext TemplateContext => new(DateTimeOffset.Now, Environment.UserName, CurrentSchema);

    /// <summary>Asks for a line of text (title, initial text); set by the window.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Saves the selection as a new template, asking for its name.</summary>
    public async Task SaveSelectionAsTemplateAsync()
    {
        if (SelectionLength == 0 || AskText is not { } ask)
        {
            return;
        }

        var body = Text.Substring(SelectionStart, SelectionLength);
        if (await ask(Loc.Instance["Console.TemplateName"], string.Empty).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var settings = _services.Settings.Current;
        settings.Templates.RemoveAll(t => string.Equals(t.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        settings.Templates.Add(new SqlTemplate(name.Trim(), ConsoleLogRow.FirstLine(body), body) { Dialect = Dialect.Name });
        _services.Settings.Save();
        Output.Add(Loc.Instance.Format("Console.TemplateSaved", name.Trim()));
    }

    // ---- Editor operations (commands of the SQL editor) ---------------------------------------

    /// <summary>The SQL editor has the keyboard focus (editor commands only run then).</summary>
    [ObservableProperty] public partial bool IsEditorFocused { get; set; }

    /// <summary>The view applies an edit to the document (so it can be undone) and selects the result.</summary>
    public event EventHandler<ConsoleEdit>? EditRequested;

    /// <summary>The view opens the completion list or the find panel.</summary>
    public event EventHandler<EditorAction>? EditorActionRequested;

    public void RequestEditorAction(EditorAction action) => EditorActionRequested?.Invoke(this, action);

    private void Edit(int start, int length, string text, int? selectionStart = null, int selectionLength = 0)
    {
        var edit = new ConsoleEdit(start, length, text, selectionStart ?? start + text.Length, selectionLength);
        if (EditRequested is { } apply)
        {
            apply(this, edit);
            return;
        }

        Text = Text[..start] + text + Text[(start + length)..];
        SelectionStart = edit.SelectionStart;
        SelectionLength = edit.SelectionLength;
        Caret = edit.SelectionStart + edit.SelectionLength;
    }

    private (int Start, int Length) SelectionOrWord() =>
        SelectionLength > 0 ? (SelectionStart, SelectionLength) : SqlEditing.WordAt(Text, Caret) ?? (Caret, 0);

    /// <summary>The whole lines touched by the selection (or the caret's line).</summary>
    private (int Start, int End) Lines()
    {
        var from = SelectionLength > 0 ? SelectionStart : Caret;
        var to = SelectionLength > 0 ? SelectionStart + SelectionLength : Caret;
        if (to > from && Text[to - 1] == '\n')
        {
            to--;
        }

        var start = from == 0 ? 0 : Text.LastIndexOf('\n', from - 1) + 1;
        var end = Text.IndexOf('\n', to);
        return (start, end < 0 ? Text.Length : end);
    }

    private void EditLines(Func<string, string> change)
    {
        var (start, end) = Lines();
        var text = change(Text[start..end]);
        Edit(start, end - start, text, start, text.Length);
    }

    /// <summary>Comments the selected lines out (or back in); block comments when Settings ask for them.</summary>
    public void ToggleComment()
    {
        if (!_services.Settings.Current.Editor.BlockComments)
        {
            EditLines(SqlEditing.ToggleLineComments);
        }
        else if (SelectionLength > 0)
        {
            var text = SqlEditing.ToggleBlockComment(Text.Substring(SelectionStart, SelectionLength));
            Edit(SelectionStart, SelectionLength, text, SelectionStart, text.Length);
        }
        else
        {
            EditLines(SqlEditing.ToggleBlockComment);
        }
    }

    /// <summary>Upper case for the selection or the word at the caret (lower case when it already is upper case).</summary>
    public void ChangeCase(bool upper)
    {
        var (start, length) = SelectionOrWord();
        var text = Text.Substring(start, length);
        var changed = upper && text != text.ToUpperInvariant() ? text.ToUpperInvariant() : text.ToLowerInvariant();
        Edit(start, length, changed, start, changed.Length);
    }

    public void TrimLines() => EditLines(SqlEditing.TrimLines);

    /// <summary>The keywords of the selection, or of the whole text, in upper or lower case (names and strings stay as they are).</summary>
    public void RecaseKeywords(bool upper)
    {
        var (start, length) = SelectionLength > 0 ? (SelectionStart, SelectionLength) : (0, Text.Length);
        var text = SqlEditing.Recase(Text.Substring(start, length), Dialect, upper ? WordCase.Upper : WordCase.Lower);
        Edit(start, length, text, start, text.Length);
    }

    /// <summary>Removes zero-width and control characters from the selection, or the whole text; special spaces become plain ones.</summary>
    public void RemoveInvisible()
    {
        var (start, length) = SelectionLength > 0 ? (SelectionStart, SelectionLength) : (0, Text.Length);
        Edit(start, length, SqlEditing.RemoveInvisible(Text.Substring(start, length)));
    }

    /// <summary>Long lines wrap at the editor's edge (this console only).</summary>
    [ObservableProperty]
    public partial bool WordWrap { get; set; }

    /// <summary>The font size of this console's editor relative to the editor font of Settings (other editors keep theirs).</summary>
    [ObservableProperty]
    public partial double EditorZoom { get; set; } = 1.0;

    /// <summary>One step bigger (+1), smaller (-1), or back to the settings' size (0); between half and three times the size.</summary>
    public void ZoomEditor(int step) => EditorZoom = step == 0 ? 1.0 : Math.Clamp(Math.Round(EditorZoom + (step * 0.1), 1), 0.5, 3.0);

    /// <summary>The selected values as an IN list.</summary>
    public void ToInList()
    {
        if (SelectionLength > 0)
        {
            var text = SqlEditing.ToInList(Text.Substring(SelectionStart, SelectionLength), Dialect);
            Edit(SelectionStart, SelectionLength, text, SelectionStart, text.Length);
        }
    }

    /// <summary>Removes the comments of the selection, or of the whole text.</summary>
    public void RemoveComments()
    {
        var (start, length) = SelectionLength > 0 ? (SelectionStart, SelectionLength) : (0, Text.Length);
        Edit(start, length, SqlEditing.StripComments(Text.Substring(start, length), Dialect));
    }

    /// <summary>Puts the selection, or the statement at the caret, on one line.</summary>
    public void Compact()
    {
        if (Target() is { } target)
        {
            var text = SqlFormatter.Minify(target.Text, Dialect);
            Edit(target.Offset, target.Text.Length, text, target.Offset, text.Length);
        }
    }

    public void InsertUuid() => Edit(SelectionLength > 0 ? SelectionStart : Caret, SelectionLength, Guid.NewGuid().ToString());

    /// <summary>Copies the selection, or the statement at the caret, as a string literal of a programming language.</summary>
    public void CopyAsCode(CodeLanguage language)
    {
        if (Target() is { } target)
        {
            CopyRequested?.Invoke(this, SqlEditing.QuoteFor(target.Text, language));
        }
    }

    /// <summary>Selects the next (or previous) occurrence of the selection or the word at the caret.</summary>
    public void GoToOccurrence(bool forward)
    {
        var (start, length) = SelectionOrWord();
        if (length == 0)
        {
            return;
        }

        var word = Text.Substring(start, length);
        if (SqlEditing.NextOccurrence(Text, word, start, forward) is { } found)
        {
            CaretRequested?.Invoke(this, (found, length));
        }
    }

    private int LineOf(int offset) => Text.AsSpan(0, Math.Clamp(offset, 0, Text.Length)).Count('\n') + 1;

    public void ToggleBookmarkAtCaret() => ToggleBookmark(LineOf(Caret));

    /// <summary>The text of a line (1-based), trimmed; empty past the end.</summary>
    public string LineText(int line) => Text.Split('\n').ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty;

    /// <summary>Moves the caret to the start of a line (1-based).</summary>
    public void GoToLine(int line)
    {
        var offset = Text.Split('\n').Take(Math.Max(0, line - 1)).Sum(l => l.Length + 1);
        CaretRequested?.Invoke(this, (Math.Min(offset, Text.Length), 0));
    }

    public void GoToNextBookmark()
    {
        if (NextBookmark(LineOf(Caret)) is { } line)
        {
            var offset = 0;
            for (var i = 1; i < line; i++)
            {
                var next = Text.IndexOf('\n', offset);
                if (next < 0)
                {
                    offset = Text.Length; // the line went away: its bookmark leads to the end
                    break;
                }

                offset = next + 1;
            }

            CaretRequested?.Invoke(this, (offset, 0));
        }
    }

    /// <summary>Moves the caret to the next or previous part of an identifier (underscores, camelCase humps).</summary>
    public void MoveByWordPart(bool forward) => CaretRequested?.Invoke(this, (SqlEditing.WordPartBoundary(Text, Caret, forward), 0));

    // ---- Panels -------------------------------------------------------------------------------

    private void RefreshVariables() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        Variables.Clear();
        foreach (var (name, value) in _variables.All.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
        {
            Variables.Add(new VariableRow(name, value));
        }
    });

    /// <summary>Sets a variable from "name = value" typed in the Variables tab.</summary>
    [RelayCommand]
    public void SetVariable()
    {
        try
        {
            _variables.Set(NewVariable);
            NewVariable = string.Empty;
        }
        catch (FormatException e)
        {
            Output.Add(e.Message);
        }
    }

    [RelayCommand]
    public void RemoveVariable(VariableRow? row)
    {
        if (row is not null)
        {
            _variables[row.Name] = null;
        }
    }

    /// <summary>The log as text, one statement per line.</summary>
    public string LogText => string.Join(Environment.NewLine, VisibleLog.Select(r => r.Text));

    [RelayCommand]
    public void CopyLog() => CopyRequested?.Invoke(this, LogText);

    /// <summary>Asks for a file name and writes the log there.</summary>
    [RelayCommand]
    public async Task SaveLogAsync()
    {
        if (SaveFile is not { } ask || await ask(Loc.Instance["Console.SaveLog"], "console-log.txt").ConfigureAwait(true) is not { Length: > 0 } file)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(file, LogText + Environment.NewLine).ConfigureAwait(true);
            Output.Add(Loc.Instance.Format("Console.LogSaved", file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Output.Add(e.Message);
        }
    }

    /// <summary>Moves the caret to the statement of a log row.</summary>
    [RelayCommand]
    public void GoToLog(ConsoleLogRow? row)
    {
        if (row is not null && row.Offset <= Text.Length)
        {
            CaretRequested?.Invoke(this, (row.Offset, 0));
        }
    }

    [RelayCommand]
    public void ClearOutput()
    {
        Output.Clear();
        _outputLocations.Clear();
    }

    // ---- Result tabs --------------------------------------------------------------------------

    [RelayCommand]
    public void CloseResult(ResultTabViewModel? result)
    {
        if ((result ?? SelectedResult) is { } tab)
        {
            Results.Remove(tab);
        }
    }

    /// <summary>Closes every result but this one (and the pinned ones).</summary>
    [RelayCommand]
    public void CloseOtherResults(ResultTabViewModel? result)
    {
        var kept = result ?? SelectedResult;
        foreach (var other in Results.Where(r => r != kept && !r.IsPinned).ToList())
        {
            Results.Remove(other);
        }
    }

    /// <summary>Closes every result that is not pinned.</summary>
    [RelayCommand]
    public void CloseUnpinnedResults()
    {
        foreach (var result in Results.Where(r => !r.IsPinned).ToList())
        {
            Results.Remove(result);
        }
    }

    /// <summary>Asks for a new name for a result tab.</summary>
    [RelayCommand]
    public async Task RenameResultAsync(ResultTabViewModel? result)
    {
        if ((result ?? SelectedResult) is { } tab && AskText is { } ask
            && await ask(Loc.Instance["Console.RenameResult"], tab.Title).ConfigureAwait(true) is { } name && name.Trim().Length > 0)
        {
            tab.Title = name.Trim();
        }
    }

    /// <summary>Pins or unpins a result tab.</summary>
    [RelayCommand]
    public void TogglePin(ResultTabViewModel? result)
    {
        if ((result ?? SelectedResult) is { } tab)
        {
            tab.IsPinned = !tab.IsPinned;
        }
    }

    /// <summary>A new result's name: its table when all its columns come from one, otherwise "Result n".</summary>
    private string ResultTitle(IReadOnlyList<ColumnInfo> columns)
    {
        if (columns.Select(c => c.Source?.Table).Distinct().ToList() is not [{ } table])
        {
            return string.Format(CultureInfo.CurrentCulture, Loc.Instance["Console.Result"], Results.Count + 1);
        }

        var title = table;
        for (var n = 2; Results.Any(r => r.Title == title); n++)
        {
            title = $"{table} ({n})";
        }

        return title;
    }

    /// <summary>Keeps at most the configured number of result tabs: the oldest unpinned ones close first.</summary>
    private void CapResults(ResultTabViewModel newest)
    {
        var cap = _services.Settings.Current.Execution.MaxResultTabs;
        var closed = 0;
        while (cap > 0 && Results.Count > cap && Results.FirstOrDefault(r => !r.IsPinned && r != newest) is { } oldest)
        {
            Results.Remove(oldest);
            closed++;
        }

        if (closed > 0)
        {
            Output.Add(Loc.Instance.Format("Console.ResultsCapped", closed, cap));
        }
    }

    /// <summary>All result sets as one text, each under its name, in the output.</summary>
    [RelayCommand]
    public async Task MergeResultsAsync()
    {
        var results = Results.Where(r => r.Plan is null).ToList();
        if (results.Count == 0)
        {
            return;
        }

        var text = new System.Text.StringBuilder();
        foreach (var result in results)
        {
            text.Append("== ").Append(result.Title).Append(" (").Append(result.Summary).AppendLine(") ==");
            text.AppendLine((await ResultText(result).ConfigureAwait(true)).TrimEnd());
        }

        Output.Add(Loc.Instance.Format("Console.Merged", results.Count) + Environment.NewLine + text.ToString().TrimEnd());
        OutputRequested?.Invoke(this, EventArgs.Empty);
    }

    // ---- Query magics ----------------------------------------------------------------------------

    /// <summary>Opens links and e-mail addresses (a test passes its own).</summary>
    public Func<string, bool> Launch { get; set; } = ExternalLauncher.Open;

    /// <summary>Opens a table of this data source at the rows whose column (null: the key) has a value.</summary>
    public Action<Dude.Sdk.Editing.TableRef, string?, object?>? OpenGoto { get; set; }

    /// <summary>Custom enums for enum magics, from enums.json in the settings folder (none when missing or unreadable).</summary>
    private IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? Enums()
    {
        var file = Path.Combine(_services.Paths.Config, "enums.json");
        try
        {
            return File.Exists(file) ? Dude.Tools.Grid.QueryMagic.ReadEnums(File.ReadAllText(file)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Output.Add(Loc.Instance.Format("Console.EnumsUnreadable", file, e.Message));
            return null;
        }
    }

    /// <summary>A click on a magic value: a link or e-mail opens outside, a goto opens the other table.</summary>
    public void FollowMagic(Dude.Tools.Grid.QueryMagic magic, object? value)
    {
        ArgumentNullException.ThrowIfNull(magic);
        if (value is null)
        {
            return;
        }

        var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        switch (magic.Kind)
        {
            case Dude.Tools.Grid.MagicKind.Link:
                Launch(text);
                break;
            case Dude.Tools.Grid.MagicKind.Email:
                Launch("mailto:" + text);
                break;
            case Dude.Tools.Grid.MagicKind.Goto:
                var (schema, table, column) = magic.Target(name => Schemas.Contains(name));
                OpenGoto?.Invoke(new Dude.Sdk.Editing.TableRef(schema ?? EffectiveSchema, table), column, value);
                break;
        }
    }

    // ---- Session operation history ----------------------------------------------------------------

    /// <summary>The statement selected in the log.</summary>
    [ObservableProperty]
    public partial ConsoleLogRow? SelectedLogRow { get; set; }

    /// <summary>How many SELECT, INSERT, UPDATE and DELETE statements ran in this session, and how many failed.</summary>
    public string LogCounts
    {
        get
        {
            int Count(string verb) => Log.Count(r => !r.Failed && string.Equals(Verb(r.Sql), verb, StringComparison.OrdinalIgnoreCase));
            return Loc.Instance.Format("Console.LogCounts", Count("select"), Count("insert"), Count("update"), Count("delete"), Log.Count(r => r.Failed));
        }
    }

    private string? Verb(string sql) => Dude.Sql.Analysis.StatementAnalyzer.Analyze(sql, Dialect).Verb;

    /// <summary>Opens a new query console with the statement of a log row.</summary>
    public Func<string, QueryConsoleViewModel>? OpenNewQuery { get; set; }

    /// <summary>Reopens the selected statement of the log in a new query console.</summary>
    [RelayCommand]
    public void ReopenStatement(ConsoleLogRow? row)
    {
        if ((row ?? SelectedLogRow) is { } statement && OpenNewQuery is { } open)
        {
            open(statement.Sql);
        }
    }

    /// <summary>Shows the SQL that produced a result in a popup.</summary>
    [RelayCommand]
    public void ShowQuery(ResultTabViewModel? result) => ShownQuery = (result ?? SelectedResult)?.Sql;

    [RelayCommand]
    public void CopyShownQuery()
    {
        if (ShownQuery is { } sql)
        {
            CopyRequested?.Invoke(this, sql);
        }
    }

    [RelayCommand]
    public void CloseShownQuery() => ShownQuery = null;

    /// <summary>Puts a PNG picture on the clipboard (a chart of a result).</summary>
    public Func<byte[], Task>? CopyImage { get; set; }

    /// <summary>The chart of a result, made when it is first shown.</summary>
    public ResultChartViewModel ChartOf(ResultTabViewModel result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Chart ??= new ResultChartViewModel(result.Title, result.Sql, result.Columns, [.. result.Rows]) { SaveFile = SaveFile, CopyPng = CopyImage };
    }

    /// <summary>Characters of a value a result cell shows (Settings, 0 shows all).</summary>
    public int MaxShownValueLength => _services.Settings.Current.Execution.MaxShownValueLength;

    /// <summary>Characters a result cell of a column shows: XML values have a limit of their own (Settings, 0 shows all).</summary>
    public int MaxShownLength(ColumnInfo column) => column.TypeName.Equals("xml", StringComparison.OrdinalIgnoreCase)
        ? _services.Settings.Current.Execution.MaxShownXmlLength
        : MaxShownValueLength;

    /// <summary>Copies one value: as the grid shows it, or as an SQL literal of the console's dialect (NULL unquoted).</summary>
    public void CopyValue(object? value, bool quoted) =>
        CopyRequested?.Invoke(this, quoted ? value is null ? "NULL" : Dialect.Literal(value) : ResultTabViewModel.ValueText(value));

    /// <summary>Copies rows of a result (the given ones, or all) as TSV, CSV, JSON or INSERT statements.</summary>
    public async Task CopyRowsAsync(ResultTabViewModel result, IReadOnlyList<object?[]>? rows, ExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(result);
        var options = ExportOptions.For(format) with { TableName = result.Editable?.Table.Name ?? "result" };
        var shown = (rows is { Count: > 0 } ? rows : result.Rows)
            .Select(r => result.Masked.Count == 0 ? r : [.. r.Select((v, i) => result.IsHidden(r, i) ? ColumnMasking.Mask : v)]);
        var text = await RowExporter.ToTextAsync(result.Columns, shown, options, Dialect).ConfigureAwait(true);
        CopyRequested?.Invoke(this, text);
    }

    /// <summary>Opens the export of a result (set by the window); masked values stay masked.</summary>
    public Action<ExportRequest>? Export { get; set; }

    /// <summary>Exports a result (the given rows offered as "selection only").</summary>
    public void ExportResult(ResultTabViewModel result, IReadOnlyList<object?[]> selection)
    {
        ArgumentNullException.ThrowIfNull(result);
        object?[] Shown(object?[] row) => result.Masked.Count == 0 ? row : [.. row.Select((v, i) => result.IsHidden(row, i) ? ColumnMasking.Mask : v)];
        var rows = result.Rows.Select(Shown).ToList();
        Export?.Invoke(new ExportRequest(Source, result.Title, result.Columns, _ => rows.ToAsyncEnumerable())
        {
            Count = rows.Count,
            Selection = [.. selection.Select(Shown)],
            Table = result.Editable?.Table,
        });
    }

    [RelayCommand]
    public void ExportResultTab(ResultTabViewModel? result)
    {
        if ((result ?? SelectedResult) is { Plan: null } tab)
        {
            ExportResult(tab, []);
        }
    }

    /// <summary>Prints the selection, or the whole script, to a PDF file.</summary>
    [RelayCommand]
    public async Task PrintScriptAsync()
    {
        var text = SelectionLength > 0 ? Text.Substring(SelectionStart, SelectionLength) : Text;
        await PrintAsync(Title, text).ConfigureAwait(true);
    }

    /// <summary>Prints a result as a table of aligned columns to a PDF file (masked values stay masked).</summary>
    [RelayCommand]
    public async Task PrintResultAsync(ResultTabViewModel? result)
    {
        if ((result ?? SelectedResult) is not { Plan: null } tab)
        {
            return;
        }

        object?[] Shown(object?[] row) => [.. row.Select((v, i) => tab.IsHidden(row, i) ? ColumnMasking.Mask : v)];
        var text = await RowExporter.ToTextAsync(tab.Columns, tab.Rows.Select(Shown), ExportOptions.For(ExportFormat.Text), Dialect).ConfigureAwait(true);
        await PrintAsync(tab.Title, text).ConfigureAwait(true);
    }

    private async Task PrintAsync(string title, string text)
    {
        if (SaveFile is not { } ask || await ask(Loc.Instance["Console.PrintPdf"], "print.pdf").ConfigureAwait(true) is not { Length: > 0 } file)
        {
            return;
        }

        await GuardedAsync(() =>
        {
            var pages = Dude.App.Services.PdfPrinter.Write(file, title, text);
            Output.Add(Loc.Instance.Format("Console.Printed", pages, file));
            return Task.CompletedTask;
        }).ConfigureAwait(true);
    }

    /// <summary>Copies the plan's raw output.</summary>
    [RelayCommand]
    public void CopyPlan(PlanViewModel? plan)
    {
        if ((plan ?? SelectedResult?.Plan) is { } shown)
        {
            CopyRequested?.Invoke(this, shown.RawText);
        }
    }

    /// <summary>Saves the pending edits of a result (the selected one by default) on this console's session.</summary>
    [RelayCommand]
    public Task SubmitResultAsync(ResultTabViewModel? result = null) => GuardedAsync(() => SubmitAsync(result));

    private async Task SubmitAsync(ResultTabViewModel? result)
    {
        if ((result ?? SelectedResult) is not { Buffer: { HasChanges: true } buffer } || IsRunning)
        {
            return;
        }

        var changes = buffer.Changes().Select(c => c.Change).ToList();
        if (IsReadOnly)
        {
            Output.Add(Loc.Instance["Table.ReadOnlySource"]);
            return;
        }

        // Safe mode: confirm every change, or (destructive level) any deletion.
        var deletes = changes.Count(c => c.Kind == ChangeKind.Delete);
        if ((SafeMode == SafeModeLevel.ConfirmChanges || (SafeMode == SafeModeLevel.ConfirmDestructive && deletes > 0))
            && await AskAsync(new ConsoleQuestion(Question_("Console.Confirm"), [], detail: Loc.Instance.Format("Console.SubmitDetail", changes.Count, deletes))).ConfigureAwait(true) is null)
        {
            Output.Add(Loc.Instance["Console.NotSubmitted"]);
            return;
        }

        Connection connection;
        try
        {
            connection = await ConnectionAsync().ConfigureAwait(true);
        }
        catch (Exception e) when (TableEditorViewModel.Recoverable(e))
        {
            Output.Add(e.Message); // a refused or lost connection is reported, not thrown at the window
            return;
        }

        var outcome = await Dude.Tools.Editing.ChangeSubmitter.SubmitAsync(
            connection.Session, _services.Drivers.Get(Source.DriverId).CreateDmlBuilder(), changes).ConfigureAwait(true);
        TransactionStatus = connection.Session.TransactionStatus;
        if (outcome.Succeeded)
        {
            buffer.AcceptChanges();
            Output.Add(string.Format(CultureInfo.CurrentCulture, Loc.Instance[InTransaction ? "Table.SubmittedPending" : "Table.Submitted"], outcome.RowsAffected));
        }
        else
        {
            Output.Add(outcome.Failure switch
            {
                Dude.Tools.Editing.SubmitFailure.RowNotFound => string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.RowGone"], outcome.Error),
                Dude.Tools.Editing.SubmitFailure.TooManyRows => string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.TooManyRows"], outcome.Error),
                _ => outcome.Error!, // a server error always comes with its text
            });
        }
    }

    [RelayCommand]
    public void RevertResult(ResultTabViewModel? result = null) => (result ?? SelectedResult)?.Buffer?.RevertAll();

    /// <summary>The schema names at the caret resolve against: in Script mode the last SET search_path before it.</summary>
    public string? EffectiveSchema => ResolveMode == ResolveMode.Script ? Resolution.SchemaAt(Text, Caret, Dialect) ?? CurrentSchema : CurrentSchema;

    public async ValueTask CloseConnectionAsync()
    {
        _services.RecentScripts.Remember(Source.Id, Text);
        Snapshot();
        _services.Unlocks.Changed -= OnUnlocksChanged;
        await DropConnectionAsync().ConfigureAwait(true);
    }

    /// <summary>The schema a new session starts in (a run configuration's); used once.</summary>
    public string? StartSchema { get; set; }

    /// <summary>The console's own session is open.</summary>
    public bool IsConnected => _connection is { Session.IsOpen: true };

    /// <summary>Closes the console's session and opens a new one.</summary>
    public Task NewSessionAsync() => GuardedAsync(async () =>
    {
        await DropConnectionAsync().ConfigureAwait(true);
        await ConnectionAsync().ConfigureAwait(true);
    });

    /// <summary>Moves the console to another data source; its text stays, its session is closed.</summary>
    public async Task SwitchSourceAsync(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        await DropConnectionAsync().ConfigureAwait(true);
        Schemas.Clear();
        SourceChanged(source);
        TransactionMode = ConnectionTypes.TransactionModeOf(source, _services.DataSources.ConnectionTypes);
        Output.Add(Loc.Instance.Format("Console.MovedTo", source.Name));
    }

    /// <summary>Closes the console's own connection (the next run opens a new one).</summary>
    private async Task DropConnectionAsync()
    {
        if (_connection is { } connection)
        {
            _connection = null;
            UseServer(null);
            connection.Session.MessageReceived -= OnServerMessage;
            await connection.DisposeAsync().ConfigureAwait(true);
            RefreshStatus();
        }
    }

    public override Dictionary<string, string> CaptureState()
    {
        var state = new Dictionary<string, string> { ["dataSource"] = Source.Id.ToString("N"), ["text"] = Text };
        if (Source.SessionTemplateName is { } template)
        {
            state["template"] = template;
        }

        return state;
    }

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue("text", out var text))
        {
            Text = text;
        }

        foreach (var version in _services.LocalHistory.Versions(Id))
        {
            Versions.Add(version);
        }

        if (state.TryGetValue("template", out var template) && Source.SessionTemplates.FirstOrDefault(t => t.Name == template) is { } found)
        {
            Source = found.ApplyTo(Source);
            SetDefaultTitle(TitleOf(Source));
        }
    }

    // IScriptHost: questions are shown above the results and awaited.
    private async Task<string?> AskAsync(ConsoleQuestion question)
    {
        Question = question;
        var answer = await question.Answer.ConfigureAwait(true);
        Question = null;
        return answer;
    }

    async Task<bool> IScriptHost.ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken) =>
        await AskAsync(new ConsoleQuestion(Question_("Console.Confirm"), [], detail: request.Reason + Environment.NewLine + request.Statement.Text)).ConfigureAwait(true) is not null;

    /// <summary>A question whose text starts with "{0}" (the detail), without that placeholder: the detail is shown on its own line.</summary>
    private static string Question_(string key) => string.Format(CultureInfo.CurrentCulture, Loc.Instance[key], string.Empty).Trim();

    async Task<IReadOnlyDictionary<string, object?>?> IScriptHost.AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var question = new ConsoleQuestion(Loc.Instance["Console.Parameters"], names);
        foreach (var field in question.Fields)
        {
            if (_runner?.RememberedParameters.TryGetValue(field.Name, out var previous) == true)
            {
                field.Value = string.Create(CultureInfo.InvariantCulture, $"{previous}");
            }
        }

        return await AskAsync(question).ConfigureAwait(true) is null
            ? null
            : question.Fields.ToDictionary(f => f.Name, f => (object?)f.Value);
    }

    async Task<ErrorDecision> IScriptHost.DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken)
    {
        // A lost connection is not a question: the run stops and connects again (see ExecuteAsync).
        if (_connection is { Session.IsOpen: false })
        {
            return ErrorDecision.Stop;
        }

        var answer = await AskAsync(new ConsoleQuestion(Question_("Console.ErrorAsk"), [], isError: true, detail: error.Text)).ConfigureAwait(true);
        return answer switch
        {
            "continue" => ErrorDecision.Continue,
            "retry" => ErrorDecision.Retry,
            _ => ErrorDecision.Stop,
        };
    }

    async Task<bool> IScriptHost.PauseAsync(string message, CancellationToken cancellationToken) =>
        await AskAsync(new ConsoleQuestion(message.Length == 0 ? Loc.Instance["Console.Paused"] : message, [])).ConfigureAwait(true) is not null;

    async Task<string?> IScriptHost.AcceptAsync(string name, string prompt, CancellationToken cancellationToken)
    {
        var question = new ConsoleQuestion(prompt, [name]);
        return await AskAsync(question).ConfigureAwait(true) is null ? null : question.Fields[0].Value;
    }
}

/// <summary>One step of the caret's path in a statement, with the offset in the console's text.</summary>
public sealed record CaretCrumb(string Label, int Offset);

/// <summary>"Run to file": each result set of the run streams into a file (the second into name-2.ext, …).</summary>
internal sealed class ResultFileSink(string path)
{
    private readonly string _file = path;

    private System.Threading.Channels.Channel<object?[]>? _rows;
    private Task<long>? _writer;
    private FileStream? _stream;
    private int _count;

    public string CurrentFile { get; private set; } = path;

    public void Start(IReadOnlyList<ColumnInfo> columns, Dude.Sdk.Dialects.SqlDialect dialect)
    {
        _count++;
        CurrentFile = _count == 1 ? _file : Path.Join(Path.GetDirectoryName(_file), $"{Path.GetFileNameWithoutExtension(_file)}-{_count}{Path.GetExtension(_file)}");
        var format = Enum.GetValues<ExportFormat>().FirstOrDefault(f => string.Equals(ExportSettings.Extension(f), Path.GetExtension(_file), StringComparison.OrdinalIgnoreCase), ExportFormat.Csv);
        _rows = System.Threading.Channels.Channel.CreateUnbounded<object?[]>();
        _stream = File.Create(CurrentFile);
        _writer = RowExporter.WriteAsync(_stream, columns, _rows.Reader.ReadAllAsync(), ExportOptions.For(format), dialect);
    }

    public void Add(IEnumerable<object?[]> rows)
    {
        foreach (var row in rows)
        {
            _rows!.Writer.TryWrite(row);
        }
    }

    /// <summary>Ends the current file; the rows written (0 when none was open).</summary>
    public async Task<long> FinishAsync()
    {
        if (_writer is null)
        {
            return 0;
        }

        _rows!.Writer.TryComplete();
        var written = await _writer.ConfigureAwait(true);
        await _stream!.DisposeAsync().ConfigureAwait(true);
        _writer = null;
        return written;
    }
}

/// <summary>Another open tab whose text the console can be compared with.</summary>
public sealed record CompareChoice(string Title, Func<string> Text);

/// <summary>A schema in the console's schema selector, with its table and view count when shown.</summary>
public sealed record ConsoleSchemaChoice(string Name, int? Objects)
{
    public string Label => Objects is { } count ? $"{Name}  ({count})" : Name;
}

/// <summary>One row of the INSERT values editor; <c>row[i]</c> is the SQL of column i.</summary>
public sealed class InsertRowEdit : ObservableObject
{
    private readonly string[] _values;

    public InsertRowEdit(int columns, IReadOnlyList<string> values)
    {
        _values = [.. Enumerable.Range(0, columns).Select(i => i < values.Count ? values[i] : "NULL")];
    }

    public IReadOnlyList<string> Values => _values;

    [System.Runtime.CompilerServices.IndexerName("Item")]
    public string this[int index]
    {
        get => _values[index];
        set
        {
            _values[index] = value ?? string.Empty;
            OnPropertyChanged("Item[]");
        }
    }
}

