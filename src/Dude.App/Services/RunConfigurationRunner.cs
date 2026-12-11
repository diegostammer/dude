using System.Diagnostics;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Execution;
using Dude.Core.Notifications;

namespace Dude.App.Services;

/// <summary>
/// Runs run configurations: each step's before-launch command and disconnect, then its SQL in a console on its data
/// source (the console's Output is the run's log), saving the output to a file when asked.
/// </summary>
public static class RunConfigurationRunner
{
    public static async Task RunAsync(MainWindowViewModel main, AppServices services, string name)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(services);
        foreach (var config in RunConfiguration.Plan(name, services.Settings.Current.RunConfigurations))
        {
            if (services.DataSources.All.FirstOrDefault(s => s.Id == config.DataSourceId) is not { } source)
            {
                services.Notifications.Post(config.Name, Loc.Instance["Run.NoDataSource"], NotificationSeverity.Error, "run");
                return;
            }

            string script;
            try
            {
                if (!string.IsNullOrWhiteSpace(config.BeforeCommand))
                {
                    await RunCommandAsync(config.BeforeCommand).ConfigureAwait(true);
                }

                script = config.Script();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                services.Notifications.Post(config.Name, e.Message, NotificationSeverity.Error, "run");
                return;
            }

            if (config.DisconnectFirst)
            {
                await services.Connections.DisconnectAsync(source.Id).ConfigureAwait(true);
            }

            var console = main.OpenConsole(source, script);
            console.StartSchema = string.IsNullOrWhiteSpace(config.Schema) ? null : config.Schema.Trim();
            console.Output.Add(Loc.Instance.Format("Run.Started", config.Name));
            await console.RunScriptAsync().ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(config.OutputFile))
            {
                try
                {
                    await File.WriteAllLinesAsync(config.OutputFile, console.Output).ConfigureAwait(true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    console.Output.Add(e.Message);
                }
            }
        }
    }

    /// <summary>Runs a command line through the system shell and waits for it; a failing exit code stops the run.</summary>
    private static async Task RunCommandAsync(string command)
    {
        var start = ShellStart(command, OperatingSystem.IsWindows());

        // Disposed once it has exited, not by a using: an await inside a using leaves the compiler branches no run takes.
        var process = Process.Start(start)!;
        await process.WaitForExitAsync().ConfigureAwait(true);
        var exitCode = process.ExitCode;
        process.Dispose();
        if (exitCode != 0)
        {
            throw new InvalidOperationException(Loc.Instance.Format("Run.CommandFailed", command, exitCode));
        }
    }

    /// <summary>(Re)registers one command per run configuration, so each runs from the palette (Run Anything) or a shortcut.</summary>
    public static void RegisterCommands(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var stale in services.Commands.All.Where(c => c.Id.StartsWith("run.config.", StringComparison.Ordinal)).Select(c => c.Id).ToList())
        {
            services.Commands.Unregister(stale);
        }

        foreach (var name in services.Settings.Current.RunConfigurations.Select(c => c.Name).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            services.Commands.Register(new CommandDefinition("run.config." + name, Loc.Instance.Format("Run.Command", name), Loc.Instance["Cat.Database"],
                () => _ = RunAsync(active(), services, name))
            {
                Keywords = ["run anything", "configuration"],
            });
        }
    }

    /// <summary>How the system shell runs a command line: cmd.exe /c on Windows, /bin/sh -c elsewhere.</summary>
    internal static ProcessStartInfo ShellStart(string command, bool windows)
    {
        var start = new ProcessStartInfo(windows ? "cmd.exe" : "/bin/sh") { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add(windows ? "/c" : "-c");
        start.ArgumentList.Add(command);
        return start;
    }
}
