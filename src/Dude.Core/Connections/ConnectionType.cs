using Dude.Sdk.Sessions;

namespace Dude.Core.Connections;

/// <summary>
/// A class of connection with the defaults that suit it: colour, icon, transaction mode, statement guard and an
/// optional watermark. Development, Test and Production come built in; users add their own (Staging, QA, Sandbox…),
/// and can edit, rename or remove the built-in ones.
/// </summary>
public sealed record ConnectionType
{
    public required string Name { get; init; }

    /// <summary>Colour (#RRGGBB) used when a data source has none of its own.</summary>
    public string Color { get; init; } = "#5B8DEF";

    /// <summary>Icon name shown next to data sources of this type; null shows none.</summary>
    public string? Icon { get; init; }

    /// <summary>Marks a built-in type the user removed (only stored to hide it).</summary>
    public bool Removed { get; init; }

    public TransactionMode TransactionMode { get; init; } = TransactionMode.Auto;

    public SafeModeLevel SafeMode { get; init; } = SafeModeLevel.Off;

    /// <summary>Show the connection type as a watermark in editors and grids.</summary>
    public bool Watermark { get; init; }

    /// <summary>The watermark's text; null shows the type's name.</summary>
    public string? WatermarkText { get; init; }

    /// <summary>Font size of the watermark.</summary>
    public double WatermarkSize { get; init; } = 44;

    /// <summary>Colour (#RRGGBB) of the watermark; null uses the type's colour.</summary>
    public string? WatermarkColor { get; init; }

    /// <summary>Roll back transactions left idle this many minutes (0 = never), unless the data source says otherwise.</summary>
    public int IdleTransactionMinutes { get; init; }

    /// <summary>Close connections left unused this many minutes (0 = never), unless the data source says otherwise.</summary>
    public int IdleDisconnectMinutes { get; init; }
}

/// <summary>A watermark as it is drawn: its text, font size and colour (#RRGGBB).</summary>
public sealed record WatermarkLook(string Text, double Size, string Color);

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

    /// <summary>Colour of a type nobody defined (a data source naming a type that was removed elsewhere).</summary>
    public const string NeutralColor = "#8B949E";

    /// <summary>
    /// The types to offer, in order: the built-in ones (replaced by a custom type of the same name, hidden when
    /// removed), then the custom ones.
    /// </summary>
    public static IReadOnlyList<ConnectionType> All(IEnumerable<ConnectionType>? custom = null)
    {
        var own = (custom ?? []).ToList();
        ConnectionType? Own(string name) => own.Find(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        return [.. BuiltIn.Select(b => Own(b.Name) ?? b)
            .Concat(own.Where(t => !IsBuiltIn(t.Name)))
            .Where(t => !t.Removed)];
    }

    public static bool IsBuiltIn(string? name) => BuiltIn.Any(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Finds a type by name among <paramref name="custom"/> types first, then the built-in ones. Without a name it is the
    /// first type offered; a name nobody defines gives a neutral type of that name (default behaviour, grey).
    /// </summary>
    public static ConnectionType Find(string? name, IEnumerable<ConnectionType>? custom = null)
    {
        var all = All(custom);
        if (string.IsNullOrWhiteSpace(name))
        {
            return all.Count > 0 ? all[0] : BuiltIn[0];
        }

        return all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? new ConnectionType { Name = name.Trim(), Color = NeutralColor };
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

    /// <summary>
    /// The watermark consoles, table editors and grids of a data source show: the data source's own (shown or hidden,
    /// text, size, colour) wins over its type's; null when none is shown.
    /// </summary>
    public static WatermarkLook? WatermarkOf(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var type = Find(source.ConnectionType, custom);
        var own = source.Watermark;
        return own?.Show ?? type.Watermark
            ? new WatermarkLook(own?.Text ?? type.WatermarkText ?? type.Name, own?.Size ?? type.WatermarkSize, own?.Color ?? type.WatermarkColor ?? type.Color)
            : null;
    }

    public static int IdleTransactionMinutesOf(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.IdleTransactionMinutes > 0 ? source.IdleTransactionMinutes : Find(source.ConnectionType, custom).IdleTransactionMinutes;
    }

    /// <summary>Minutes of disuse after which a connection is closed: the data source's own limit, else its type's (0 = never).</summary>
    public static int IdleDisconnectMinutesOf(DataSource source, IEnumerable<ConnectionType>? custom = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.IdleDisconnectMinutes > 0 ? source.IdleDisconnectMinutes : Find(source.ConnectionType, custom).IdleDisconnectMinutes;
    }
}
