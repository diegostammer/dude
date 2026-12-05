using System.Globalization;
using System.Text;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.MySql;

/// <summary>
/// Forward and reverse engineering of data models for MySQL and MariaDB: CREATE scripts for a target server version,
/// ALTER TABLE scripts between two versions of a table (with online DDL clauses), and models read from scripts.
/// </summary>
public sealed partial class MySqlModelSql : IModelSql
{
    public static MySqlModelSql Instance { get; } = new();

    private static MySqlDialect D => MySqlDialect.Instance;

    public IReadOnlyList<string> TargetVersions { get; } = ["5.5", "5.6", "5.7", "8.0", "8.4", "9.0"];

    public IReadOnlyList<string> DataTypes { get; } =
    [
        "TINYINT", "SMALLINT", "MEDIUMINT", "INT", "BIGINT", "DECIMAL(10,2)", "FLOAT", "DOUBLE", "BIT(1)", "BOOLEAN",
        "CHAR(1)", "VARCHAR(45)", "VARCHAR(255)", "BINARY(16)", "VARBINARY(255)", "TINYTEXT", "TEXT", "MEDIUMTEXT", "LONGTEXT",
        "TINYBLOB", "BLOB", "MEDIUMBLOB", "LONGBLOB", "ENUM('a','b')", "SET('a','b')", "DATE", "TIME", "DATETIME", "TIMESTAMP",
        "YEAR", "JSON", "GEOMETRY", "POINT", "LINESTRING", "POLYGON",
    ];

    public ModelFeatures Features =>
        ModelFeatures.NumericFlags | ModelFeatures.Charsets | ModelFeatures.OnUpdate | ModelFeatures.IndexOptions | ModelFeatures.IndexMethods
        | ModelFeatures.FullTextSpatial | ModelFeatures.StorageEngines | ModelFeatures.Partitioning | ModelFeatures.UnenforcedChecks
        | ModelFeatures.TriggerOrder | ModelFeatures.ViewAlgorithms | ModelFeatures.OnlineAlter;

    public IReadOnlyList<string> StorageEngines { get; } = ["InnoDB", "MyISAM", "MEMORY", "ARCHIVE", "CSV", "BLACKHOLE", "Aria", "ROCKSDB"];

    public string ShowCreateTable(string schema, string table) => $"SHOW CREATE TABLE {Q(schema)}.{Q(table)}";

    private static string Q(string name) => D.Quote(name);

    private static string Name(string schema, string name) => $"{Q(schema)}.{Q(name)}";

    private static Version VersionOf(string? text) =>
        Version.TryParse(text is { } t && !t.Contains('.', StringComparison.Ordinal) ? t + ".0" : text, out var version) ? version : new Version(8, 0);

    // ---- Forward engineering ------------------------------------------------------------------

    public string CreateScript(DataModel model, ForwardOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        var target = VersionOf(options.TargetVersion ?? model.Options.TargetVersion);
        var sql = new StringBuilder();
        sql.Append("-- ").Append(model.Name).Append(": MySQL ").Append(target.ToString(2)).Append(" script written by DUDE\n\n");
        sql.Append("SET @DUDE_UNIQUE_CHECKS = @@UNIQUE_CHECKS, UNIQUE_CHECKS = 0;\n");
        sql.Append("SET @DUDE_FOREIGN_KEY_CHECKS = @@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS = 0;\n");
        bool Included(ModelSchema schema, string name) => !options.Excluded.Contains(schema.Name + "." + name);
        foreach (var schema in model.Schemas)
        {
            sql.Append('\n');
            if (options.DropSchemas)
            {
                sql.Append("DROP SCHEMA IF EXISTS ").Append(Q(schema.Name)).Append(";\n");
            }

            sql.Append("CREATE SCHEMA IF NOT EXISTS ").Append(Q(schema.Name));
            Append(sql, " DEFAULT CHARACTER SET ", schema.Charset);
            Append(sql, " COLLATE ", schema.Collation);
            sql.Append(";\n");
            if (options.GenerateUse)
            {
                sql.Append("USE ").Append(Q(schema.Name)).Append(";\n");
            }

            if (options.IncludeTables)
            {
                foreach (var table in Order(schema.Tables, options.SortAlphabetically).Where(t => Included(schema, t.Name)))
                {
                    sql.Append('\n');
                    if (options.DropObjects)
                    {
                        sql.Append("DROP TABLE IF EXISTS ").Append(Name(schema.Name, table.Name)).Append(";\n");
                    }

                    sql.Append(CreateTable(model, schema.Name, table, target, options.SeparateIndexes, options.SkipForeignKeys)).Append(";\n");
                    if (options.SeparateIndexes)
                    {
                        foreach (var index in table.Indexes.Where(i => i.Kind != IndexKind.Primary))
                        {
                            sql.Append(CreateIndex(schema.Name, table.Name, index, target)).Append(";\n");
                        }
                    }
                }
            }

            if (options.IncludeViews)
            {
                foreach (var view in schema.Views.Where(v => Included(schema, v.Name)))
                {
                    sql.Append('\n');
                    if (options.DropObjects)
                    {
                        sql.Append("DROP VIEW IF EXISTS ").Append(Name(schema.Name, view.Name)).Append(";\n");
                    }

                    sql.Append(CreateView(schema.Name, view)).Append(";\n");
                }
            }

            var routines = options.IncludeRoutines ? schema.Routines.Where(r => Included(schema, r.Name)).ToList() : [];
            var triggers = options.IncludeTables && options.IncludeTriggers
                ? schema.Tables.Where(t => Included(schema, t.Name)).SelectMany(t => t.Triggers.Select(g => (Table: t, Trigger: g))).ToList()
                : [];
            if (routines.Count + triggers.Count > 0)
            {
                var end = options.UseDelimiters ? "$$" : ";";
                sql.Append('\n');
                if (options.UseDelimiters)
                {
                    sql.Append("DELIMITER $$\n");
                }

                foreach (var routine in routines)
                {
                    if (options.DropObjects)
                    {
                        sql.Append("DROP ").Append(routine.Kind == "function" ? "FUNCTION" : "PROCEDURE").Append(" IF EXISTS ").Append(Name(schema.Name, routine.Name)).Append(end).Append('\n');
                    }

                    sql.Append(routine.Definition.Trim().TrimEnd(';').TrimEnd('$').TrimEnd()).Append(end).Append('\n');
                }

                foreach (var (table, trigger) in triggers)
                {
                    if (options.DropObjects)
                    {
                        sql.Append("DROP TRIGGER IF EXISTS ").Append(Name(schema.Name, trigger.Name)).Append(end).Append('\n');
                    }

                    sql.Append(CreateTrigger(schema.Name, table.Name, trigger)).Append(end).Append('\n');
                }

                if (options.UseDelimiters)
                {
                    sql.Append("DELIMITER ;\n");
                }
            }

            if (options.IncludeInserts && options.IncludeTables)
            {
                foreach (var table in schema.Tables.Where(t => t.Inserts.Count > 0 && Included(schema, t.Name)))
                {
                    sql.Append('\n');
                    foreach (var row in table.Inserts)
                    {
                        sql.Append(Insert(schema.Name, table, row)).Append(";\n");
                    }
                }
            }
        }

        if (options.IncludeUsers)
        {
            var users = model.Users.Where(u => !options.Excluded.Contains(Account(u))).ToList();
            if (users.Count > 0)
            {
                sql.Append('\n').Append(Users(users, target, options.DropObjects));
            }
        }

        sql.Append("\nSET FOREIGN_KEY_CHECKS = @DUDE_FOREIGN_KEY_CHECKS;\n");
        sql.Append("SET UNIQUE_CHECKS = @DUDE_UNIQUE_CHECKS;\n");
        return sql.ToString();
    }

    /// <summary>Tables in name order, or referenced tables before the tables that reference them (else model order).</summary>
    internal static List<ModelTable> Order(IReadOnlyList<ModelTable> tables, bool alphabetically)
    {
        if (alphabetically)
        {
            return [.. tables.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)];
        }

        var ordered = new List<ModelTable>();
        var placed = new HashSet<ModelTable>();
        var visiting = new HashSet<ModelTable>();
        void Visit(ModelTable table)
        {
            if (placed.Contains(table) || !visiting.Add(table))
            {
                return; // placed already, or a cycle: the caller's order decides
            }

            foreach (var key in table.ForeignKeys)
            {
                if (tables.FirstOrDefault(t => t != table && string.Equals(t.Name, key.ReferencedTable, StringComparison.OrdinalIgnoreCase)) is { } parent)
                {
                    Visit(parent);
                }
            }

            placed.Add(table);
            ordered.Add(table);
        }

        foreach (var table in tables)
        {
            Visit(table);
        }

        return ordered;
    }

    private static void Append(StringBuilder sql, string prefix, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            sql.Append(prefix).Append(value);
        }
    }

    /// <summary>A column's type with user data types replaced by what they stand for on this server version.</summary>
    internal static string ResolveType(DataModel? model, string type, Version target)
    {
        if (model?.DataTypes.FirstOrDefault(t => string.Equals(t.Name, type, StringComparison.OrdinalIgnoreCase)) is { } user)
        {
            type = user.Kind is DataTypeKind.Distinct or DataTypeKind.Logical ? user.BaseType : "JSON";
        }

        return type.Equals("JSON", StringComparison.OrdinalIgnoreCase) && target < new Version(5, 7) ? "LONGTEXT" : type;
    }

    internal static string ColumnSql(DataModel? model, ModelColumn column, Version target)
    {
        var sql = new StringBuilder(Q(column.Name)).Append(' ').Append(ResolveType(model, column.Type, target));
        if (column.Unsigned)
        {
            sql.Append(" UNSIGNED");
        }

        if (column.ZeroFill)
        {
            sql.Append(" ZEROFILL");
        }

        if (column.Binary)
        {
            sql.Append(" BINARY");
        }

        Append(sql, " CHARACTER SET ", column.Charset);
        Append(sql, " COLLATE ", column.Collation);
        if (column.Generated is { Length: > 0 } expression)
        {
            sql.Append(" GENERATED ALWAYS AS (").Append(expression).Append(column.Stored ? ") STORED" : ") VIRTUAL");
        }

        sql.Append(column.NotNull ? " NOT NULL" : " NULL");
        if (column.Generated is not { Length: > 0 })
        {
            Append(sql, " DEFAULT ", column.Default);
            Append(sql, " ON UPDATE ", column.OnUpdate);
        }

        if (column.AutoIncrement)
        {
            sql.Append(" AUTO_INCREMENT");
        }

        if (column.Comment is { Length: > 0 } comment)
        {
            sql.Append(" COMMENT ").Append(D.StringLiteral(comment));
        }

        return sql.ToString();
    }

    private static string Parts(ModelIndex index, Version target) => string.Join(", ", index.Columns.Select(c =>
        (c.Column.StartsWith('(') ? c.Column : Q(c.Column))
        + (c.Length is { } length ? string.Create(CultureInfo.InvariantCulture, $"({length})") : string.Empty)
        + (c.Descending && target >= new Version(8, 0) ? " DESC" : string.Empty)));

    private static string IndexOptions(ModelIndex index, Version target)
    {
        var sql = new StringBuilder();
        Append(sql, " USING ", index.Using);
        Append(sql, " KEY_BLOCK_SIZE = ", index.KeyBlockSize);
        Append(sql, " WITH PARSER ", index.Kind == IndexKind.FullText ? index.Parser : null);
        if (index.Comment is { Length: > 0 } comment)
        {
            sql.Append(" COMMENT ").Append(D.StringLiteral(comment));
        }

        if (!index.Visible && target >= new Version(8, 0) && index.Kind != IndexKind.Primary)
        {
            sql.Append(" INVISIBLE");
        }

        return sql.ToString();
    }

    /// <summary>INDEX, UNIQUE INDEX, FULLTEXT INDEX or SPATIAL INDEX (primary keys are written apart).</summary>
    private static string IndexWord(IndexKind kind) => kind == IndexKind.Index ? "INDEX" : kind.ToString().ToUpperInvariant() + " INDEX";

    internal static string IndexSql(ModelIndex index, Version target) => index.Kind == IndexKind.Primary
        ? $"PRIMARY KEY ({Parts(index, target)}){IndexOptions(index, target)}"
        : $"{IndexWord(index.Kind)} {Q(index.Name)} ({Parts(index, target)}){IndexOptions(index, target)}";

    internal static string CreateIndex(string schema, string table, ModelIndex index, Version target) =>
        $"CREATE {IndexWord(index.Kind)} {Q(index.Name)} ON {Name(schema, table)} ({Parts(index, target)}){IndexOptions(index, target)}";

    internal static string ForeignKeySql(string schema, ModelForeignKey key)
    {
        var sql = new StringBuilder("CONSTRAINT ").Append(Q(key.Name)).Append(" FOREIGN KEY (").Append(Names(key.Columns))
            .Append(") REFERENCES ").Append(Name(key.ReferencedSchema ?? schema, key.ReferencedTable))
            .Append(" (").Append(Names(key.ReferencedColumns)).Append(')');
        Append(sql, " ON DELETE ", key.OnDelete);
        Append(sql, " ON UPDATE ", key.OnUpdate);
        return sql.ToString();
    }

    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(Q));

    internal static string CheckSql(ModelCheck check) =>
        $"CONSTRAINT {Q(check.Name)} CHECK ({check.Expression.Trim().TrimStart('(').TrimEnd(')')}){(check.Enforced ? string.Empty : " NOT ENFORCED")}";

    internal static string TableOptions(ModelTable table)
    {
        var sql = new StringBuilder();
        Append(sql, "\nENGINE = ", table.Engine);
        Append(sql, "\nDEFAULT CHARACTER SET = ", table.Charset);
        Append(sql, "\nCOLLATE = ", table.Collation);
        Append(sql, "\nROW_FORMAT = ", table.RowFormat);
        Append(sql, "\nAUTO_INCREMENT = ", table.AutoIncrement);
        Append(sql, "\nKEY_BLOCK_SIZE = ", table.KeyBlockSize);
        Append(sql, "\nSTATS_PERSISTENT = ", table.StatsPersistent);
        if (table.Comment is { Length: > 0 } comment)
        {
            sql.Append("\nCOMMENT = ").Append(D.StringLiteral(comment));
        }

        return sql.ToString();
    }

    internal static string PartitionSql(ModelPartitioning partitioning)
    {
        var sql = new StringBuilder("PARTITION BY ").Append(partitioning.Method).Append(" (").Append(partitioning.Expression).Append(')');
        if (partitioning.Partitions.Count == 0 && partitioning.Count is { } count)
        {
            sql.Append(CultureInfo.InvariantCulture, $" PARTITIONS {count}");
        }

        if (partitioning.SubMethod is { Length: > 0 } sub)
        {
            sql.Append(" SUBPARTITION BY ").Append(sub).Append(" (").Append(partitioning.SubExpression).Append(')');
            if (partitioning.SubCount is { } subCount)
            {
                sql.Append(CultureInfo.InvariantCulture, $" SUBPARTITIONS {subCount}");
            }
        }

        if (partitioning.Partitions.Count > 0)
        {
            sql.Append(" (\n  ").Append(string.Join(",\n  ", partitioning.Partitions.Select(p =>
            {
                var part = "PARTITION " + Q(p.Name) + (p.Values.Length > 0 ? " VALUES " + p.Values : string.Empty);
                return p.Comment is { Length: > 0 } comment ? part + " COMMENT = " + D.StringLiteral(comment) : part;
            }))).Append(')');
        }

        return sql.ToString();
    }

    internal static string CreateTable(DataModel? model, string schema, ModelTable table, Version target, bool separateIndexes, bool skipForeignKeys)
    {
        var lines = table.Columns.Select(c => ColumnSql(model, c, target)).ToList();
        lines.AddRange(table.Indexes.Where(i => i.Kind == IndexKind.Primary || !separateIndexes).Select(i => IndexSql(i, target)));
        if (!skipForeignKeys)
        {
            lines.AddRange(table.ForeignKeys.Select(k => ForeignKeySql(schema, k)));
        }

        if (target >= new Version(8, 0))
        {
            lines.AddRange(table.Checks.Select(CheckSql));
        }

        var sql = new StringBuilder("CREATE TABLE IF NOT EXISTS ").Append(Name(schema, table.Name)).Append(" (\n  ")
            .Append(string.Join(",\n  ", lines)).Append(')').Append(TableOptions(table));
        if (table.Partitioning is { } partitioning)
        {
            sql.Append('\n').Append(PartitionSql(partitioning));
        }

        return sql.ToString();
    }

    internal static string CreateView(string schema, ModelView view)
    {
        var sql = new StringBuilder("CREATE OR REPLACE");
        Append(sql, " ALGORITHM = ", view.Algorithm);
        Append(sql, " SQL SECURITY ", view.Security);
        sql.Append(" VIEW ").Append(Name(schema, view.Name)).Append(" AS\n").Append(view.Definition.Trim().TrimEnd(';'));
        if (view.CheckOption is { Length: > 0 } check)
        {
            sql.Append("\nWITH ").Append(check).Append(" CHECK OPTION");
        }

        return sql.ToString();
    }

    internal static string CreateTrigger(string schema, string table, ModelTrigger trigger)
    {
        var sql = new StringBuilder("CREATE TRIGGER ").Append(Name(schema, trigger.Name)).Append(' ').Append(trigger.Timing).Append(' ').Append(trigger.Event)
            .Append(" ON ").Append(Name(schema, table)).Append(" FOR EACH ROW");
        Append(sql, " ", trigger.Order);
        return sql.Append('\n').Append(trigger.Body.Trim().TrimEnd(';')).ToString();
    }

    private static string Insert(string schema, ModelTable table, List<string?> row) =>
        $"INSERT INTO {Name(schema, table.Name)} ({string.Join(", ", table.Columns.Take(row.Count).Select(c => Q(c.Name)))}) VALUES ({string.Join(", ", row.Select(v => v ?? "NULL"))})";

    private static string Account(ModelUser user) => user.IsRole && user.Host == "%" ? user.Name : $"{user.Name}@{user.Host}";

    private static string AccountSql(ModelUser user) => user.IsRole && user.Host == "%"
        ? D.StringLiteral(user.Name)
        : $"{D.StringLiteral(user.Name)}@{D.StringLiteral(user.Host)}";

    internal static string Users(IReadOnlyList<ModelUser> users, Version target, bool drop)
    {
        var sql = new StringBuilder();
        var roles = target >= new Version(8, 0);
        foreach (var user in users.Where(u => roles || !u.IsRole))
        {
            if (drop)
            {
                sql.Append(user.IsRole ? "DROP ROLE IF EXISTS " : "DROP USER IF EXISTS ").Append(AccountSql(user)).Append(";\n");
            }

            sql.Append(user.IsRole ? "CREATE ROLE IF NOT EXISTS " : "CREATE USER IF NOT EXISTS ").Append(AccountSql(user)).Append(";\n");
        }

        foreach (var user in users.Where(u => roles || !u.IsRole))
        {
            foreach (var privilege in user.Privileges.Where(p => p.Privileges.Count > 0))
            {
                var on = (privilege.Schema == "*" ? "*" : Q(privilege.Schema)) + "." + (privilege.Object == "*" ? "*" : Q(privilege.Object));
                sql.Append("GRANT ").Append(string.Join(", ", privilege.Privileges)).Append(" ON ").Append(on).Append(" TO ").Append(AccountSql(user))
                    .Append(privilege.GrantOption ? " WITH GRANT OPTION" : string.Empty).Append(";\n");
            }

            if (roles && user.Roles.Count > 0)
            {
                sql.Append("GRANT ").Append(string.Join(", ", user.Roles.Select(D.StringLiteral))).Append(" TO ").Append(AccountSql(user)).Append(";\n");
            }
        }

        return sql.ToString();
    }

    // ---- ALTER scripts ------------------------------------------------------------------------

    public string AlterScript(string schema, ModelTable? before, ModelTable after, AlterOptions options)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(options);
        var target = new Version(8, 0);
        if (before is null)
        {
            var create = new StringBuilder(CreateTable(null, schema, after, target, false, false)).Append(';');
            foreach (var trigger in after.Triggers)
            {
                create.Append('\n').Append(CreateTrigger(schema, after.Name, trigger)).Append(';');
            }

            return create.ToString();
        }

        var statements = new List<string>();
        var table = Name(schema, before.Name);

        // Foreign keys that go or change are dropped first, in a statement of their own.
        var droppedKeys = before.ForeignKeys.Where(k => !after.ForeignKeys.Any(a => ForeignKeySql(schema, a) == ForeignKeySql(schema, k))).ToList();
        if (droppedKeys.Count > 0)
        {
            statements.Add($"ALTER TABLE {table}\n  " + string.Join(",\n  ", droppedKeys.Select(k => "DROP FOREIGN KEY " + Q(k.Name))));
        }

        var clauses = new List<string>();
        if (!string.Equals(before.Name, after.Name, StringComparison.Ordinal))
        {
            clauses.Add("RENAME TO " + Name(schema, after.Name));
        }

        var indexText = before.Indexes.ToDictionary(i => i, i => IndexSql(i, target));
        foreach (var index in before.Indexes.Where(i => !after.Indexes.Any(a => IndexSql(a, target) == indexText[i])))
        {
            clauses.Add(index.Kind == IndexKind.Primary ? "DROP PRIMARY KEY" : "DROP INDEX " + Q(index.Name));
        }

        foreach (var check in before.Checks.Where(c => !after.Checks.Any(a => CheckSql(a) == CheckSql(c))))
        {
            clauses.Add("DROP CONSTRAINT " + Q(check.Name));
        }

        var kept = after.Columns.Select(c => c.OldName).Where(n => n is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var column in before.Columns.Where(c => !kept.Contains(c.Name)))
        {
            clauses.Add("DROP COLUMN " + Q(column.Name));
        }

        // Columns in their new order: changed or moved columns are changed, new ones added, each after its predecessor.
        var survivors = before.Columns.Where(c => kept.Contains(c.Name)).Select(c => c.Name).ToList();
        var placed = new List<string>();
        for (var i = 0; i < after.Columns.Count; i++)
        {
            var column = after.Columns[i];
            var position = i == 0 ? " FIRST" : " AFTER " + Q(after.Columns[i - 1].Name);
            if (column.OldName is { } old && before.Column(old) is { } previous)
            {
                var expected = survivors.Where(s => !placed.Contains(s, StringComparer.OrdinalIgnoreCase)).FirstOrDefault();
                var moved = !string.Equals(expected, old, StringComparison.OrdinalIgnoreCase);
                if (moved || ColumnSql(null, previous, target) != ColumnSql(null, column, target) || !string.Equals(old, column.Name, StringComparison.Ordinal))
                {
                    clauses.Add($"CHANGE COLUMN {Q(old)} {ColumnSql(null, column, target)}{(moved ? position : string.Empty)}");
                }

                placed.Add(old);
            }
            else
            {
                clauses.Add($"ADD COLUMN {ColumnSql(null, column, target)}{position}");
            }
        }

        foreach (var index in after.Indexes.Where(a => !indexText.ContainsValue(IndexSql(a, target))))
        {
            clauses.Add("ADD " + IndexSql(index, target));
        }

        foreach (var check in after.Checks.Where(a => !before.Checks.Any(c => CheckSql(a) == CheckSql(c))))
        {
            clauses.Add("ADD " + CheckSql(check));
        }

        var newOptions = TableOptions(after).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var oldOptions = TableOptions(before).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        clauses.AddRange(newOptions.Where(o => !oldOptions.Contains(o, StringComparer.Ordinal)));
        if (clauses.Count > 0)
        {
            if (options.Algorithm is { Length: > 0 } algorithm)
            {
                clauses.Add("ALGORITHM = " + algorithm);
            }

            if (options.Lock is { Length: > 0 } lockMode)
            {
                clauses.Add("LOCK = " + lockMode);
            }

            statements.Add($"ALTER TABLE {table}\n  " + string.Join(",\n  ", clauses));
        }

        table = Name(schema, after.Name);
        var partitioning = after.Partitioning is null ? null : PartitionSql(after.Partitioning);
        if (partitioning != (before.Partitioning is null ? null : PartitionSql(before.Partitioning)))
        {
            statements.Add($"ALTER TABLE {table}\n  " + (partitioning ?? "REMOVE PARTITIONING"));
        }

        var addedKeys = after.ForeignKeys.Where(a => !before.ForeignKeys.Any(k => ForeignKeySql(schema, a) == ForeignKeySql(schema, k))).ToList();
        if (addedKeys.Count > 0)
        {
            statements.Add($"ALTER TABLE {table}\n  " + string.Join(",\n  ", addedKeys.Select(k => "ADD " + ForeignKeySql(schema, k))));
        }

        foreach (var trigger in before.Triggers.Where(t => !after.Triggers.Any(a => Same(a, t))))
        {
            statements.Add("DROP TRIGGER IF EXISTS " + Name(schema, trigger.Name));
        }

        foreach (var trigger in after.Triggers.Where(a => !before.Triggers.Any(t => Same(a, t))))
        {
            statements.Add(CreateTrigger(schema, after.Name, trigger));
        }

        return statements.Count == 0 ? string.Empty : string.Join(";\n", statements) + ";";
    }

    // ---- Single objects (model synchronisation) ------------------------------------------------------

    string IModelSql.ViewScript(string schema, ModelView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return CreateView(schema, view) + ";";
    }

    public string RoutineScript(string schema, ModelRoutine routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        // No DELIMITER: the script runs as one batch, and the server reads a routine's body to its end.
        return DropScript(schema, routine.Kind, routine.Name) + "\nUSE " + Q(schema) + ";\n" + routine.Definition.Trim().TrimEnd(';').TrimEnd('$').TrimEnd() + ";";
    }

    public string DropScript(string schema, string kind, string name)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return $"DROP {kind.ToUpperInvariant()} IF EXISTS {Name(schema, name)};";
    }

    public string SchemaScript(ModelSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var sql = new StringBuilder("CREATE SCHEMA IF NOT EXISTS ").Append(Q(schema.Name));
        Append(sql, " DEFAULT CHARACTER SET ", schema.Charset);
        Append(sql, " COLLATE ", schema.Collation);
        return sql.Append(';').ToString();
    }

    private static bool Same(ModelTrigger a, ModelTrigger b) =>
        a.Name == b.Name && a.Timing == b.Timing && a.Event == b.Event && a.Order == b.Order && a.Body.Trim() == b.Body.Trim();
}
