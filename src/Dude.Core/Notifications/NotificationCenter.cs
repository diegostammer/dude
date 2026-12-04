using Dude.Core.Settings;

namespace Dude.Core.Notifications;

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>A notification; <paramref name="Group"/> lets the user mute a whole kind of message.</summary>
public sealed record Notification(string Title, string Message, NotificationSeverity Severity, string Group, DateTimeOffset Timestamp)
{
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Optional actions shown as buttons (label → action).</summary>
    public IReadOnlyList<KeyValuePair<string, Action>> Actions { get; init; } = [];
}

/// <summary>Keeps the notification history and decides how each one is shown.</summary>
public sealed class NotificationCenter(Func<NotificationSettings> settings, TimeProvider? clock = null)
{
    private readonly List<Notification> _history = [];
    private readonly HashSet<Guid> _unread = [];
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private const int MaxHistory = 500;

    /// <summary>Raised for every new notification; <c>ShowToast</c> says whether to pop up a toast.</summary>
    public event EventHandler<(Notification Notification, bool ShowToast)>? Posted;

    public IReadOnlyList<Notification> History => _history;

    public int UnreadCount => _unread.Count;

    public Notification Post(string title, string message, NotificationSeverity severity = NotificationSeverity.Info, string group = "general",
        IReadOnlyList<KeyValuePair<string, Action>>? actions = null)
    {
        var notification = new Notification(title, message, severity, group, _clock.GetUtcNow()) { Actions = actions ?? [] };
        _history.Insert(0, notification);
        if (_history.Count > MaxHistory)
        {
            _unread.Remove(_history[^1].Id);
            _history.RemoveAt(_history.Count - 1);
        }

        _unread.Add(notification.Id);
        var current = settings();
        var toast = current.ShowToasts && !current.MutedGroups.Contains(group, StringComparer.Ordinal);
        Posted?.Invoke(this, (notification, toast));
        return notification;
    }

    /// <summary>Seconds a toast stays visible: errors and warnings stay until dismissed; 0 means never auto-close.</summary>
    public TimeSpan? AutoCloseAfter(Notification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var seconds = settings().AutoCloseSeconds;
        return notification.Severity is NotificationSeverity.Error or NotificationSeverity.Warning || seconds <= 0
            ? null
            : TimeSpan.FromSeconds(seconds);
    }

    public void MarkAllRead() => _unread.Clear();

    public void Clear()
    {
        _history.Clear();
        _unread.Clear();
    }
}
