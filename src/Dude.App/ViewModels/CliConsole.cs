using System.Diagnostics;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// The engine's own command-line client (psql for PostgreSQL) running for a data source in a tab: what it prints is
/// shown, lines typed are sent to it.
/// </summary>
public sealed partial class CliConsoleViewModel : SourceDocument, IDisposable
{
    public const string KindName = "cli";

    /// <summary>Output kept in the tab (older text is dropped).</summary>
    internal const int MaxOutput = 1_000_000;

    private readonly StringBuilder _output = new();
    private Process? _process;

    public CliConsoleViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", $"psql: {source.Name}")
    {
    }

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
        var info = new ProcessStartInfo(Services.Settings.Current.Explorer.PsqlPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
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

        if ((Services.Secrets.Get(Source.SecretKey) ?? Services.SessionSecrets.Get(Source.SecretKey)) is { } password)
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

    /// <summary>Asks which psql program to run (a name on the PATH or a full path); the next start uses it.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    [RelayCommand]
    public async Task ChooseProgram()
    {
        if (AskText is not null && await AskText(Loc.Instance["Cli.Program"], Services.Settings.Current.Explorer.PsqlPath).ConfigureAwait(true) is { Length: > 0 } path)
        {
            Services.Settings.Current.Explorer.PsqlPath = path.Trim();
            Services.Settings.Save();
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
