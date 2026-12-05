namespace Dude.Sdk.Metadata;

/// <summary>Kinds of database objects. Engine-specific variants use the closest kind plus <see cref="DbObject.Subtype"/>.</summary>
public enum ObjectKind
{
    DataSource,
    Database,
    Schema,
    Table,
    View,
    MaterializedView,
    ForeignTable,
    Column,
    Index,
    PrimaryKey,
    ForeignKey,
    UniqueKey,
    CheckConstraint,
    ExclusionConstraint,
    Trigger,
    Rule,
    Policy,
    Function,
    Procedure,
    Aggregate,
    Sequence,
    Type,
    Domain,
    Extension,
    Role,
    Tablespace,
    Collation,
    Operator,
    Cast,
    Language,
    ForeignDataWrapper,
    ForeignServer,
    UserMapping,
    Publication,
    Subscription,
    EventTrigger,
    TextSearchConfiguration,
    Statistics,
    Synonym,
    Package,
    Job,
    Other,
}

/// <summary>How much an introspection loads, cheapest first.</summary>
public enum IntrospectionLevel
{
    /// <summary>Object names and kinds only.</summary>
    NamesOnly,

    /// <summary>Names, columns, keys and indexes, but no routine or view sources.</summary>
    NoSources,

    /// <summary>Everything, including sources of views, routines and triggers.</summary>
    Full,
}

/// <summary>A table or view column.</summary>
public sealed record ColumnDetails(string DataType, bool Nullable, int Position)
{
    public string? Default { get; init; }

    public bool IsIdentity { get; init; }

    /// <summary>Expression of a generated (computed) column.</summary>
    public string? GeneratedExpression { get; init; }

    public string? Collation { get; init; }

    public bool IsGenerated => GeneratedExpression is not null;
}

/// <summary>Columns of a key or constraint; for foreign keys also the referenced side.</summary>
public sealed record KeyDetails(IReadOnlyList<string> Columns)
{
    public string? ReferencedSchema { get; init; }

    public string? ReferencedTable { get; init; }

    public IReadOnlyList<string> ReferencedColumns { get; init; } = [];

    public string? OnDelete { get; init; }

    public string? OnUpdate { get; init; }

    /// <summary>Check or exclusion expression.</summary>
    public string? Expression { get; init; }

    public bool Deferrable { get; init; }
}

/// <summary>An index.</summary>
public sealed record IndexDetails(IReadOnlyList<string> Columns, bool Unique)
{
    /// <summary>Access method, e.g. "btree", "gin".</summary>
    public string? Method { get; init; }

    /// <summary>Partial index predicate.</summary>
    public string? Predicate { get; init; }

    public bool IsPrimary { get; init; }
}

/// <summary>A function, procedure or aggregate.</summary>
public sealed record RoutineDetails(string Arguments, string? ReturnType)
{
    public string? Language { get; init; }

    /// <summary>Volatility or determinism marker, e.g. "immutable".</summary>
    public string? Volatility { get; init; }

    public bool ReturnsSet { get; init; }
}

/// <summary>
/// One node of the metadata tree (data source → databases → schemas → tables → columns, …). Drivers fill the
/// typed details that apply; anything else goes in <see cref="Properties"/>.
/// </summary>
public sealed class DbObject(ObjectKind kind, string name)
{
    private readonly List<DbObject> _children = [];

    public ObjectKind Kind { get; } = kind;

    public string Name { get; } = name;

    /// <summary>Engine-specific variant, e.g. "partitioned", "unlogged", "temporary", "enum".</summary>
    public string? Subtype { get; init; }

    /// <summary>Server-side identifier (e.g. an OID), used for fragment refreshes.</summary>
    public string? Id { get; init; }

    public DbObject? Parent { get; private set; }

    public IReadOnlyList<DbObject> Children => _children;

    public string? Comment { get; set; }

    public string? Owner { get; init; }

    /// <summary>System object (catalog schema, template database, built-in role).</summary>
    public bool IsSystem { get; init; }

    /// <summary>Server-side source: view query, routine body, trigger definition. Null until loaded.</summary>
    public string? Source { get; set; }

    /// <summary>Estimated rows (tables) or null when unknown.</summary>
    public long? RowEstimate { get; init; }

    /// <summary>Size on disk in bytes, when known.</summary>
    public long? SizeBytes { get; init; }

    public ColumnDetails? Column { get; init; }

    public KeyDetails? Key { get; init; }

    public IndexDetails? Index { get; init; }

    public RoutineDetails? Routine { get; init; }

    /// <summary>Introspection level this node (and its children) was loaded at.</summary>
    public IntrospectionLevel Level { get; set; } = IntrospectionLevel.Full;

    /// <summary>When this node was last introspected (UTC).</summary>
    public DateTimeOffset? RefreshedAt { get; set; }

    public Dictionary<string, string> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Adds a child and returns it, for fluent tree building.</summary>
    public DbObject Add(DbObject child)
    {
        ArgumentNullException.ThrowIfNull(child);
        child.Parent?._children.Remove(child);
        child.Parent = this;
        _children.Add(child);
        return child;
    }

    /// <summary>Replaces the child with the same kind and name (fragment refresh), or adds it.</summary>
    public DbObject Replace(DbObject child)
    {
        ArgumentNullException.ThrowIfNull(child);
        var index = _children.FindIndex(c => c.Kind == child.Kind && c.Name == child.Name);
        if (index < 0)
        {
            return Add(child);
        }

        _children[index].Parent = null;
        child.Parent?._children.Remove(child);
        child.Parent = this;
        _children[index] = child;
        return child;
    }

    public bool Remove(DbObject child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!_children.Remove(child))
        {
            return false;
        }

        child.Parent = null;
        return true;
    }

    public IEnumerable<DbObject> ChildrenOf(ObjectKind kind) => _children.Where(c => c.Kind == kind);

    /// <summary>First child of <paramref name="kind"/> named <paramref name="name"/> (exact match first, then case-insensitive).</summary>
    public DbObject? Find(ObjectKind kind, string name) =>
        _children.FirstOrDefault(c => c.Kind == kind && c.Name == name)
        ?? _children.FirstOrDefault(c => c.Kind == kind && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>This node and every node below it, depth first.</summary>
    public IEnumerable<DbObject> Descendants()
    {
        yield return this;
        foreach (var child in _children)
        {
            foreach (var node in child.Descendants())
            {
                yield return node;
            }
        }
    }

    /// <summary>Name of the schema this object is in (or is), or null for objects outside schemas (databases, roles).</summary>
    public string? SchemaName => Ancestor(ObjectKind.Schema)?.Name;

    /// <summary>Nearest ancestor (or this node) of <paramref name="kind"/>.</summary>
    public DbObject? Ancestor(ObjectKind kind)
    {
        for (var node = this; node is not null; node = node.Parent)
        {
            if (node.Kind == kind)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>Names from the database down to this node, e.g. ["shop", "public", "orders"].</summary>
    public IReadOnlyList<string> Path
    {
        get
        {
            var names = new List<string>();
            for (var node = this; node is not null && node.Kind != ObjectKind.DataSource; node = node.Parent)
            {
                names.Add(node.Name);
            }

            names.Reverse();
            return names;
        }
    }

    public override string ToString() => $"{Kind} {string.Join('.', Path)}";
}
