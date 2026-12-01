using Microsoft.Extensions.Logging;

namespace Dude.Core.Cli;

/// <summary>Options accepted by the <c>dude</c> executable.</summary>
public sealed record CommandLineOptions
{
    public bool Portable { get; init; }

    public string? ConfigDirectory { get; init; }

    public string? Workspace { get; init; }

    public bool NewInstance { get; init; }

    public string? Language { get; init; }

    public LogLevel? LogLevel { get; init; }

    public bool ClearCaches { get; init; }

    public bool ResetLayout { get; init; }

    public bool ShowVersion { get; init; }

    public bool ShowHelp { get; init; }

    /// <summary>Saves a PNG of the main window to this file once it has rendered, then exits (CI smoke tests).</summary>
    public string? Screenshot { get; init; }

    /// <summary>Files to open (SQL scripts, workspaces).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    public const string HelpText = """
        Usage: dude [options] [files...]

        Options:
          --portable              Keep settings, data, caches and logs next to the executable.
          --config-dir <path>     Use <path> as the root for settings, data, caches and logs.
          --workspace <path>      Open the workspace at <path>.
          --new-instance          Start a new window even if DUDE is already running.
          --lang <code>           User-interface language (en, pt-BR).
          --log-level <level>     Trace, Debug, Information, Warning, Error or Critical.
          --clear-caches          Delete cached data before starting.
          --reset-layout          Start with the default window layout.
          --screenshot <file>     Save a PNG of the main window once it has rendered, then exit.
          --version               Print the version and exit.
          -h, --help              Print this help and exit.
        """;
}

/// <summary>Result of parsing: the options, or the problems found.</summary>
public sealed record CommandLineParseResult(CommandLineOptions Options, IReadOnlyList<string> Errors)
{
    public bool Success => Errors.Count == 0;
}

public static class CommandLineParser
{
    public static CommandLineParseResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = new CommandLineOptions();
        var errors = new List<string>();
        var files = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string? Value()
            {
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    return args[++i];
                }

                errors.Add($"Option {arg} needs a value.");
                return null;
            }

            switch (arg)
            {
                case "--portable":
                    options = options with { Portable = true };
                    break;
                case "--config-dir":
                    options = options with { ConfigDirectory = Value() };
                    break;
                case "--workspace":
                    options = options with { Workspace = Value() };
                    break;
                case "--new-instance":
                    options = options with { NewInstance = true };
                    break;
                case "--lang":
                    options = options with { Language = Value() };
                    break;
                case "--log-level":
                    var level = Value();
                    if (level is not null)
                    {
                        if (Enum.TryParse<LogLevel>(level, ignoreCase: true, out var parsed) && parsed != LogLevel.None)
                        {
                            options = options with { LogLevel = parsed };
                        }
                        else
                        {
                            errors.Add($"Unknown log level '{level}'.");
                        }
                    }

                    break;
                case "--clear-caches":
                    options = options with { ClearCaches = true };
                    break;
                case "--screenshot":
                    options = options with { Screenshot = Value() };
                    break;
                case "--reset-layout":
                    options = options with { ResetLayout = true };
                    break;
                case "--version":
                    options = options with { ShowVersion = true };
                    break;
                case "-h" or "--help":
                    options = options with { ShowHelp = true };
                    break;
                default:
                    if (arg.StartsWith('-'))
                    {
                        errors.Add($"Unknown option '{arg}'.");
                    }
                    else
                    {
                        files.Add(arg);
                    }

                    break;
            }
        }

        return new CommandLineParseResult(options with { Files = files }, errors);
    }
}
