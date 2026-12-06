using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;

namespace Dude.Sdk.Drivers;

/// <summary>What kind of data an engine stores; the UI picks its editors from it.</summary>
public enum EngineFamily
{
    Relational,
    Document,
    KeyValue,
    Graph,
    Search,
    WideColumn,
    TimeSeries,
    Analytical,
}

/// <summary>Value type of a driver property, used to render its editor.</summary>
public enum DriverPropertyType
{
    Text,
    Number,
    Boolean,
    Choice,
    File,
    Secret,
}

/// <summary>One tunable driver option (e.g. PostgreSQL's <c>sslnegotiation</c>), with its default.</summary>
public sealed record DriverProperty(string Name, DriverPropertyType Type, string? DefaultValue, string Description)
{
    /// <summary>Allowed values for <see cref="DriverPropertyType.Choice"/>.</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>Group shown in the driver properties editor (e.g. "Network", "Performance").</summary>
    public string Category { get; init; } = "General";

    /// <summary>Choices that weaken the connection's security: the user confirms them before they are set.</summary>
    public IReadOnlyList<string> ConfirmChoices { get; init; } = [];

    /// <summary>The option works only when DUDE runs on Windows (SQL Server's shared memory): other systems do not offer it.</summary>
    public bool WindowsOnly { get; init; }
}

/// <summary>Static facts about a driver, known before connecting.</summary>
public sealed record DriverInfo
{
    /// <summary>Stable identifier stored in data sources, e.g. "postgresql".</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    public EngineFamily Family { get; init; } = EngineFamily.Relational;

    public int DefaultPort { get; init; }

    public string? DefaultDatabase { get; init; }

    public string? DefaultUser { get; init; }

    /// <summary>URL schemes this driver parses, e.g. "postgresql", "postgres", "jdbc:postgresql".</summary>
    public IReadOnlyList<string> UrlSchemes { get; init; } = [];

    /// <summary>Products that speak this driver's protocol (e.g. CockroachDB, TimescaleDB for PostgreSQL).</summary>
    public IReadOnlyList<string> CompatibleProducts { get; init; } = [];

    /// <summary>Version of the client library the driver uses.</summary>
    public string? ClientVersion { get; init; }

    public bool SupportsSocket { get; init; }

    public bool SupportsTls { get; init; } = true;

    /// <summary>
    /// The engine has one level of namespaces, which it calls databases (MySQL, MariaDB): the inspector returns them as
    /// the schemas of a single catalog node, and user interfaces call them databases and skip the catalog level.
    /// </summary>
    public bool SchemasAreDatabases { get; init; }

    public IReadOnlyList<DriverProperty> Properties { get; init; } = [];

    /// <summary>Accepts a URL whose scheme is one of <see cref="UrlSchemes"/> (case-insensitive).</summary>
    public bool Accepts(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return UrlSchemes.Any(s => url.StartsWith(s + ":", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A database driver: parses and builds connection URLs and opens sessions.</summary>
public interface IDriver
{
    DriverInfo Info { get; }

    SqlDialect Dialect { get; }

    /// <summary>Parses a connection URL or connection string into settings (without resolving secrets).</summary>
    ConnectionSettings ParseUrl(string url);

    /// <summary>Builds a URL from settings, never including the password.</summary>
    string BuildUrl(ConnectionSettings settings);

    /// <summary>
    /// Why these settings cannot connect from this computer whatever the password (a transport its operating system does
    /// not have), or null when they may: checked before anyone is asked for a password.
    /// </summary>
    string? CannotConnectHere(ConnectionSettings settings) => null;

    /// <summary>Opens a session. The caller owns and disposes it.</summary>
    Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Builds INSERT/UPDATE/DELETE for edited grid rows, with this engine's parameter markers.</summary>
    Editing.DmlBuilder CreateDmlBuilder() => new(Dialect);

    /// <summary>The engine's native dump and restore clients, or null when it has none.</summary>
    Backup.INativeBackupTools? BackupTools => null;

    /// <summary>Forms and statements that create and change objects, or null when the engine has none.</summary>
    Design.IObjectDesigner? Designer => null;

    /// <summary>Forward and reverse engineering of data models, or null when the engine has none.</summary>
    Modeling.IModelSql? ModelSql => null;

    /// <summary>The routine debugger, or null when the engine has none.</summary>
    Debugging.IRoutineDebugger? Debugger => null;

    /// <summary>Builds the statements that run functions and procedures with arguments, or null when the engine has none.</summary>
    Routines.IRoutineCaller? RoutineCaller => null;

    /// <summary>
    /// Servers of this engine found on this machine and the local network (SQL Server's browser service), listening for
    /// <paramref name="wait"/>; none for engines that cannot be discovered.
    /// </summary>
    Task<IReadOnlyList<DiscoveredServer>> DiscoverAsync(TimeSpan wait, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DiscoveredServer>>([]);

    /// <summary>Closes the idle server connections the driver keeps pooled for reuse (nothing for drivers without a pool).</summary>
    void ClearPools()
    {
    }
}
