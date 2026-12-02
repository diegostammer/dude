using Dude.Sdk.Sessions;

namespace Dude.Core.Connections;

/// <summary>
/// A class of connection (Development, Test, Production or custom) with the defaults that suit it: colour,
/// transaction mode, statement guard and an optional watermark for production.
/// </summary>
public sealed record ConnectionType
{
    public required string Name { get; init; }

    /// <summary>Colour (#RRGGBB) used when a data source has none of its own.</summary>
    public string Color { get; init; } = "#5B8DEF";

    public TransactionMode TransactionMode { get; init; } = TransactionMode.Auto;

    public SafeModeLevel SafeMode { get; init; } = SafeModeLevel.Off;

    /// <summary>Show the connection type as a watermark in editors and grids.</summary>
    public bool Watermark { get; init; }

    /// <summary>Roll back transactions left idle this many minutes (0 = never), unless the data source says otherwise.</summary>
    public int IdleTransactionMinutes { get; init; }
}

/// <summary>Built-in connection types and resolution of a data source's effective settings.</summary>
public static class ConnectionTypes
{
    public const string Development = "Development";
    public const string Test = "Test";
    public const string Production = "Production";

    public static IReadOnlyList<ConnectionType> BuiltIn { get; } =
    [
        new() { Name = Development, Color = "#3FB950" },
        new() { Name = Test, Color = "#D29922", SafeMode = SafeModeLevel.ConfirmDestructive },
        new()
        {
            Name = Production, Color = "#F85149", TransactionMode = TransactionMode.Manual, SafeMode = SafeModeLevel.ConfirmChanges,
            Watermark = true, IdleTransactionMinutes = 15,
        },
    ];

    /// <summary>Finds a type by name among <paramref name="custom"/> types first, then the built-in ones; falls back to Development.</summary>
    public static ConnectionType Find(string? name, IEnumerable<ConnectionType>? custom = null)
    {
        var all = (custom ?? []).Concat(BuiltIn);
        return all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? BuiltIn[0];
    }

    /// <summary>The colour a data source shows: its own, else its type's.</summary>
    public static string ColorOf(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Color ?? Find(source.ConnectionType, custom).Color;
    }

    public static TransactionMode TransactionModeOf(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.TransactionMode ?? Find(source.ConnectionType, custom).TransactionMode;
    }

    /// <summary>Effective statement guard: read-only wins, then the data source's level, then its type's.</summary>
    public static SafeModeLevel SafeModeOf(DataSource source, IEnumerable<ConnectionType>? custom = null, SafeModeLevel organizationMinimum = SafeModeLevel.Off)
    {
        ArgumentNullException.ThrowIfNull(source);
        var level = source.ReadOnly ? SafeModeLevel.ReadOnly : source.SafeMode ?? Find(source.ConnectionType, custom).SafeMode;
        return level < organizationMinimum ? organizationMinimum : level;
    }

    public static int IdleTransactionMinutesOf(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.IdleTransactionMinutes > 0 ? source.IdleTransactionMinutes : Find(source.ConnectionType, custom).IdleTransactionMinutes;
    }
}
