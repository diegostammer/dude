using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Sql.Completion;
using Dude.Sql.Formatting;
using Dude.Sql.Scripts;

namespace Dude.App.ViewModels;

/// <summary>One result set of a console run.</summary>
public sealed partial class ResultTabViewModel : ObservableObject
{
    public ResultTabViewModel(string title, IReadOnlyList<ColumnInfo> columns, string sql)
    {
        Title = title;
        Columns = columns;
        Sql = sql;
    }

    public string Title { get; }

    public IReadOnlyList<ColumnInfo> Columns { get; }

    /// <summary>The statement that produced the result.</summary>
    public string Sql { get; }

    public ObservableCollection<object?[]> Rows { get; } = [];

    [ObservableProperty]
    public partial bool Truncated { get; set; }

    /// <summary>Run time in milliseconds.</summary>
    [ObservableProperty]
    public partial double ElapsedMilliseconds { get; set; }

    public string Summary => string.Format(CultureInfo.CurrentCulture, Loc.Instance[Truncated ? "Console.RowsTruncated" : "Console.Rows"], Rows.Count, ElapsedMilliseconds);

    internal void Refresh() => OnPropertyChanged(nameof(Summary));

    /// <summary>Where the rows come from, when the result can be edited (one table, its key included).</summary>
    public Dude.Tools.Editing.EditableResult? Editable { get; private set; }

    /// <summary>Pending edits of an editable result; null while read-only.</summary>
    [ObservableProperty]
    public partial Dude.Tools.Editing.EditBuffer? Buffer { get; private set; }

    /// <summary>The rows as editable grid rows (only for an editable result).</summary>
    public ObservableCollection<GridRow> GridRows { get; } = [];

    public bool HasChanges => Buffer?.HasChanges == true;

    /// <summary>Turns a finished result into an editable one when it qualifies.</summary>
    public bool MakeEditable()
    {
        if (Dude.Tools.Editing.EditableResult.Of(Columns) is not { } editable)
        {
            return false;
        }

        Editable = editable;
        var buffer = new Dude.Tools.Editing.EditBuffer(editable.Table, editable.Columns, editable.Identity);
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

/// <summary>
/// A query console: an editor bound to a data source with its own session. Runs the statement at the caret, the
/// selection or the whole script; streams results into tabs; tracks the transaction; asks questions inline.
/// </summary>
public sealed partial class QueryConsoleViewModel : DudeDocument, IDataSourceDocument, IScriptHost
{
    public const string KindName = "console";

    private readonly AppServices _services;
    private readonly Func<DbObject?> _metadata;
    private Connection? _connection;
    private ScriptRunner? _runner;
    private CancellationTokenSource? _running;

    public QueryConsoleViewModel(AppServices services, DataSource source, Func<DbObject?>? metadata = null, string? id = null)
        : base(KindName, id ?? $"{KindName}:{Guid.NewGuid():N}", DataSourceLook.Title(services, source))
    {
        _services = services;
        _metadata = metadata ?? (() => null);
        Source = source;
        TransactionMode = ConnectionTypes.TransactionModeOf(source, services.DataSources.ConnectionTypes);
    }

    public DataSource Source { get; private set; }

    public override string? TabColor => Color;

    public override string? TabIcon => DataSourceLook.Icon(_services, Source);

    /// <summary>The data source was edited: follow its new name, colour and icon.</summary>
    public void SourceChanged(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        // An edited data source keeps the session template this console was opened with.
        source = Source.SessionTemplateName is { } template && source.SessionTemplates.FirstOrDefault(t => t.Name == template) is { } kept ? kept.ApplyTo(source) : source;
        Source = source;
        SetDefaultTitle(DataSourceLook.Title(_services, source));

        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(Color));
        NotifyTabLook();
    }

    public override string ObjectKey => Id;

    public Sdk.Dialects.SqlDialect Dialect => _services.Drivers.Get(Source.DriverId).Dialect;

    /// <summary>The colour of the data source, shown on the tab and the editor border.</summary>
    public string Color => DataSourceLook.Color(_services, Source);

    [ObservableProperty] public partial string Text { get; set; } = string.Empty;
    [ObservableProperty] public partial int Caret { get; set; }
    [ObservableProperty] public partial int SelectionStart { get; set; }
    [ObservableProperty] public partial int SelectionLength { get; set; }
    [ObservableProperty] public partial bool IsRunning { get; set; }
    [ObservableProperty] public partial TransactionMode TransactionMode { get; set; }
    [ObservableProperty] public partial TransactionStatus TransactionStatus { get; set; }
    [ObservableProperty] public partial string? CurrentSchema { get; set; }
    [ObservableProperty] public partial ResultTabViewModel? SelectedResult { get; set; }
    [ObservableProperty] public partial ConsoleQuestion? Question { get; set; }

    public ObservableCollection<ResultTabViewModel> Results { get; } = [];

    /// <summary>Messages, row counts, timings and errors of the runs.</summary>
    public ObservableCollection<string> Output { get; } = [];

    public IReadOnlyList<TransactionMode> TransactionModes { get; } = Enum.GetValues<TransactionMode>();

    public bool InTransaction => TransactionStatus != TransactionStatus.Idle;

    /// <summary>Maximum rows read per result (the rest are counted, not kept).</summary>
    public long MaxRows { get; set; } = 500;

    partial void OnTransactionStatusChanged(TransactionStatus value) => OnPropertyChanged(nameof(InTransaction));

    partial void OnTransactionModeChanged(TransactionMode value)
    {
        if (_connection is { } connection)
        {
            _ = ApplyModeAsync(connection, value);
        }
    }

    private async Task ApplyModeAsync(Connection connection, TransactionMode mode)
    {
        await connection.Session.SetTransactionModeAsync(mode).ConfigureAwait(true);
        TransactionStatus = connection.Session.TransactionStatus;
    }

    private async Task<Connection> ConnectionAsync()
    {
        if (_connection is { IsStale: false } open && open.Session.IsOpen)
        {
            open.Touch();
            return open;
        }

        _connection = await _services.Connections.OpenAsync(Source, _services.DataSources).ConfigureAwait(true);
        await _connection.Session.SetTransactionModeAsync(TransactionMode).ConfigureAwait(true);
        _runner = new ScriptRunner(_connection.Session, Dialect, history: _services.History, source: Source);
        CurrentSchema = _connection.Session.CurrentSchema;
        foreach (var message in _connection.StartupMessages)
        {
            Output.Add(message.Text);
        }

        return _connection;
    }

    /// <summary>Runs the selection, or the statement at the caret.</summary>
    [RelayCommand]
    public Task RunAsync()
    {
        var text = SelectionLength > 0
            ? Text.Substring(SelectionStart, Math.Min(SelectionLength, Text.Length - SelectionStart))
            : ScriptSplitter.StatementAt(Text, Caret, Dialect)?.Text;
        return string.IsNullOrWhiteSpace(text) ? Task.CompletedTask : ExecuteAsync(text);
    }

    /// <summary>Runs every statement of the console.</summary>
    [RelayCommand]
    public Task RunScriptAsync() => string.IsNullOrWhiteSpace(Text) ? Task.CompletedTask : ExecuteAsync(Text);

    public async Task ExecuteAsync(string script)
    {
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;
        IsBusy = true;
        _running = new CancellationTokenSource();
        Results.Clear();
        var started = DateTimeOffset.Now;
        try
        {
            var connection = await ConnectionAsync().ConfigureAwait(true);
            var options = new RunOptions
            {
                SafeMode = ConnectionTypes.SafeModeOf(Source, _services.DataSources.ConnectionTypes),
                OnError = ErrorPolicy.Ask,
                Execution = new ExecutionOptions { MaxRows = MaxRows, MaxValueLength = 100_000 },
            };
            ResultTabViewModel? current = null;
            ScriptStatement? statement = null;
            await foreach (var e in _runner!.RunAsync(script, options, this, _running.Token).ConfigureAwait(true))
            {
                switch (e)
                {
                    case StatementStarted s:
                        statement = s.Statement;
                        break;
                    case StatementOutput { Event: ResultSetStarted set }:
                        current = new ResultTabViewModel(statement?.LeadingComment ?? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Console.Result"], Results.Count + 1), set.Columns, statement?.Text ?? script);
                        Results.Add(current);
                        SelectedResult ??= current;
                        break;
                    case StatementOutput { Event: RowsChunk chunk } when current is not null:
                        foreach (var row in chunk.Rows)
                        {
                            current.Rows.Add(row);
                        }

                        break;
                    case StatementOutput { Event: ResultSetCompleted done } when current is not null:
                        current.Truncated = done.Truncated;
                        if (!Source.ReadOnly)
                        {
                            current.MakeEditable();
                        }

                        break;
                    case StatementOutput { Event: RowsAffected affected }:
                        Output.Add(affected.CommandTag ?? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Console.Affected"], affected.Count));
                        break;
                    case StatementOutput { Event: MessageEvent message }:
                        Output.Add($"{message.Message.Severity}: {message.Message.Text}");
                        break;
                    case StatementFinished finished:
                        if (current is not null)
                        {
                            current.ElapsedMilliseconds = finished.Elapsed.TotalMilliseconds;
                            current.Refresh();
                            current = null;
                        }

                        Output.Add(finished.Error is { } error
                            ? $"[{started:HH:mm:ss}] {finished.Status}: {error.Text}{(error.Code is null ? string.Empty : $" ({error.Code})")}"
                            : string.Format(CultureInfo.CurrentCulture, Loc.Instance["Console.Done"], started, finished.Elapsed.TotalMilliseconds));
                        break;
                    case ScriptMessage message:
                        Output.Add(message.Text);
                        break;
                }
            }

            TransactionStatus = connection.Session.TransactionStatus;
            CurrentSchema = connection.Session.CurrentSchema;
        }
        catch (OperationCanceledException)
        {
            Output.Add(Loc.Instance["Console.Cancelled"]);
        }
        catch (ConnectionException e)
        {
            Output.Add(e.Message);
        }
        finally
        {
            Question = null;
            IsRunning = false;
            IsBusy = false;
            _running.Dispose();
            _running = null;
        }
    }

    [RelayCommand]
    public async Task CancelAsync()
    {
        Question?.Decline();
        if (_connection is { } connection)
        {
            await connection.Session.CancelAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task CommitAsync()
    {
        if (_connection is { } connection)
        {
            await connection.Session.CommitAsync().ConfigureAwait(true);
            TransactionStatus = connection.Session.TransactionStatus;
            Output.Add(Loc.Instance["Console.Committed"]);
        }
    }

    [RelayCommand]
    public async Task RollbackAsync()
    {
        if (_connection is { } connection)
        {
            await connection.Session.RollbackAsync().ConfigureAwait(true);
            TransactionStatus = connection.Session.TransactionStatus;
            Output.Add(Loc.Instance["Console.RolledBack"]);
        }
    }

    /// <summary>Reformats the console text with the default code style.</summary>
    [RelayCommand]
    public void Format() => Text = SqlFormatter.Format(Text, Dialect, Source.CodeStyle);

    /// <summary>Saves the pending edits of a result (the selected one by default) on this console's session.</summary>
    [RelayCommand]
    public async Task SubmitResultAsync(ResultTabViewModel? result = null)
    {
        if ((result ?? SelectedResult) is not { Buffer: { HasChanges: true } buffer } || IsRunning)
        {
            return;
        }

        var connection = await ConnectionAsync().ConfigureAwait(true);
        var outcome = await Dude.Tools.Editing.ChangeSubmitter.SubmitAsync(
            connection.Session, _services.Drivers.Get(Source.DriverId).CreateDmlBuilder(), [.. buffer.Changes().Select(c => c.Change)]).ConfigureAwait(true);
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
                _ => outcome.Error ?? string.Empty,
            });
        }
    }

    [RelayCommand]
    public void RevertResult(ResultTabViewModel? result = null) => (result ?? SelectedResult)?.Buffer?.RevertAll();

    /// <summary>Completion at the caret, from the explorer's metadata of this data source.</summary>
    public CompletionResult Complete() => new CompletionEngine(Dialect).Complete(Text, Caret, _metadata(), CurrentSchema);

    public async ValueTask CloseConnectionAsync()
    {
        if (_connection is { } connection)
        {
            _connection = null;
            await connection.DisposeAsync().ConfigureAwait(true);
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

        if (state.TryGetValue("template", out var template) && Source.SessionTemplates.FirstOrDefault(t => t.Name == template) is { } found)
        {
            Source = found.ApplyTo(Source);
            SetDefaultTitle(DataSourceLook.Title(_services, Source));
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
        await AskAsync(new ConsoleQuestion(Question_("Console.Confirm"), [], detail: request.Reason)).ConfigureAwait(true) is not null;

    /// <summary>A question whose text starts with "{0}" (the detail), without that placeholder: the detail is shown on its own line.</summary>
    private static string Question_(string key) => string.Format(CultureInfo.CurrentCulture, Loc.Instance[key], string.Empty).Trim();

    async Task<IReadOnlyDictionary<string, object?>?> IScriptHost.AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var question = new ConsoleQuestion(Loc.Instance["Console.Parameters"], names);
        foreach (var field in question.Fields)
        {
            if (_runner?.RememberedParameters.TryGetValue(field.Name, out var previous) == true)
            {
                field.Value = Convert.ToString(previous, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        return await AskAsync(question).ConfigureAwait(true) is null
            ? null
            : question.Fields.ToDictionary(f => f.Name, f => (object?)f.Value);
    }

    async Task<ErrorDecision> IScriptHost.DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken)
    {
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
