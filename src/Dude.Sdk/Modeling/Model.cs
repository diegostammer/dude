namespace Dude.Sdk.Modeling;

/// <summary>
/// An engine-neutral data model: schemas with their tables, views and routines, diagrams that show them, SQL scripts,
/// notes, users and roles with privileges, and user data types. Engines add forward and reverse engineering
/// (<see cref="IModelSql"/>); everything else (diagrams, validation, reports) works on this model alone.
/// Stored as JSON (docs/model-format.md).
/// </summary>
public sealed class DataModel
{
    /// <summary>The storage format version this model was written with.</summary>
    public int FormatVersion { get; set; } = 1;

    public string Name { get; set; } = "Model";

    /// <summary>
    /// The engine the model targets: the id of the driver whose forward and reverse engineering it uses ("mysql" for
    /// MySQL and MariaDB, "sqlserver" for SQL Server and Azure SQL). The version is <see cref="ModelOptions.TargetVersion"/>.
    /// </summary>
    public string Engine { get; set; } = "mysql";

    public List<ModelSchema> Schemas { get; set; } = [];

    public List<ModelDiagram> Diagrams { get; set; } = [];

    public List<ModelScript> Scripts { get; set; } = [];

    public List<ModelNote> Notes { get; set; } = [];

    /// <summary>Users and roles, with their privileges.</summary>
    public List<ModelUser> Users { get; set; } = [];

    public List<ModelDataType> DataTypes { get; set; } = [];

    public ModelOptions Options { get; set; } = new();

    /// <summary>Every table of every schema, with its schema.</summary>
    public IEnumerable<(ModelSchema Schema, ModelTable Table)> AllTables() =>
        Schemas.SelectMany(s => s.Tables.Select(t => (s, t)));

    /// <summary>The schema, table, view, routine, routine group, sequence, synonym or data type with this id, or null.</summary>
    public object? Find(string id) =>
        Schemas.FirstOrDefault(s => s.Id == id) as object
        ?? Schemas.SelectMany(s => s.Tables).FirstOrDefault(t => t.Id == id) as object
        ?? Schemas.SelectMany(s => s.Views).FirstOrDefault(v => v.Id == id) as object
        ?? Schemas.SelectMany(s => s.Routines).FirstOrDefault(r => r.Id == id) as object
        ?? Schemas.SelectMany(s => s.RoutineGroups).FirstOrDefault(g => g.Id == id) as object
        ?? Schemas.SelectMany(s => s.Sequences).FirstOrDefault(q => q.Id == id) as object
        ?? Schemas.SelectMany(s => s.Synonyms).FirstOrDefault(y => y.Id == id) as object
        ?? DataTypes.FirstOrDefault(t => t.Id == id);

    /// <summary>The schema that holds the object with this id, or null.</summary>
    public ModelSchema? SchemaOf(string id) => Schemas.FirstOrDefault(s =>
        s.Tables.Any(t => t.Id == id) || s.Views.Any(v => v.Id == id) || s.Routines.Any(r => r.Id == id) || s.RoutineGroups.Any(g => g.Id == id)
        || s.Sequences.Any(q => q.Id == id) || s.Synonyms.Any(y => y.Id == id));

    /// <summary>A new short id for a model object.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..12];
}

/// <summary>Defaults a model uses for new objects and for drawing its diagrams.</summary>
public sealed class ModelOptions
{
    /// <summary>The server version generated scripts target ("5.7", "8.0", …).</summary>
    public string TargetVersion { get; set; } = "8.0";

    // ---- Naming templates: {table}, {column}, {stable} and {scolumn} (the referencing side), {dtable} and {dcolumn} (the referenced side), {n} ----
    public string PrimaryKeyColumn { get; set; } = "id";

    public string PrimaryKeyType { get; set; } = "INT";

    public string ColumnName { get; set; } = "column{n}";

    public string ColumnType { get; set; } = "VARCHAR(45)";

    public string ForeignKeyName { get; set; } = "fk_{stable}_{dtable}{n}";

    public string ForeignKeyColumn { get; set; } = "{dtable}_{dcolumn}";

    public string AssociativeTable { get; set; } = "{stable}_{dtable}";

    public string IndexName { get; set; } = "{column}_idx";

    public string ForeignKeyOnDelete { get; set; } = "NO ACTION";

    public string ForeignKeyOnUpdate { get; set; } = "NO ACTION";

    // ---- Display ----
    public bool ShowColumnTypes { get; set; } = true;

    /// <summary>Shows PK, NN, UQ, AI … after each column.</summary>
    public bool ShowColumnFlags { get; set; }

    public bool ShowSchemaNames { get; set; }

    /// <summary>At most this many columns per table (0: all).</summary>
    public int MaxColumns { get; set; }

    /// <summary>ENUM and SET value lists are cut to this many characters (0: whole).</summary>
    public int MaxEnumLength { get; set; } = 20;

    // ---- Relationships ----
    /// <summary>Relationship captions (the foreign key names) on the lines.</summary>
    public bool ShowCaptions { get; set; }

    /// <summary>Small hops where relationship lines cross.</summary>
    public bool ShowLineCrossings { get; set; } = true;

    // ---- Colours and fonts ----
    public string TableColor { get; set; } = "#4F8FC0";

    public string ViewColor { get; set; } = "#D9A441";

    public string RoutineGroupColor { get; set; } = "#5FA86F";

    public string LayerColor { get; set; } = "#E8ECF5";

    public string NoteColor { get; set; } = "#FFF6BF";

    public string FontFamily { get; set; } = "Inter";

    public double FontSize { get; set; } = 11;

    // ---- Grid ----
    public bool ShowGrid { get; set; } = true;

    public bool SnapToGrid { get; set; } = true;

    public double GridSize { get; set; } = 10;
}

public sealed class ModelSchema
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    public string? Charset { get; set; }

    public string? Collation { get; set; }

    public string? Comment { get; set; }

    public List<ModelTable> Tables { get; set; } = [];

    public List<ModelView> Views { get; set; } = [];

    public List<ModelRoutine> Routines { get; set; } = [];

    public List<ModelRoutineGroup> RoutineGroups { get; set; } = [];

    /// <summary>Number generators (SQL Server, MariaDB, Oracle, PostgreSQL).</summary>
    public List<ModelSequence> Sequences { get; set; } = [];

    /// <summary>Other names of objects (SQL Server, Oracle).</summary>
    public List<ModelSynonym> Synonyms { get; set; } = [];

    public ModelTable? Table(string name) => Tables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
}

public sealed class ModelTable
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    public string? Comment { get; set; }

    public string? Engine { get; set; }

    public string? Charset { get; set; }

    public string? Collation { get; set; }

    public string? RowFormat { get; set; }

    public string? AutoIncrement { get; set; }

    public string? KeyBlockSize { get; set; }

    public string? StatsPersistent { get; set; }

    /// <summary>Kept in memory (SQL Server In-Memory OLTP).</summary>
    public bool MemoryOptimized { get; set; }

    /// <summary>SCHEMA_AND_DATA or SCHEMA_ONLY for a memory-optimized table; null for the default (SCHEMA_AND_DATA).</summary>
    public string? Durability { get; set; }

    /// <summary>System-versioned (temporal): the server keeps old rows in <see cref="HistoryTable"/>; the period columns are the two with <see cref="ModelColumn.GeneratedAlways"/>.</summary>
    public bool SystemVersioned { get; set; }

    /// <summary>The history table of a system-versioned table ("schema.name" or "name"), or null for the server's own name.</summary>
    public string? HistoryTable { get; set; }

    /// <summary>"node" or "edge" for a graph table (SQL Server), or null.</summary>
    public string? Graph { get; set; }

    /// <summary>The filegroup (SQL Server) or tablespace the table is stored in, or null for the default.</summary>
    public string? Filegroup { get; set; }

    /// <summary>Data compression: NONE, ROW or PAGE (SQL Server), or null for none.</summary>
    public string? Compression { get; set; }

    public List<ModelColumn> Columns { get; set; } = [];

    public List<ModelIndex> Indexes { get; set; } = [];

    public List<ModelForeignKey> ForeignKeys { get; set; } = [];

    public List<ModelCheck> Checks { get; set; } = [];

    public List<ModelTrigger> Triggers { get; set; } = [];

    public ModelPartitioning? Partitioning { get; set; }

    /// <summary>Rows written as INSERT statements by forward engineering (values as SQL literals, null for NULL).</summary>
    public List<List<string?>> Inserts { get; set; } = [];

    public ModelColumn? Column(string name) => Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    [System.Text.Json.Serialization.JsonIgnore] // derived from the indexes, not stored
    public ModelIndex? PrimaryKey => Indexes.FirstOrDefault(i => i.Kind == IndexKind.Primary);

    public bool IsPrimary(string column) => PrimaryKey?.Columns.Any(c => string.Equals(c.Column, column, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The column is alone in a unique index.</summary>
    public bool IsUnique(string column) =>
        Indexes.Any(i => i.Kind == IndexKind.Unique && i.Columns.Count == 1 && string.Equals(i.Columns[0].Column, column, StringComparison.OrdinalIgnoreCase));

    public bool IsForeignKey(string column) =>
        ForeignKeys.Any(f => f.Columns.Contains(column, StringComparer.OrdinalIgnoreCase));
}

public sealed class ModelColumn
{
    public string Name { get; set; } = string.Empty;

    /// <summary>The data type as written, with its length or values ("VARCHAR(45)", "ENUM('a','b')").</summary>
    public string Type { get; set; } = "INT";

    public bool NotNull { get; set; }

    public bool Unsigned { get; set; }

    public bool ZeroFill { get; set; }

    public bool Binary { get; set; }

    public bool AutoIncrement { get; set; }

    /// <summary>The default as SQL (a literal, NULL or an expression), or null for none.</summary>
    public string? Default { get; set; }

    public string? OnUpdate { get; set; }

    /// <summary>The expression of a generated column, or null.</summary>
    public string? Generated { get; set; }

    /// <summary>A generated column is stored (not virtual).</summary>
    public bool Stored { get; set; }

    public string? Charset { get; set; }

    public string? Collation { get; set; }

    public string? Comment { get; set; }

    /// <summary>The first value of an identity (auto-increment) column, or null for 1.</summary>
    public string? IdentitySeed { get; set; }

    /// <summary>The step of an identity column, or null for 1.</summary>
    public string? IdentityIncrement { get; set; }

    /// <summary>A sparse column: NULLs take no space (SQL Server).</summary>
    public bool Sparse { get; set; }

    /// <summary>"ROW START" or "ROW END": a period column of a system-versioned table the server fills; null for others.</summary>
    public string? GeneratedAlways { get; set; }

    /// <summary>Left out of SELECT * (SQL Server period columns).</summary>
    public bool Hidden { get; set; }

    /// <summary>
    /// While a table is edited: the name the column has on the server (or in the saved table), so that a change becomes
    /// CHANGE COLUMN rather than DROP and ADD. Not stored.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OldName { get; set; }

    public ModelColumn Clone() => (ModelColumn)MemberwiseClone();
}

public enum IndexKind
{
    Primary,
    Unique,
    Index,
    FullText,
    Spatial,

    /// <summary>A column store (SQL Server): clustered, the whole table, or nonclustered on chosen columns.</summary>
    Columnstore,

    /// <summary>An index on the paths of a JSON column (SQL Server 2025).</summary>
    Json,

    /// <summary>An approximate nearest-neighbour index on a vector column (SQL Server 2025).</summary>
    Vector,
}

public sealed class ModelIndex
{
    public string Name { get; set; } = string.Empty;

    public IndexKind Kind { get; set; } = IndexKind.Index;

    public List<ModelIndexColumn> Columns { get; set; } = [];

    /// <summary>BTREE or HASH, or null for the engine's default.</summary>
    public string? Using { get; set; }

    public string? Comment { get; set; }

    public string? KeyBlockSize { get; set; }

    /// <summary>The full-text parser plugin.</summary>
    public string? Parser { get; set; }

    public bool Visible { get; set; } = true;

    /// <summary>The table's rows are stored in this index's order (SQL Server); null for the engine's default (the primary key).</summary>
    public bool? Clustered { get; set; }

    /// <summary>Columns stored in the index's leaf level without being keys (SQL Server INCLUDE).</summary>
    public List<string> Included { get; set; } = [];

    /// <summary>The WHERE predicate of a filtered index, or null.</summary>
    public string? Filter { get; set; }

    /// <summary>Buckets of a hash index of a memory-optimized table.</summary>
    public int? BucketCount { get; set; }

    /// <summary>Further options as SQL: a JSON index's FOR ('$.path', …) or a vector index's WITH (METRIC = 'cosine').</summary>
    public string? Options { get; set; }

    /// <summary>A shallow copy (its column lists are shared).</summary>
    public ModelIndex Clone() => (ModelIndex)MemberwiseClone();
}

public sealed class ModelIndexColumn
{
    public string Column { get; set; } = string.Empty;

    /// <summary>Prefix length, or null for the whole value.</summary>
    public int? Length { get; set; }

    public bool Descending { get; set; }
}

public sealed class ModelForeignKey
{
    public string Name { get; set; } = string.Empty;

    public List<string> Columns { get; set; } = [];

    /// <summary>The referenced table's schema, or null for the table's own.</summary>
    public string? ReferencedSchema { get; set; }

    public string ReferencedTable { get; set; } = string.Empty;

    public List<string> ReferencedColumns { get; set; } = [];

    public string? OnDelete { get; set; }

    public string? OnUpdate { get; set; }

    /// <summary>At most one referencing row per referenced row (1:1); else 1:n.</summary>
    public bool OneToOne { get; set; }

    /// <summary>The key's columns are part of the referencing table's primary key.</summary>
    public bool Identifying { get; set; }

    /// <summary>Every referencing row has a parent (the columns are NOT NULL).</summary>
    public bool Mandatory { get; set; } = true;

    /// <summary>Shown as the line's caption, or null for the key's name.</summary>
    public string? Caption { get; set; }
}

public sealed class ModelCheck
{
    public string Name { get; set; } = string.Empty;

    public string Expression { get; set; } = string.Empty;

    public bool Enforced { get; set; } = true;
}

public sealed class ModelTrigger
{
    public string Name { get; set; } = string.Empty;

    /// <summary>BEFORE or AFTER.</summary>
    public string Timing { get; set; } = "BEFORE";

    /// <summary>INSERT, UPDATE or DELETE.</summary>
    public string Event { get; set; } = "INSERT";

    /// <summary>The statement the trigger runs (a single statement or BEGIN … END).</summary>
    public string Body { get; set; } = "BEGIN\nEND";

    /// <summary>"FOLLOWS other" or "PRECEDES other", or null.</summary>
    public string? Order { get; set; }
}

public sealed class ModelPartitioning
{
    /// <summary>RANGE, LIST, HASH, KEY, RANGE COLUMNS, LIST COLUMNS, LINEAR HASH or LINEAR KEY.</summary>
    public string Method { get; set; } = "HASH";

    /// <summary>The expression or column list partitioned by.</summary>
    public string Expression { get; set; } = string.Empty;

    /// <summary>
    /// An existing partition scheme the table is stored on (SQL Server, method SCHEME). With RANGE LEFT or RANGE RIGHT
    /// and listed partitions, forward engineering creates the function and the scheme (named pf_ and ps_ after the table).
    /// </summary>
    public string? Scheme { get; set; }

    /// <summary>PARTITIONS n (HASH and KEY without listed partitions).</summary>
    public int? Count { get; set; }

    public string? SubMethod { get; set; }

    public string? SubExpression { get; set; }

    public int? SubCount { get; set; }

    public List<ModelPartition> Partitions { get; set; } = [];
}

public sealed class ModelPartition
{
    public string Name { get; set; } = string.Empty;

    /// <summary>"LESS THAN (10)", "LESS THAN MAXVALUE" or "IN (1, 2)"; empty for HASH and KEY.</summary>
    public string Values { get; set; } = string.Empty;

    public string? Comment { get; set; }
}

public sealed class ModelView
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    /// <summary>The query (SELECT …).</summary>
    public string Definition { get; set; } = "SELECT 1";

    /// <summary>UNDEFINED, MERGE or TEMPTABLE, or null.</summary>
    public string? Algorithm { get; set; }

    /// <summary>DEFINER or INVOKER, or null.</summary>
    public string? Security { get; set; }

    /// <summary>CASCADED or LOCAL check option, or null.</summary>
    public string? CheckOption { get; set; }

    /// <summary>The view is bound to the tables it reads: they cannot change under it (SQL Server WITH SCHEMABINDING).</summary>
    public bool SchemaBinding { get; set; }

    public string? Comment { get; set; }
}

public sealed class ModelRoutine
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    /// <summary>"procedure" or "function".</summary>
    public string Kind { get; set; } = "procedure";

    /// <summary>The whole CREATE statement.</summary>
    public string Definition { get; set; } = string.Empty;

    public string? Comment { get; set; }
}

/// <summary>A sequence: numbers handed out in order.</summary>
public sealed class ModelSequence
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    /// <summary>The numbers' type.</summary>
    public string Type { get; set; } = "BIGINT";

    /// <summary>The first number, or null for the type's minimum (ascending) or maximum (descending).</summary>
    public string? Start { get; set; }

    /// <summary>The step, or null for 1.</summary>
    public string? Increment { get; set; }

    public string? Minimum { get; set; }

    public string? Maximum { get; set; }

    /// <summary>After the last number, start again.</summary>
    public bool Cycle { get; set; }

    /// <summary>Numbers kept ready in memory: a count, "0" for none, or null for the server's default.</summary>
    public string? Cache { get; set; }

    public string? Comment { get; set; }
}

/// <summary>A synonym: another name for an object, maybe of another database or server.</summary>
public sealed class ModelSynonym
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    /// <summary>The object it names, as written ("dbo.orders", "otherdb.dbo.t", "server.db.dbo.t").</summary>
    public string Target { get; set; } = string.Empty;

    public string? Comment { get; set; }
}

/// <summary>Routines shown together as one box on a diagram.</summary>
public sealed class ModelRoutineGroup
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    /// <summary>Names of the schema's routines in the group.</summary>
    public List<string> Routines { get; set; } = [];

    public string? Comment { get; set; }
}

public sealed class ModelScript
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;
}

public sealed class ModelNote
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;
}

/// <summary>A user (name@host) or a role, its roles and its privileges.</summary>
public sealed class ModelUser
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    public string Host { get; set; } = "%";

    public bool IsRole { get; set; }

    public List<string> Roles { get; set; } = [];

    public List<ModelPrivilege> Privileges { get; set; } = [];

    public string? Comment { get; set; }
}

/// <summary>Privileges on an object: schema "*" and object "*" for all.</summary>
public sealed class ModelPrivilege
{
    public string Schema { get; set; } = "*";

    public string Object { get; set; } = "*";

    public List<string> Privileges { get; set; } = [];

    public bool GrantOption { get; set; }
}

public enum DataTypeKind
{
    /// <summary>A new name for a built-in type with its own meaning (a postal code is a CHAR(8)).</summary>
    Distinct,

    /// <summary>A type made of named fields.</summary>
    Structured,

    /// <summary>A list of values of one type.</summary>
    Collection,

    /// <summary>A name engines map to their own type (BOOLEAN, MONEY).</summary>
    Logical,
}

/// <summary>A user data type; columns may use its name as their type.</summary>
public sealed class ModelDataType
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = string.Empty;

    public DataTypeKind Kind { get; set; } = DataTypeKind.Distinct;

    /// <summary>The built-in type a distinct or logical type stands for, or a collection's element type.</summary>
    public string BaseType { get; set; } = "VARCHAR(45)";

    public List<ModelTypeField> Fields { get; set; } = [];

    public string? Comment { get; set; }
}

public sealed class ModelTypeField
{
    public string Name { get; set; } = string.Empty;

    public string Type { get; set; } = "INT";
}

public enum FigureKind
{
    Table,
    View,
    RoutineGroup,
    Layer,
    Note,
    Label,
    Shape,
    Image,
    DataType,
}

/// <summary>A diagram: figures placed on a canvas, and markers that remember places on it.</summary>
public sealed class ModelDiagram
{
    public string Id { get; set; } = DataModel.NewId();

    public string Name { get; set; } = "Diagram";

    public double Width { get; set; } = 2400;

    public double Height { get; set; } = 1600;

    /// <summary>Back to front.</summary>
    public List<DiagramFigure> Figures { get; set; } = [];

    public List<DiagramMarker> Markers { get; set; } = [];
}

/// <summary>A box on a diagram: a model object (table, view, routine group, data type) or a drawing (layer, note, label, shape, image).</summary>
public sealed class DiagramFigure
{
    public string Id { get; set; } = DataModel.NewId();

    public FigureKind Kind { get; set; }

    /// <summary>The model object shown (table, view, routine group or data type id).</summary>
    public string? ObjectId { get; set; }

    /// <summary>Another model file the object comes from, or null for this model.</summary>
    public string? ModelFile { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; } = 180;

    public double Height { get; set; } = 120;

    /// <summary>#RRGGBB, or null for the model's preset.</summary>
    public string? Color { get; set; }

    /// <summary>The text of a note, label or layer title.</summary>
    public string? Text { get; set; }

    public string? FontFamily { get; set; }

    public double? FontSize { get; set; }

    /// <summary>rectangle, rounded or ellipse.</summary>
    public string? Shape { get; set; }

    /// <summary>An image's PNG or JPEG bytes, base64.</summary>
    public string? ImageData { get; set; }

    /// <summary>Cannot be moved or resized.</summary>
    public bool Locked { get; set; }

    /// <summary>Figures with the same group move together.</summary>
    public string? Group { get; set; }

    /// <summary>The layer the figure sits on, or null.</summary>
    public string? Layer { get; set; }

    public bool Contains(double x, double y) => x >= X && x <= X + Width && y >= Y && y <= Y + Height;
}

/// <summary>A remembered place on a diagram (keys 1 to 9).</summary>
public sealed class DiagramMarker
{
    public int Number { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public double Zoom { get; set; } = 1;
}
