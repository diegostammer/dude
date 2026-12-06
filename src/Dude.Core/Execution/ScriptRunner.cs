using System.Diagnostics;
using System.Runtime.CompilerServices;
using Dude.Core.Connections;
using Dude.Core.History;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;
using Dude.Sql.Analysis;
using Dude.Sql.Scripts;

namespace Dude.Core.Execution;

/// <summary>What to do when a statement of a script fails.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ErrorPolicy>))]
public enum ErrorPolicy
{
    Stop,
    Continue,

    /// <summary>Ask through <see cref="IScriptHost.DecideOnErrorAsync"/>.</summary>
    Ask,
}

/// <summary>A decision after an error.</summary>
public enum ErrorDecision
{
    Stop,
    Continue,
    Retry,
}

/// <summary>How a script ends its transaction (in manual mode).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ScriptCommitMode>))]
public enum ScriptCommitMode
{
    /// <summary>Leave the transaction as the session's mode leaves it.</summary>
    Session,

    /// <summary>Commit after the script when every statement succeeded, otherwise roll back.</summary>
    CommitAtEnd,

    /// <summary>Commit after each statement that succeeds.</summary>
    CommitEachStatement,
}

/// <summary>How to run a script.</summary>
public sealed record RunOptions
{
    public ErrorPolicy OnError { get; init; } = ErrorPolicy.Stop;

    public ScriptCommitMode CommitMode { get; init; } = ScriptCommitMode.Session;

    public ExecutionOptions Execution { get; init; } = new();

    public SplitOptions Split { get; init; } = new();

    public ParameterStyle Parameters { get; init; } = new();

    /// <summary>Safe-mode level of the data source (see <see cref="ConnectionTypes.SafeModeOf"/>).</summary>
    public SafeModeLevel SafeMode { get; init; } = SafeModeLevel.Off;

    /// <summary>Warn before UPDATE/DELETE without a WHERE (or with an always-true one) even when safe mode is off.</summary>
    public bool WarnUnsafeChanges { get; init; } = true;

    /// <summary>Folder for relative @include and @run paths (until @cd changes it).</summary>
    public string? BaseDirectory { get; init; }

    /// <summary>Send the whole script as one request (client commands and splitting are skipped).</summary>
    public bool SingleBatch { get; init; }

    /// <summary>Refuse statements that change structure (the connection's restriction).</summary>
    public bool BlockStructureChanges { get; init; }

    /// <summary>Refuse scripts of more than one statement (the connection's restriction).</summary>
    public bool BlockScripts { get; init; }

    /// <summary>The permission mode of the data source (see <see cref="ExecutionPermissions"/>); null lets everything run.</summary>
    public Func<StatementInfo, PermissionAction>? Permission { get; init; }

    /// <summary>Who runs the script, as the audit log records it.</summary>
    public string Actor { get; init; } = Environment.UserName;

    /// <summary>Recorded in the history ("console", "file", "run configuration", …).</summary>
    public string Origin { get; init; } = "console";

    /// <summary>Client commands the runner does not know itself (@export, @import, @copy from the tools).</summary>
    public IClientCommands? Commands { get; init; }
}

/// <summary>Client commands implemented outside the runner, e.g. by the export and import tools.</summary>
public interface IClientCommands
{
    bool Handles(string command);

    /// <summary>Runs <c>@command arguments</c> (variables already expanded).</summary>
    Task<ClientCommandResult> RunAsync(string command, string arguments, ClientCommandContext context, CancellationToken cancellationToken);

    /// <summary>Where the result sets of the statement about to run go instead of the results (an export in progress); null shows them.</summary>
    IResultCapture? Capture(string sql);
}

/// <summary>What a client command can use: the runner's session and dialect, the script's folder and data source.</summary>
public sealed record ClientCommandContext(IDbSession Session, SqlDialect Dialect, string Directory, DataSource? Source);

/// <summary>The outcome of a client command: text for the output and whether it failed.</summary>
public sealed record ClientCommandResult(string? Message, bool Failed = false);

/// <summary>Takes the result sets of a statement (e.g. into a file).</summary>
public interface IResultCapture
{
    void Start(IReadOnlyList<ColumnInfo> columns);

    void Add(IReadOnlyList<object?[]> rows);

    /// <summary>Ends the current result set; returns text for the output.</summary>
    Task<string> FinishAsync(CancellationToken cancellationToken);
}

/// <summary>The arguments of a client command: positional words and <c>Name="value"</c> pairs.</summary>
public sealed record ClientCommandArguments(IReadOnlyList<string> Words, IReadOnlyDictionary<string, string> Named)
{
    /// <summary>Splits at spaces (quoted parts stay together, without their quotes); <c>Name=value</c> words become named values.</summary>
    public static ClientCommandArguments Parse(string arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var words = new List<string>();
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in ScriptRunner.Words(arguments.Trim().TrimEnd(';')))
        {
            var equals = word.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && word[..equals].All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                named[word[..equals]] = word[(equals + 1)..];
            }
            else
            {
                words.Add(word);
            }
        }

        return new ClientCommandArguments(words, named);
    }

    public string? this[string name] => Named.TryGetValue(name, out var value) ? value : null;

    /// <summary>A yes/no value ("true", "yes", "on", "1" are yes); <paramref name="fallback"/> when absent.</summary>
    public bool Flag(string name, bool fallback = false) =>
        this[name] is { } value ? value.ToLowerInvariant() is "true" or "yes" or "on" or "1" : fallback;

    /// <summary>A whole number; <paramref name="fallback"/> when absent or not a number.</summary>
    public int Number(string name, int fallback) =>
        int.TryParse(this[name], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
}

/// <summary>Why a statement needs the user's confirmation.</summary>
public sealed record ConfirmationRequest(ScriptStatement Statement, StatementInfo Info, string Reason);

/// <summary>The questions a script asks while it runs; the UI (or a command-line host) answers them.</summary>
public interface IScriptHost
{
    Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken);

    /// <summary>Values for named or positional parameters; null cancels the script.</summary>
    Task<IReadOnlyDictionary<string, object?>?> AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken);

    Task<ErrorDecision> DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken);

    /// <summary>@pause: wait until the user continues; false stops the script.</summary>
    Task<bool> PauseAsync(string message, CancellationToken cancellationToken);

    /// <summary>@accept name [prompt]: ask for a variable value; null stops the script.</summary>
    Task<string?> AcceptAsync(string name, string prompt, CancellationToken cancellationToken);

    /// <summary>
    /// sqlcmd's ":connect server[\instance] [-l timeout] [-U login [-P password]]": a session on that server for the
    /// batches after it (the host closes it when the script ends); null when the host cannot connect, which stops the script.
    /// </summary>
    Task<IDbSession?> ConnectAsync(string arguments, CancellationToken cancellationToken) => Task.FromResult<IDbSession?>(null);
}

/// <summary>Something that happened while a script ran.</summary>
public abstract record ScriptEvent;

public sealed record StatementStarted(int Index, ScriptStatement Statement, string SentSql) : ScriptEvent;

/// <summary>An event of the statement's execution (result sets, rows, messages, …).</summary>
public sealed record StatementOutput(int Index, ExecutionEvent Event) : ScriptEvent;

public sealed record StatementFinished(int Index, RunStatus Status, TimeSpan Elapsed, long Rows, ServerMessage? Error) : ScriptEvent
{
    /// <summary>The statement (also for one that was blocked and never started).</summary>
    public ScriptStatement? Statement { get; init; }
}

/// <summary>Text for the output pane (@echo, skipped statements, …).</summary>
public sealed record ScriptMessage(string Text) : ScriptEvent;

public sealed record ScriptFinished(int Executed, int Failed, int Blocked, TimeSpan Elapsed, bool Stopped) : ScriptEvent;

/// <summary>
/// Runs scripts on a session: splitting, variables, parameters, safe-mode confirmations, client commands
/// (@set, @include, @echo, @pause, @accept), error policy, commit mode and history.
/// </summary>
public sealed class ScriptRunner(IDbSession session, SqlDialect dialect, ScriptVariables? variables = null, QueryHistory? history = null, DataSource? source = null)
{
    private static readonly HashSet<string> HarmlessOther = new(StringComparer.OrdinalIgnoreCase)
    {
        "set", "reset", "show", "listen", "unlisten", "discard", "deallocate", "fetch", "move", "close", "declare", "load",

        // Transact-SQL control of flow and session statements.
        "print", "use", "open", "throw", "raiserror", "waitfor", "if", "while", "begin", "end", "return", "break", "continue", "goto", "revert",
    };

    public ScriptVariables Variables { get; } = variables ?? new ScriptVariables();

    /// <summary>The session statements run on: the runner's own, or the one of the script's last ":connect".</summary>
    private IDbSession _session = session;

    /// <summary>The runner's own session, which every run starts on.</summary>
    private readonly IDbSession _own = session;

    /// <summary>The dialect scripts are split and expanded in (a console changes it with sqlcmd mode or the session's SQL mode).</summary>
    public SqlDialect Dialect { get; set; } = dialect;

    /// <summary>Parameter values given earlier in this runner's life, offered again on the next prompt.</summary>
    public Dictionary<string, object?> RememberedParameters { get; } = new(StringComparer.Ordinal);

    private string _directory = Environment.CurrentDirectory;

    /// <summary>The error policy in force (sqlcmd's ":on error" changes it while the script runs).</summary>
    private ErrorPolicy _onError;

    /// <summary>Where sqlcmd's ":out file" sends result sets; null shows them.</summary>
    private TextFileCapture? _out;

    /// <summary>Where sqlcmd's ":error file" writes errors too; null when not redirected.</summary>
    private string? _errorFile;

    public async IAsyncEnumerable<ScriptEvent> RunAsync(string script, RunOptions options, IScriptHost host, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(host);
        var clock = Stopwatch.StartNew();
        var queue = new Queue<ScriptStatement>(options.SingleBatch
            ? [new ScriptStatement(script.Trim(), script.Length - script.TrimStart().Length, script.TrimEnd().Length)]
            : Repeated(ScriptSplitter.Split(script, Dialect, options.Split)));
        _directory = options.BaseDirectory ?? Environment.CurrentDirectory;
        _onError = options.OnError;
        (_out, _errorFile) = (null, null);
        _session = _own;
        if (options.BlockScripts && queue.Count > 1)
        {
            yield return new ScriptMessage("Scripts may not run on this connection: run one statement at a time.");
            yield return new ScriptFinished(0, 0, queue.Count, clock.Elapsed, true);
            yield break;
        }

        int index = 0, executed = 0, failed = 0, blocked = 0;
        var stopped = false;
        while (queue.Count > 0 && !stopped)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statement = queue.Dequeue();
            if (statement.IsClientCommand)
            {
                var outcome = await ClientCommandAsync(statement, options, host, queue, cancellationToken).ConfigureAwait(false);
                if (outcome.Message is not null)
                {
                    yield return new ScriptMessage(outcome.Message);
                }

                stopped = outcome.Stop;
                continue;
            }

            var sql = Variables.Expand(statement.Text, Dialect);
            var info = StatementAnalyzer.Analyze(sql, Dialect);
            var refusal = await GuardAsync(statement with { Text = sql }, info, options, host, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                blocked++;
                Record(sql, TimeSpan.Zero, 0, RunStatus.Blocked, refusal, options, info);
                yield return new StatementFinished(index++, RunStatus.Blocked, TimeSpan.Zero, 0, new ServerMessage(MessageSeverity.Warning, refusal)) { Statement = statement };
                stopped = _onError != ErrorPolicy.Continue;
                continue;
            }

            var markers = Parameters.Find(sql, Dialect, options.Parameters);
            var execution = options.Execution;
            if (markers.Count > 0)
            {
                var values = await host.AskParametersAsync(statement, Parameters.Names(markers), cancellationToken).ConfigureAwait(false);
                if (values is null)
                {
                    yield return new ScriptMessage("Cancelled at the parameter prompt.");
                    stopped = true;
                    break;
                }

                foreach (var (name, value) in values)
                {
                    RememberedParameters[name] = value;
                }

                var (bound, parameters) = Parameters.Bind(sql, markers, values, Dialect.ParameterPlaceholder);
                sql = bound;
                execution = execution with { Parameters = parameters };
            }

            var attempt = true;
            while (attempt)
            {
                attempt = false;
                var current = index;
                yield return new StatementStarted(current, statement, sql);
                var started = Stopwatch.StartNew();
                long rows = 0;
                RequestCompleted? done = null;
                var capture = options.Commands?.Capture(sql) ?? (IResultCapture?)_out;
                var capturing = false;
                await foreach (var e in _session.ExecuteAsync(sql, capture is null ? execution : execution with { MaxRows = 0 }, cancellationToken).ConfigureAwait(false))
                {
                    rows += e switch
                    {
                        RowsChunk chunk => chunk.Rows.Count,
                        RowsAffected affected => affected.Count,
                        _ => 0,
                    };
                    done = e as RequestCompleted ?? done;
                    switch (e)
                    {
                        // An export in progress takes the rows instead of the results.
                        case ResultSetStarted set when capture is not null:
                            capture.Start(set.Columns);
                            capturing = true;
                            break;
                        case RowsChunk chunk when capturing:
                            capture!.Add(chunk.Rows);
                            break;
                        case ResultSetCompleted when capturing:
                            capturing = false;
                            yield return new ScriptMessage(await capture!.FinishAsync(cancellationToken).ConfigureAwait(false));
                            break;
                        default:
                            yield return new StatementOutput(current, e);
                            break;
                    }
                }

                if (capturing)
                {
                    yield return new ScriptMessage(await capture!.FinishAsync(cancellationToken).ConfigureAwait(false));
                }

                var status = done!.Cancelled ? RunStatus.Cancelled : done.Error is null ? RunStatus.Succeeded : RunStatus.Failed;
                Record(sql, started.Elapsed, rows, status, done.Error?.Text, options, info);
                yield return new StatementFinished(current, status, started.Elapsed, rows, done.Error) { Statement = statement };
                index++;
                executed++;
                if (status == RunStatus.Succeeded)
                {
                    if (options.CommitMode == ScriptCommitMode.CommitEachStatement && _session.TransactionStatus == TransactionStatus.Active)
                    {
                        await _session.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                failed++;
                if (_errorFile is not null && done.Error is { } error)
                {
                    await File.AppendAllTextAsync(_errorFile, error.Text + Environment.NewLine, cancellationToken).ConfigureAwait(false);
                }

                if (status == RunStatus.Cancelled)
                {
                    stopped = true;
                    break;
                }

                var decision = _onError switch
                {
                    ErrorPolicy.Continue => ErrorDecision.Continue,
                    ErrorPolicy.Stop => ErrorDecision.Stop,
                    _ => await host.DecideOnErrorAsync(statement, done.Error!, cancellationToken).ConfigureAwait(false),
                };
                if (decision == ErrorDecision.Retry)
                {
                    failed--;
                    executed--;
                    attempt = true;
                }

                stopped = decision == ErrorDecision.Stop;
            }
        }

        if (options.CommitMode == ScriptCommitMode.CommitAtEnd && _session.TransactionStatus != TransactionStatus.Idle)
        {
            if (failed == 0 && blocked == 0 && !stopped)
            {
                await _session.CommitAsync(cancellationToken).ConfigureAwait(false);
                yield return new ScriptMessage("Committed.");
            }
            else
            {
                await _session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                yield return new ScriptMessage("Rolled back because the script did not finish cleanly.");
            }
        }

        yield return new ScriptFinished(executed, failed, blocked, clock.Elapsed, stopped);
    }

    /// <summary>Statements production protection refuses: they change or remove existing rows.</summary>
    private static readonly HashSet<string> ProtectedVerbs = new(StringComparer.OrdinalIgnoreCase) { "update", "delete", "merge", "truncate" };

    /// <summary>Returns why the statement may not run, or null when it may.</summary>
    private static async Task<string?> GuardAsync(ScriptStatement statement, StatementInfo info, RunOptions options, IScriptHost host, CancellationToken cancellationToken)
    {
        if (options.BlockStructureChanges && info.Kind == StatementKind.Structure)
        {
            return "Structure changes are not allowed on this connection.";
        }

        // The analyzer gives every statement of kind Other its verb.
        var changes = info.Modifies || (info.Kind == StatementKind.Other && !HarmlessOther.Contains(info.Verb!));
        switch (options.Permission?.Invoke(info))
        {
            case PermissionAction.Deny:
                return $"The execution permissions do not allow {ExecutionPermissions.VerbOf(info)} on this connection.";
            case PermissionAction.Confirm when !await host.ConfirmAsync(new ConfirmationRequest(statement, info, $"The execution permissions ask before {ExecutionPermissions.VerbOf(info)} runs."), cancellationToken).ConfigureAwait(false):
                return "Not run: the confirmation was declined.";
        }

        if (options.SafeMode == SafeModeLevel.ReadOnly && changes)
        {
            return "The connection is read-only: statements that change data or structure are not run.";
        }

        if (options.SafeMode == SafeModeLevel.ProtectData && ProtectedVerbs.Contains(info.Verb ?? string.Empty))
        {
            return $"Production protection: {info.Verb!.ToUpperInvariant()} is not run on this connection.";
        }

        string? reason = null;
        if (options.SafeMode is SafeModeLevel.ConfirmChanges or SafeModeLevel.ProtectData && changes)
        {
            reason = info.IsDangerous ? Describe(info) : "This statement changes data or structure.";
        }
        else if (options.SafeMode == SafeModeLevel.ConfirmDestructive && info.IsDangerous)
        {
            reason = Describe(info);
        }
        else if (options.WarnUnsafeChanges && info.Dangers.Any(d => d is Danger.NoWhere or Danger.AlwaysTrueWhere))
        {
            reason = Describe(info);
        }

        return reason is null || await host.ConfirmAsync(new ConfirmationRequest(statement, info, reason), cancellationToken).ConfigureAwait(false)
            ? null
            : "Not run: the confirmation was declined.";
    }

    private static string Describe(StatementInfo info) => info.Dangers[0] switch
    {
        Danger.NoWhere => $"{info.Verb!.ToUpperInvariant()} without WHERE changes every row of {info.Target}.",
        Danger.AlwaysTrueWhere => $"The WHERE clause is always true: {info.Verb!.ToUpperInvariant()} changes every row of {info.Target}.",
        Danger.Drop => "DROP removes the object and its data.",
        Danger.Truncate => $"TRUNCATE removes every row of {info.Target}.",
        Danger.AlterDatabase => $"ALTER DATABASE changes the whole database {info.Target}.",
        Danger.Shutdown => "SHUTDOWN stops the server.",
        Danger.AlterDrop => "ALTER … DROP removes part of the object and its data.",
        _ => $"KILL ends session {info.Target} and rolls its work back.",
    };

    private sealed record CommandOutcome(string? Message, bool Stop);

    private async Task<CommandOutcome> ClientCommandAsync(ScriptStatement statement, RunOptions options, IScriptHost host, Queue<ScriptStatement> queue, CancellationToken cancellationToken)
    {
        switch (statement.ClientCommand)
        {
            case "set":
                if (!statement.Arguments.Contains('=', StringComparison.Ordinal) && statement.Arguments.Split(' ', 2) is [var name, var value])
                {
                    // psql spells it "\set name value".
                    Variables[name] = value.Trim();
                }
                else if (statement.Arguments.IndexOf('=', StringComparison.Ordinal) > 0)
                {
                    Variables.Set(statement.Arguments);
                }
                else
                {
                    return new CommandOutcome(
                        $"set: a variable needs a name and a value, as \"@set name = value\" or \"\\set name value\"; got \"{statement.Arguments.Trim()}\".", _onError != ErrorPolicy.Continue);
                }

                return new CommandOutcome(null, false);
            case "echo":
                return new CommandOutcome(Variables.Expand(statement.Arguments, Dialect), false);
            case "include" or "i":
                return await IncludeAsync("@" + statement.ClientCommand, statement.Arguments.Trim('\'', '"'), options, queue, cancellationToken).ConfigureAwait(false);
            case "r" or "setvar" or "on error" or "out" or "error" or "connect" or "exit" or "quit" or "listvar" or "!!" when Dialect.SqlCmdCommands:
                return await SqlCmdAsync(statement, options, host, queue, cancellationToken).ConfigureAwait(false);
            case "run":
                // @run file [name=value …]: the values become variables, then the file runs like @include.
                var words = Words(statement.Arguments);
                if (words.Count == 0)
                {
                    return new CommandOutcome("@run: no file given.", _onError != ErrorPolicy.Continue);
                }

                foreach (var assignment in words.Skip(1))
                {
                    Variables.Set(assignment);
                }

                return await IncludeAsync("@run", words[0], options, queue, cancellationToken).ConfigureAwait(false);
            case "cd":
                var folder = Path.GetFullPath(Path.Combine(_directory, statement.Arguments.Trim().Trim('\'', '"')));
                if (!Directory.Exists(folder))
                {
                    return new CommandOutcome($"@cd: {folder} not found.", _onError != ErrorPolicy.Continue);
                }

                _directory = folder;
                return new CommandOutcome($"Folder: {folder}", false);
            case "pause":
                return new CommandOutcome(null, !await host.PauseAsync(statement.Arguments, cancellationToken).ConfigureAwait(false));
            case "accept":
                var parts = statement.Arguments.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                var answer = await host.AcceptAsync(parts[0], parts.Length > 1 ? parts[1].Trim('\'', '"') : parts[0], cancellationToken).ConfigureAwait(false);
                if (answer is null)
                {
                    return new CommandOutcome("Cancelled at @accept.", true);
                }

                Variables[parts[0]] = answer;
                return new CommandOutcome(null, false);
            case { } command when options.Commands is { } commands && commands.Handles(command):
                var result = await commands.RunAsync(command, Variables.Expand(statement.Arguments, Dialect), new ClientCommandContext(_session, Dialect, _directory, source), cancellationToken).ConfigureAwait(false);
                return new CommandOutcome(result.Message, result.Failed && _onError != ErrorPolicy.Continue);
            default:
                return new CommandOutcome($"Unknown client command {(statement.Text.StartsWith(':') ? ":" : "@")}{statement.ClientCommand}; skipped.", false);
        }
    }

    /// <summary>
    /// sqlcmd commands: :setvar name [value] (no value removes the variable), :r file (runs it next), :on error exit |
    /// ignore, :out file | stdout (result sets go to the file as tab-separated text), :error file | stdout (errors are
    /// written there too), :listvar, :exit and :quit (stop), :connect (the batches after it run on the session the host
    /// opens there; the script stops when the host cannot) and !! command (an operating system command, after the user agrees).
    /// </summary>
    private async Task<CommandOutcome> SqlCmdAsync(ScriptStatement statement, RunOptions options, IScriptHost host, Queue<ScriptStatement> queue, CancellationToken cancellationToken)
    {
        var arguments = Variables.Expand(statement.Arguments, Dialect);
        var words = Words(arguments);
        switch (statement.ClientCommand)
        {
            case "setvar":
                if (words.Count == 0)
                {
                    return new CommandOutcome(":setvar: no variable name given.", _onError != ErrorPolicy.Continue);
                }

                Variables[words[0]] = words.Count > 1 ? string.Join(' ', words.Skip(1)) : null;
                return new CommandOutcome(null, false);
            case "r":
                return await IncludeAsync(":r", arguments.Trim().Trim('\'', '"'), options, queue, cancellationToken).ConfigureAwait(false);
            case "on error":
                _onError = arguments.Trim().ToLowerInvariant() switch
                {
                    "exit" => ErrorPolicy.Stop,
                    "ignore" => ErrorPolicy.Continue,
                    _ => _onError,
                };
                return new CommandOutcome($"On error: {(_onError == ErrorPolicy.Continue ? "ignore" : "exit")}.", false);
            case "out":
                _out = Redirected(words) is { } file ? new TextFileCapture(file) : null;
                return new CommandOutcome(_out is null ? "Results: shown here." : $"Results: written to {_out.Path}.", false);
            case "error":
                _errorFile = Redirected(words);
                return new CommandOutcome(_errorFile is null ? "Errors: shown here." : $"Errors: also written to {_errorFile}.", false);
            case "listvar":
                return new CommandOutcome(string.Join('\n', Variables.All.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => $"{v.Key} = \"{v.Value}\"")), false);
            case "connect":
                if (await host.ConnectAsync(arguments.Trim(), cancellationToken).ConfigureAwait(false) is not { } connected)
                {
                    return new CommandOutcome($":connect {arguments}: the script stops here; open a console on that server to run the rest.", true);
                }

                _session = connected;
                return new CommandOutcome($"Connected to {words.FirstOrDefault()}: the batches after :connect run there.", false);
            case "!!":
                return await ShellAsync(statement, arguments, host, cancellationToken).ConfigureAwait(false);
            default:
                return new CommandOutcome($"Stopped at :{statement.ClientCommand}.", true);
        }
    }

    /// <summary>The file of ":out file" / ":error file" (relative to the script's folder); null for stdout and stderr.</summary>
    private string? Redirected(List<string> words) =>
        words.Count == 0 || words[0].Equals("stdout", StringComparison.OrdinalIgnoreCase) || words[0].Equals("stderr", StringComparison.OrdinalIgnoreCase)
            ? null
            : Path.GetFullPath(Path.Combine(_directory, words[0]));

    /// <summary>"!! command": runs it in the system shell once the user agrees, and shows what it printed.</summary>
    private static async Task<CommandOutcome> ShellAsync(ScriptStatement statement, string command, IScriptHost host, CancellationToken cancellationToken)
    {
        var request = new ConfirmationRequest(statement, new StatementInfo(StatementKind.Other, "!!"), $"The script runs the operating system command: {command}");
        if (!await host.ConfirmAsync(request, cancellationToken).ConfigureAwait(false))
        {
            return new CommandOutcome("Not run: the confirmation was declined.", false);
        }

        var start = Shell(command);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var text = ((await output.ConfigureAwait(false)) + (await errors.ConfigureAwait(false))).TrimEnd();
        return new CommandOutcome(process.ExitCode == 0 ? text : $"{text}\n(exit code {process.ExitCode})".TrimStart(), false);
    }

    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage(Justification = "Each arm runs only on its own OS; the tests run the Unix shell.")]
    private static ProcessStartInfo Shell(string command)
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", command } } : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
        return start;
    }

    /// <summary>Each batch as many times as its separator's count says ("GO 3").</summary>
    private static IEnumerable<ScriptStatement> Repeated(IEnumerable<ScriptStatement> statements) =>
        statements.SelectMany(s => Enumerable.Repeat(s, Math.Max(1, s.Repeat)));

    /// <summary>Queues the statements of a file to run next, before the rest of the script.</summary>
    private async Task<CommandOutcome> IncludeAsync(string command, string file, RunOptions options, Queue<ScriptStatement> queue, CancellationToken cancellationToken)
    {
        var path = Path.Combine(_directory, file);
        if (!File.Exists(path))
        {
            return new CommandOutcome($"{command}: {path} not found.", _onError != ErrorPolicy.Continue);
        }

        var included = Repeated(ScriptSplitter.Split(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), Dialect, options.Split)).ToList();
        var rest = queue.ToList();
        queue.Clear();
        foreach (var item in included.Concat(rest))
        {
            queue.Enqueue(item);
        }

        return new CommandOutcome($"Including {path} ({included.Count} statements).", false);
    }

    /// <summary>Splits arguments at spaces, keeping quoted parts ('a b' or "a b") together without their quotes.</summary>
    internal static List<string> Words(string arguments)
    {
        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        char? quote = null;
        foreach (var c in arguments)
        {
            if (quote is null && c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == quote)
            {
                quote = null;
            }
            else if (quote is null && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    words.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            words.Add(current.ToString());
        }

        return words;
    }

    private void Record(string sql, TimeSpan duration, long rows, RunStatus status, string? error, RunOptions options, StatementInfo info)
    {
        Remember(sql, duration, rows, status, error, options);
        if (status == RunStatus.Succeeded && info.Modifies && history is not null)
        {
            // Data and structure changes also go to the tamper-evident audit log.
            history.Audit(options.Actor, info.Kind == StatementKind.Structure ? "ddl" : "dml", source?.Name ?? _session.CurrentDatabase, sql);
        }
    }

    private void Remember(string sql, TimeSpan duration, long rows, RunStatus status, string? error, RunOptions options) => history?.Add(new HistoryEntry
    {
        DataSourceId = source?.Id,
        DataSourceName = source?.Name,
        Database = _session.CurrentDatabase,
        Schema = _session.CurrentSchema,
        Sql = sql,
        Duration = duration,
        Rows = rows,
        Status = status,
        Error = error,
        Origin = options.Origin,
    });
}

/// <summary>sqlcmd's ":out file": result sets appended to a text file, a header line and tab-separated values per row.</summary>
internal sealed class TextFileCapture(string path) : IResultCapture
{
    private readonly System.Text.StringBuilder _text = new();
    private int _rows;

    public string Path { get; } = path;

    public void Start(IReadOnlyList<ColumnInfo> columns)
    {
        _rows = 0;
        _text.AppendJoin('\t', columns.Select(c => c.Name)).Append(Environment.NewLine);
    }

    public void Add(IReadOnlyList<object?[]> rows)
    {
        foreach (var row in rows)
        {
            _text.AppendJoin('\t', row.Select(v => v is null or DBNull ? "NULL" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture))).Append(Environment.NewLine);
            _rows++;
        }
    }

    public async Task<string> FinishAsync(CancellationToken cancellationToken)
    {
        await File.AppendAllTextAsync(Path, _text.Append(Environment.NewLine).ToString(), cancellationToken).ConfigureAwait(false);
        _text.Clear();
        return $"{_rows} rows written to {Path}.";
    }
}
