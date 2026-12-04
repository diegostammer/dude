using Microsoft.Extensions.Logging;

namespace Dude.Core.Cli;

/// <summary>What <c>dude run</c> runs: a script file ("-" reads standard input) on a data source.</summary>
public sealed record RunRequest(string DataSource, string File)
{
    public const string Csv = "csv";
    public const string Json = "json";

    /// <summary>Environment variable with the password of encrypted data sources.</summary>
    public const string PasswordVariable = "DUDE_DATA_SOURCES_PASSWORD";

    /// <summary>"csv" or "json".</summary>
    public string Output { get; init; } = Csv;

    /// <summary>Statements that change rows may run.</summary>
    public bool AllowWrites { get; init; }

    /// <summary>Statements that change structure or permissions may run (and rows too).</summary>
    public bool AllowDdl { get; init; }
}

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

    /// <summary>"list" or "apply" for <c>dude datasources …</c>: manage data sources without opening a window.</summary>
    public string? DataSourcesCommand { get; init; }

    /// <summary><c>dude run …</c>: run a script without opening a window.</summary>
    public RunRequest? Run { get; init; }

    /// <summary>Files to open (SQL scripts, workspaces).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    public const string HelpText = """
        Usage: dude [options] [files...]
               dude datasources list|apply [options]
               dude run --datasource <name> --file <script.sql|-> [--output csv|json] [--allow-writes] [--allow-ddl] [options]

        Data sources:
          datasources list        Print the data sources as JSON.
          datasources apply       Read a JSON array of create, modify and delete actions from standard input.

        Scripts:
          run                     Run a script on a data source and print its results (read-only unless allowed).
          --datasource <name>     The data source (its name or folder/name).
          --file <path>           The script; - reads it from standard input.
          --output csv|json       How result sets are printed (csv).
          --allow-writes          Allow statements that change rows.
          --allow-ddl             Also allow statements that change structure or permissions.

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
        var start = 0;
        var run = args.Count > 0 && args[0] == "run";
        string? dataSource = null, file = null, output = null;
        bool allowWrites = false, allowDdl = false;
        if (run)
        {
            start = 1;
        }
        else if (args.Count > 0 && args[0] == "datasources")
        {
            start = 2;
            if (args.Count > 1 && args[1] is DataSourceCommands.List or DataSourceCommands.Apply)
            {
                options = options with { DataSourcesCommand = args[1] };
            }
            else
            {
                errors.Add("Use \"dude datasources list\" or \"dude datasources apply\".");
            }
        }

        for (var i = start; i < args.Count; i++)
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
                case "--datasource" when run:
                    dataSource = Value();
                    break;
                case "--file" when run:
                    file = Value(); // "-" reads standard input
                    break;
                case "--output" when run:
                    output = Value();
                    break;
                case "--allow-writes" when run:
                    allowWrites = true;
                    break;
                case "--allow-ddl" when run:
                    allowDdl = true;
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

        if (run)
        {
            if (dataSource is null || file is null)
            {
                errors.Add("\"dude run\" needs --datasource <name> and --file <path>.");
            }
            else if (output is not null and not RunRequest.Csv and not RunRequest.Json)
            {
                errors.Add($"Unknown output '{output}': use csv or json.");
            }
            else
            {
                options = options with { Run = new RunRequest(dataSource, file) { Output = output ?? RunRequest.Csv, AllowWrites = allowWrites, AllowDdl = allowDdl } };
            }
        }

        return new CommandLineParseResult(options with { Files = files }, errors);
    }
}
