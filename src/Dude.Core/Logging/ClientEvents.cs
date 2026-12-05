using System.Data.Common;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Dude.Core.Logging;

/// <summary>
/// The database client libraries' events as a log channel (category <see cref="Category"/>), for diagnosing what DUDE
/// sends: every command the drivers run, the explorer's and tools' own included, with errors as warnings. SqlClient
/// reports through its diagnostic listener; Npgsql and MySqlConnector through their activity sources. Nothing is
/// recorded until <see cref="Enabled"/> is set.
/// </summary>
public sealed class ClientEventChannel : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    /// <summary>The log category of the channel.</summary>
    public const string Category = "Client";

    internal const string SqlClientListener = "SqlClientDiagnosticListener";

    private static readonly string[] ActivitySources = ["Npgsql", "MySqlConnector"];

    private readonly ILogger _logger;
    private readonly ActivityListener _activities;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly Lock _gate = new();

    public ClientEventChannel(ILogger logger)
    {
        _logger = logger;
        _activities = new ActivityListener
        {
            ShouldListenTo = source => ActivitySources.Contains(source.Name),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => Enabled ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
            ActivityStopped = OnActivityStopped,
        };
        ActivitySource.AddActivityListener(_activities);
        lock (_gate)
        {
            _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }
    }

    /// <summary>Whether the events are recorded.</summary>
    public bool Enabled { get; set; }

    public void Dispose()
    {
        _activities.Dispose();
        lock (_gate)
        {
            _subscriptions.ForEach(s => s.Dispose());
            _subscriptions.Clear();
        }
    }

    void IObserver<DiagnosticListener>.OnNext(DiagnosticListener value)
    {
        if (value.Name == SqlClientListener)
        {
            lock (_gate)
            {
                _subscriptions.Add(value.Subscribe(this, (_, _, _) => Enabled));
            }
        }
    }

    void IObserver<DiagnosticListener>.OnCompleted()
    {
    }

    void IObserver<DiagnosticListener>.OnError(Exception error)
    {
    }

    void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> value) => OnSqlClient(value.Key, value.Value);

    void IObserver<KeyValuePair<string, object?>>.OnCompleted()
    {
    }

    void IObserver<KeyValuePair<string, object?>>.OnError(Exception error)
    {
    }

    private void OnActivityStopped(Activity activity)
    {
        var text = (activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement")) as string;
        if (!Enabled || text is null)
        {
            return;
        }

        var database = (activity.GetTagItem("db.namespace") ?? activity.GetTagItem("db.name")) as string;
        Write(activity.Source.Name, database, text, activity.Status == ActivityStatusCode.Error ? activity.StatusDescription ?? string.Empty : null);
    }

    /// <summary>A SqlClient event: commands done or failed (the payload's Command and Exception properties).</summary>
    internal void OnSqlClient(string name, object? payload)
    {
        if (!Enabled || Property(payload, "Command") is not DbCommand command)
        {
            return;
        }

        if (name.EndsWith("WriteCommandAfter", StringComparison.Ordinal))
        {
            Write("SqlClient", command.Connection?.Database, command.CommandText, null);
        }
        else if (name.EndsWith("WriteCommandError", StringComparison.Ordinal))
        {
            Write("SqlClient", command.Connection?.Database, command.CommandText, (Property(payload, "Exception") as Exception)?.Message ?? string.Empty);
        }
    }

    private static object? Property(object? payload, string name) => payload?.GetType().GetProperty(name)?.GetValue(payload);

    private void Write(string library, string? database, string text, string? error)
    {
        var line = string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (error is null)
        {
            _logger.LogInformation("{Library} [{Database}] {Command}", library, database, line);
        }
        else
        {
            _logger.LogWarning("{Library} [{Database}] {Command}: {Error}", library, database, line, error);
        }
    }
}
