using System.Text;
using Dude.Sdk.Modeling;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Dude.Tools.SqlServer;

/// <summary>
/// The table file of a SQL project as DUDE's table designer edits it: <see cref="Read"/> turns its CREATE TABLE (and
/// the CREATE INDEX statements after it) into a model table, <see cref="Write"/> writes the table back as T-SQL. The
/// designer's T-SQL types come from <see cref="DataTypes"/>; the other script kinds of <see cref="IModelSql"/> are not
/// needed for a project file and are refused.
/// </summary>
public sealed class SqlTableScript : IModelSql
{
    public static SqlTableScript Instance { get; } = new();

    public IReadOnlyList<string> TargetVersions => [.. SqlPlatform.All.Select(p => p.Name)];

    public IReadOnlyList<string> DataTypes { get; } =
    [
        "BIGINT", "BINARY(50)", "BIT", "CHAR(10)", "DATE", "DATETIME2(7)", "DATETIMEOFFSET(7)", "DECIMAL(18, 2)", "FLOAT", "INT", "MONEY",
        "NCHAR(10)", "NVARCHAR(50)", "NVARCHAR(MAX)", "REAL", "SMALLINT", "TIME(7)", "TINYINT", "UNIQUEIDENTIFIER", "VARBINARY(MAX)",
        "VARCHAR(50)", "VARCHAR(MAX)", "XML",
    ];

    public IReadOnlyList<string> StorageEngines => [];

    /// <summary>Reads the first CREATE TABLE of a file, with its constraints and the indexes created on it.</summary>
    /// <exception cref="InvalidDataException">The file does not parse or has no CREATE TABLE.</exception>
    public static (string Schema, ModelTable Table) Read(string script)
    {
        ArgumentNullException.ThrowIfNull(script);
        using var reader = new StringReader(script);
        var fragment = new TSql170Parser(true).Parse(reader, out var errors);
        if (errors.Count > 0)
        {
            throw new InvalidDataException($"Line {errors[0].Line}: {errors[0].Message}");
        }

        var statements = ((TSqlScript)fragment).Batches.SelectMany(b => b.Statements).ToList();
        var create = statements.OfType<CreateTableStatement>().FirstOrDefault() ?? throw new InvalidDataException("The file has no CREATE TABLE statement.");
        var schema = create.SchemaObjectName.SchemaIdentifier?.Value ?? "dbo";
        var table = new ModelTable { Name = create.SchemaObjectName.BaseIdentifier.Value };
        var definition = create.Definition;
        foreach (var column in definition.ColumnDefinitions)
        {
            var model = new ModelColumn
            {
                Name = column.ColumnIdentifier.Value,
                Type = column.DataType is null ? string.Empty : Text(column.DataType),
                AutoIncrement = column.IdentityOptions is not null,
                Default = column.DefaultConstraint is { } d ? Text(d.Expression) : null,
                Collation = column.Collation?.Value,
                Generated = column.ComputedColumnExpression is { } computed ? Text(computed) : null,
                Stored = column.IsPersisted,
            };
            foreach (var constraint in column.Constraints)
            {
                switch (constraint)
                {
                    case NullableConstraintDefinition nullable:
                        model.NotNull = !nullable.Nullable;
                        break;
                    case UniqueConstraintDefinition unique:
                        table.Indexes.Add(new ModelIndex
                        {
                            Name = Name(unique.ConstraintIdentifier),
                            Kind = unique.IsPrimaryKey ? IndexKind.Primary : IndexKind.Unique,
                            Columns = [new ModelIndexColumn { Column = model.Name }],
                        });
                        model.NotNull |= unique.IsPrimaryKey;
                        break;
                    case CheckConstraintDefinition check:
                        table.Checks.Add(new ModelCheck { Name = Name(check.ConstraintIdentifier), Expression = Text(check.CheckCondition) });
                        break;
                    default: // a column's other constraint is a reference (its default is DefaultConstraint)
                        table.ForeignKeys.Add(Foreign((ForeignKeyConstraintDefinition)constraint, [model.Name]));
                        break;
                }
            }

            table.Columns.Add(model);
        }

        foreach (var constraint in definition.TableConstraints)
        {
            switch (constraint)
            {
                case UniqueConstraintDefinition unique:
                    table.Indexes.Add(new ModelIndex
                    {
                        Name = Name(unique.ConstraintIdentifier),
                        Kind = unique.IsPrimaryKey ? IndexKind.Primary : IndexKind.Unique,
                        Columns = [.. unique.Columns.Select(c => IndexColumn(c))],
                    });
                    break;
                case CheckConstraintDefinition check:
                    table.Checks.Add(new ModelCheck { Name = Name(check.ConstraintIdentifier), Expression = Text(check.CheckCondition) });
                    break;
                case ForeignKeyConstraintDefinition foreign:
                    table.ForeignKeys.Add(Foreign(foreign, [.. foreign.Columns.Select(c => c.Value)]));
                    break;
            }
        }

        foreach (var index in statements.OfType<CreateIndexStatement>().Where(i => string.Equals(i.OnName.BaseIdentifier.Value, table.Name, StringComparison.OrdinalIgnoreCase)))
        {
            table.Indexes.Add(new ModelIndex
            {
                Name = index.Name.Value,
                Kind = index.Unique ? IndexKind.Unique : IndexKind.Index,
                Columns = [.. index.Columns.Select(c => IndexColumn(c))],
            });
        }

        return (schema, table);
    }

    /// <summary>The CREATE TABLE of a table, and a CREATE INDEX for each of its plain indexes.</summary>
    public static string Write(string schema, ModelTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var name = $"{Quote(schema)}.{Quote(table.Name)}";
        var lines = new List<string>();
        foreach (var column in table.Columns)
        {
            var line = new StringBuilder("    ").Append(Quote(column.Name));
            if (column.Generated is { Length: > 0 } generated)
            {
                line.Append(" AS ").Append(generated).Append(column.Stored ? " PERSISTED" : string.Empty);
            }
            else
            {
                line.Append(' ').Append(column.Type);
                if (column.Collation is { Length: > 0 } collation)
                {
                    line.Append(" COLLATE ").Append(collation);
                }

                line.Append(column.AutoIncrement ? " IDENTITY (1, 1)" : string.Empty).Append(column.NotNull ? " NOT NULL" : " NULL");
                if (column.Default is { Length: > 0 } value)
                {
                    line.Append(" DEFAULT ").Append(value);
                }
            }

            lines.Add(line.ToString());
        }

        foreach (var index in table.Indexes.Where(i => i.Kind is IndexKind.Primary or IndexKind.Unique))
        {
            lines.Add($"    {Constraint(index.Name)}{(index.Kind == IndexKind.Primary ? "PRIMARY KEY" : "UNIQUE")} ({Columns(index)})");
        }

        foreach (var foreign in table.ForeignKeys)
        {
            var referenced = $"{Quote(string.IsNullOrEmpty(foreign.ReferencedSchema) ? schema : foreign.ReferencedSchema)}.{Quote(foreign.ReferencedTable)}";
            var line = $"    {Constraint(foreign.Name)}FOREIGN KEY ({string.Join(", ", foreign.Columns.Select(c => Quote(c)))}) REFERENCES {referenced} ({string.Join(", ", foreign.ReferencedColumns.Select(c => Quote(c)))})";
            line += foreign.OnDelete is { Length: > 0 } onDelete ? " ON DELETE " + onDelete : string.Empty;
            line += foreign.OnUpdate is { Length: > 0 } onUpdate ? " ON UPDATE " + onUpdate : string.Empty;
            lines.Add(line);
        }

        foreach (var check in table.Checks)
        {
            lines.Add($"    {Constraint(check.Name)}CHECK ({check.Expression})");
        }

        var text = new StringBuilder().Append("CREATE TABLE ").Append(name).AppendLine().AppendLine("(").AppendJoin("," + Environment.NewLine, lines).AppendLine().AppendLine(");");
        foreach (var index in table.Indexes.Where(i => i.Kind is not (IndexKind.Primary or IndexKind.Unique)))
        {
            text.AppendLine("GO").AppendLine($"CREATE INDEX {Quote(index.Name)} ON {name} ({Columns(index)});");
        }

        return text.ToString();
    }

    public string CreateScript(DataModel model, ForwardOptions options) => throw new NotSupportedException();

    /// <summary>The whole table as the file holds it (a project file is a definition, not a change).</summary>
    public string AlterScript(string schema, ModelTable? before, ModelTable after, AlterOptions options) => Write(schema, after);

    public string ViewScript(string schema, ModelView view) => throw new NotSupportedException();

    public string RoutineScript(string schema, ModelRoutine routine) => throw new NotSupportedException();

    public string DropScript(string schema, string kind, string name) => throw new NotSupportedException();

    public string SchemaScript(ModelSchema schema) => throw new NotSupportedException();

    public DataModel ImportScript(string script, string defaultSchema) => throw new NotSupportedException();

    public string ShowCreateTable(string schema, string table) => throw new NotSupportedException();

    private static string Quote(string name) => DacTasks.Quote(name);

    private static string Name(Identifier? identifier) => identifier is null ? string.Empty : identifier.Value;

    private static string Constraint(string name) => name.Length > 0 ? $"CONSTRAINT {Quote(name)} " : string.Empty;

    private static string Columns(ModelIndex index) => string.Join(", ", index.Columns.Select(c => Quote(c.Column) + (c.Descending ? " DESC" : string.Empty)));

    private static ModelIndexColumn IndexColumn(ColumnWithSortOrder column) => new()
    {
        Column = column.Column.MultiPartIdentifier.Identifiers[^1].Value,
        Descending = column.SortOrder == SortOrder.Descending,
    };

    private static ModelForeignKey Foreign(ForeignKeyConstraintDefinition foreign, List<string> columns) => new()
    {
        Name = Name(foreign.ConstraintIdentifier),
        Columns = columns,
        ReferencedSchema = foreign.ReferenceTableName.SchemaIdentifier?.Value,
        ReferencedTable = foreign.ReferenceTableName.BaseIdentifier.Value,
        ReferencedColumns = [.. foreign.ReferencedTableColumns.Select(c => c.Value)],
        OnDelete = Action(foreign.DeleteAction),
        OnUpdate = Action(foreign.UpdateAction),
    };

    private static string? Action(DeleteUpdateAction action) => action switch
    {
        DeleteUpdateAction.Cascade => "CASCADE",
        DeleteUpdateAction.SetNull => "SET NULL",
        DeleteUpdateAction.SetDefault => "SET DEFAULT",
        _ => null,
    };

    /// <summary>A fragment's own text, as written in the file.</summary>
    private static string Text(TSqlFragment fragment)
    {
        var text = new StringBuilder();
        for (var i = fragment.FirstTokenIndex; i <= fragment.LastTokenIndex; i++)
        {
            text.Append(fragment.ScriptTokenStream[i].Text);
        }

        return text.ToString();
    }
}
