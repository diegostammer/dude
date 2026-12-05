using Dude.Core.Platform;
using Dude.Core.Secrets;

namespace Dude.Core.Connections;

/// <summary>What a password prompt shows.</summary>
public sealed record PasswordRequest(DataSource Source, string? User, string Purpose)
{
    /// <summary>False when the administrator's policy forbids saving passwords.</summary>
    public bool SavingAllowed { get; init; } = true;

    /// <summary>The user may tick "save password" (the data source keeps passwords, and the policy allows it).</summary>
    public bool CanSave => SavingAllowed && Source.PasswordStorage != PasswordStorage.Never;
}

/// <summary>What the user typed in a password prompt; null cancels.</summary>
public sealed record PasswordAnswer(string Password, bool Save);

/// <summary>A connection could not be prepared or opened; the message is shown to the user as is.</summary>
public sealed class ConnectionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Finds the password of a data source from its configured source, prompting when needed.</summary>
public sealed class CredentialResolver(
    ISecretStore saved,
    ISecretStore session,
    IPlatform platform,
    ICommandRunner commands,
    Func<PasswordRequest, CancellationToken, Task<PasswordAnswer?>>? prompt = null,
    Cloud.CloudTokens? cloud = null)
{
    /// <summary>Seconds a password command may run.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether passwords may be saved (the administrator's policy); off, typed passwords are kept until restart at most.</summary>
    public Func<bool> SavingAllowed { get; init; } = () => true;

    /// <summary>Reads passwords kept in secret managers (<see cref="PasswordSource.SecretManager"/>).</summary>
    public SecretManagers SecretManagers { get; init; } = new(commands, platform);

    /// <summary>
    /// Resolves the password for <paramref name="source"/> (or for a shared credential profile's source).
    /// Returns null for "no password". Throws <see cref="ConnectionException"/> when the user cancels or a command fails.
    /// </summary>
    /// <param name="beforeAsking">Runs before the user is asked for a password (a check that the server can be reached, so nobody types a password for a server that is not there).</param>
    public async Task<string?> ResolveAsync(DataSource source, PasswordSource how, string? user, ConnectionVariables variables, CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? beforeAsking = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(variables);
        _beforeAsking.Value = beforeAsking;
        switch (how)
        {
            case PasswordSource.None:
                return null;
            case PasswordSource.Environment:
                var name = source.PasswordCommand ?? throw new ConnectionException($"{source.Name}: no environment variable is set for the password.");
                return platform.GetEnvironmentVariable(name) ?? throw new ConnectionException($"{source.Name}: the environment variable {name} is not set.");
            case PasswordSource.Command:
                return await FromCommandAsync(source, variables, cancellationToken).ConfigureAwait(false);
            case PasswordSource.PgPass:
                var file = PgPass.Load(PgPass.DefaultPath(platform));
                var host = source.Transport == Sdk.Connections.Transport.Socket ? source.SocketPath ?? "localhost" : source.Host;
                return file?.Find(host, source.Port ?? 5432, source.Database ?? user ?? string.Empty, user ?? string.Empty)
                    ?? await AskAsync(source, user, "pgpass has no matching line", cancellationToken).ConfigureAwait(false);
            case PasswordSource.SecretManager:
                return await SecretManagers.GetAsync(source.Secret, cancellationToken).ConfigureAwait(false);
            case PasswordSource.Prompt:
                return await AskAsync(source, user, "connect", cancellationToken).ConfigureAwait(false);
            case PasswordSource.AwsIam or PasswordSource.AzureEntra or PasswordSource.GoogleCloud:
                return await (cloud ?? throw new ConnectionException($"{source.Name}: cloud sign-in is not available here.")).TokenAsync(
                    source, how, user, saved.Get, (purpose, token) => AskCodeAsync(source, user, purpose, token), cancellationToken).ConfigureAwait(false);
            default:
                var store = source.PasswordStorage == PasswordStorage.UntilRestart ? session : saved;
                return (source.PasswordStorage == PasswordStorage.Never ? null : store.Get(source.SecretKey))
                    ?? await AskAsync(source, user, "connect", cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Saves (or forgets) the password per the data source's storage policy.</summary>
    public void Remember(DataSource source, string? password)
    {
        ArgumentNullException.ThrowIfNull(source);
        var store = source.PasswordStorage switch
        {
            PasswordStorage.Forever => saved,
            PasswordStorage.UntilRestart => session,
            _ => null,
        };
        if (store is null)
        {
            return;
        }

        if (password is null)
        {
            store.Delete(source.SecretKey);
        }
        else
        {
            store.Set(source.SecretKey, password);
        }
    }

    /// <summary>Forgets passwords kept until restart (used when the vault is locked).</summary>
    public void ForgetSessionPasswords()
    {
        foreach (var key in session.Keys.ToList())
        {
            session.Delete(key);
        }
    }

    private async Task<string> FromCommandAsync(DataSource source, ConnectionVariables variables, CancellationToken cancellationToken)
    {
        var command = variables.Expand(source.PasswordCommand);
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ConnectionException($"{source.Name}: the password command is empty.");
        }

        CommandResult result;
        try
        {
            result = await commands.RunAsync(command, CommandTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new ConnectionException($"{source.Name}: the password command timed out.", e);
        }

        if (!result.Succeeded)
        {
            throw new ConnectionException($"{source.Name}: the password command failed (exit code {result.ExitCode}). {result.Error}".TrimEnd());
        }

        // The first line is the password; tools often print a trailing newline or notes after it.
        return result.Output.Split('\n')[0].TrimEnd('\r');
    }

    /// <summary>Asks for a one-time code (never saved); null when cancelled.</summary>
    private async Task<string?> AskCodeAsync(DataSource source, string? user, string purpose, CancellationToken cancellationToken) =>
        prompt is null ? null : (await prompt(new PasswordRequest(source with { PasswordStorage = PasswordStorage.Never }, user, purpose), cancellationToken).ConfigureAwait(false))?.Password;

    private readonly AsyncLocal<Func<CancellationToken, Task>?> _beforeAsking = new();

    private async Task<string> AskAsync(DataSource source, string? user, string purpose, CancellationToken cancellationToken)
    {
        if (prompt is null)
        {
            throw new ConnectionException($"{source.Name}: a password is required.");
        }

        if (_beforeAsking.Value is { } check)
        {
            await check(cancellationToken).ConfigureAwait(false);
        }

        var answer = await prompt(new PasswordRequest(source, user, purpose) { SavingAllowed = SavingAllowed() }, cancellationToken).ConfigureAwait(false)
            ?? throw new ConnectionException($"{source.Name}: connection cancelled.");
        if (answer.Save)
        {
            Remember(source, answer.Password);
        }
        else if (source.PasswordStorage == PasswordStorage.UntilRestart)
        {
            session.Set(source.SecretKey, answer.Password);
        }

        return answer.Password;
    }
}
