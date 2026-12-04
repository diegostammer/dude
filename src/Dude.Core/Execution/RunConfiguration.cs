namespace Dude.Core.Execution;

/// <summary>
/// A saved way to run SQL: a script file or inline SQL on a data source (and schema), with before-launch tasks
/// (an external command, other configurations, disconnecting the data source) and an optional file the output is
/// saved to. A compound configuration has members instead and runs them one after another.
/// </summary>
public sealed class RunConfiguration
{
    public string Name { get; set; } = string.Empty;

    public Guid? DataSourceId { get; set; }

    public string? Schema { get; set; }

    /// <summary>A script file to run; when empty, <see cref="Sql"/> runs.</summary>
    public string? ScriptFile { get; set; }

    public string? Sql { get; set; }

    /// <summary>A command line run (and waited for) before the configuration starts.</summary>
    public string? BeforeCommand { get; set; }

    /// <summary>Configurations run before this one, by name.</summary>
    public List<string> Before { get; set; } = [];

    /// <summary>Close every session of the data source before running.</summary>
    public bool DisconnectFirst { get; set; }

    /// <summary>A file the run's output is written to.</summary>
    public string? OutputFile { get; set; }

    /// <summary>The configurations a compound configuration runs, by name.</summary>
    public List<string> Members { get; set; } = [];

    public bool IsCompound => Members.Count > 0;

    /// <summary>The SQL the configuration runs: the script file's text or the inline SQL.</summary>
    public string Script() => !string.IsNullOrWhiteSpace(ScriptFile) ? File.ReadAllText(ScriptFile) : Sql ?? string.Empty;

    /// <summary>
    /// The configurations to run, in order, for <paramref name="name"/>: each one's before-launch configurations
    /// first, compound members expanded. Unknown names and cycles are skipped; a configuration runs once.
    /// </summary>
    public static IReadOnlyList<RunConfiguration> Plan(string name, IReadOnlyList<RunConfiguration> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        var plan = new List<RunConfiguration>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string n)
        {
            if (all.FirstOrDefault(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase)) is not { } config || !visiting.Add(config.Name))
            {
                return;
            }

            foreach (var before in config.Before)
            {
                Visit(before);
            }

            if (config.IsCompound)
            {
                foreach (var member in config.Members)
                {
                    Visit(member);
                }
            }
            else if (!plan.Contains(config))
            {
                plan.Add(config);
            }
        }

        Visit(name);
        return plan;
    }
}
