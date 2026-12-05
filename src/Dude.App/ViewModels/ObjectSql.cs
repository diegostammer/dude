using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.ViewModels;

/// <summary>
/// SQL the explorer runs on objects (rename, drop, comment, truncate, call), in PostgreSQL's syntax or, for the MySQL
/// dialect, in MySQL's and MariaDB's (RENAME TABLE, DROP INDEX … ON, ALTER TABLE … COMMENT, routines without argument lists).
/// </summary>
public static partial class ObjectSql
{
    /// <summary>The dialect is MySQL's (MySQL, MariaDB and the servers that speak their protocol).</summary>
    public static bool IsMySql(SqlDialect? dialect) => dialect?.Name == "MySQL";

    /// <summary>The SQL keyword of an object kind in DDL, or null when the explorer does not change that kind.</summary>
    public static string? Keyword(ObjectKind kind) => kind switch
    {
        ObjectKind.Table => "TABLE",
        ObjectKind.View => "VIEW",
        ObjectKind.MaterializedView => "MATERIALIZED VIEW",
        ObjectKind.ForeignTable => "FOREIGN TABLE",
        ObjectKind.Sequence => "SEQUENCE",
        ObjectKind.Schema => "SCHEMA",
        ObjectKind.Function => "FUNCTION",
        ObjectKind.Procedure => "PROCEDURE",
        ObjectKind.Aggregate => "AGGREGATE",
        ObjectKind.Type => "TYPE",
        ObjectKind.Domain => "DOMAIN",
        ObjectKind.Index => "INDEX",
        ObjectKind.Extension => "EXTENSION",
        ObjectKind.Role => "ROLE",
        ObjectKind.Column => "COLUMN",
        ObjectKind.Trigger => "TRIGGER",
        ObjectKind.PrimaryKey or ObjectKind.UniqueKey or ObjectKind.ForeignKey or ObjectKind.CheckConstraint or ObjectKind.ExclusionConstraint => "CONSTRAINT",
        _ => null,
    };

    /// <summary>The object's name as SQL refers to it: schema-qualified, with the argument list of a routine.</summary>
    public static string Name(DbObject target, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(dialect);
        var name = target.Kind is ObjectKind.Schema or ObjectKind.Extension or ObjectKind.Role or ObjectKind.Database
            ? dialect.QuoteIfNeeded(target.Name)
            : dialect.Qualify([target.Ancestor(ObjectKind.Schema)?.Name, target.Name]);
        return target.Routine is { } routine && !IsMySql(dialect) && !IsSqlServer(dialect) ? $"{name}({routine.Arguments})" : name;
    }

    /// <summary>The table a column, key or trigger belongs to.</summary>
    private static string Owner(DbObject target, SqlDialect dialect) => Name(target.Parent!, dialect);

    public static bool CanRename(DbObject target, SqlDialect? dialect = null) =>
        IsSqlServer(dialect) ? SqlServerRenames(target) : IsMySql(dialect) ? MySqlRenames(target) : Keyword(target.Kind) is not null && target.Kind is not ObjectKind.Extension;

    public static bool CanDrop(DbObject target, SqlDialect? dialect = null) =>
        IsSqlServer(dialect) ? SqlServerKeyword(target.Kind) is not null && target.Kind is not ObjectKind.Column : IsMySql(dialect) ? MySqlKeyword(target.Kind) is not null && target.Kind is not ObjectKind.Column : Keyword(target.Kind) is not null && target.Kind is not ObjectKind.Column;

    public static bool CanComment(DbObject target, SqlDialect? dialect = null) =>
        IsSqlServer(dialect) ? SqlServerKeyword(target.Kind) is not null && target.Kind is not ObjectKind.Role : IsMySql(dialect) ? target.Kind is ObjectKind.Table or ObjectKind.Column or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Job : Keyword(target.Kind) is not null;

    public static string Rename(DbObject target, string newName, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsSqlServer(dialect))
        {
            return SqlServerRename(target, newName, dialect);
        }

        if (IsMySql(dialect))
        {
            return MySqlRename(target, newName, dialect);
        }

        var to = dialect.QuoteIfNeeded(newName);
        return target.Kind switch
        {
            ObjectKind.Column => $"ALTER TABLE {Owner(target, dialect)} RENAME COLUMN {dialect.QuoteIfNeeded(target.Name)} TO {to};",
            ObjectKind.Trigger => $"ALTER TRIGGER {dialect.QuoteIfNeeded(target.Name)} ON {Owner(target, dialect)} RENAME TO {to};",
            _ when Keyword(target.Kind) == "CONSTRAINT" => $"ALTER TABLE {Owner(target, dialect)} RENAME CONSTRAINT {dialect.QuoteIfNeeded(target.Name)} TO {to};",
            _ => $"ALTER {Keyword(target.Kind)} {Name(target, dialect)} RENAME TO {to};",
        };
    }

    public static string Drop(DbObject target, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsSqlServer(dialect))
        {
            return SqlServerDrop(target, dialect);
        }

        if (IsMySql(dialect))
        {
            return MySqlDrop(target, dialect);
        }

        return target.Kind switch
        {
            ObjectKind.Trigger => $"DROP TRIGGER {dialect.QuoteIfNeeded(target.Name)} ON {Owner(target, dialect)};",
            _ when Keyword(target.Kind) == "CONSTRAINT" => $"ALTER TABLE {Owner(target, dialect)} DROP CONSTRAINT {dialect.QuoteIfNeeded(target.Name)};",
            _ => $"DROP {Keyword(target.Kind)} {Name(target, dialect)};",
        };
    }

    /// <summary>COMMENT ON the object; an empty text removes the comment.</summary>
    public static string Comment(DbObject target, string? text, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsSqlServer(dialect))
        {
            return SqlServerComment(target, text, dialect);
        }

        if (IsMySql(dialect))
        {
            return MySqlComment(target, text, dialect);
        }

        var value = string.IsNullOrEmpty(text) ? "NULL" : dialect.StringLiteral(text);
        return target.Kind switch
        {
            ObjectKind.Column => $"COMMENT ON COLUMN {Owner(target, dialect)}.{dialect.QuoteIfNeeded(target.Name)} IS {value};",
            ObjectKind.Trigger => $"COMMENT ON TRIGGER {dialect.QuoteIfNeeded(target.Name)} ON {Owner(target, dialect)} IS {value};",
            _ when Keyword(target.Kind) == "CONSTRAINT" => $"COMMENT ON CONSTRAINT {dialect.QuoteIfNeeded(target.Name)} ON {Owner(target, dialect)} IS {value};",
            _ => $"COMMENT ON {Keyword(target.Kind)} {Name(target, dialect)} IS {value};",
        };
    }

    /// <summary>TRUNCATE (fast, resets nothing else) or DELETE (row by row, runs delete triggers).</summary>
    public static string Empty(DbObject table, bool truncate, SqlDialect dialect) =>
        truncate ? $"TRUNCATE TABLE {Name(table, dialect)};" : $"DELETE FROM {Name(table, dialect)};";

    /// <summary>A statement that runs a function (SELECT) or procedure (CALL) with the given arguments.</summary>
    public static string Call(DbObject routine, string arguments, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var name = dialect.Qualify([routine.Ancestor(ObjectKind.Schema)?.Name, routine.Name]);
        if (IsSqlServer(dialect))
        {
            return SqlServerCall(routine, name, arguments);
        }

        return routine.Kind == ObjectKind.Procedure ? $"CALL {name}({arguments});"
            : IsMySql(dialect) ? $"SELECT {name}({arguments});" : $"SELECT * FROM {name}({arguments});";
    }

    /// <summary>Runs one statement and returns the rows of its first result; a server error becomes an exception.</summary>
    public static async Task<List<object?[]>> QueryAsync(IDbSession session, string sql, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = new List<object?[]>();
        await foreach (var e in session.ExecuteAsync(sql, new ExecutionOptions { SavepointOnError = false }, cancellationToken).ConfigureAwait(true))
        {
            switch (e)
            {
                case RowsChunk { ResultIndex: 0 } chunk:
                    rows.AddRange(chunk.Rows);
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return rows;
    }
}
