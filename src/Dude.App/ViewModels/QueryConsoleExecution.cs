using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Sdk.Monitoring;

namespace Dude.App.ViewModels;

/// <summary>A run's edges: cancelling the connection being made, ending a stalled session, error lines that lead to the script, the long-run notice.</summary>
public sealed partial class QueryConsoleViewModel
{
    /// <summary>The console's session is being opened (Cancel then stops the attempt).</summary>
    private bool _connecting;

    /// <summary>Error lines of the output and where in the script they point.</summary>
    private readonly Dictionary<string, int> _outputLocations = [];

    /// <summary>The query history entries of this console carry this origin.</summary>
    public string HistoryOrigin => "console:" + Id;

    /// <summary>Moves the caret to where an error line of the output points; other lines do nothing.</summary>
    [RelayCommand]
    public void GoToOutput(string? line)
    {
        if (line is not null && _outputLocations.TryGetValue(line, out var offset))
        {
            CaretRequested?.Invoke(this, (Math.Min(offset, Text.Length), 0));
        }
    }

    /// <summary>When the run cancelled still goes on after the configured wait, ends its server session from a second one.</summary>
    private void EndIfStalled(CancellationTokenSource? run, Connection connection)
    {
        if (run is not null && _services.Settings.Current.Execution.KillAfterCancelSeconds is > 0 and var seconds)
        {
            _ = EndIfStalledAsync(run, connection, TimeSpan.FromSeconds(seconds));
        }
    }

    private async Task EndIfStalledAsync(CancellationTokenSource run, Connection connection, TimeSpan wait)
    {
        await Task.Delay(wait).ConfigureAwait(true);
        if (_running != run)
        {
            return; // the run has ended
        }

        try
        {
            await using var other = await _services.Connections.OpenAsync(Source, _services.DataSources, role: SessionRole.Introspection).ConfigureAwait(true);
            var ended = other.Session != connection.Session && other.Session is IServerMonitor monitor && await monitor.TerminateAsync(connection.Session.SessionId).ConfigureAwait(true);
            Output.Add(Loc.Instance.Format(ended ? "Console.SessionEnded" : "Console.SessionNotEnded", connection.Session.SessionId));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Output.Add(e.Message);
        }

        OutputRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A run that took long posts a notification when it ends.</summary>
    private void NotifyIfLong(TimeSpan elapsed, bool failed)
    {
        if (_services.Settings.Current.Execution.NotifyAfterSeconds is > 0 and var seconds && elapsed.TotalSeconds >= seconds)
        {
            _services.Notifications.Post(
                Loc.Instance[failed ? "Console.LongRunFailed" : "Console.LongRunDone"],
                Loc.Instance.Format("Console.LongRunBody", Title, Source.Name, elapsed.TotalSeconds),
                failed ? NotificationSeverity.Error : NotificationSeverity.Info,
                "console");
        }
    }
}
