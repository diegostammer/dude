using System.Globalization;
using System.Text;
using System.Text.Json;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.Settings;
using Dude.Sdk.Sessions;
using Dude.Sql.Analysis;
using Dude.Sql.Scripts;

namespace Dude.App.Services;

/// <summary>
/// <c>dude run --datasource &lt;name&gt; --file script.sql [--output csv|json] [--allow-writes] [--allow-ddl]</c>:
/// runs a script without a window and prints its result sets to standard output; messages, row counts and errors go
/// to standard error. Read-only by default: a script that changes rows needs <c>--allow-writes</c>, one that changes
/// structure or permissions needs <c>--allow-ddl</c>, and either is refused before anything runs. The data source's
/// own safe mode, the administrator's policy and the trusted shell commands still apply; nothing is ever confirmed.
/// </summary>
public static class ScriptCommand
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Refused = 3;
    public const int NoConnection = 4;

    /// <summary>Runs the script; returns the process exit code.</summary>
    public static async Task<int> RunAsync(AppServices services, RunRequest request, TextReader input, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (!services.Settings.Policy.Allows(Restriction.ScriptExecution))
        {
            error.WriteLine("Your administrator's policy does not allow running scripts.");
            return Refused;
        }

        if (services.DataSources.IsLocked
            && !(services.Platform.GetEnvironmentVariable(RunRequest.PasswordVariable) is { Length: > 0 } password && services.DataSources.Unlock(password)))
        {
            error.WriteLine($"The data sources are encrypted: set {RunRequest.PasswordVariable} to their password.");
            return Usage;
        }

        if (services.DataSources.FindByName(request.DataSource) is not { } source)
        {
            error.WriteLine($"No data source named \"{request.DataSource}\".");
            return Usage;
        }

        services.Vault.TryOpen(); // saved passwords, as the window opens them at start-up (a master password vault stays locked)

        string script;
        try
        {
            script = request.File == "-" ? await input.ReadToEndAsync(cancellationToken).ConfigureAwait(false) : await File.ReadAllTextAsync(request.File, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException e)
        {
            error.WriteLine($"Cannot read {request.File}: {e.Message}");
            return Usage;
        }

        var dialect = services.Drivers.Get(source.DriverId).Dialect;
        if (Refusal(script, dialect, request) is { } refusal)
        {
            error.WriteLine(refusal);
            return Refused;
        }

        Connection connection;
        try
        {
            connection = await services.Connections.OpenAsync(source, services.DataSources, scripted: true, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (ConnectionException e)
        {
            error.WriteLine(e.Message);
            return NoConnection;
        }

        await using (connection.ConfigureAwait(false))
        {
            var safeMode = ConnectionTypes.SafeModeOf(source, services.DataSources.ConnectionTypes);
            var options = new RunOptions
            {
                OnError = ErrorPolicy.Ask, // the host answers Stop
                SafeMode = request.AllowWrites || request.AllowDdl ? safeMode : SafeModeLevel.ReadOnly,
                Permission = ExecutionPermissions.For(services.Settings.Current.Permissions, source.ConnectionType),
                BaseDirectory = request.File == "-" ? null : Path.GetDirectoryName(Path.GetFullPath(request.File)),
                Origin = "command line",
                Commands = new ToolCommands(services),
            };
            var runner = new ScriptRunner(connection.Session, dialect, history: services.History, source: source);
            var writer = request.Output == RunRequest.Json ? (ResultWriter)new JsonResults(output) : new CsvResults(output);
            ScriptFinished? finished = null;
            await foreach (var e in runner.RunAsync(script, options, new Host(error), cancellationToken).ConfigureAwait(false))
            {
                switch (e)
                {
                    case StatementOutput { Event: ResultSetStarted started }:
                        writer.Start(started.Columns);
                        break;
                    case StatementOutput { Event: RowsChunk chunk }:
                        foreach (var row in chunk.Rows)
                        {
                            writer.Row(row);
                        }

                        break;
                    case StatementOutput { Event: ResultSetCompleted }:
                        writer.End();
                        break;
                    case StatementOutput { Event: RowsAffected affected }:
                        error.WriteLine($"{affected.CommandTag ?? "OK"}: {affected.Count} row(s)");
                        break;
                    case StatementOutput { Event: MessageEvent message }:
                        error.WriteLine($"{message.Message.Severity}: {message.Message.Text}");
                        break;
                    case StatementFinished { Error: { } failure } done:
                        error.WriteLine($"{done.Status}: {failure.Text}");
                        break;
                    case ScriptMessage message:
                        error.WriteLine(message.Text);
                        break;
                    case ScriptFinished last:
                        finished = last;
                        break;
                }
            }

            writer.Finish();
            return finished is { Failed: 0, Blocked: 0, Stopped: false } ? Ok : Failed;
        }
    }

    /// <summary>Why the script may not run with the flags given (checked for every statement before any runs), or null.</summary>
    public static string? Refusal(string script, Dude.Sdk.Dialects.SqlDialect dialect, RunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var statement in ScriptSplitter.Split(script, dialect).Where(s => !s.IsClientCommand))
        {
            var info = StatementAnalyzer.Analyze(statement.Text, dialect);
            if (info.Kind == StatementKind.Structure && !request.AllowDdl)
            {
                return $"Refused: {info.Verb!.ToUpperInvariant()} changes structure or permissions; run with --allow-ddl to allow it.";
            }

            if (info.Kind == StatementKind.DataChange && !request.AllowWrites && !request.AllowDdl)
            {
                return $"Refused: {info.Verb!.ToUpperInvariant()} changes rows; run with --allow-writes to allow it.";
            }
        }

        return null;
    }

    /// <summary>A command line cannot answer questions: confirmations and prompts are refused, which stops the script.</summary>
    private sealed class Host(TextWriter error) : IScriptHost
    {
        public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
        {
            error.WriteLine($"Refused (needs confirmation): {request.Reason}");
            return Task.FromResult(false);
        }

        public Task<IReadOnlyDictionary<string, object?>?> AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken)
        {
            error.WriteLine($"The script needs parameters ({string.Join(", ", names)}), which the command line cannot ask for.");
            return Task.FromResult<IReadOnlyDictionary<string, object?>?>(null);
        }

        /// <summary>A failed statement stops the script (its error is printed as the statement finishes).</summary>
        public Task<ErrorDecision> DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken) => Task.FromResult(ErrorDecision.Stop);

        public Task<bool> PauseAsync(string message, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<string?> AcceptAsync(string name, string prompt, CancellationToken cancellationToken)
        {
            error.WriteLine($"The script asks for {name}, which the command line cannot ask for.");
            return Task.FromResult<string?>(null);
        }
    }

    private abstract class ResultWriter
    {
        public abstract void Start(IReadOnlyList<ColumnInfo> columns);

        public abstract void Row(object?[] row);

        public abstract void End();

        public abstract void Finish();
    }

    /// <summary>Each result set as CSV (RFC 4180, header first), separated by an empty line.</summary>
    private sealed class CsvResults(TextWriter output) : ResultWriter
    {
        private bool _first = true;

        public override void Start(IReadOnlyList<ColumnInfo> columns)
        {
            if (!_first)
            {
                output.WriteLine();
            }

            _first = false;
            output.WriteLine(string.Join(',', columns.Select(c => Quote(c.Name))));
        }

        public override void Row(object?[] row) => output.WriteLine(string.Join(',', row.Select(v => v is null ? string.Empty : Quote(Text(v)))));

        public override void End()
        {
        }

        public override void Finish() => output.Flush();

        private static string Quote(string text) =>
            text.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    /// <summary>A JSON array with one object per result set: its column names and its rows (arrays of values).</summary>
    private sealed class JsonResults : ResultWriter
    {
        private readonly TextWriter _output;
        private readonly MemoryStream _buffer = new();
        private bool _started;

        public JsonResults(TextWriter output)
        {
            _output = output;
            Json = new Utf8JsonWriter(_buffer);
        }

        private Utf8JsonWriter Json { get; }

        public override void Start(IReadOnlyList<ColumnInfo> columns)
        {
            Begin();
            Json.WriteStartObject();
            Json.WriteStartArray("columns");
            foreach (var column in columns)
            {
                Json.WriteStringValue(column.Name);
            }

            Json.WriteEndArray();
            Json.WriteStartArray("rows");
        }

        public override void Row(object?[] row)
        {
            Json.WriteStartArray();
            foreach (var value in row)
            {
                switch (value)
                {
                    case null:
                        Json.WriteNullValue();
                        break;
                    case bool b:
                        Json.WriteBooleanValue(b);
                        break;
                    case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                        Json.WriteRawValue(Convert.ToString(value, CultureInfo.InvariantCulture)!);
                        break;
                    default:
                        Json.WriteStringValue(Text(value));
                        break;
                }
            }

            Json.WriteEndArray();
            Flush();
        }

        public override void End()
        {
            Json.WriteEndArray();
            Json.WriteEndObject();
            Flush();
        }

        public override void Finish()
        {
            Begin();
            Json.WriteEndArray();
            Flush();
            _output.WriteLine();
            _output.Flush();
        }

        private void Begin()
        {
            if (!_started)
            {
                _started = true;
                Json.WriteStartArray();
            }
        }

        private void Flush()
        {
            Json.Flush();
            _output.Write(Encoding.UTF8.GetString(_buffer.GetBuffer(), 0, (int)_buffer.Length));
            _buffer.SetLength(0);
        }
    }

    /// <summary>A value as text: invariant numbers, ISO 8601 times, hexadecimal bytes.</summary>
    internal static string Text(object value) => value switch
    {
        DateTime time => time.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture), // ISO, as dates with a time: not the invariant culture's month first
        byte[] bytes => "\\x" + Convert.ToHexStringLower(bytes),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
