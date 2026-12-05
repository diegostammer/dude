using System.Collections.Concurrent;
using System.Text.Json;

namespace Dude.Core.Connections;

/// <summary>
/// Temporary write access to read-only data sources ("unlock for 5 minutes"), shared by every console and data
/// editor, and the safe mode that results: an unlocked read-only data source confirms each change instead.
/// </summary>
public sealed class WriteUnlocks(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _until = new();

    /// <summary>Raised with the data source id when it is unlocked or locked again.</summary>
    public event EventHandler<Guid>? Changed;

    public void Unlock(Guid dataSourceId, TimeSpan duration)
    {
        _until[dataSourceId] = _clock.GetUtcNow() + duration;
        Changed?.Invoke(this, dataSourceId);
    }

    public void Lock(Guid dataSourceId)
    {
        if (_until.TryRemove(dataSourceId, out _))
        {
            Changed?.Invoke(this, dataSourceId);
        }
    }

    /// <summary>When the unlock ends, or null when the data source is not unlocked (any more).</summary>
    public DateTimeOffset? UnlockedUntil(Guid dataSourceId) =>
        _until.TryGetValue(dataSourceId, out var until) && until > _clock.GetUtcNow() ? until : null;

    /// <summary>The safe mode to apply: the data source's own, with an unlocked read-only one confirming changes.</summary>
    public SafeModeLevel Effective(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var level = ConnectionTypes.SafeModeOf(source, custom);
        return level == SafeModeLevel.ReadOnly && UnlockedUntil(source.Id) is not null ? SafeModeLevel.ConfirmChanges : level;
    }
}

/// <summary>Hides the values of columns whose names look sensitive (passwords, tokens, card numbers…).</summary>
public static class ColumnMasking
{
    public const string DefaultPatterns = "password, passwd, secret, token, api_key, ssn, credit_card, card_number, cvv, iban";

    /// <summary>What a masked value shows instead.</summary>
    public const string Mask = "••••••";

    /// <summary>True when the column name contains one of the comma-separated patterns (any case).</summary>
    public static bool IsSensitive(string column, string patterns)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(patterns);
        return patterns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(p => column.Contains(p, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>The last script of each data source's consoles, kept between sessions ("open recent script").</summary>
public sealed class RecentScripts(string file)
{
    private readonly object _lock = new();
    private Dictionary<Guid, string>? _scripts;

    private Dictionary<Guid, string> Scripts
    {
        get
        {
            if (_scripts is null)
            {
                try
                {
                    _scripts = JsonSerializer.Deserialize<Dictionary<Guid, string>>(File.ReadAllText(file)) ?? [];
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                {
                    _scripts = [];
                }
            }

            return _scripts;
        }
    }

    /// <summary>Remembers a data source's script (blank text is ignored).</summary>
    public void Remember(Guid dataSourceId, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Trim().Length == 0)
        {
            return;
        }

        lock (_lock)
        {
            Scripts[dataSourceId] = text;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            File.WriteAllText(file, JsonSerializer.Serialize(Scripts));
        }
    }

    public string? Latest(Guid dataSourceId)
    {
        lock (_lock)
        {
            return Scripts.GetValueOrDefault(dataSourceId);
        }
    }
}
