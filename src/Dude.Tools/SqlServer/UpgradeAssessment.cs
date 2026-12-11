using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Dude.Tools.SqlServer;

/// <summary>What kind of finding an assessment makes.</summary>
public enum AssessmentKind
{
    /// <summary>The object cannot exist on the target platform (a DacFx compatibility error).</summary>
    Incompatible,

    /// <summary>The object uses a feature that is deprecated (still works, will be removed).</summary>
    Deprecated,

    /// <summary>A database setting to review before or after moving.</summary>
    Setting,
}

/// <summary>A finding of an assessment: its kind, the object (or database) concerned, a code and the explanation.</summary>
public sealed record AssessmentIssue(AssessmentKind Kind, string Object, string Code, string Message);

/// <summary>
/// Assesses moving a database to a newer SQL Server or to Azure SQL: DacFx checks the database's model against the target
/// platform (objects it cannot hold), the code of every module is scanned for deprecated syntax, columns of the
/// deprecated text types are listed, and the compatibility level is compared with what the target offers.
/// </summary>
public static class UpgradeAssessment
{
    /// <summary>Assesses a database for a target platform.</summary>
    public static async Task<IReadOnlyList<AssessmentIssue>> AssessAsync(string connection, string database, SqlPlatform target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var at = DacTasks.WithDatabase(connection, database);
        var issues = new List<AssessmentIssue>();
        issues.AddRange(await Task.Run(() => Compatibility(at, target, cancellationToken), cancellationToken).ConfigureAwait(false));

        await using var sql = new SqlConnection(at);
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (var command = sql.CreateCommand())
        {
            command.CommandText = """
                SELECT QUOTENAME(OBJECT_SCHEMA_NAME(m.object_id)) + '.' + QUOTENAME(OBJECT_NAME(m.object_id)), m.definition
                FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
                WHERE o.is_ms_shipped = 0 AND m.definition IS NOT NULL ORDER BY 1
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                issues.AddRange(Deprecated(reader.GetString(0), reader.GetString(1)));
            }
        }

        await using (var command = sql.CreateCommand())
        {
            command.CommandText = """
                SELECT QUOTENAME(OBJECT_SCHEMA_NAME(c.object_id)) + '.' + QUOTENAME(OBJECT_NAME(c.object_id)) + '.' + QUOTENAME(c.name), t.name
                FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id JOIN sys.objects o ON o.object_id = c.object_id
                WHERE t.name IN ('text', 'ntext', 'image') AND o.is_ms_shipped = 0 AND o.type = 'U' ORDER BY 1
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var type = reader.GetString(1);
                issues.Add(new AssessmentIssue(AssessmentKind.Deprecated, reader.GetString(0), "TYPE-" + type.ToUpperInvariant(),
                    $"The {type} type is deprecated: use {(type == "image" ? "varbinary(max)" : type == "text" ? "varchar(max)" : "nvarchar(max)")}."));
            }
        }

        await using (var command = sql.CreateCommand())
        {
            command.CommandText = "SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()";
            var level = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
            issues.AddRange(Level(database, level, target));
        }

        return issues;
    }

    /// <summary>The compatibility errors DacFx finds in the database's model for the target platform.</summary>
    private static IEnumerable<AssessmentIssue> Compatibility(string connection, SqlPlatform target, CancellationToken cancellationToken)
    {
        using var model = TSqlModel.LoadFromDatabase(connection, new ModelExtractOptions(), cancellationToken);
        return [.. model.CheckVersionCompatibility(Enum.Parse<SqlServerVersion>(target.ModelVersion), cancellationToken)
            .Select(e => Incompatible(e.SourceName, e.Prefix, e.ErrorCode, e.Message))];
    }

    /// <summary>A DacFx compatibility error as a finding; DacFx does not promise the name of the source it was found in.</summary>
    internal static AssessmentIssue Incompatible(string? source, string prefix, int code, string message) =>
        new(AssessmentKind.Incompatible, source ?? string.Empty, prefix + code.ToString(CultureInfo.InvariantCulture), message);

    /// <summary>The newest compatibility level of each SQL Server version (the cloud platforms have 170).</summary>
    private static readonly Dictionary<string, int> Newest = new() { ["Sql130"] = 130, ["Sql140"] = 140, ["Sql150"] = 150, ["Sql160"] = 160 };

    /// <summary>The finding about the database's compatibility level for the target (none when it is the target's newest).</summary>
    public static IEnumerable<AssessmentIssue> Level(string database, int level, SqlPlatform target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var newest = Newest.TryGetValue(target.Provider, out var known) ? known : 170;
        if (level < 100)
        {
            yield return new AssessmentIssue(AssessmentKind.Setting, database, "LEVEL", $"Compatibility level {level} is not supported by the target: it becomes 100 at least. The newest level is {newest}.");
        }
        else if (level < newest)
        {
            yield return new AssessmentIssue(AssessmentKind.Setting, database, "LEVEL", $"Compatibility level {level} is kept after the move; raise it to {newest} to use the target's newest query processing.");
        }
    }

    /// <summary>The deprecated syntax in a module's code (or a parse error, which an upgrade would hit too).</summary>
    public static IReadOnlyList<AssessmentIssue> Deprecated(string module, string definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        using var reader = new StringReader(definition);
        var fragment = new TSql170Parser(true).Parse(reader, out var errors);
        if (errors.Count > 0)
        {
            return [.. errors.Select(e => new AssessmentIssue(AssessmentKind.Incompatible, module, "PARSE", $"Line {e.Line}: {e.Message}"))];
        }

        var finder = new DeprecatedFinder(module);
        fragment.Accept(finder);
        return finder.Issues;
    }

    /// <summary>Finds deprecated T-SQL constructs.</summary>
    private sealed class DeprecatedFinder(string module) : TSqlFragmentVisitor
    {
        private static readonly HashSet<string> Procedures = new(StringComparer.OrdinalIgnoreCase)
        {
            "sp_addlogin", "sp_droplogin", "sp_adduser", "sp_dropuser", "sp_grantdbaccess", "sp_revokedbaccess", "sp_addrole", "sp_droprole",
            "sp_addgroup", "sp_changegroup", "sp_dropgroup", "sp_password", "sp_defaultdb", "sp_defaultlanguage", "sp_change_users_login",
            "sp_dboption", "sp_attach_db", "sp_attach_single_file_db", "sp_bindrule", "sp_unbindrule", "sp_bindefault", "sp_unbindefault", "sp_depends",
        };

        private static readonly HashSet<string> Dbcc = new(StringComparer.OrdinalIgnoreCase) { "DBREINDEX", "INDEXDEFRAG", "SHOWCONTIG" };

        public List<AssessmentIssue> Issues { get; } = [];

        private void Add(TSqlFragment fragment, string code, string message) =>
            Issues.Add(new AssessmentIssue(AssessmentKind.Deprecated, module, code, $"Line {fragment.StartLine}: {message}"));

        public override void Visit(ExecutableProcedureReference node)
        {
            if (node.ProcedureReference.ProcedureReference?.Name.BaseIdentifier.Value is { } name && Procedures.Contains(name))
            {
                Add(node, "PROC", $"{name} is deprecated.");
            }
        }

        public override void Visit(DbccStatement node)
        {
            if (Dbcc.Contains(node.Command.ToString()))
            {
                Add(node, "DBCC", $"DBCC {node.Command.ToString().ToUpperInvariant()} is deprecated.");
            }
        }

        public override void Visit(SetRowCountStatement node) => Add(node, "ROWCOUNT", "SET ROWCOUNT with INSERT, UPDATE and DELETE is deprecated: use TOP.");

        public override void Visit(ReadTextStatement node) => Add(node, "TEXT", "READTEXT is deprecated: use SUBSTRING on varchar(max).");

        public override void Visit(WriteTextStatement node) => Add(node, "TEXT", "WRITETEXT is deprecated: use UPDATE on varchar(max).");

        public override void Visit(UpdateTextStatement node) => Add(node, "TEXT", "UPDATETEXT is deprecated: use UPDATE … .WRITE on varchar(max).");

        public override void Visit(SelectScalarExpression node)
        {
            if (node.ColumnName?.ValueExpression is StringLiteral)
            {
                Add(node, "ALIAS", "A string literal as a column alias ('name' = …) is deprecated: use AS [name].");
            }
        }

        public override void Visit(QuerySpecification node)
        {
            if (node.GroupByClause?.All == true)
            {
                Add(node, "GROUPBYALL", "GROUP BY ALL is deprecated.");
            }
        }

        public override void Visit(FunctionCall node)
        {
            if (string.Equals(node.FunctionName.Value, "TEXTPTR", StringComparison.OrdinalIgnoreCase))
            {
                Add(node, "TEXT", "TEXTPTR is deprecated.");
            }
        }
    }
}
