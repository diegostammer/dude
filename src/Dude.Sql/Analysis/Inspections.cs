using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Analysis;

/// <summary>A problem found in a script: what it is (<see cref="Id"/>), where, the object concerned and a replacement that fixes it.</summary>
public sealed record SqlInspection(string Id, int Start, int Length, string Subject, string? Fix)
{
    /// <summary>More about the problem: the release that has a function, the argument counts ("2-3|4"), …</summary>
    public string? Detail { get; init; }
}

/// <summary>Checks a script against the database's metadata for mistakes the server would reject.</summary>
public static partial class SqlInspections
{
    /// <summary>SELECT of a procedure: PostgreSQL calls procedures only with CALL.</summary>
    public const string SelectProcedure = "select-procedure";

    public static IReadOnlyList<SqlInspection> Inspect(string script, SqlDialect dialect, DbObject? database)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(dialect);
        var found = new List<SqlInspection>();
        var procedures = database?.Descendants().Where(o => o.Kind == ObjectKind.Procedure).ToList() ?? [];
        foreach (var statement in ScriptSplitter.Split(script, dialect).Where(s => !s.IsClientCommand))
        {
            if (dialect.OptionalTerminators)
            {
                InspectTSql(script[statement.Start..statement.End], statement.Start, dialect, found);
                continue;
            }

            var tokens = SqlLexer.Significant(statement.Text, dialect);
            if (dialect.ExecutableComments)
            {
                InspectMySql(statement, tokens, dialect, found);
            }

            if (procedures.Count == 0 || tokens.Count < 4 || !tokens[0].Is("select"))
            {
                continue;
            }

            // SELECT [* FROM] name[.name] ( … )
            var index = tokens.Count > 3 && tokens[1].IsSymbol("*") && tokens[2].Is("from") ? 3 : 1;
            var nameStart = index;
            var parts = new List<string> { dialect.Unquote(tokens[index].Text) };
            while (index + 2 < tokens.Count && tokens[index + 1].IsSymbol("."))
            {
                parts.Add(dialect.Unquote(tokens[index + 2].Text));
                index += 2;
            }

            if (index + 1 >= tokens.Count || !tokens[index + 1].IsSymbol("(") || CloseOf(tokens, index + 1) is not { } close)
            {
                continue;
            }

            var schema = parts.Count > 1 ? parts[^2] : null;
            if (procedures.FirstOrDefault(p => string.Equals(p.Name, parts[^1], StringComparison.OrdinalIgnoreCase)
                && (schema is null || string.Equals(p.Ancestor(ObjectKind.Schema)?.Name, schema, StringComparison.OrdinalIgnoreCase))) is not { } procedure)
            {
                continue;
            }

            var call = statement.Text[tokens[nameStart].Start..tokens[close].End];
            found.Add(new SqlInspection(SelectProcedure, statement.Start, statement.Text.Length, procedure.Name, "CALL " + call));
        }

        if (dialect.OptionalTerminators && database is not null)
        {
            InspectObjects(script, dialect, database, found);
        }

        return found;
    }

    /// <summary>The index of the parenthesis closing the one at <paramref name="open"/>, or null.</summary>
    private static int? CloseOf(IReadOnlyList<Token> tokens, int open)
    {
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            depth += tokens[i].IsSymbol("(") ? 1 : tokens[i].IsSymbol(")") ? -1 : 0;
            if (depth == 0)
            {
                return i;
            }
        }

        return null;
    }
}
