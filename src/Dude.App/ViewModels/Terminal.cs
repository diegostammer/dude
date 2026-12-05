using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>
/// Terminal (bottom tool window): a shell — sh, bash, zsh, PowerShell, cmd or one the user adds in Settings — started
/// in the workspace folder; commands typed below run in it and its output appears above.
/// </summary>
public sealed partial class TerminalToolViewModel : Tool
{
    /// <summary>Output kept on screen, in characters (older text scrolls away).</summary>
    public int MaxOutput { get; set; } = 200_000;

    private readonly AppServices _services;
    private readonly StringBuilder _output = new();
    private Process? _process;

    public TerminalToolViewModel(AppServices services)
    {
        _services = services;
        Id = "terminal";
        Title = Loc.Instance["Terminal.Title"];
        CanClose = false;
        LoadProfiles();
    }

    /// <summary>The shells found on this computer, then the user's own (Settings → Terminal).</summary>
    public ObservableCollection<TerminalProfile> Profiles { get; } = [];

    [ObservableProperty] public partial TerminalProfile? Profile { get; set; }

    [ObservableProperty] public partial string Input { get; set; } = string.Empty;

    [ObservableProperty] public partial string Output { get; private set; } = string.Empty;

    [ObservableProperty] public partial bool IsRunning { get; private set; }

    /// <summary>A different shell starts on the next command.</summary>
    partial void OnProfileChanged(TerminalProfile? value) => Stop();

    /// <summary>Reads the profiles again (after Settings changed them), keeping the chosen one when it is still there.</summary>
    public void LoadProfiles()
    {
        var keep = Profile?.Name;
        Profiles.Clear();
        foreach (var profile in Detected(_services.Platform.Os, command => Find(_services.Platform.GetEnvironmentVariable("PATH"), command)).Concat(_services.Settings.Current.Terminal.Profiles))
        {
            Profiles.Add(profile);
        }

        Profile = Profiles.FirstOrDefault(p => p.Name == (keep ?? _services.Settings.Current.Terminal.DefaultProfile)) ?? Profiles.FirstOrDefault();
    }

    /// <summary>The shells this computer has, found on the PATH.</summary>
    public static IEnumerable<TerminalProfile> Detected(Core.Platform.OsFamily os, Func<string, string?> find)
    {
        var windows = os == Core.Platform.OsFamily.Windows;
        var shells = windows
            ? new[] { ("cmd", "cmd.exe", "/Q"), ("PowerShell", "powershell.exe", "-NoLogo -NoProfile -Command -"), ("PowerShell 7", "pwsh.exe", "-NoLogo -NoProfile -Command -") }
            : [("sh", "sh", "-s"), ("bash", "bash", "--noprofile --norc -s"), ("zsh", "zsh", "-f -s"), ("PowerShell 7", "pwsh", "-NoLogo -NoProfile -Command -")];
        foreach (var (name, command, arguments) in shells)
        {
            if (find(command) is { } path)
            {
                yield return new TerminalProfile { Name = name, Command = path, Arguments = arguments };
            }
        }
    }

    /// <summary>The first folder of <paramref name="path"/> (a PATH value) that holds <paramref name="command"/>.</summary>
    public static string? Find(string? path, string command) => (path ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(folder => Path.Combine(folder, command))
        .FirstOrDefault(File.Exists);

    /// <summary>Runs the typed command in the shell (starting it first when needed).</summary>
    [RelayCommand]
    public void Send()
    {
        var command = Input;
        Input = string.Empty;
        if (_process is null && !Start())
        {
            return;
        }

        Append("> " + command + Environment.NewLine);
        _process!.StandardInput.WriteLine(command);
        _process.StandardInput.Flush();
    }

    /// <summary>
    /// Runs <paramref name="lines"/> in PowerShell 7 (<paramref name="pwsh"/>), as typed commands: the terminal
    /// switches to that shell first when it runs another one.
    /// </summary>
    public void Run(string pwsh, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var profile = Profiles.FirstOrDefault(p => p.Command == pwsh);
        if (profile is null)
        {
            profile = new TerminalProfile { Name = Profiles.Any(p => p.Name == "PowerShell 7") ? pwsh : "PowerShell 7", Command = pwsh, Arguments = "-NoLogo -NoProfile -Command -" };
            Profiles.Add(profile);
        }

        Profile = profile;
        foreach (var line in lines)
        {
            Input = line;
            Send();
        }
    }

    /// <summary>Starts the chosen shell in the workspace folder (or the home folder).</summary>
    private bool Start()
    {
        if (Profile is not { } profile)
        {
            Append(Loc.Instance["Terminal.NoShell"] + Environment.NewLine);
            return false;
        }

        var info = new ProcessStartInfo(profile.Command)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _services.Workspaces.Current?.Directory ?? _services.Platform.HomeDirectory,
        };
        info.Environment["TERM"] = "dumb"; // no terminal control sequences: the output is plain text
        foreach (var argument in profile.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            _process = Process.Start(info)!;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Append(Loc.Instance.Format("Terminal.Failed", profile.Name, e.Message) + Environment.NewLine);
            return false;
        }

        var process = _process;
        process.OutputDataReceived += (_, e) => Received(process, e.Data);
        process.ErrorDataReceived += (_, e) => Received(process, e.Data);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Dispatcher.UIThread.Post(() => Exited(process));
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        IsRunning = true;
        Append(Loc.Instance.Format("Terminal.Started", profile.Name, info.WorkingDirectory) + Environment.NewLine);
        return true;
    }

    private void Received(Process process, string? line)
    {
        if (line is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (process == _process)
                {
                    Append(line + Environment.NewLine);
                }
            });
        }
    }

    private void Exited(Process process)
    {
        if (process == _process)
        {
            _process = null;
            IsRunning = false;
            Append(Loc.Instance["Terminal.Exited"] + Environment.NewLine);
        }

        process.Dispose();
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

    /// <summary>Ends the shell (and what it runs).</summary>
    [RelayCommand]
    public void Stop()
    {
        if (_process is { } process)
        {
            _process = null;
            IsRunning = false;
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.Dispose();
        }
    }

    /// <summary>Starts the shell again.</summary>
    [RelayCommand]
    public void Restart()
    {
        Stop();
        Start();
    }

    [RelayCommand]
    public void Clear()
    {
        _output.Clear();
        Output = string.Empty;
    }
}
