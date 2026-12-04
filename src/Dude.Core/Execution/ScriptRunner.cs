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

    /// <summary>Folder for relative @include paths.</summary>
    public string? BaseDirectory { get; init; }

    /// <summary>Recorded in the history ("console", "file", "run configuration", …).</summary>
    public string Origin { get; init; } = "console";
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
}

/// <summary>Something that happened while a script ran.</summary>
public abstract record ScriptEvent;

public sealed record StatementStarted(int Index, ScriptStatement Statement, string SentSql) : ScriptEvent;

/// <summary>An event of the statement's execution (result sets, rows, messages, …).</summary>
public sealed record StatementOutput(int Index, ExecutionEvent Event) : ScriptEvent;

public sealed record StatementFinished(int Index, RunStatus Status, TimeSpan Elapsed, long Rows, ServerMessage? Error) : ScriptEvent;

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
    };

    public ScriptVariables Variables { get; } = variables ?? new ScriptVariables();

    /// <summary>Parameter values given earlier in this runner's life, offered again on the next prompt.</summary>
    public Dictionary<string, object?> RememberedParameters { get; } = new(StringComparer.Ordinal);

    public async IAsyncEnumerable<ScriptEvent> RunAsync(string script, RunOptions options, IScriptHost host, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(host);
        var clock = Stopwatch.StartNew();
        var queue = new Queue<ScriptStatement>(ScriptSplitter.Split(script, dialect, options.Split));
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

            var sql = Variables.Expand(statement.Text, dialect);
            var info = StatementAnalyzer.Analyze(sql, dialect);
            var refusal = await GuardAsync(statement with { Text = sql }, info, options, host, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                blocked++;
                Record(sql, TimeSpan.Zero, 0, RunStatus.Blocked, refusal, options);
                yield return new StatementFinished(index++, RunStatus.Blocked, TimeSpan.Zero, 0, new ServerMessage(MessageSeverity.Warning, refusal));
                stopped = options.OnError != ErrorPolicy.Continue;
                continue;
            }

            var markers = Parameters.Find(sql, dialect, options.Parameters);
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

                var (bound, parameters) = Parameters.Bind(sql, markers, values, i => "$" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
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
                await foreach (var e in session.ExecuteAsync(sql, execution, cancellationToken).ConfigureAwait(false))
                {
                    rows += e switch
                    {
                        RowsChunk chunk => chunk.Rows.Count,
                        RowsAffected affected => affected.Count,
                        _ => 0,
                    };
                    done = e as RequestCompleted ?? done;
                    yield return new StatementOutput(current, e);
                }

                var status = done!.Cancelled ? RunStatus.Cancelled : done.Error is null ? RunStatus.Succeeded : RunStatus.Failed;
                Record(sql, started.Elapsed, rows, status, done.Error?.Text, options);
                yield return new StatementFinished(current, status, started.Elapsed, rows, done.Error);
                index++;
                executed++;
                if (status == RunStatus.Succeeded)
                {
                    if (options.CommitMode == ScriptCommitMode.CommitEachStatement && session.TransactionStatus == TransactionStatus.Active)
                    {
                        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
                    }

                    continue;
                }

                failed++;
                if (status == RunStatus.Cancelled)
                {
                    stopped = true;
                    break;
                }

                var decision = options.OnError switch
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

        if (options.CommitMode == ScriptCommitMode.CommitAtEnd && session.TransactionStatus != TransactionStatus.Idle)
        {
            if (failed == 0 && blocked == 0 && !stopped)
            {
                await session.CommitAsync(cancellationToken).ConfigureAwait(false);
                yield return new ScriptMessage("Committed.");
            }
            else
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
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
        var changes = info.Modifies || (info.Kind == StatementKind.Other && !HarmlessOther.Contains(info.Verb ?? string.Empty));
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
        _ => "ALTER … DROP removes part of the object and its data.",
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
                else
                {
                    Variables.Set(statement.Arguments);
                }

                return new CommandOutcome(null, false);
            case "echo":
                return new CommandOutcome(Variables.Expand(statement.Arguments, dialect), false);
            case "include" or "i":
                var path = Path.Combine(options.BaseDirectory ?? Environment.CurrentDirectory, statement.Arguments.Trim('\'', '"'));
                if (!File.Exists(path))
                {
                    return new CommandOutcome($"@include: {path} not found.", options.OnError != ErrorPolicy.Continue);
                }

                // The included statements run next, before the rest of this script.
                var included = ScriptSplitter.Split(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), dialect, options.Split);
                var rest = queue.ToList();
                queue.Clear();
                foreach (var item in included.Concat(rest))
                {
                    queue.Enqueue(item);
                }

                return new CommandOutcome($"Including {path} ({included.Count} statements).", false);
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
            default:
                return new CommandOutcome($"Unknown client command @{statement.ClientCommand}; skipped.", false);
        }
    }

    private void Record(string sql, TimeSpan duration, long rows, RunStatus status, string? error, RunOptions options) => history?.Add(new HistoryEntry
    {
        DataSourceId = source?.Id,
        DataSourceName = source?.Name,
        Database = session.CurrentDatabase,
        Schema = session.CurrentSchema,
        Sql = sql,
        Duration = duration,
        Rows = rows,
        Status = status,
        Error = error,
        Origin = options.Origin,
    });
}
