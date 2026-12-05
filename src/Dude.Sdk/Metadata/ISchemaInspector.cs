namespace Dude.Sdk.Metadata;

/// <summary>Which schemas an introspection covers.</summary>
public sealed record InspectionScope
{
    /// <summary>Schemas to load; empty means all non-system schemas.</summary>
    public IReadOnlyList<string> Schemas { get; init; } = [];

    /// <summary>Include system schemas (pg_catalog, information_schema, …).</summary>
    public bool IncludeSystem { get; init; }

    public IntrospectionLevel Level { get; init; } = IntrospectionLevel.Full;

    public static InspectionScope All { get; } = new();

    public static InspectionScope Of(params string[] schemas) => new() { Schemas = schemas };
}

/// <summary>Reads the database structure into the <see cref="DbObject"/> tree.</summary>
public interface ISchemaInspector
{
    /// <summary>Databases on the server (each a <see cref="ObjectKind.Database"/> node without children).</summary>
    Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the session's current database: schemas in <paramref name="scope"/> with their objects at its level,
    /// plus server-level objects (roles, tablespaces, extensions) as database children.
    /// </summary>
    Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default);

    /// <summary>Reloads one object (a table with its columns and keys, a view, a routine) for a fragment refresh.</summary>
    Task<DbObject?> InspectObjectAsync(DbObject target, CancellationToken cancellationToken = default);

    /// <summary>The server's own DDL for an object, or null when the engine cannot produce it.</summary>
    Task<string?> GetDefinitionAsync(DbObject target, CancellationToken cancellationToken = default);
}
