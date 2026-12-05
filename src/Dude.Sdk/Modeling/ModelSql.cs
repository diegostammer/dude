using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.Sdk.Modeling;

/// <summary>What forward engineering writes, and for which server.</summary>
public sealed class ForwardOptions
{
    /// <summary>The server version the script targets ("5.7", "8.0", …); null for the model's.</summary>
    public string? TargetVersion { get; set; }

    /// <summary>DROP each object before creating it.</summary>
    public bool DropObjects { get; set; }

    /// <summary>DROP each schema before creating it.</summary>
    public bool DropSchemas { get; set; }

    /// <summary>Tables in name order instead of dependency order.</summary>
    public bool SortAlphabetically { get; set; }

    /// <summary>Leaves out foreign keys.</summary>
    public bool SkipForeignKeys { get; set; }

    /// <summary>USE each schema before its objects.</summary>
    public bool GenerateUse { get; set; } = true;

    /// <summary>Indexes as separate CREATE INDEX statements after the table.</summary>
    public bool SeparateIndexes { get; set; }

    /// <summary>CREATE USER, CREATE ROLE and GRANT for the model's users and roles.</summary>
    public bool IncludeUsers { get; set; }

    /// <summary>The tables' INSERT rows.</summary>
    public bool IncludeInserts { get; set; }

    /// <summary>Routines and triggers between DELIMITER lines (for script files); off for statements run on a server.</summary>
    public bool UseDelimiters { get; set; } = true;

    public bool IncludeTables { get; set; } = true;

    public bool IncludeViews { get; set; } = true;

    public bool IncludeRoutines { get; set; } = true;

    public bool IncludeTriggers { get; set; } = true;

    /// <summary>Comments as the engine stores them apart from the objects (SQL Server extended properties).</summary>
    public bool IncludeComments { get; set; } = true;

    /// <summary>Where tables go: filegroups, partition schemes and compression (SQL Server).</summary>
    public bool IncludeStorage { get; set; } = true;

    /// <summary>Sequences and synonyms.</summary>
    public bool IncludeSequences { get; set; } = true;

    /// <summary>Objects left out, as "schema.name" (users as "user@host").</summary>
    public HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Options of an ALTER TABLE: MySQL's online DDL clauses, and whether a change the engine cannot make in place may
/// rebuild the table (a new table, the rows copied over, the old one dropped).
/// </summary>
public sealed record AlterOptions(string? Algorithm = null, string? Lock = null, bool AllowRebuild = true);

/// <summary>
/// A risk of a table change, shown before it runs. <see cref="Code"/> names it (the user interface words it):
/// Rebuild (the table is made anew and the rows copied), RebuildBlocked (a rebuild is needed but not allowed),
/// DropColumn, DropTable, ChangeType (values may not convert), NotNull (existing NULLs fail), Identity.
/// </summary>
public sealed record ChangeRisk(string Code, string Subject);

/// <summary>What the model and the table designer offer for an engine (the rest is hidden).</summary>
[Flags]
public enum ModelFeatures : long
{
    None = 0,

    // ---- Columns ----
    /// <summary>UNSIGNED and ZEROFILL integers, BINARY strings.</summary>
    NumericFlags = 1L << 0,

    /// <summary>A character set per column and table.</summary>
    Charsets = 1L << 1,

    /// <summary>ON UPDATE expressions.</summary>
    OnUpdate = 1L << 2,

    /// <summary>The seed and increment of identity columns.</summary>
    IdentityOptions = 1L << 3,

    /// <summary>Sparse columns.</summary>
    Sparse = 1L << 4,

    // ---- Indexes ----
    /// <summary>Index prefix lengths, key block sizes, parsers and invisible indexes.</summary>
    IndexOptions = 1L << 10,

    /// <summary>Clustered and nonclustered indexes.</summary>
    Clustered = 1L << 11,

    /// <summary>INCLUDE columns.</summary>
    IncludedColumns = 1L << 12,

    /// <summary>Filtered indexes (WHERE).</summary>
    FilteredIndexes = 1L << 13,

    /// <summary>Column-store indexes.</summary>
    Columnstore = 1L << 14,

    /// <summary>BTREE and HASH index methods.</summary>
    IndexMethods = 1L << 15,

    /// <summary>Full-text and spatial indexes.</summary>
    FullTextSpatial = 1L << 16,

    /// <summary>JSON and vector indexes.</summary>
    JsonVectorIndexes = 1L << 17,

    // ---- Tables ----
    /// <summary>Storage engines, row formats, the auto-increment start, key block sizes and persistent statistics.</summary>
    StorageEngines = 1L << 20,

    /// <summary>Memory-optimized tables with hash indexes.</summary>
    MemoryOptimized = 1L << 21,

    /// <summary>System-versioned (temporal) tables.</summary>
    Temporal = 1L << 22,

    /// <summary>Graph node and edge tables.</summary>
    Graph = 1L << 23,

    /// <summary>Filegroups and data compression.</summary>
    Filegroups = 1L << 24,

    /// <summary>MySQL-style partitioning: HASH, KEY, RANGE, LIST, with subpartitions.</summary>
    Partitioning = 1L << 25,

    /// <summary>Partition functions and schemes (RANGE LEFT, RANGE RIGHT, an existing scheme).</summary>
    PartitionSchemes = 1L << 26,

    /// <summary>Check constraints that are declared but not enforced.</summary>
    UnenforcedChecks = 1L << 27,

    // ---- Triggers, views, schemas ----
    /// <summary>FOLLOWS and PRECEDES between triggers.</summary>
    TriggerOrder = 1L << 30,

    /// <summary>Views with an algorithm and SQL SECURITY.</summary>
    ViewAlgorithms = 1L << 31,

    /// <summary>Schema-bound views.</summary>
    SchemaBinding = 1L << 32,

    /// <summary>Sequences and synonyms in schemas.</summary>
    Sequences = 1L << 33,

    /// <summary>ALGORITHM and LOCK clauses of ALTER TABLE.</summary>
    OnlineAlter = 1L << 34,
}

/// <summary>
/// An engine's forward and reverse engineering of <see cref="DataModel"/>s: CREATE scripts, ALTER scripts between two
/// versions of a table, and models read back from scripts. A driver offers it through its ModelSql property.
/// </summary>
public interface IModelSql
{
    /// <summary>Server versions a script can target, oldest first.</summary>
    IReadOnlyList<string> TargetVersions { get; }

    /// <summary>Data types offered for columns.</summary>
    IReadOnlyList<string> DataTypes { get; }

    /// <summary>Storage engines offered for tables (empty when the engine has none).</summary>
    IReadOnlyList<string> StorageEngines { get; }

    /// <summary>The script that creates the model's objects.</summary>
    string CreateScript(DataModel model, ForwardOptions options);

    /// <summary>
    /// The statements that change <paramref name="before"/> into <paramref name="after"/> in <paramref name="schema"/>
    /// (CREATE TABLE when <paramref name="before"/> is null); empty when nothing changed.
    /// </summary>
    string AlterScript(string schema, ModelTable? before, ModelTable after, AlterOptions options);

    /// <summary>The statement that creates (or replaces) a view of <paramref name="schema"/>.</summary>
    string ViewScript(string schema, ModelView view);

    /// <summary>The statements that create a routine in <paramref name="schema"/>, dropping one of the same name first.</summary>
    string RoutineScript(string schema, ModelRoutine routine);

    /// <summary>The statement that drops a table, view, procedure or function ("table", "view", "procedure", "function").</summary>
    string DropScript(string schema, string kind, string name);

    /// <summary>The statement that creates a schema when it does not exist.</summary>
    string SchemaScript(ModelSchema schema);

    /// <summary>Reads the schemas, tables, views, routines, triggers, users and grants of a script into a model.</summary>
    DataModel ImportScript(string script, string defaultSchema);

    /// <summary>The query whose first row's second column is the CREATE statement of a table, or null.</summary>
    string ShowCreateTable(string schema, string table);

    // ---- What the engine offers (defaults: MySQL's) ---------------------------------------------------

    /// <summary>The engine's name as models show it ("MySQL / MariaDB", "SQL Server / Azure SQL").</summary>
    string EngineName => "MySQL / MariaDB";

    /// <summary>What the model and its table designer offer for this engine.</summary>
    ModelFeatures Features => ModelFeatures.None;

    /// <summary>The schema a new model starts with.</summary>
    string DefaultSchema => "mydb";

    /// <summary>The longest name an object can have.</summary>
    int MaxNameLength => 64;

    /// <summary>Data types offered for columns of a server version (the newest types only where the version has them).</summary>
    IReadOnlyList<string> DataTypesFor(string? version) => DataTypes;

    /// <summary>ON DELETE and ON UPDATE rules of foreign keys.</summary>
    IReadOnlyList<string> ReferentialActions => ["RESTRICT", "CASCADE", "SET NULL", "NO ACTION", "SET DEFAULT"];

    /// <summary>When triggers fire.</summary>
    IReadOnlyList<string> TriggerTimings => ["BEFORE", "AFTER"];

    /// <summary>Partitioning methods ("" for none).</summary>
    IReadOnlyList<string> PartitionMethods => ["", "HASH", "LINEAR HASH", "KEY", "LINEAR KEY", "RANGE", "LIST", "RANGE COLUMNS", "LIST COLUMNS"];

    /// <summary>Defaults offered for columns besides a typed one.</summary>
    IReadOnlyList<string> DefaultValues => ["NULL", "0", "''", "CURRENT_TIMESTAMP"];

    /// <summary>The body a new trigger starts with.</summary>
    string NewTriggerBody => "BEGIN\n    SET NEW.id = NEW.id;\nEND";

    /// <summary>The CREATE statement a new, empty stored procedure of the model starts with.</summary>
    string NewProcedure(string name) => $"CREATE PROCEDURE {name}()\nBEGIN\nEND";

    /// <summary>Sets the engine's naming defaults and target version on a new model's options.</summary>
    void ApplyDefaults(ModelOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.TargetVersion = TargetVersions.Contains("8.0") ? "8.0" : TargetVersions[^1];
    }

    /// <summary>What may go wrong when <see cref="AlterScript"/> changes <paramref name="before"/> into <paramref name="after"/>.</summary>
    IReadOnlyList<ChangeRisk> Risks(ModelTable? before, ModelTable after, AlterOptions options) => [];

    // ---- Reading live databases ---------------------------------------------------------------------

    /// <summary>Reads a table of a live database (by <see cref="ShowCreateTable"/> by default); null when it does not exist.</summary>
    async Task<ModelTable?> ReadTableAsync(IDbSession session, string schema, string table, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        string? ddl = null;
        await foreach (var e in session.ExecuteAsync(ShowCreateTable(schema, table), new ExecutionOptions { MaxRows = 1 }, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case RowsChunk { Rows: [var row, ..] }:
                    ddl = row[1]?.ToString();
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return ddl is null ? null : ImportScript(ddl, schema).AllTables().Select(t => t.Table).FirstOrDefault();
    }

    /// <summary>
    /// Whether reverse engineering offers an object the explorer found (a SQL Server history table comes with its
    /// system-versioned table, and is not offered on its own).
    /// </summary>
    bool Importable(DbObject item) => true;

    /// <summary>
    /// Reads objects of a live database (tables, views, routines, sequences, synonyms the explorer found) into a model
    /// from their definitions; null when the engine builds them from the explorer's metadata instead.
    /// </summary>
    Task<DataModel?> ReadObjectsAsync(IDbSession session, IReadOnlyList<DbObject> objects, CancellationToken cancellationToken = default) =>
        Task.FromResult<DataModel?>(null);
}
