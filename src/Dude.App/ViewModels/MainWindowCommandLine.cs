using Dude.App.Localization;
using Dude.Core.Cli;
using Dude.Core.Connections;
using Dude.Core.Notifications;

namespace Dude.App.ViewModels;

/// <summary>
/// The main window's side of the command line: what a start-up asks for, or what a later launch forwards to the running
/// window (files, dude:// links, connections, closing tabs, disconnecting, focus, exit).
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Raised when a command line asks to bring the window to the front.</summary>
    public event EventHandler? FocusRequested;

    /// <summary>Data sources defined on an earlier command line and not saved are forgotten at the next start (once per start, not for every window).</summary>
    private void ForgetCommandLineDataSources()
    {
        if (_services.CommandLineSourcesForgotten)
        {
            return;
        }

        _services.CommandLineSourcesForgotten = true;
        foreach (var source in _services.DataSources.All.Where(s => s.Tags.Contains(CommandLineConnections.TemporaryTag)).ToList())
        {
            _services.DataSources.Remove(source.Id, _services.Secrets);
        }
    }

    /// <summary>
    /// Takes command lines from the start-up and from later launches: <paramref name="instance"/> hands over what another
    /// launch was started with.
    /// </summary>
    public void AttachCommandLine(CommandLineOptions? startup, Core.Instance.SingleInstance? instance)
    {
        if (startup is { HasActions: true })
        {
            _ = HandleCommandLineAsync(startup);
        }

        if (instance is not null)
        {
            instance.ArgumentsReceived += (_, args) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var parsed = CommandLineParser.Parse(args);
                if (!parsed.Success)
                {
                    _services.Notifications.Post(Loc.Instance["CommandLine.Title"], string.Join(Environment.NewLine, parsed.Errors), NotificationSeverity.Error, "command-line");
                    return;
                }

                // A plain second launch, or one that opens a workspace or files, brings this window forward.
                var options = parsed.Options;
                _ = HandleCommandLineAsync(!options.HasActions || options.Workspace is not null || options.Files.Count > 0 ? options with { Focus = true } : options);
            });
        }
    }

    /// <summary>Carries out a command line, the start-up one or one another launch handed over.</summary>
    public async Task HandleCommandLineAsync(CommandLineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var title = Loc.Instance["CommandLine.Title"];
        var errors = new List<string>();
        options = CommandLineConnections.ApplyUrls(options, errors);
        foreach (var error in errors)
        {
            _services.Notifications.Post(title, error, NotificationSeverity.Warning, "command-line");
        }

        if (options.Workspace is { } workspace)
        {
            OpenWorkspaceFolder(workspace);
        }

        if (options.CloseTabs)
        {
            Factory.CloseAllTabs();
        }

        if (options.DisconnectAll)
        {
            await _services.Connections.DisconnectAllAsync().ConfigureAwait(true);
            foreach (var node in Factory.Explorer.Roots.SelectMany(Flatten).OfType<DataSourceNode>())
            {
                node.MarkDisconnected();
            }
        }

        if (options.Files.Count > 0)
        {
            OpenFiles(options.Files);
        }

        try
        {
            if (CommandLineConnections.Resolve(options, _services.DataSources.All, _services.Drivers) is { } connection)
            {
                Connect(connection);
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException or ConnectionException)
        {
            _services.Notifications.Post(title, e.Message, NotificationSeverity.Error, "command-line");
        }

        if (options.Focus)
        {
            FocusRequested?.Invoke(this, EventArgs.Empty);
        }

        if (options.Quit)
        {
            RequestClose();
        }
    }

    /// <summary>Adds a new data source (kept only until the next start unless saving was asked), connects it and opens a console when asked.</summary>
    private void Connect(CommandLineConnection connection)
    {
        var source = connection.Source;
        if (connection.IsNew)
        {
            source = _services.DataSources.Save(connection.Save
                ? source
                : source with { Tags = [.. source.Tags, CommandLineConnections.TemporaryTag], PasswordStorage = PasswordStorage.UntilRestart });
        }

        if (connection.Password is { } password)
        {
            (source.PasswordStorage == PasswordStorage.UntilRestart ? _services.SessionSecrets : _services.Secrets).Set(source.SecretKey, password);
        }

        if (Factory.Explorer.Roots.SelectMany(Flatten).OfType<DataSourceNode>().FirstOrDefault(n => n.Source.Id == source.Id) is { } node)
        {
            Factory.Explorer.Selected = node;
            node.IsExpanded = true; // connects and loads, like opening it in the tree
        }

        if (connection.OpenConsole)
        {
            OpenConsole(source);
        }
    }
}
