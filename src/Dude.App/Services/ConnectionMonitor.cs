using Avalonia.Threading;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;

namespace Dude.App.Services;

/// <summary>
/// Runs the connection housekeeping (<see cref="ConnectionManager.TickAsync"/>) on a timer: keep-alive pings, idle
/// disconnects and the rollback of forgotten transactions, telling the user about each as a notification. A session
/// the keep-alive found dead is closed (with its tunnels): the console or explorer that used it opens a fresh
/// connection the next time it is used.
/// </summary>
public sealed class ConnectionMonitor : IDisposable
{
    /// <summary>Notification group of connection housekeeping (can be muted in the notification settings).</summary>
    public const string Group = "connections";

    private readonly AppServices _services;
    private DispatcherTimer? _timer;
    private ConnectionManager? _watched;
    private bool _ticking;

    // The warning about an idle transaction is given once per idle stretch (the housekeeping repeats it every round).
    private readonly Dictionary<Connection, DateTimeOffset> _warned = [];

    public ConnectionMonitor(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>Time between housekeeping rounds.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The current time (tests move it forward).</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    public bool IsRunning => _timer is { IsEnabled: true };

    /// <summary>Starts the timer (again, with the current <see cref="Interval"/>).</summary>
    public void Start()
    {
        Stop();
        _timer = new DispatcherTimer(Interval, DispatcherPriority.Background, (_, _) => _ = TickAsync());
        _timer.Start();
    }

    public void Stop() => _timer?.Stop();

    /// <summary>One housekeeping round; rounds never overlap.</summary>
    public async Task TickAsync()
    {
        if (_ticking)
        {
            return;
        }

        _ticking = true;
        try
        {
            Watch(_services.Connections);
            await _services.Connections.TickAsync(Clock()).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _services.Notifications.Post(Loc.Instance["Monitor.Title"], e.Message, NotificationSeverity.Warning, Group);
        }
        finally
        {
            _ticking = false;
        }
    }

    /// <summary>Listens to the background events of the current connection manager (it is rebuilt when secrets change).</summary>
    private void Watch(ConnectionManager manager)
    {
        if (_watched == manager)
        {
            return;
        }

        _watched?.Background -= OnBackground;
        _watched = manager;
        manager.Background += OnBackground;
    }

    private void OnBackground(object? sender, ConnectionEvent e) => Dispatcher.UIThread.Post(() => Report(e));

    private void Report(ConnectionEvent e)
    {
        if (e.Kind == ConnectionEvent.IdleTransactionWarning)
        {
            if (_warned.TryGetValue(e.Connection, out var since) && since == e.Connection.LastUsed)
            {
                return;
            }

            _warned[e.Connection] = e.Connection.LastUsed;
        }
        else
        {
            _warned.Remove(e.Connection);
        }

        var (key, severity) = e.Kind switch
        {
            ConnectionEvent.Lost => ("Monitor.Lost", NotificationSeverity.Warning),
            ConnectionEvent.IdleDisconnect => ("Monitor.IdleDisconnect", NotificationSeverity.Info),
            ConnectionEvent.IdleTransactionWarning => ("Monitor.IdleTransactionWarning", NotificationSeverity.Warning),
            _ => ("Monitor.IdleTransactionRolledBack", NotificationSeverity.Warning),
        };
        _services.Notifications.Post(e.Connection.Source.Name, Loc.Instance[key], severity, Group);
        if (e.Kind == ConnectionEvent.Lost)
        {
            _ = e.Connection.DisposeAsync().AsTask();
        }
    }

    public void Dispose()
    {
        Stop();
        _watched?.Background -= OnBackground;
    }
}
