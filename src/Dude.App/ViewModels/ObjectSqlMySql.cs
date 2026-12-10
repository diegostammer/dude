using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>The explorer's object statements in MySQL's and MariaDB's syntax.</summary>
public static partial class ObjectSql
{
    /// <summary>The SQL keyword of a kind MySQL drops with DROP &lt;keyword&gt;, or null.</summary>
    public static string? MySqlKeyword(ObjectKind kind) => kind switch
    {
        ObjectKind.Table => "TABLE",
        ObjectKind.View => "VIEW",
        ObjectKind.Sequence => "SEQUENCE",
        ObjectKind.Schema => "DATABASE",
        ObjectKind.Function => "FUNCTION",
        ObjectKind.Procedure => "PROCEDURE",
        ObjectKind.Trigger => "TRIGGER",
        ObjectKind.Job => "EVENT",
        ObjectKind.Index => "INDEX",
        ObjectKind.Role => "USER",
        ObjectKind.Column => "COLUMN",
        ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint => "CONSTRAINT",
        _ => null,
    };

    /// <summary>MySQL renames tables, views and sequences (RENAME TABLE), columns, indexes and events; not databases, routines, triggers or keys.</summary>
    private static bool MySqlRenames(DbObject target) =>
        target.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Sequence or ObjectKind.Column or ObjectKind.Index or ObjectKind.Job;

    /// <summary>'user'@'host' of an account node.</summary>
    private static string Account(DbObject account, SqlDialect dialect) =>
        $"{dialect.StringLiteral(account.Properties.GetValueOrDefault("user") ?? account.Name)}@{dialect.StringLiteral(account.Properties.GetValueOrDefault("host") ?? "%")}";

    private static string MySqlRename(DbObject target, string newName, SqlDialect dialect)
    {
        var to = dialect.QuoteIfNeeded(newName);
        return target.Kind switch
        {
            ObjectKind.Column => throw new InvalidOperationException("A MySQL column is renamed with its whole definition."),
            ObjectKind.Index => $"ALTER TABLE {Owner(target, dialect)} RENAME INDEX {dialect.QuoteIfNeeded(target.Name)} TO {to};",
            ObjectKind.Job => $"ALTER EVENT {Name(target, dialect)} RENAME TO {dialect.Qualify([target.Ancestor(ObjectKind.Schema)?.Name, newName])};",
            _ => $"RENAME TABLE {Name(target, dialect)} TO {dialect.Qualify([target.Ancestor(ObjectKind.Schema)?.Name, newName])};",
        };
    }

    private static string MySqlDrop(DbObject target, SqlDialect dialect) => target.Kind switch
    {
        ObjectKind.Index => $"DROP INDEX {dialect.QuoteIfNeeded(target.Name)} ON {Owner(target, dialect)};",
        ObjectKind.PrimaryKey => $"ALTER TABLE {Owner(target, dialect)} DROP PRIMARY KEY;",
        ObjectKind.UniqueKey => $"ALTER TABLE {Owner(target, dialect)} DROP INDEX {dialect.QuoteIfNeeded(target.Name)};",
        ObjectKind.ForeignKey => $"ALTER TABLE {Owner(target, dialect)} DROP FOREIGN KEY {dialect.QuoteIfNeeded(target.Name)};",
        ObjectKind.CheckConstraint => $"ALTER TABLE {Owner(target, dialect)} DROP CONSTRAINT {dialect.QuoteIfNeeded(target.Name)};",
        ObjectKind.Role => $"DROP {(target.Subtype == "role" ? "ROLE" : "USER")} {Account(target, dialect)};",
        _ => $"DROP {MySqlKeyword(target.Kind)} {Name(target, dialect)};",
    };

    /// <summary>
    /// A comment on a table (ALTER TABLE … COMMENT), routine or event (ALTER … COMMENT). A column's comment is part of its
    /// definition: see <see cref="MySqlColumnChange"/>.
    /// </summary>
    private static string MySqlComment(DbObject target, string? text, SqlDialect dialect)
    {
        var value = dialect.StringLiteral(text ?? string.Empty);
        return target.Kind switch
        {
            ObjectKind.Table => $"ALTER TABLE {Name(target, dialect)} COMMENT = {value};",
            ObjectKind.Job => $"ALTER EVENT {Name(target, dialect)} COMMENT {value};",
            ObjectKind.Column => throw new InvalidOperationException("A MySQL column's comment is set with its whole definition."),
            _ => $"ALTER {MySqlKeyword(target.Kind)} {Name(target, dialect)} COMMENT {value};",
        };
    }

    /// <summary>
    /// A column's definition as the table's SHOW CREATE TABLE text has it (type, character set, default, generation and
    /// attributes, with its comment), or null when it is not there.
    /// </summary>
    private static string? ColumnDefinition(DbObject column, string tableDdl, SqlDialect dialect)
    {
        var quoted = dialect.Quote(column.Name);
        return tableDdl.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(quoted + " ", StringComparison.Ordinal)) is { } line
            ? line[(quoted.Length + 1)..].TrimEnd(',')
            : null;
    }

    /// <summary>
    /// A MySQL column renamed (ALTER TABLE … CHANGE COLUMN, which every version has) or given another comment (ALTER TABLE …
    /// MODIFY COLUMN), with the rest of its definition taken from the table's DDL; null when the definition is not found.
    /// </summary>
    public static string? MySqlColumnChange(DbObject column, string tableDdl, SqlDialect dialect, string? newName = null, string? comment = null)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(tableDdl);
        ArgumentNullException.ThrowIfNull(dialect);
        if (ColumnDefinition(column, tableDdl, dialect) is not { } definition)
        {
            return null;
        }

        var quoted = dialect.Quote(column.Name);
        if (newName is not null)
        {
            return $"ALTER TABLE {Owner(column, dialect)} CHANGE COLUMN {quoted} {dialect.Quote(newName)} {definition};";
        }

        var text = comment is { Length: > 0 } ? " COMMENT " + dialect.StringLiteral(comment) : string.Empty;
        return $"ALTER TABLE {Owner(column, dialect)} MODIFY COLUMN {quoted} {WithoutComment(definition)}{text};";
    }

    /// <summary>
    /// A column definition (or a line of DDL) without its COMMENT '…' clause, and without a table's COMMENT='…' option when
    /// <paramref name="equals"/> is "="; the comment may hold '' and backslash escapes.
    /// </summary>
    internal static string WithoutComment(string definition, string equals = "")
    {
        var result = new StringBuilder();
        var i = 0;
        while (i < definition.Length)
        {
            if (definition[i] == '\'')
            {
                var end = StringEnd(definition, i);
                result.Append(definition, i, end - i);
                i = end;
            }
            else if (string.CompareOrdinal(definition, i, " COMMENT '", 0, 10) == 0)
            {
                i = StringEnd(definition, i + 9);
            }
            else if (equals.Length > 0 && string.CompareOrdinal(definition, i, " COMMENT='", 0, 10) == 0)
            {
                i = StringEnd(definition, i + 9);
            }
            else
            {
                result.Append(definition[i++]);
            }
        }

        return result.ToString();
    }

    /// <summary>The index just past the quoted string that starts at <paramref name="start"/>.</summary>
    private static int StringEnd(string text, int start)
    {
        var i = start + 1;
        while (i < text.Length)
        {
            if (text[i] == '\\')
            {
                i += 2;
            }
            else if (text[i] == '\'')
            {
                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    i += 2;
                }
                else
                {
                    return i + 1;
                }
            }
            else
            {
                i++;
            }
        }

        return text.Length;
    }
}
