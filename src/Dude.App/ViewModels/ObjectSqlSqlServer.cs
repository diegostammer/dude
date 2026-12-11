using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;

namespace Dude.App.ViewModels;

/// <summary>
/// The explorer's object statements in SQL Server's syntax: sp_rename, DROP INDEX … ON, DROP TRIGGER by its schema,
/// descriptions as the MS_Description extended property, EXECUTE for procedures and TOP for first rows.
/// </summary>
public static partial class ObjectSql
{
    /// <summary>The dialect is SQL Server's (the driver's or the language services' T-SQL).</summary>
    public static bool IsSqlServer(SqlDialect? dialect) => dialect?.Name == "SQL Server";

    /// <summary>"SELECT … FROM name" limited to the first <paramref name="rows"/> rows: TOP on SQL Server, LIMIT elsewhere.</summary>
    public static string FirstRows(string from, int rows, SqlDialect? dialect, string columns = "*") =>
        IsSqlServer(dialect)
            ? $"SELECT TOP ({rows.ToString(System.Globalization.CultureInfo.InvariantCulture)}) {columns} FROM {from}"
            : $"SELECT {columns} FROM {from} LIMIT {rows.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The SQL keyword of a kind SQL Server drops with DROP &lt;keyword&gt;, or null.</summary>
    public static string? SqlServerKeyword(ObjectKind kind) => kind switch
    {
        ObjectKind.Table => "TABLE",
        ObjectKind.View => "VIEW",
        ObjectKind.Sequence => "SEQUENCE",
        ObjectKind.Schema => "SCHEMA",
        ObjectKind.Function => "FUNCTION",
        ObjectKind.Procedure => "PROCEDURE",
        ObjectKind.Aggregate => "AGGREGATE",
        ObjectKind.Trigger => "TRIGGER",
        ObjectKind.Index => "INDEX",
        ObjectKind.Synonym => "SYNONYM",
        ObjectKind.Type => "TYPE",
        ObjectKind.Role => "ROLE",
        ObjectKind.Column => "COLUMN",
        ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint => "CONSTRAINT",
        _ => null,
    };

    /// <summary>sp_rename renames tables, views, routines, synonyms… (objects), columns, indexes and constraints; not schemas, types or principals.</summary>
    private static bool SqlServerRenames(DbObject target) =>
        SqlServerKeyword(target.Kind) is not null && target.Kind is not (ObjectKind.Schema or ObjectKind.Type or ObjectKind.Role);

    private static string SqlServerRename(DbObject target, string newName, SqlDialect dialect)
    {
        var to = dialect.StringLiteral(newName);
        return target.Kind switch
        {
            ObjectKind.Column => $"EXEC sp_rename {dialect.StringLiteral($"{Owner(target, dialect)}.{dialect.Quote(target.Name)}")}, {to}, 'COLUMN';",
            ObjectKind.Index => $"EXEC sp_rename {dialect.StringLiteral($"{Owner(target, dialect)}.{dialect.Quote(target.Name)}")}, {to}, 'INDEX';",
            _ => $"EXEC sp_rename {dialect.StringLiteral(Name(target, dialect))}, {to};",
        };
    }

    private static string SqlServerDrop(DbObject target, SqlDialect dialect) => target.Kind switch
    {
        ObjectKind.Index => $"DROP INDEX {dialect.QuoteIfNeeded(target.Name)} ON {Owner(target, dialect)};",
        ObjectKind.Trigger => $"DROP TRIGGER {Name(target, dialect)};",
        ObjectKind.Column => $"ALTER TABLE {Owner(target, dialect)} DROP COLUMN {dialect.QuoteIfNeeded(target.Name)};",
        ObjectKind.Role when target.Subtype is not ("role" or "application-role") => $"DROP USER {dialect.QuoteIfNeeded(target.Name)};",
        ObjectKind.Role when target.Subtype == "application-role" => $"DROP APPLICATION ROLE {dialect.QuoteIfNeeded(target.Name)};",
        _ when SqlServerKeyword(target.Kind) == "CONSTRAINT" => $"ALTER TABLE {Owner(target, dialect)} DROP CONSTRAINT {dialect.QuoteIfNeeded(target.Name)};",
        _ => $"DROP {SqlServerKeyword(target.Kind)} {Name(target, dialect)};",
    };

    /// <summary>
    /// A description (the MS_Description extended property) on a schema, an object of a schema, or a column, index,
    /// constraint or trigger of a table: added or replaced, or dropped for an empty text.
    /// </summary>
    private static string SqlServerComment(DbObject target, string? text, SqlDialect dialect)
    {
        string Level(int n, string type, string name) => $"@level{n}type = N'{type}', @level{n}name = {dialect.StringLiteral(name)}";
        var schema = target.Ancestor(ObjectKind.Schema)?.Name ?? "dbo";
        var levels = target.Kind switch
        {
            ObjectKind.Schema => Level(0, "SCHEMA", target.Name),
            ObjectKind.Column or ObjectKind.Index or ObjectKind.Trigger or ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint =>
                $"{Level(0, "SCHEMA", schema)}, {Level(1, target.Parent!.Kind == ObjectKind.View ? "VIEW" : "TABLE", target.Parent!.Name)}, " +
                Level(2, target.Kind switch { ObjectKind.Column => "COLUMN", ObjectKind.Index => "INDEX", ObjectKind.Trigger => "TRIGGER", _ => "CONSTRAINT" }, target.Name),
            _ => $"{Level(0, "SCHEMA", schema)}, {Level(1, SqlServerKeyword(target.Kind)!, target.Name)}",
        };
        if (string.IsNullOrEmpty(text))
        {
            return $"EXEC sys.sp_dropextendedproperty @name = N'MS_Description', {levels};";
        }

        // Replace the description when there is one, else add it.
        var value = dialect.StringLiteral(text);
        return $"IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE name = N'MS_Description' AND major_id = OBJECT_ID({dialect.StringLiteral(ExtendedPropertyOwner(target, dialect))}) " +
            $"AND minor_id = {MinorId(target, dialect)} AND class = {(target.Kind == ObjectKind.Schema ? 3 : 1)}) " +
            $"EXEC sys.sp_updateextendedproperty @name = N'MS_Description', @value = {value}, {levels}; " +
            $"ELSE EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = {value}, {levels};";
    }

    /// <summary>The object whose id an extended property hangs on: the table of a column, the object itself otherwise.</summary>
    private static string ExtendedPropertyOwner(DbObject target, SqlDialect dialect) =>
        target.Kind is ObjectKind.Column or ObjectKind.Index ? Name(target.Parent!, dialect) : Name(target, dialect);

    /// <summary>The minor id of a column's (or index's) extended property; 0 for the object's own.</summary>
    private static string MinorId(DbObject target, SqlDialect dialect) => target.Kind switch
    {
        ObjectKind.Column => $"COLUMNPROPERTY(OBJECT_ID({dialect.StringLiteral(Name(target.Parent!, dialect))}), {dialect.StringLiteral(target.Name)}, 'ColumnId')",
        ObjectKind.Index => $"(SELECT index_id FROM sys.indexes WHERE object_id = OBJECT_ID({dialect.StringLiteral(Name(target.Parent!, dialect))}) AND name = {dialect.StringLiteral(target.Name)})",
        _ => "0",
    };

    /// <summary>EXECUTE for a procedure; SELECT for a scalar function, SELECT * FROM for a table-valued one.</summary>
    private static string SqlServerCall(DbObject routine, string name, string arguments) =>
        routine.Kind == ObjectKind.Procedure ? $"EXEC {name}{(arguments.Length == 0 ? string.Empty : " " + arguments)};"
        : routine.Subtype is "inline-table" or "table" ? $"SELECT * FROM {name}({arguments});"
        : $"SELECT {name}({arguments});";

    /// <summary>
    /// A copy of a SQL Server table under a new name, from its model as the driver reads it: the same columns, keys,
    /// indexes, checks and foreign keys, with every schema-scoped name (primary and unique keys, checks, foreign keys)
    /// renamed after the copy, a foreign key to the table itself pointing at the copy, and no triggers or system
    /// versioning. With <paramref name="withRows"/> the rows follow by an explicit column list (computed, rowversion and
    /// period columns left to the server), with IDENTITY_INSERT around them when the table has an identity column.
    /// Batches are separated by GO lines.
    /// </summary>
    public static string SqlServerDuplicate(IModelSql sql, ModelTable table, string schema, string name, bool withRows, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(dialect);
        var old = table.Name;
        string Renamed(string constraint) =>
            (constraint.Contains(old, StringComparison.OrdinalIgnoreCase)
                ? constraint.Replace(old, name, StringComparison.OrdinalIgnoreCase)
                : name + "_" + constraint) is var renamed && renamed.Length > 128 ? renamed[..128] : renamed;

        ModelIndex Index(ModelIndex index)
        {
            var clone = index.Clone();
            clone.Name = index.Kind is IndexKind.Primary or IndexKind.Unique && index.Name.Length > 0 ? Renamed(index.Name) : index.Name;
            return clone;
        }

        var copy = new ModelTable
        {
            Name = name,
            Comment = table.Comment,
            MemoryOptimized = table.MemoryOptimized,
            Durability = table.Durability,
            Graph = table.Graph,
            Filegroup = table.Filegroup,
            Compression = table.Compression,
            Columns = [.. table.Columns.Select(c => c.Clone())],
            Indexes = [.. table.Indexes.Select(Index)],
            Checks = [.. table.Checks.Select(c => new ModelCheck { Name = c.Name.Length > 0 ? Renamed(c.Name) : c.Name, Expression = c.Expression, Enforced = c.Enforced })],
            ForeignKeys = [.. table.ForeignKeys.Select(f => new ModelForeignKey
            {
                Name = Renamed(f.Name),
                Columns = f.Columns,
                ReferencedSchema = f.ReferencedSchema,
                ReferencedTable = f.ReferencedTable.Equals(old, StringComparison.OrdinalIgnoreCase)
                    && (f.ReferencedSchema ?? schema).Equals(schema, StringComparison.OrdinalIgnoreCase) ? name : f.ReferencedTable,
                ReferencedColumns = f.ReferencedColumns,
                OnDelete = f.OnDelete,
                OnUpdate = f.OnUpdate,
            })],
        };
        var model = new DataModel { Engine = "sqlserver", Name = name, Schemas = [new ModelSchema { Name = schema, Tables = [copy] }] };
        sql.ApplyDefaults(model.Options);
        var script = sql.CreateScript(model, new ForwardOptions { IncludeTriggers = false, IncludeViews = false, IncludeRoutines = false, IncludeSequences = false, GenerateUse = false });
        if (!withRows)
        {
            return script;
        }

        var columns = string.Join(", ", copy.Columns
            .Where(c => c.Generated is null && c.GeneratedAlways is null && c.Type.ToUpperInvariant() is not ("ROWVERSION" or "TIMESTAMP"))
            .Select(c => dialect.Quote(c.Name)));
        var target = dialect.Quote(schema) + "." + dialect.Quote(name);
        var identity = copy.Columns.Any(c => c.AutoIncrement);
        var rows = new System.Text.StringBuilder(script.TrimEnd()).Append('\n');
        rows.Append(identity ? $"SET IDENTITY_INSERT {target} ON;\n" : string.Empty);
        rows.Append($"INSERT INTO {target} ({columns}) SELECT {columns} FROM {dialect.Quote(schema)}.{dialect.Quote(old)};\n");
        rows.Append(identity ? $"SET IDENTITY_INSERT {target} OFF;\n" : string.Empty);
        return rows.Append("GO\n").ToString();
    }
}
