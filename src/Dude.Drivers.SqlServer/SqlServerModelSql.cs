using System.Globalization;
using System.Text;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Forward and reverse engineering of data models for SQL Server and Azure SQL: CREATE scripts in GO batches (schemas,
/// user types, tables with identity, computed, sparse and period columns, keys, checks, clustered, filtered, included,
/// column-store, hash, full-text, spatial, JSON and vector indexes, memory-optimized, temporal and graph tables,
/// partition functions and schemes, views, routines, triggers, sequences, synonyms, users, roles and grants, comments
/// as extended properties), ALTER scripts that rebuild a table when SQL Server cannot change it in place, and models
/// read from T-SQL scripts and live databases.
/// </summary>
public sealed partial class SqlServerModelSql : IModelSql
{
    public static SqlServerModelSql Instance { get; } = new();

    private static SqlServerDialect D => SqlServerDialect.Instance;

    /// <summary>The batch separator between statements that must start a batch (views, routines, triggers).</summary>
    private const string Go = "GO\n";

    public IReadOnlyList<string> TargetVersions { get; } = ["2016", "2017", "2019", "2022", "2025", "Azure SQL Database", "Azure SQL Managed Instance"];

    public IReadOnlyList<string> DataTypes { get; } =
    [
        "BIGINT", "INT", "SMALLINT", "TINYINT", "BIT", "DECIMAL(18, 2)", "NUMERIC(18, 2)", "MONEY", "SMALLMONEY", "FLOAT", "REAL",
        "DATE", "TIME(7)", "DATETIME2(7)", "DATETIMEOFFSET(7)", "DATETIME", "SMALLDATETIME",
        "CHAR(10)", "VARCHAR(50)", "VARCHAR(MAX)", "NCHAR(10)", "NVARCHAR(50)", "NVARCHAR(MAX)", "TEXT", "NTEXT",
        "BINARY(16)", "VARBINARY(50)", "VARBINARY(MAX)", "IMAGE", "ROWVERSION", "UNIQUEIDENTIFIER", "SQL_VARIANT", "XML",
        "HIERARCHYID", "GEOMETRY", "GEOGRAPHY", "SYSNAME",
    ];

    /// <summary>Types only SQL Server 2025 and Azure SQL have.</summary>
    private static readonly string[] NewTypes = ["JSON", "VECTOR(3)"];

    public IReadOnlyList<string> StorageEngines => [];

    public string EngineName => "SQL Server / Azure SQL";

    public ModelFeatures Features =>
        ModelFeatures.IdentityOptions | ModelFeatures.Sparse | ModelFeatures.Clustered | ModelFeatures.IncludedColumns | ModelFeatures.FilteredIndexes
        | ModelFeatures.Columnstore | ModelFeatures.FullTextSpatial | ModelFeatures.JsonVectorIndexes | ModelFeatures.MemoryOptimized | ModelFeatures.Temporal
        | ModelFeatures.Graph | ModelFeatures.Filegroups | ModelFeatures.PartitionSchemes | ModelFeatures.UnenforcedChecks | ModelFeatures.SchemaBinding
        | ModelFeatures.Sequences;

    public string DefaultSchema => "dbo";

    public int MaxNameLength => 128;

    public IReadOnlyList<string> DataTypesFor(string? version) => Major(version) >= 17 ? [.. DataTypes, .. NewTypes] : DataTypes;

    public IReadOnlyList<string> ReferentialActions => ["NO ACTION", "CASCADE", "SET NULL", "SET DEFAULT"];

    public IReadOnlyList<string> TriggerTimings => ["AFTER", "INSTEAD OF"];

    public IReadOnlyList<string> PartitionMethods => ["", "RANGE LEFT", "RANGE RIGHT", "SCHEME"];

    public IReadOnlyList<string> DefaultValues => ["NULL", "0", "''", "GETDATE()", "SYSUTCDATETIME()", "NEWID()"];

    public string NewTriggerBody => "BEGIN\n    SET NOCOUNT ON;\nEND";

    public string NewProcedure(string name) => $"CREATE PROCEDURE {name}\nAS\nBEGIN\n    SET NOCOUNT ON;\nEND";

    public void ApplyDefaults(ModelOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.TargetVersion = "2022";
        options.PrimaryKeyType = "INT";
        options.ColumnType = "NVARCHAR(50)";
        options.ForeignKeyName = "FK_{stable}_{dtable}{n}";
        options.IndexName = "IX_{table}_{column}";
        options.ForeignKeyOnDelete = "NO ACTION";
        options.ForeignKeyOnUpdate = "NO ACTION";
    }

    /// <summary>Not used: SQL Server has no SHOW CREATE TABLE; <see cref="ReadTableAsync"/> builds the statement from the catalog.</summary>
    public string ShowCreateTable(string schema, string table) => $"SELECT N'{schema}', OBJECT_DEFINITION(OBJECT_ID(N'{D.Qualify(schema, table)}'))";

    /// <summary>The major version of a target: 13 for 2016 … 17 for 2025 and Azure SQL; 16 (2022) when unknown.</summary>
    internal static int Major(string? version) => version switch
    {
        "2016" => 13,
        "2017" => 14,
        "2019" => 15,
        "2022" or null or "" => 16,
        _ => version.StartsWith("Azure", StringComparison.OrdinalIgnoreCase) || version == "2025" ? 17 : 16,
    };

    private static string Q(string name) => D.Quote(name);

    private static string Name(string schema, string name) => $"{Q(schema)}.{Q(name)}";

    private static string Literal(string text) => D.StringLiteral(text);

    // ---- Forward engineering --------------------------------------------------------------------------

    public string CreateScript(DataModel model, ForwardOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        var version = options.TargetVersion ?? model.Options.TargetVersion;
        var major = Major(version);
        var sql = new StringBuilder();
        sql.Append("-- ").Append(model.Name).Append(": SQL Server ").Append(version).Append(" script written by DUDE\n\n");
        sql.Append("SET ANSI_NULLS ON;\nSET QUOTED_IDENTIFIER ON;\n").Append(Go);
        bool Included(ModelSchema schema, string name) => !options.Excluded.Contains(schema.Name + "." + name);
        var tables = options.IncludeTables
            ? model.Schemas.SelectMany(s => Order(s.Tables, options.SortAlphabetically).Where(t => Included(s, t.Name)).Select(t => (Schema: s, Table: t))).ToList()
            : [];
        var views = options.IncludeViews ? model.Schemas.SelectMany(s => s.Views.Where(v => Included(s, v.Name)).Select(v => (Schema: s, View: v))).ToList() : [];
        var routines = options.IncludeRoutines ? model.Schemas.SelectMany(s => s.Routines.Where(r => Included(s, r.Name)).Select(r => (Schema: s, Routine: r))).ToList() : [];
        var sequences = options.IncludeSequences ? model.Schemas.SelectMany(s => s.Sequences.Where(q => Included(s, q.Name)).Select(q => (Schema: s, Sequence: q))).ToList() : [];
        var synonyms = options.IncludeSequences ? model.Schemas.SelectMany(s => s.Synonyms.Where(y => Included(s, y.Name)).Select(y => (Schema: s, Synonym: y))).ToList() : [];

        if (options.DropObjects || options.DropSchemas)
        {
            sql.Append('\n').Append(Drops(model, tables, views, routines, sequences, synonyms, options.IncludeUsers ? model.Users : [])).Append(Go);
        }

        foreach (var schema in model.Schemas.Where(s => !s.Name.Equals("dbo", StringComparison.OrdinalIgnoreCase)))
        {
            sql.Append('\n').Append(SchemaScript(schema)).Append('\n');
            if (options.IncludeComments && schema.Comment is { Length: > 0 } comment)
            {
                sql.Append(Describe(comment, schema.Name)).Append('\n');
            }
        }

        foreach (var type in model.DataTypes.Where(t => t.Kind == DataTypeKind.Distinct))
        {
            sql.Append("CREATE TYPE ").Append(TypeName(type.Name)).Append(" FROM ").Append(type.BaseType).Append(";\n");
        }

        foreach (var type in model.DataTypes.Where(t => t.Kind == DataTypeKind.Structured))
        {
            sql.Append("CREATE TYPE ").Append(TypeName(type.Name)).Append(" AS TABLE (").AppendJoin(", ", type.Fields.Select(f => Q(f.Name) + " " + f.Type)).Append(");\n");
        }

        // Schemas and types end a batch of their own (tables use them); with none, there is no empty batch.
        if (!sql.ToString().EndsWith(Go, StringComparison.Ordinal))
        {
            sql.Append(Go);
        }
        foreach (var (schema, sequence) in sequences)
        {
            sql.Append('\n').Append(CreateSequence(schema.Name, sequence)).Append(";\n");
            if (options.IncludeComments && sequence.Comment is { Length: > 0 } comment)
            {
                sql.Append(Describe(comment, schema.Name, "SEQUENCE", sequence.Name)).Append('\n');
            }
        }

        foreach (var (schema, table) in tables)
        {
            sql.Append('\n').Append(CreateTable(model, schema.Name, table, major, options.IncludeStorage, prefix: string.Empty));
            if (options.IncludeComments)
            {
                sql.Append(TableComments(schema.Name, table));
            }
        }

        if (!options.SkipForeignKeys)
        {
            foreach (var (schema, table) in tables)
            {
                sql.Append(ForeignKeys(schema.Name, table));
            }
        }

        if (options.IncludeInserts)
        {
            foreach (var (schema, table) in tables.Where(t => t.Table.Inserts.Count > 0))
            {
                sql.Append('\n').Append(Inserts(schema.Name, table));
            }
        }

        sql.Append(Go);
        foreach (var (schema, synonym) in synonyms)
        {
            sql.Append('\n').Append(CreateSynonym(schema.Name, synonym)).Append(";\n").Append(Go);
        }

        foreach (var (schema, view) in views)
        {
            sql.Append('\n').Append(CreateView(schema.Name, view, orAlter: false)).Append('\n').Append(Go);
            if (options.IncludeComments && view.Comment is { Length: > 0 } comment)
            {
                sql.Append(Describe(comment, schema.Name, "VIEW", view.Name)).Append('\n').Append(Go);
            }
        }

        foreach (var (schema, routine) in routines)
        {
            sql.Append('\n').Append(Definition(routine)).Append('\n').Append(Go);
            if (options.IncludeComments && routine.Comment is { Length: > 0 } comment)
            {
                sql.Append(Describe(comment, schema.Name, routine.Kind == "function" ? "FUNCTION" : "PROCEDURE", routine.Name)).Append('\n').Append(Go);
            }
        }

        if (options.IncludeTriggers)
        {
            foreach (var (schema, table) in tables)
            {
                foreach (var trigger in table.Triggers)
                {
                    sql.Append('\n').Append(CreateTrigger(schema.Name, table.Name, trigger)).Append('\n').Append(Go);
                }
            }
        }

        if (options.IncludeUsers)
        {
            var users = model.Users.Where(u => !options.Excluded.Contains(u.Name + "@" + u.Host)).ToList();
            if (users.Count > 0)
            {
                sql.Append('\n').Append(Users(users)).Append(Go);
            }
        }

        return sql.ToString();
    }

    /// <summary>Statements that drop the objects of the script before it creates them: foreign keys first, then the rest.</summary>
    private static string Drops(DataModel model, List<(ModelSchema Schema, ModelTable Table)> tables, List<(ModelSchema Schema, ModelView View)> views,
        List<(ModelSchema Schema, ModelRoutine Routine)> routines, List<(ModelSchema Schema, ModelSequence Sequence)> sequences,
        List<(ModelSchema Schema, ModelSynonym Synonym)> synonyms, List<ModelUser> users)
    {
        var sql = new StringBuilder();
        foreach (var (schema, view) in views)
        {
            sql.Append("DROP VIEW IF EXISTS ").Append(Name(schema.Name, view.Name)).Append(";\n");
        }

        foreach (var (schema, routine) in routines)
        {
            sql.Append(Drop(schema.Name, routine.Kind, routine.Name)).Append('\n');
        }

        foreach (var (schema, synonym) in synonyms)
        {
            sql.Append("DROP SYNONYM IF EXISTS ").Append(Name(schema.Name, synonym.Name)).Append(";\n");
        }

        foreach (var (schema, table) in tables)
        {
            foreach (var key in table.ForeignKeys.Where(k => k.Name.Length > 0))
            {
                sql.Append(CultureInfo.InvariantCulture, $"IF OBJECT_ID(N'{Name(schema.Name, key.Name)}', N'F') IS NOT NULL ALTER TABLE {Name(schema.Name, table.Name)} DROP CONSTRAINT {Q(key.Name)};\n");
            }
        }

        foreach (var (schema, table) in Enumerable.Reverse(tables))
        {
            sql.Append(DropTable(schema.Name, table));
        }

        foreach (var (schema, sequence) in sequences)
        {
            sql.Append("DROP SEQUENCE IF EXISTS ").Append(Name(schema.Name, sequence.Name)).Append(";\n");
        }

        foreach (var type in model.DataTypes.Where(t => t.Kind is DataTypeKind.Distinct or DataTypeKind.Structured))
        {
            sql.Append("DROP TYPE IF EXISTS ").Append(TypeName(type.Name)).Append(";\n");
        }

        foreach (var user in users)
        {
            sql.Append(user.IsRole ? "DROP ROLE IF EXISTS " : "DROP USER IF EXISTS ").Append(Q(user.Name)).Append(";\n");
        }

        foreach (var schema in model.Schemas.Where(s => !s.Name.Equals("dbo", StringComparison.OrdinalIgnoreCase)))
        {
            sql.Append("DROP SCHEMA IF EXISTS ").Append(Q(schema.Name)).Append(";\n");
        }

        return sql.ToString();
    }

    /// <summary>DROP TABLE, turning system versioning off first and dropping its history table and partition scheme after.</summary>
    internal static string DropTable(string schema, ModelTable table)
    {
        var name = Name(schema, table.Name);
        var sql = new StringBuilder();
        if (table.SystemVersioned)
        {
            sql.Append(CultureInfo.InvariantCulture, $"IF OBJECTPROPERTY(OBJECT_ID(N'{name}'), N'TableTemporalType') = 2 ALTER TABLE {name} SET (SYSTEM_VERSIONING = OFF);\n");
        }

        sql.Append("DROP TABLE IF EXISTS ").Append(name).Append(";\n");
        if (table.SystemVersioned)
        {
            sql.Append("DROP TABLE IF EXISTS ").Append(History(schema, table)).Append(";\n");
        }

        if (OwnScheme(table) is { } scheme)
        {
            sql.Append(CultureInfo.InvariantCulture, $"IF EXISTS (SELECT 1 FROM sys.partition_schemes WHERE name = {Literal(scheme)}) DROP PARTITION SCHEME {Q(scheme)};\n");
            sql.Append(CultureInfo.InvariantCulture, $"IF EXISTS (SELECT 1 FROM sys.partition_functions WHERE name = {Literal("pf_" + table.Name)}) DROP PARTITION FUNCTION {Q("pf_" + table.Name)};\n");
        }

        return sql.ToString();
    }

    /// <summary>The history table of a system-versioned table: its own, or [schema].[table_history].</summary>
    internal static string History(string schema, ModelTable table) => table.HistoryTable is { Length: > 0 } history
        ? history.Split('.') is [var s, var n] ? Name(s.Trim('[', ']'), n.Trim('[', ']')) : Name(schema, history.Trim('[', ']'))
        : Name(schema, table.Name + "_history");

    /// <summary>The partition scheme forward engineering creates for the table (ps_table), or null.</summary>
    private static string? OwnScheme(ModelTable table) =>
        table.Partitioning is { Method: "RANGE LEFT" or "RANGE RIGHT" } partitioning && Boundaries(partitioning).Count > 0 ? "ps_" + table.Name : null;

    /// <summary>The boundary values of a partition function: each partition's value (a LESS THAN (x) as x), MAXVALUE left out.</summary>
    internal static List<string> Boundaries(ModelPartitioning partitioning) => [.. partitioning.Partitions
        .Select(p => p.Values.Trim())
        .Select(v => v.StartsWith("LESS THAN", StringComparison.OrdinalIgnoreCase) ? v[9..].Trim() : v)
        .Select(v => v.StartsWith('(') && v.EndsWith(')') ? v[1..^1].Trim() : v)
        .Where(v => v.Length > 0 && !v.Equals("MAXVALUE", StringComparison.OrdinalIgnoreCase))];

    /// <summary>Tables in name order, or referenced tables before the tables that reference them (else model order).</summary>
    internal static List<ModelTable> Order(IReadOnlyList<ModelTable> tables, bool alphabetically)
    {
        if (alphabetically)
        {
            return [.. tables.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
        }

        var ordered = new List<ModelTable>();
        var seen = new HashSet<ModelTable>();
        void Visit(ModelTable table)
        {
            if (!seen.Add(table))
            {
                return;
            }

            foreach (var key in table.ForeignKeys.Where(k => k.ReferencedSchema is null))
            {
                if (tables.FirstOrDefault(t => t != table && t.Name.Equals(key.ReferencedTable, StringComparison.OrdinalIgnoreCase)) is { } parent)
                {
                    Visit(parent);
                }
            }

            ordered.Add(table);
        }

        foreach (var table in tables)
        {
            Visit(table);
        }

        return ordered;
    }

    /// <summary>A column's type: a logical or structured user type becomes the built-in type it stands for.</summary>
    internal static string ResolveType(DataModel? model, string type)
    {
        if (model?.DataTypes.FirstOrDefault(t => string.Equals(t.Name, type, StringComparison.OrdinalIgnoreCase)) is { } user)
        {
            return user.Kind switch
            {
                DataTypeKind.Distinct or DataTypeKind.Structured => TypeName(user.Name),
                DataTypeKind.Logical => user.BaseType,
                _ => "NVARCHAR(MAX)",
            };
        }

        return type;
    }

    /// <summary>A user type's name: "schema.name" or "name" (dbo), quoted.</summary>
    internal static string TypeName(string name) => name.Split('.', 2) is [var schema, var type] ? Name(schema, type) : Name("dbo", name);

    /// <summary>A column as CREATE TABLE and ALTER TABLE ADD write it.</summary>
    internal static string ColumnSql(DataModel? model, ModelColumn column, bool withDefault = true)
    {
        var text = new StringBuilder(Q(column.Name));
        if (column.Generated is { Length: > 0 } expression)
        {
            text.Append(" AS ").Append(Parenthesized(expression)).Append(column.Stored ? " PERSISTED" : string.Empty);
            return text.Append(column.Stored && column.NotNull ? " NOT NULL" : string.Empty).ToString();
        }

        text.Append(' ').Append(ResolveType(model, column.Type));
        if (column.Collation is { Length: > 0 } collation)
        {
            text.Append(" COLLATE ").Append(collation);
        }

        text.Append(column.Sparse ? " SPARSE" : string.Empty);
        if (column.AutoIncrement)
        {
            text.Append(CultureInfo.InvariantCulture, $" IDENTITY({column.IdentitySeed ?? "1"}, {column.IdentityIncrement ?? "1"})");
        }

        if (column.GeneratedAlways is { Length: > 0 } period)
        {
            text.Append(" GENERATED ALWAYS AS ").Append(period);
        }

        text.Append(column.Hidden ? " HIDDEN" : string.Empty).Append(column.NotNull ? " NOT NULL" : " NULL");
        if (withDefault && column.Default is { Length: > 0 } value)
        {
            text.Append(" DEFAULT ").Append(Parenthesized(value));
        }

        return text.ToString();
    }

    /// <summary>An expression in parentheses (once).</summary>
    internal static string Parenthesized(string expression)
    {
        var text = expression.Trim();
        return text.StartsWith('(') && text.EndsWith(')') && Balanced(text[1..^1]) ? text : "(" + text + ")";
    }

    private static bool Balanced(string text)
    {
        var depth = 0;
        foreach (var c in text)
        {
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    /// <summary>The name of a primary key: its own, or PK_table (MySQL calls every primary key PRIMARY).</summary>
    internal static string KeyName(ModelIndex index, string table) =>
        index.Kind == IndexKind.Primary && (index.Name.Length == 0 || index.Name.Equals("PRIMARY", StringComparison.OrdinalIgnoreCase)) ? "PK_" + table : index.Name;

    /// <summary>A primary key or unique index without INCLUDE columns or a filter is a constraint of the table.</summary>
    internal static bool IsConstraint(ModelIndex index) =>
        index.Kind == IndexKind.Primary || (index.Kind == IndexKind.Unique && index.Included.Count == 0 && index.Filter is null && index.Options is null);

    /// <summary>Quoted names separated by commas.</summary>
    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(n => Q(n)));

    private static string Parts(ModelIndex index) => string.Join(", ", index.Columns.Select(c => Q(c.Column) + (c.Descending ? " DESC" : string.Empty)));

    private static string ClusterWord(bool? clustered) => clustered switch
    {
        true => " CLUSTERED",
        false => " NONCLUSTERED",
        _ => string.Empty,
    };

    private static string Bucket(ModelIndex index) =>
        index.BucketCount is { } count ? string.Create(CultureInfo.InvariantCulture, $" WITH (BUCKET_COUNT = {count})") : string.Empty;

    /// <summary>A key as a table element: CONSTRAINT name PRIMARY KEY or UNIQUE, with its kind and hash buckets.</summary>
    internal static string ConstraintSql(ModelIndex index, string table, bool memory, string prefix = "")
    {
        var word = index.Kind == IndexKind.Primary ? "PRIMARY KEY" : "UNIQUE";
        var hash = index.Using?.Equals("HASH", StringComparison.OrdinalIgnoreCase) == true;
        var kind = memory ? hash ? " NONCLUSTERED HASH" : " NONCLUSTERED" : ClusterWord(index.Clustered);
        return $"CONSTRAINT {Q(prefix + KeyName(index, table))} {word}{kind} ({Parts(index)}){(memory ? Bucket(index) : string.Empty)}";
    }

    /// <summary>An index of a memory-optimized table as a table element (they cannot be created apart).</summary>
    internal static string InlineIndexSql(ModelIndex index)
    {
        var hash = index.Using?.Equals("HASH", StringComparison.OrdinalIgnoreCase) == true;
        return index.Kind == IndexKind.Columnstore
            ? $"INDEX {Q(index.Name)} CLUSTERED COLUMNSTORE"
            : $"INDEX {Q(index.Name)}{(index.Kind == IndexKind.Unique ? " UNIQUE" : string.Empty)}{(hash ? " HASH" : " NONCLUSTERED")} ({Parts(index)}){Bucket(index)}";
    }

    /// <summary>The statement that creates an index that is not a constraint.</summary>
    internal static string CreateIndex(string schema, string table, ModelIndex index)
    {
        var on = Name(schema, table);
        var name = Q(index.Name);
        var options = index.Options is { Length: > 0 } extra ? " " + extra.Trim() : string.Empty;
        var filter = index.Filter is { Length: > 0 } where ? " WHERE " + where.Trim() : string.Empty;
        return index.Kind switch
        {
            IndexKind.Columnstore when index.Clustered != false => $"CREATE CLUSTERED COLUMNSTORE INDEX {name} ON {on}{options};",
            IndexKind.Columnstore => $"CREATE NONCLUSTERED COLUMNSTORE INDEX {name} ON {on} ({string.Join(", ", index.Columns.Select(c => Q(c.Column)))}){filter}{options};",
            IndexKind.FullText => $"IF NOT EXISTS (SELECT 1 FROM sys.fulltext_catalogs WHERE is_default = 1) CREATE FULLTEXT CATALOG {Q("dude_catalog")} AS DEFAULT;\n"
                + $"CREATE FULLTEXT INDEX ON {on} ({string.Join(", ", index.Columns.Select(c => Q(c.Column)))}) KEY INDEX {name}{options};",
            IndexKind.Spatial => $"CREATE SPATIAL INDEX {name} ON {on} ({Q(index.Columns.Select(c => c.Column).FirstOrDefault() ?? string.Empty)}){options};",
            IndexKind.Json => $"CREATE JSON INDEX {name} ON {on} ({Q(index.Columns.Select(c => c.Column).FirstOrDefault() ?? string.Empty)}){options};",
            IndexKind.Vector => $"CREATE VECTOR INDEX {name} ON {on} ({Q(index.Columns.Select(c => c.Column).FirstOrDefault() ?? string.Empty)}){options};",
            _ => $"CREATE{(index.Kind == IndexKind.Unique ? " UNIQUE" : string.Empty)}{ClusterWord(index.Clustered)} INDEX {name} ON {on} ({Parts(index)})"
                + (index.Included.Count > 0 ? $" INCLUDE ({Names(index.Included)})" : string.Empty) + filter + options + ";",
        };
    }

    /// <summary>A full-text index names the unique index it keys on; it is held in <see cref="ModelIndex.Name"/>.</summary>
    internal static bool IsSeparate(ModelIndex index, bool memory) => !IsConstraint(index) && !(memory && index.Kind is IndexKind.Index or IndexKind.Unique or IndexKind.Columnstore);

    internal static string ForeignKeySql(string schema, ModelForeignKey key)
    {
        var referenced = Name(key.ReferencedSchema ?? schema, key.ReferencedTable);
        var text = new StringBuilder();
        if (key.Name.Length > 0)
        {
            text.Append("CONSTRAINT ").Append(Q(key.Name)).Append(' ');
        }

        text.Append("FOREIGN KEY (").Append(Names(key.Columns)).Append(") REFERENCES ").Append(referenced).Append(" (").Append(Names(key.ReferencedColumns)).Append(')');
        text.Append(Rule(key.OnDelete) is { } onDelete ? " ON DELETE " + onDelete : string.Empty);
        text.Append(Rule(key.OnUpdate) is { } onUpdate ? " ON UPDATE " + onUpdate : string.Empty);
        return text.ToString();
    }

    /// <summary>A referential action SQL Server writes: none for NO ACTION and RESTRICT (its default).</summary>
    private static string? Rule(string? rule) =>
        rule is { Length: > 0 } && !rule.Equals("NO ACTION", StringComparison.OrdinalIgnoreCase) && !rule.Equals("RESTRICT", StringComparison.OrdinalIgnoreCase) ? rule.ToUpperInvariant() : null;

    internal static string CheckSql(ModelCheck check, string prefix = "") =>
        (check.Name.Length > 0 ? $"CONSTRAINT {Q(prefix + check.Name)} " : string.Empty) + "CHECK " + Parenthesized(check.Expression);

    /// <summary>ALTER TABLE … ADD the table's foreign keys, then NOCHECK the ones not enforced.</summary>
    internal static string ForeignKeys(string schema, ModelTable table)
    {
        var sql = new StringBuilder();
        foreach (var key in table.ForeignKeys)
        {
            sql.Append("ALTER TABLE ").Append(Name(schema, table.Name)).Append(" ADD ").Append(ForeignKeySql(schema, key)).Append(";\n");
        }

        return sql.ToString();
    }

    /// <summary>
    /// CREATE TABLE with its keys and checks (a partition function and scheme before it when it makes its own), then its
    /// other indexes and the checks it does not enforce. <paramref name="prefix"/> goes before the names of the table and
    /// its constraints (a table being rebuilt).
    /// </summary>
    internal static string CreateTable(DataModel? model, string schema, ModelTable table, int major, bool storage, string prefix)
    {
        var sql = new StringBuilder();
        var memory = table.MemoryOptimized;
        if (storage && OwnScheme(table) is { } scheme && prefix.Length == 0)
        {
            // A partition function takes built-in types only: an alias type is the type it stands for.
            var type = table.Column(table.Partitioning!.Expression.Trim().Trim('[', ']'))?.Type is { } columnType
                ? model?.DataTypes.FirstOrDefault(t => t.Kind == DataTypeKind.Distinct && t.Name.Equals(columnType, StringComparison.OrdinalIgnoreCase))?.BaseType ?? ResolveType(model, columnType)
                : "INT";
            sql.Append(CultureInfo.InvariantCulture,
                $"CREATE PARTITION FUNCTION {Q("pf_" + table.Name)} ({type}) AS {table.Partitioning.Method} FOR VALUES ({string.Join(", ", Boundaries(table.Partitioning))});\n");
            sql.Append(CultureInfo.InvariantCulture, $"CREATE PARTITION SCHEME {Q(scheme)} AS PARTITION {Q("pf_" + table.Name)} ALL TO ([PRIMARY]);\n");
        }

        var lines = table.Columns.Select(c => ColumnSql(model, c)).ToList();
        lines.AddRange(table.Indexes.Where(IsConstraint).Select(i => ConstraintSql(i, table.Name, memory, prefix)));
        lines.AddRange(table.Checks.Select(c => CheckSql(c, prefix)));
        if (memory)
        {
            lines.AddRange(table.Indexes.Where(i => !IsConstraint(i) && !IsSeparate(i, memory)).Select(InlineIndexSql));
        }

        var start = table.Columns.FirstOrDefault(c => c.GeneratedAlways?.Equals("ROW START", StringComparison.OrdinalIgnoreCase) == true);
        var end = table.Columns.FirstOrDefault(c => c.GeneratedAlways?.Equals("ROW END", StringComparison.OrdinalIgnoreCase) == true);
        if (start is not null && end is not null)
        {
            lines.Add($"PERIOD FOR SYSTEM_TIME ({Q(start.Name)}, {Q(end.Name)})");
        }

        sql.Append("CREATE TABLE ").Append(Name(schema, prefix + table.Name)).Append(lines.Count == 0 ? string.Empty : " (\n    " + string.Join(",\n    ", lines) + "\n)");
        sql.Append(table.Graph switch
        {
            "node" when major >= 14 => " AS NODE",
            "edge" when major >= 14 => " AS EDGE",
            _ => string.Empty,
        });
        var options = new List<string>();
        if (memory)
        {
            options.Add("MEMORY_OPTIMIZED = ON");
            options.Add("DURABILITY = " + (table.Durability ?? "SCHEMA_AND_DATA"));
        }

        if (table.SystemVersioned && prefix.Length == 0)
        {
            options.Add($"SYSTEM_VERSIONING = ON (HISTORY_TABLE = {History(schema, table)})");
        }

        if (storage && table.Compression is { Length: > 0 } compression && !memory)
        {
            options.Add("DATA_COMPRESSION = " + compression);
        }

        // Where the table goes comes before its options.
        if (storage && !memory)
        {
            if (table.Partitioning is { } partitioning && (partitioning.Method == "SCHEME" ? partitioning.Scheme : OwnScheme(table)) is { Length: > 0 } on)
            {
                sql.Append(" ON ").Append(Q(on)).Append(" (").Append(Q(partitioning.Expression.Trim().Trim('[', ']'))).Append(')');
            }
            else if (table.Filegroup is { Length: > 0 } filegroup)
            {
                sql.Append(" ON ").Append(Q(filegroup));
            }
        }

        if (options.Count > 0)
        {
            sql.Append(" WITH (").AppendJoin(", ", options).Append(')');
        }

        sql.Append(";\n");
        foreach (var index in table.Indexes.Where(i => IsSeparate(i, memory)))
        {
            sql.Append(CreateIndex(schema, prefix + table.Name, index)).Append('\n');
        }

        foreach (var check in table.Checks.Where(c => !c.Enforced && c.Name.Length > 0))
        {
            sql.Append(CultureInfo.InvariantCulture, $"ALTER TABLE {Name(schema, prefix + table.Name)} NOCHECK CONSTRAINT {Q(prefix + check.Name)};\n");
        }

        return sql.ToString();
    }

    /// <summary>EXEC sp_addextendedproperty of an MS_Description on a schema, or an object of it, or a column of that.</summary>
    internal static string Describe(string comment, string schema, string? kind = null, string? name = null, string? column = null)
    {
        var text = new StringBuilder("EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = ").Append(Literal(comment))
            .Append(", @level0type = N'SCHEMA', @level0name = ").Append(Literal(schema));
        if (kind is not null)
        {
            text.Append(", @level1type = N'").Append(kind).Append("', @level1name = ").Append(Literal(name!));
        }

        if (column is not null)
        {
            text.Append(", @level2type = N'COLUMN', @level2name = ").Append(Literal(column));
        }

        return text.Append(';').ToString();
    }

    /// <summary>The comments of a table and its columns.</summary>
    internal static string TableComments(string schema, ModelTable table)
    {
        var sql = new StringBuilder();
        if (table.Comment is { Length: > 0 } comment)
        {
            sql.Append(Describe(comment, schema, "TABLE", table.Name)).Append('\n');
        }

        foreach (var column in table.Columns.Where(c => c.Comment is { Length: > 0 }))
        {
            sql.Append(Describe(column.Comment!, schema, "TABLE", table.Name, column.Name)).Append('\n');
        }

        return sql.ToString();
    }

    /// <summary>The table's INSERT rows, with IDENTITY_INSERT around them when they give identity values.</summary>
    internal static string Inserts(string schema, ModelTable table)
    {
        var name = Name(schema, table.Name);
        var columns = table.Columns.Where(c => c.Generated is null && c.GeneratedAlways is null).ToList();
        var width = table.Inserts.Max(r => r.Count);
        var used = columns.Take(width).ToList();
        var identity = used.Any(c => c.AutoIncrement);
        var sql = new StringBuilder();
        if (identity)
        {
            sql.Append("SET IDENTITY_INSERT ").Append(name).Append(" ON;\n");
        }

        foreach (var row in table.Inserts)
        {
            sql.Append("INSERT INTO ").Append(name).Append(" (").AppendJoin(", ", used.Take(row.Count).Select(c => Q(c.Name))).Append(") VALUES (")
                .AppendJoin(", ", row.Take(used.Count).Select(v => v ?? "NULL")).Append(");\n");
        }

        if (identity)
        {
            sql.Append("SET IDENTITY_INSERT ").Append(name).Append(" OFF;\n");
        }

        return sql.ToString();
    }

    internal static string CreateView(string schema, ModelView view, bool orAlter)
    {
        var text = new StringBuilder(orAlter ? "CREATE OR ALTER VIEW " : "CREATE VIEW ").Append(Name(schema, view.Name));
        text.Append(view.SchemaBinding ? " WITH SCHEMABINDING" : string.Empty).Append(" AS\n").Append(view.Definition.Trim().TrimEnd(';').TrimEnd());
        if (view.CheckOption is { Length: > 0 })
        {
            text.Append("\nWITH CHECK OPTION");
        }

        return text.Append(';').ToString();
    }

    /// <summary>A routine's CREATE statement as the model holds it, without a closing GO.</summary>
    private static string Definition(ModelRoutine routine)
    {
        var text = routine.Definition.Trim();
        return text.EndsWith("\nGO", StringComparison.OrdinalIgnoreCase) ? text[..^3].TrimEnd() : text;
    }

    internal static string CreateTrigger(string schema, string table, ModelTrigger trigger)
    {
        var timing = trigger.Timing.Equals("BEFORE", StringComparison.OrdinalIgnoreCase) ? "INSTEAD OF" : trigger.Timing.ToUpperInvariant();
        return $"CREATE TRIGGER {Name(schema, trigger.Name)} ON {Name(schema, table)} {timing} {trigger.Event.ToUpperInvariant()} AS\n{trigger.Body.Trim()}";
    }

    internal static string CreateSequence(string schema, ModelSequence sequence)
    {
        var text = new StringBuilder("CREATE SEQUENCE ").Append(Name(schema, sequence.Name)).Append(" AS ").Append(sequence.Type);
        text.Append(" START WITH ").Append(sequence.Start ?? "1").Append(" INCREMENT BY ").Append(sequence.Increment ?? "1");
        text.Append(sequence.Minimum is { Length: > 0 } min ? " MINVALUE " + min : " NO MINVALUE");
        text.Append(sequence.Maximum is { Length: > 0 } max ? " MAXVALUE " + max : " NO MAXVALUE");
        text.Append(sequence.Cycle ? " CYCLE" : " NO CYCLE");
        text.Append(sequence.Cache switch
        {
            null or "" => string.Empty,
            "0" => " NO CACHE",
            var cache => " CACHE " + cache,
        });
        return text.ToString();
    }

    internal static string CreateSynonym(string schema, ModelSynonym synonym) => $"CREATE SYNONYM {Name(schema, synonym.Name)} FOR {synonym.Target.Trim()}";

    /// <summary>
    /// CREATE ROLE and CREATE USER (for the login named as its host, or without a login when the host is "%"), role
    /// members, then GRANT.
    /// </summary>
    internal static string Users(IReadOnlyList<ModelUser> users)
    {
        var sql = new StringBuilder();
        foreach (var role in users.Where(u => u.IsRole))
        {
            sql.Append("CREATE ROLE ").Append(Q(role.Name)).Append(";\n");
        }

        foreach (var user in users.Where(u => !u.IsRole))
        {
            sql.Append("CREATE USER ").Append(Q(user.Name)).Append(user.Host is "%" or "" ? " WITHOUT LOGIN" : " FOR LOGIN " + Q(user.Host)).Append(";\n");
        }

        foreach (var user in users)
        {
            foreach (var role in user.Roles)
            {
                sql.Append("ALTER ROLE ").Append(Q(role)).Append(" ADD MEMBER ").Append(Q(user.Name)).Append(";\n");
            }

            foreach (var privilege in user.Privileges.Where(p => p.Privileges.Count > 0))
            {
                var on = (privilege.Schema, privilege.Object) switch
                {
                    ("*", _) => string.Empty,
                    (var schema, "*") => " ON SCHEMA::" + Q(schema),
                    var (schema, name) => " ON " + Name(schema, name),
                };
                sql.Append("GRANT ").AppendJoin(", ", privilege.Privileges).Append(on).Append(" TO ").Append(Q(user.Name))
                    .Append(privilege.GrantOption ? " WITH GRANT OPTION" : string.Empty).Append(";\n");
            }
        }

        return sql.ToString();
    }

    // ---- Single objects (model synchronisation) ---------------------------------------------------------

    public string ViewScript(string schema, ModelView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return CreateView(schema, view, orAlter: true);
    }

    public string RoutineScript(string schema, ModelRoutine routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        return Drop(schema, routine.Kind, routine.Name) + "\n" + Go + Definition(routine) + "\n" + Go.TrimEnd();
    }

    public string DropScript(string schema, string kind, string name)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return Drop(schema, kind, name);
    }

    private static string Drop(string schema, string kind, string name) => $"DROP {kind.ToUpperInvariant()} IF EXISTS {Name(schema, name)};";

    public string SchemaScript(ModelSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return $"IF SCHEMA_ID({Literal(schema.Name)}) IS NULL EXEC (N'CREATE SCHEMA {Q(schema.Name).Replace("'", "''", StringComparison.Ordinal)}');";
    }
}
