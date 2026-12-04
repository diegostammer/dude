namespace Dude.Core.Connections;

/// <summary>
/// The shell commands the user confirmed once (password commands, connection hooks, tunnel commands), kept in an
/// editable text file: one command per line, exactly as it runs (after ${variables} are filled in); lines starting
/// with # are comments.
/// </summary>
public sealed class TrustedCommands(string file)
{
    private readonly Lock _gate = new();

    public string File { get; } = file;

    /// <summary>The trusted commands, in file order.</summary>
    public IReadOnlyList<string> All
    {
        get
        {
            lock (_gate)
            {
                return Parse(Text);
            }
        }
    }

    /// <summary>The file's text (empty when there is no file).</summary>
    public string Text
    {
        get => System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File) : string.Empty;
        set
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
                System.IO.File.WriteAllText(File, value);
            }
        }
    }

    public bool Contains(string command) => All.Contains(command.Trim(), StringComparer.Ordinal);

    /// <summary>Trusts <paramref name="command"/> from now on.</summary>
    public void Add(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        lock (_gate)
        {
            if (!Parse(Text).Contains(command.Trim(), StringComparer.Ordinal))
            {
                var text = Text;
                Text = text + (text.Length == 0 || text.EndsWith('\n') ? string.Empty : Environment.NewLine) + command.Trim() + Environment.NewLine;
            }
        }
    }

    /// <summary>Stops trusting <paramref name="command"/>.</summary>
    public void Remove(string command)
    {
        lock (_gate)
        {
            Text = string.Join(Environment.NewLine, Parse(Text, keepComments: true).Where(l => l != command.Trim())) + Environment.NewLine;
        }
    }

    private static List<string> Parse(string text, bool keepComments = false) =>
        [.. text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && (keepComments || !l.StartsWith('#')))];
}

/// <summary>
/// Runs shell commands only once they are trusted: a command not in <see cref="TrustedCommands"/> is shown to the user
/// first; confirmed, it runs and is remembered, refused, it does not run. Off (<paramref name="enabled"/> false), every
/// command runs as before.
/// </summary>
public sealed class TrustingCommandRunner(
    ICommandRunner inner,
    TrustedCommands trusted,
    Func<string, CancellationToken, Task<bool>>? confirm,
    Func<bool> enabled) : ICommandRunner
{
    /// <summary>Asks for confirmation (set by the window); null refuses every untrusted command.</summary>
    public Func<string, CancellationToken, Task<bool>>? Confirm { get; set; } = confirm;

    public async Task ApproveAsync(string command, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (!enabled() || trusted.Contains(command))
        {
            return;
        }

        if (Confirm is null || !await Confirm(command.Trim(), cancellationToken).ConfigureAwait(false))
        {
            throw new ConnectionException($"The shell command was not run because it is not trusted: {command.Trim()}");
        }

        trusted.Add(command);
    }

    public async Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        await ApproveAsync(command, cancellationToken).ConfigureAwait(false);
        return await inner.RunAsync(command, timeout, cancellationToken).ConfigureAwait(false);
    }

    public IRunningCommand Start(string command, Action<string> onOutput)
    {
        // Callers approve first (ApproveAsync); a command that skipped that step still never runs untrusted.
        if (enabled() && !trusted.Contains(command))
        {
            throw new ConnectionException($"The shell command was not run because it is not trusted: {command.Trim()}");
        }

        return inner.Start(command, onOutput);
    }
}
