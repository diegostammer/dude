using System.Text.RegularExpressions;
using Dude.Sdk;
using Dude.Sdk.Backup;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;
using Dude.Sql.Scripts;

namespace Dude.Tools.Backup;

/// <summary>What a built-in restore did.</summary>
public sealed record RestoreResult(int Statements, int Errors);

/// <summary>
/// The built-in restore of a plain SQL dump: the script is split into statements and run one by one on a session,
/// optionally in one transaction (<see cref="RestoreOptions.SingleTransaction"/>) and stopping at the first error
/// (<see cref="RestoreOptions.ExitOnError"/>).
/// </summary>
public static partial class SqlScriptRestore
{
    [GeneratedRegex(@"^\s*COPY\s[^;]*\bFROM\s+stdin\b", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CopyFromStdin();

    public static async Task<RestoreResult> RunAsync(
        IDbSession session,
        string script,
        SqlDialect dialect,
        RestoreOptions options,
        IProgress<double>? progress = null,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(options);
        var say = log ?? (_ => { });
        if (CopyFromStdin().IsMatch(script))
        {
            throw new NotSupportedException("The script loads rows with COPY … FROM stdin, which only psql can run. Restore it with psql.");
        }

        var statements = ScriptSplitter.Split(script, dialect).Where(s => !s.IsClientCommand).ToList();
        var errors = 0;
        if (options.SingleTransaction)
        {
            await RunAsync(session, dialect.Name == TSqlDialect.DialectName ? "BEGIN TRANSACTION" : "BEGIN", cancellationToken).ConfigureAwait(false);
        }

        try
        {
            for (var i = 0; i < statements.Count; i++)
            {
                var statement = statements[i];
                if (await RunAsync(session, statement.Text, cancellationToken).ConfigureAwait(false) is { } error)
                {
                    errors++;
                    say($"ERROR (line {statement.Line}): {error}");
                    if (options.ExitOnError || options.SingleTransaction)
                    {
                        throw new InvalidOperationException($"Line {statement.Line}: {error}");
                    }
                }

                progress?.Report((i + 1.0) / statements.Count);
            }

            if (options.SingleTransaction)
            {
                await RunAsync(session, "COMMIT", cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (options.SingleTransaction)
        {
            await RunAsync(session, "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
            throw e.Rethrow();
        }

        say($"{statements.Count} statements, {errors} errors");
        return new RestoreResult(statements.Count, errors);
    }

    /// <summary>Runs one statement and returns its error message, or null when it succeeded.</summary>
    private static async Task<string?> RunAsync(IDbSession session, string sql, CancellationToken cancellationToken)
    {
        string? error = null;
        await foreach (var e in session.ExecuteAsync(sql, new ExecutionOptions { MaxRows = 1, SavepointOnError = false }, cancellationToken).ConfigureAwait(false))
        {
            if (e is RequestCompleted { Error: { } failure })
            {
                error = failure.Text;
            }
        }

        // A cancelled statement ends the run (the session reports it as the statement's error).
        cancellationToken.ThrowIfCancellationRequested();
        return error;
    }
}
