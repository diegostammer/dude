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

    /// <summary>Objects left out, as "schema.name" (users as "user@host").</summary>
    public HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Online DDL clauses of an ALTER TABLE.</summary>
public sealed record AlterOptions(string? Algorithm = null, string? Lock = null);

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
}
