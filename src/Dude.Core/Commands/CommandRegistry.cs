namespace Dude.Core.Commands;

/// <summary>An action the user can invoke from menus, toolbars, shortcuts, the command palette or Find Action.</summary>
/// <param name="Id">Stable id, e.g. "view.commandPalette". Used for shortcuts, quick lists and settings.</param>
/// <param name="Title">Localized display title.</param>
/// <param name="Category">Localized group shown next to the title (e.g. "View").</param>
/// <param name="Execute">What the command does.</param>
public sealed record CommandDefinition(string Id, string Title, string Category, Action Execute)
{
    /// <summary>Extra words that help search (synonyms, English names in localized builds).</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>Returns false when the command cannot run right now (it is shown disabled).</summary>
    public Func<bool> CanExecute { get; init; } = static () => true;

    /// <summary>Commands for preview features are hidden unless preview features are on.</summary>
    public bool IsPreview { get; init; }
}

/// <summary>All registered commands. One registry per application.</summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, CommandDefinition> _commands = new(StringComparer.Ordinal);

    /// <summary>Raised after a command runs, with its id (used by the presentation overlay and history).</summary>
    public event EventHandler<CommandDefinition>? Executed;

    public IReadOnlyCollection<CommandDefinition> All => _commands.Values;

    public void Register(CommandDefinition command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!_commands.TryAdd(command.Id, command))
        {
            throw new InvalidOperationException($"Command '{command.Id}' is already registered.");
        }
    }

    /// <summary>Removes a command (used for user-defined commands such as quick lists). Returns whether it existed.</summary>
    public bool Unregister(string id) => _commands.Remove(id);

    public CommandDefinition? Find(string id) => _commands.GetValueOrDefault(id);

    /// <summary>Runs the command when it exists and can execute. Returns whether it ran.</summary>
    public bool TryExecute(string id)
    {
        if (Find(id) is not { } command || !command.CanExecute())
        {
            return false;
        }

        command.Execute();
        Executed?.Invoke(this, command);
        return true;
    }
}
