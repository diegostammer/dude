using System.Globalization;
using System.Text;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.PostgreSql;

/// <summary>DDL for objects PostgreSQL cannot script itself (tables, sequences, types, roles, …), built from the metadata tree.</summary>
public static class PostgresDdl
{
    private static PostgresDialect D => PostgresDialect.Instance;

    public static string Name(DbObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return D.Qualify(node.Ancestor(ObjectKind.Schema)?.Name, node.Name);
    }

    /// <summary>CREATE TABLE with columns, constraints, partitioning, options, then indexes, triggers and comments.</summary>
    public static string Table(DbObject table) => TableBody(table) + TableExtras(table);

    /// <summary>
    /// CREATE TABLE with columns, constraints (foreign keys only when <paramref name="foreignKeys"/>), partitioning, options
    /// and, when <paramref name="owner"/>, its owner.
    /// </summary>
    public static string TableBody(DbObject table, bool foreignKeys = true, bool owner = true)
    {
        ArgumentNullException.ThrowIfNull(table);
        var name = Name(table);
        var sql = new StringBuilder();
        var keyword = table.Subtype switch
        {
            "unlogged" => "CREATE UNLOGGED TABLE",
            "temporary" => "CREATE TEMPORARY TABLE",
            _ => table.Kind == ObjectKind.ForeignTable ? "CREATE FOREIGN TABLE" : "CREATE TABLE",
        };

        if (table.Properties.TryGetValue("partition_of", out var parent) && table.Properties.TryGetValue("partition_bound", out var bound))
        {
            var parentParts = parent.Split('.', 2);
            sql.Append(CultureInfo.InvariantCulture, $"{keyword} {name} PARTITION OF {D.Qualify(parentParts[0], parentParts[^1])}\n    {bound}");
        }
        else
        {
            sql.Append(CultureInfo.InvariantCulture, $"{keyword} {name} (\n");
            var lines = new List<string>();
            foreach (var column in table.ChildrenOf(ObjectKind.Column))
            {
                lines.Add("    " + ColumnDefinition(column));
            }

            foreach (var constraint in table.Children.Where(c => c.Kind is ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.CheckConstraint or ObjectKind.ExclusionConstraint
                || (foreignKeys && c.Kind == ObjectKind.ForeignKey)))
            {
                lines.Add($"    CONSTRAINT {D.QuoteIfNeeded(constraint.Name)} {Constraint(constraint)}");
            }

            sql.Append(string.Join(",\n", lines)).Append("\n)");
            if (table.Properties.TryGetValue("partition_key", out var key))
            {
                sql.Append(CultureInfo.InvariantCulture, $"\nPARTITION BY {key}");
            }
        }

        if (table.Properties.TryGetValue("options", out var options))
        {
            sql.Append(CultureInfo.InvariantCulture, $"\nWITH ({options})");
        }

        if (table.Properties.TryGetValue("tablespace", out var tablespace))
        {
            sql.Append(CultureInfo.InvariantCulture, $"\nTABLESPACE {D.QuoteIfNeeded(tablespace)}");
        }

        sql.Append(";\n");
        if (owner && table.Owner is { } tableOwner)
        {
            sql.Append(CultureInfo.InvariantCulture, $"\nALTER TABLE {name} OWNER TO {D.QuoteIfNeeded(tableOwner)};\n");
        }

        return sql.ToString();
    }

    /// <summary>What follows a table's CREATE: its indexes (other than those of constraints), triggers and comments.</summary>
    public static string TableExtras(DbObject table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var sql = new StringBuilder();
        foreach (var index in table.ChildrenOf(ObjectKind.Index).Where(i => !IsConstraintIndex(table, i)))
        {
            sql.Append(CultureInfo.InvariantCulture, $"\n{index.Source};\n");
        }

        foreach (var trigger in table.ChildrenOf(ObjectKind.Trigger))
        {
            sql.Append(CultureInfo.InvariantCulture, $"\n{trigger.Source};\n");
        }

        AppendComments(sql, table, Name(table));
        return sql.ToString();
    }

    /// <summary>The body of a constraint: the server's definition, or one built from the key's columns.</summary>
    public static string Constraint(DbObject constraint)
    {
        ArgumentNullException.ThrowIfNull(constraint);
        return constraint.Source ?? ConstraintBody(constraint);
    }

    public static string ColumnDefinition(DbObject column)
    {
        ArgumentNullException.ThrowIfNull(column);
        var details = column.Column ?? throw new ArgumentException("Not a column.", nameof(column));
        var text = new StringBuilder($"{D.QuoteIfNeeded(column.Name)} {details.DataType}");
        if (details.Collation is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $" COLLATE {D.Quote(details.Collation)}");
        }

        if (details.IsIdentity)
        {
            text.Append(column.Properties.GetValueOrDefault("identity") == "always" ? " GENERATED ALWAYS AS IDENTITY" : " GENERATED BY DEFAULT AS IDENTITY");
        }
        else if (details.GeneratedExpression is not null)
        {
            // PostgreSQL 18 adds virtual generated columns (computed when read); stored ones are the default before it.
            var kind = column.Properties.GetValueOrDefault("generated") == "virtual" ? "VIRTUAL" : "STORED";
            text.Append(CultureInfo.InvariantCulture, $" GENERATED ALWAYS AS ({details.GeneratedExpression}) {kind}");
        }
        else if (details.Default is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $" DEFAULT {details.Default}");
        }

        if (!details.Nullable)
        {
            text.Append(" NOT NULL");
        }

        return text.ToString();
    }

    private static string ConstraintBody(DbObject constraint)
    {
        var key = constraint.Key!;
        var columns = D.ColumnList(key.Columns);
        return constraint.Kind switch
        {
            ObjectKind.PrimaryKey => $"PRIMARY KEY ({columns})",
            ObjectKind.UniqueKey => $"UNIQUE ({columns})",
            ObjectKind.ForeignKey => $"FOREIGN KEY ({columns}) REFERENCES {D.Qualify(key.ReferencedSchema, key.ReferencedTable)} ({D.ColumnList(key.ReferencedColumns)})"
                + (key.OnDelete is null ? string.Empty : $" ON DELETE {key.OnDelete}")
                + (key.OnUpdate is null ? string.Empty : $" ON UPDATE {key.OnUpdate}"),
            _ => key.Expression ?? string.Empty,
        };
    }

    /// <summary>Indexes created by a primary key, unique or exclusion constraint are scripted with the constraint.</summary>
    private static bool IsConstraintIndex(DbObject table, DbObject index) =>
        table.Children.Any(c => c.Name == index.Name && c.Kind is ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ExclusionConstraint);

    private static void AppendComments(StringBuilder sql, DbObject node, string name)
    {
        var objectType = node.Kind switch
        {
            ObjectKind.View => "VIEW",
            ObjectKind.MaterializedView => "MATERIALIZED VIEW",
            ObjectKind.ForeignTable => "FOREIGN TABLE",
            _ => "TABLE",
        };
        if (node.Comment is not null)
        {
            sql.Append(CultureInfo.InvariantCulture, $"\nCOMMENT ON {objectType} {name} IS {D.StringLiteral(node.Comment)};\n");
        }

        foreach (var column in node.ChildrenOf(ObjectKind.Column).Where(c => c.Comment is not null))
        {
            sql.Append(CultureInfo.InvariantCulture, $"COMMENT ON COLUMN {name}.{D.QuoteIfNeeded(column.Name)} IS {D.StringLiteral(column.Comment!)};\n");
        }
    }

    public static string View(DbObject view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var name = Name(view);
        var head = view.Kind == ObjectKind.MaterializedView ? $"CREATE MATERIALIZED VIEW {name} AS" : $"CREATE OR REPLACE VIEW {name} AS";
        var sql = new StringBuilder($"{head}\n{(view.Source ?? string.Empty).TrimEnd().TrimEnd(';')};\n");
        foreach (var index in view.ChildrenOf(ObjectKind.Index))
        {
            sql.Append(CultureInfo.InvariantCulture, $"\n{index.Source};\n");
        }

        AppendComments(sql, view, name);
        return sql.ToString();
    }

    public static string Schema(DbObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var sql = $"CREATE SCHEMA {D.QuoteIfNeeded(schema.Name)}" + (schema.Owner is null ? string.Empty : $" AUTHORIZATION {D.QuoteIfNeeded(schema.Owner)}") + ";\n";
        return schema.Comment is null ? sql : sql + $"COMMENT ON SCHEMA {D.QuoteIfNeeded(schema.Name)} IS {D.StringLiteral(schema.Comment)};\n";
    }

    public static string Type(DbObject type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var name = Name(type);
        if (type.Kind == ObjectKind.Domain)
        {
            var domain = new StringBuilder($"CREATE DOMAIN {name} AS {type.Properties.GetValueOrDefault("base_type")}");
            if (type.Properties.GetValueOrDefault("not_null") == "true")
            {
                domain.Append(" NOT NULL");
            }

            if (type.Properties.GetValueOrDefault("checks") is { Length: > 0 } checks)
            {
                domain.Append(' ').Append(checks);
            }

            return domain.Append(";\n").ToString();
        }

        return type.Subtype == "enum"
            ? $"CREATE TYPE {name} AS ENUM ({string.Join(", ", (type.Properties.GetValueOrDefault("labels") ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(D.StringLiteral))});\n"
            : $"-- {type.Subtype ?? "base"} type {name}: use the type's own definition script\n";
    }

    public static string Role(DbObject role)
    {
        ArgumentNullException.ThrowIfNull(role);
        string Flag(string key, string yes, string no) => role.Properties.GetValueOrDefault(key) == "true" ? yes : no;
        var sql = new StringBuilder($"CREATE ROLE {D.QuoteIfNeeded(role.Name)} WITH ");
        sql.Append(string.Join(' ', Flag("login", "LOGIN", "NOLOGIN"), Flag("superuser", "SUPERUSER", "NOSUPERUSER"), Flag("create_db", "CREATEDB", "NOCREATEDB"),
            Flag("create_role", "CREATEROLE", "NOCREATEROLE"), Flag("replication", "REPLICATION", "NOREPLICATION")));
        if (role.Properties.GetValueOrDefault("connection_limit") is { } limit && limit != "-1")
        {
            sql.Append(CultureInfo.InvariantCulture, $" CONNECTION LIMIT {limit}");
        }

        if (role.Properties.GetValueOrDefault("valid_until") is { } until)
        {
            sql.Append(CultureInfo.InvariantCulture, $" VALID UNTIL {D.StringLiteral(until)}");
        }

        sql.Append(";\n");
        foreach (var group in (role.Properties.GetValueOrDefault("member_of") ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            sql.Append(CultureInfo.InvariantCulture, $"GRANT {D.QuoteIfNeeded(group)} TO {D.QuoteIfNeeded(role.Name)};\n");
        }

        return sql.ToString();
    }
}
