using Avalonia.Controls;
using Avalonia.Threading;
using Dude.Core.Cli;
using Dude.Core.Instance;

namespace Dude.App.Services;

/// <summary>
/// What the command line asks DUDE to open: <c>--workspace</c> and files, at start-up and when a second launch hands
/// its arguments to the running instance (which then comes to the front).
/// </summary>
public static class LaunchArguments
{
    /// <summary>
    /// Makes the paths in <paramref name="args"/> absolute against <paramref name="workingDirectory"/>, so the running
    /// instance (which has its own working directory) finds them.
    /// </summary>
    public static IReadOnlyList<string> Absolute(IReadOnlyList<string> args, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = new List<string>(args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var isPath = !arg.StartsWith('-') && (i == 0 || args[i - 1] is not ("--config-dir" or "--lang" or "--log-level" or "--screenshot"));
            result.Add(isPath ? Path.GetFullPath(arg, workingDirectory) : arg);
        }

        return result;
    }

    /// <summary>Opens the workspace and the files the options name in <paramref name="window"/>.</summary>
    public static void Open(ViewModels.MainWindowViewModel window, CommandLineOptions options)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Workspace is { } workspace)
        {
            window.OpenWorkspaceFolder(workspace);
        }

        if (options.Files.Count > 0)
        {
            window.OpenFiles(options.Files);
        }
    }

    /// <summary>
    /// Handles the arguments of a later launch: opens what they name in the active window and brings it to the front.
    /// Options that only matter at start-up (configuration folder, language…) are ignored; bad arguments are reported.
    /// </summary>
    public static void Received(WindowManager windows, IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var active = windows.Active;
        var parsed = CommandLineParser.Parse(args);
        if (!parsed.Success)
        {
            active.Services.Notifications.Post(Localization.Loc.Instance["Launch.Title"], string.Join(Environment.NewLine, parsed.Errors), Core.Notifications.NotificationSeverity.Warning, "launch");
            return;
        }

        Open(active, parsed.Options);
        if (windows.Windows.FirstOrDefault(w => w.DataContext == active) is { } window)
        {
            if (window.WindowState == WindowState.Minimized)
            {
                window.WindowState = WindowState.Normal;
            }

            window.Activate();
        }
    }

    /// <summary>Forwards the arguments of later launches to <paramref name="windows"/> (on the UI thread).</summary>
    public static void Listen(SingleInstance instance, Func<WindowManager?> windows)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(windows);
        instance.ArgumentsReceived += (_, args) => Dispatcher.UIThread.Post(() =>
        {
            if (windows() is { } manager)
            {
                Received(manager, args);
            }
        });
    }
}
