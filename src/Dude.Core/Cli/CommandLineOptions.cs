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

    /// <summary><c>dude format [--write] files…</c>: SQL files to format without opening a window.</summary>
    public IReadOnlyList<string>? FormatFiles { get; init; }

    /// <summary>With <see cref="FormatFiles"/>: rewrite the files instead of printing them.</summary>
    public bool FormatWrite { get; init; }

    /// <summary>A file to edit alone in LightEdit (no tool windows, no workspace).</summary>
    public string? LightEdit { get; init; }

    /// <summary><c>dude run …</c>: run a script without opening a window.</summary>
    public RunRequest? Run { get; init; }

    /// <summary>Files to open (SQL scripts, workspaces).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>dude:// links to handle (the operating system passes them when a link is opened).</summary>
    public IReadOnlyList<string> Urls { get; init; } = [];

    /// <summary>An ad-hoc connection: "host=…|port=…|database=…|user=…|password=…|name=…|folder=…|save=true|console=true".</summary>
    public string? Connect { get; init; }

    /// <summary>A saved data source to connect, by name or id.</summary>
    public string? DataSource { get; init; }

    public string? Host { get; init; }

    public int? Port { get; init; }

    public string? User { get; init; }

    public string? Password { get; init; }

    public string? Database { get; init; }

    /// <summary>Unix socket folder (connects through it instead of TCP).</summary>
    public string? Socket { get; init; }

    /// <summary>TLS mode: disable, allow, prefer, require, verify-ca or verify-full.</summary>
    public string? Ssl { get; init; }

    /// <summary>An SSH hop to tunnel through: [user@]host[:port].</summary>
    public string? Ssh { get; init; }

    public string? SshKey { get; init; }

    /// <summary>Open a query console on the connection.</summary>
    public bool OpenConsole { get; init; }

    /// <summary>Close every tab of the running window.</summary>
    public bool CloseTabs { get; init; }

    /// <summary>Disconnect every data source of the running window.</summary>
    public bool DisconnectAll { get; init; }

    /// <summary>Exit the running DUDE.</summary>
    public bool Quit { get; init; }

    /// <summary>Bring the running window to the front.</summary>
    public bool Focus { get; init; }

    /// <summary>A diagram of the model file named among <see cref="Files"/> to show (by name).</summary>
    public string? Diagram { get; init; }

    /// <summary>Saves the model's diagram (<see cref="Diagram"/>, or its first) as a PNG image to this file.</summary>
    public string? ExportPng { get; init; }

    /// <summary>Asks something of DUDE beyond starting it (a connection, a link, a window action).</summary>
    public bool HasActions => Workspace is not null || Files.Count > 0 || Urls.Count > 0 || Connect is not null || DataSource is not null || Host is not null
        || CloseTabs || DisconnectAll || Quit || Focus || Diagram is not null || ExportPng is not null;

    public const string HelpText = """
        Usage: dude [options] [files...]
               dude datasources list|apply [options]
               dude format [--write] <file.sql>...
               dude run --datasource <name> --file <script.sql|-> [--output csv|json] [--allow-writes] [--allow-ddl] [options]

        Data sources:
          datasources list        Print the data sources as JSON.
          datasources apply       Read a JSON array of create, modify and delete actions from standard input.

        Scripts:
          format                  Print SQL files formatted with the code style from Settings (--write rewrites them).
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
          --light-edit <file>     Edit one file alone in LightEdit.

        Connections (also sent to a DUDE that is already running):
          --connect <spec>        Connect ad hoc: "host=h|port=5432|database=db|user=u|password=p|name=n|folder=f|save=true|console=true"
                                  (also url=postgresql://…, driver=postgresql, ssl=…, prop.<name>=<value>).
          --data-source <name>    Connect the saved data source with this name (or id).
          --host, --port, --user, --password, --database, --socket <value>
                                  Use these instead of the data source's own (or connect ad hoc with them).
          --ssl <mode>            disable, allow, prefer, require, verify-ca or verify-full.
          --ssh <[user@]host[:port]> [--ssh-key <file>]
                                  Tunnel through this SSH server.
          --console               Open a query console on the connection.

        Models (also sent to a DUDE that is already running):
          <model.dudemodel> --diagram <name>
                                  Open the model and show this diagram.
          <model.dudemodel> [--diagram <name>] --export-png <file>
                                  Save the diagram (or the model's first) as a PNG image; add --quit to exit afterwards.

        Controlling a running DUDE:
          --focus                 Bring its window to the front.
          --close-tabs            Close every tab.
          --disconnect-all        Disconnect every data source.
          --quit                  Exit it.
          dude://…                Open a DUDE link (connect, open).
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
        if (args.Count > 0 && args[0] == "format")
        {
            var write = args.Contains("--write");
            var targets = args.Skip(1).Where(a => a != "--write").ToList();
            return new CommandLineParseResult(new CommandLineOptions { FormatFiles = targets, FormatWrite = write },
                targets.Count == 0 ? ["Give the SQL files to format: dude format [--write] <file.sql>..."] : []);
        }

        var run = args.Count > 0 && args[0] == "run";
        string? dataSource = null, script = null, output = null;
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

        var urls = new List<string>();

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
                case "--light-edit":
                    options = options with { LightEdit = Value() };
                    break;
                case "--reset-layout":
                    options = options with { ResetLayout = true };
                    break;
                case "--connect":
                    options = options with { Connect = Value() };
                    break;
                case "--data-source":
                    options = options with { DataSource = Value() };
                    break;
                case "--host":
                    options = options with { Host = Value() };
                    break;
                case "--port":
                    var port = Value();
                    if (port is not null)
                    {
                        if (int.TryParse(port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number is > 0 and < 65536)
                        {
                            options = options with { Port = number };
                        }
                        else
                        {
                            errors.Add($"Invalid port '{port}'.");
                        }
                    }

                    break;
                case "--user":
                    options = options with { User = Value() };
                    break;
                case "--password":
                    options = options with { Password = Value() };
                    break;
                case "--database":
                    options = options with { Database = Value() };
                    break;
                case "--socket":
                    options = options with { Socket = Value() };
                    break;
                case "--ssl":
                    options = options with { Ssl = Value() };
                    break;
                case "--ssh":
                    options = options with { Ssh = Value() };
                    break;
                case "--ssh-key":
                    options = options with { SshKey = Value() };
                    break;
                case "--console":
                    options = options with { OpenConsole = true };
                    break;
                case "--close-tabs":
                    options = options with { CloseTabs = true };
                    break;
                case "--disconnect-all":
                    options = options with { DisconnectAll = true };
                    break;
                case "--quit":
                    options = options with { Quit = true };
                    break;
                case "--focus":
                    options = options with { Focus = true };
                    break;
                case "--diagram":
                    options = options with { Diagram = Value() };
                    break;
                case "--export-png":
                    options = options with { ExportPng = Value() };
                    break;
                case "--version":
                    options = options with { ShowVersion = true };
                    break;
                case "--datasource" when run:
                    dataSource = Value();
                    break;
                case "--file" when run:
                    script = Value(); // "-" reads standard input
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
                    else if (arg.StartsWith("dude:", StringComparison.OrdinalIgnoreCase))
                    {
                        urls.Add(arg);
                    }
                    else if (arg.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(arg, UriKind.Absolute, out var file))
                    {
                        // Desktops that pass links (%U) hand over local files as file:// links.
                        files.Add(file.LocalPath);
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
            if (dataSource is null || script is null)
            {
                errors.Add("\"dude run\" needs --datasource <name> and --file <path>.");
            }
            else if (output is not null and not RunRequest.Csv and not RunRequest.Json)
            {
                errors.Add($"Unknown output '{output}': use csv or json.");
            }
            else
            {
                options = options with { Run = new RunRequest(dataSource, script) { Output = output ?? RunRequest.Csv, AllowWrites = allowWrites, AllowDdl = allowDdl } };
            }
        }

        return new CommandLineParseResult(options with { Files = files, Urls = urls }, errors);
    }
}
