using System.Diagnostics;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.App.ViewModels;

/// <summary>The command-line programs a data source opens in a tab.</summary>
public enum CliProgram
{
    /// <summary>PostgreSQL's psql.</summary>
    Psql,

    /// <summary>The mysql (mariadb) client.</summary>
    MySql,

    /// <summary>MySQL Shell in SQL mode.</summary>
    MySqlShell,
}

/// <summary>
/// The engine's own command-line client (psql for PostgreSQL; the mysql client or MySQL Shell for MySQL and MariaDB)
/// running for a data source in a tab, or in the system's terminal: what it prints is shown, lines typed are sent to
/// it. The password never goes on the command line: it travels in the environment (PGPASSWORD, MYSQL_PWD) or, for
/// MySQL Shell, as the first line of its input.
/// </summary>
public sealed partial class CliConsoleViewModel : SourceDocument, IDisposable
{
    public const string KindName = "cli";

    /// <summary>Output kept in the tab (older text is dropped).</summary>
    internal const int MaxOutput = 1_000_000;

    private readonly StringBuilder _output = new();
    private Process? _process;

    public CliConsoleViewModel(AppServices services, DataSource source, string? id = null, CliProgram program = CliProgram.Psql)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", $"{NameOf(program)}: {source.Name}")
    {
        Program = program;
    }

    public CliProgram Program { get; }

    private static string NameOf(CliProgram program) => program switch
    {
        CliProgram.MySql => "mysql",
        CliProgram.MySqlShell => "mysqlsh",
        _ => "psql",
    };

    /// <summary>The label of the button that chooses the program.</summary>
    public string ProgramLabel => Program == CliProgram.Psql ? Loc.Instance["Cli.Program"] : Loc.Instance.Format("Cli.ClientProgram", NameOf(Program));

    /// <summary>The name of the output box.</summary>
    public string OutputLabel => Program == CliProgram.Psql ? Loc.Instance["Cli.Output"] : Loc.Instance.Format("Cli.ClientOutput", NameOf(Program));

    /// <summary>Starts a program outside DUDE (the system's terminal); tests replace it.</summary>
    public Func<ProcessStartInfo, bool> StartExternal { get; set; } = ExternalLauncher.Start;

    /// <summary>The program as set in the settings (a name on the PATH, or a full path).</summary>
    internal string ProgramPath
    {
        get
        {
            var tools = Services.Settings.Current.DatabaseTools;
            return Program switch
            {
                CliProgram.MySql => tools.MySqlClient.Trim() is { Length: > 0 } client ? client : tools.MySqlProgram("mysql"),
                CliProgram.MySqlShell => tools.MySqlShell.Trim() is { Length: > 0 } shell ? shell : tools.MySqlProgram("mysqlsh"),
                _ => Services.Settings.Current.Explorer.PsqlPath,
            };
        }

        set
        {
            var tools = Services.Settings.Current.DatabaseTools;
            switch (Program)
            {
                case CliProgram.MySql:
                    tools.MySqlClient = value;
                    break;
                case CliProgram.MySqlShell:
                    tools.MySqlShell = value;
                    break;
                default:
                    Services.Settings.Current.Explorer.PsqlPath = value;
                    break;
            }

            Services.Settings.Save();
        }
    }

    private string? Password => Services.Secrets.Get(Source.SecretKey) ?? Services.SessionSecrets.Get(Source.SecretKey);

    public override string ObjectKey => Id!;

    [ObservableProperty]
    public partial string Output { get; private set; } = string.Empty;

    /// <summary>The line being typed.</summary>
    [ObservableProperty]
    public partial string Input { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    public partial bool IsRunning { get; private set; }

    public bool IsStopped => !IsRunning;

    /// <summary>The program, its arguments and environment for the data source.</summary>
    internal ProcessStartInfo StartInfo()
    {
        var info = new ProcessStartInfo(ProgramPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (Program != CliProgram.Psql)
        {
            MySqlArguments(info);
            return info;
        }

        info.ArgumentList.Add("-X"); // not the user's .psqlrc: its prompts and settings expect a terminal
        info.ArgumentList.Add("-h");
        info.ArgumentList.Add(Source.Transport == Transport.Socket && Source.SocketPath is { Length: > 0 } socket ? socket : Source.Host);
        info.ArgumentList.Add("-p");
        info.ArgumentList.Add((Source.Port ?? 5432).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (Source.User is { Length: > 0 } user)
        {
            info.ArgumentList.Add("-U");
            info.ArgumentList.Add(user);
        }

        if (Source.Database is { Length: > 0 } database)
        {
            info.ArgumentList.Add("-d");
            info.ArgumentList.Add(database);
        }

        if (Password is { } password)
        {
            info.Environment["PGPASSWORD"] = password;
        }

        info.Environment["PGSSLMODE"] = Source.Tls.Mode switch
        {
            TlsMode.Disable => "disable",
            TlsMode.Allow => "allow",
            TlsMode.Require => "require",
            TlsMode.VerifyCa => "verify-ca",
            TlsMode.VerifyFull => "verify-full",
            _ => "prefer",
        };
        info.Environment["PGAPPNAME"] = "DUDE psql";
        return info;
    }

    /// <summary>
    /// The mysql client's (or MySQL Shell's) options for the data source: where it connects, as whom, the database, and
    /// TLS; tables print with borders, as in a terminal. mysql reads the password from MYSQL_PWD; MySQL Shell from its
    /// first line of input.
    /// </summary>
    private void MySqlArguments(ProcessStartInfo info)
    {
        var shell = Program == CliProgram.MySqlShell;
        if (shell)
        {
            info.ArgumentList.Add("--sql");
            info.ArgumentList.Add("--passwords-from-stdin");
            info.ArgumentList.Add("--interactive"); // without a terminal, results would only come when its input ends
        }
        else
        {
            info.ArgumentList.Add("--table");
            info.ArgumentList.Add("--unbuffered");
        }

        if (Source.Transport == Transport.Socket && Source.SocketPath is { Length: > 0 } socket)
        {
            info.ArgumentList.Add("--socket=" + socket);
        }
        else
        {
            info.ArgumentList.Add("--host=" + Source.Host);
            info.ArgumentList.Add("--port=" + (Source.Port ?? 3306).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (Source.User is { Length: > 0 } user)
        {
            info.ArgumentList.Add("--user=" + user);
        }

        if (Source.Database is { Length: > 0 } database)
        {
            info.ArgumentList.Add((shell ? "--schema=" : "--database=") + database);
        }

        if (shell && Source.Tls.Mode is TlsMode.Disable or TlsMode.Require)
        {
            info.ArgumentList.Add(Source.Tls.Mode == TlsMode.Disable ? "--ssl-mode=DISABLED" : "--ssl-mode=REQUIRED");
        }

        if (!shell && Password is { } password)
        {
            info.Environment["MYSQL_PWD"] = password;
        }
    }

    /// <summary>
    /// The client in the system's terminal: a console window on Windows, the desktop's terminal elsewhere
    /// (x-terminal-emulator), with the same options and the password in the environment it inherits.
    /// </summary>
    internal ProcessStartInfo TerminalStartInfo()
    {
        var client = StartInfo();
        var windows = Services.Platform.Os == Dude.Core.Platform.OsFamily.Windows;
        var info = new ProcessStartInfo(windows ? "cmd.exe" : "x-terminal-emulator") { UseShellExecute = false };
        foreach (var argument in windows ? ["/c", "start", "DUDE " + NameOf(Program), "cmd", "/k"] : new[] { "-e" })
        {
            info.ArgumentList.Add(argument);
        }

        info.ArgumentList.Add(client.FileName);
        foreach (var argument in client.ArgumentList.Where(a => a is not ("--passwords-from-stdin" or "--interactive")))
        {
            info.ArgumentList.Add(argument); // MySQL Shell asks for the password itself in a terminal
        }

        foreach (var (name, value) in client.Environment.Where(e => e.Key is "PGPASSWORD" or "PGSSLMODE" or "PGAPPNAME" or "MYSQL_PWD"))
        {
            info.Environment[name] = value;
        }

        return info;
    }

    /// <summary>Opens the client in the system's terminal; says so when no terminal could start.</summary>
    [RelayCommand]
    public void OpenInTerminal()
    {
        var info = TerminalStartInfo();
        Append(StartExternal(info) ? Loc.Instance.Format("Cli.TerminalOpened", info.FileName) + "\n" : Loc.Instance.Format("Cli.TerminalFailed", info.FileName) + "\n");
    }

    /// <summary>Starts the client; when it cannot start, says why in the tab.</summary>
    [RelayCommand]
    public void Start()
    {
        if (IsRunning)
        {
            return;
        }

        var info = StartInfo();
        Append($"$ {info.FileName} {string.Join(' ', info.ArgumentList)}\n");
        try
        {
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => Received(e.Data);
            process.ErrorDataReceived += (_, e) => Received(e.Data);
            process.Exited += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Exited(process));
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _process = process;
            IsRunning = true;
            if (Program == CliProgram.MySqlShell)
            {
                process.StandardInput.WriteLine(Password ?? string.Empty); // --passwords-from-stdin: the first line
                process.StandardInput.Flush();
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Append(Loc.Instance.Format("Cli.StartFailed", info.FileName, e.Message) + "\n");
        }
    }

    private void Received(string? line)
    {
        if (line is not null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Append(line + "\n"));
        }
    }

    private void Exited(Process process)
    {
        if (process != _process)
        {
            return;
        }

        process.WaitForExit(); // the last lines are read before saying it ended
        Append(Loc.Instance.Format("Cli.Exited", process.ExitCode) + "\n");
        process.Dispose();
        _process = null;
        IsRunning = false;
    }

    private void Append(string text)
    {
        _output.Append(text);
        if (_output.Length > MaxOutput)
        {
            _output.Remove(0, _output.Length - MaxOutput);
        }

        Output = _output.ToString();
    }

    /// <summary>Sends the typed line to the client.</summary>
    [RelayCommand]
    public async Task SendAsync()
    {
        if (_process is not { } process)
        {
            return;
        }

        var line = Input;
        Input = string.Empty;
        Append(line + "\n");
        await process.StandardInput.WriteLineAsync(line).ConfigureAwait(true);
        await process.StandardInput.FlushAsync().ConfigureAwait(true);
    }

    /// <summary>Ends the client (closing its input, as typing \q would; then stopping it if it does not end).</summary>
    [RelayCommand]
    public void Stop()
    {
        if (_process is not { } process)
        {
            return;
        }

        process.StandardInput.Close();
        if (!process.WaitForExit(2000))
        {
            process.Kill(entireProcessTree: true);
        }
    }

    /// <summary>Asks which program to run (a name on the PATH or a full path); the next start uses it.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    [RelayCommand]
    public async Task ChooseProgram()
    {
        if (AskText is not null && await AskText(ProgramLabel, ProgramPath).ConfigureAwait(true) is { Length: > 0 } path)
        {
            ProgramPath = path.Trim();
        }
    }

    [RelayCommand]
    public void Clear()
    {
        _output.Clear();
        Output = string.Empty;
    }

    public void Dispose()
    {
        Stop();
        _process?.Dispose();
        _process = null;
    }
}
