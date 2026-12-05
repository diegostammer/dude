using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Analysis;

/// <summary>Names of tables and views a T-SQL script reads that the database does not have.</summary>
public static partial class SqlInspections
{
    /// <summary>A table or view after FROM, JOIN or INSERT INTO that is neither in the database nor made by the script.</summary>
    public const string UnknownObject = "unknown-object";

    private static readonly HashSet<string> SystemSchemas = new(["sys", "INFORMATION_SCHEMA"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The unknown objects of a T-SQL script: one- and two-part names read after FROM, JOIN and INSERT INTO that no
    /// schema of <paramref name="database"/> has, skipping temporary tables, table variables, table functions, system
    /// schemas, common table expressions and the objects (and schemas) the script creates itself.
    /// </summary>
    private static void InspectObjects(string script, SqlDialect dialect, DbObject database, List<SqlInspection> found)
    {
        var schemas = database.ChildrenOf(ObjectKind.Schema).ToList();
        if (schemas.Count == 0)
        {
            return;
        }

        var all = SqlLexer.Significant(script, dialect);
        var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var k = 0; k + 1 < all.Count; k++)
        {
            // CREATE [OR ALTER] TABLE|VIEW|SCHEMA|… name, SELECT … INTO name, and WITH name … AS (
            var name = all[k].Is("create") ? k + (all[k + 1].Is("or") ? 4 : 2) : (all[k].Is("into") && k > 0 && !all[k - 1].Is("insert") && !all[k - 1].Is("merge")) || all[k].Is("with") ? k + 1 : -1;
            while (name > 0 && name + 2 < all.Count && all[name + 1].IsSymbol("."))
            {
                name += 2;
            }

            if (name > 0 && name < all.Count)
            {
                made.Add(dialect.Unquote(all[name].Text));
            }

            if (all[k].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier && all[k + 1].Is("as") && k + 2 < all.Count && all[k + 2].IsSymbol("("))
            {
                made.Add(dialect.Unquote(all[k].Text));
            }
        }

        foreach (var statement in ScriptSplitter.Split(script, dialect).Where(s => !s.IsClientCommand))
        {
            var tokens = SqlLexer.Significant(statement.Text, dialect);
            var subqueries = new Stack<bool>();
            for (var k = 0; k + 1 < tokens.Count; k++)
            {
                if (tokens[k].IsSymbol("("))
                {
                    subqueries.Push(tokens[k + 1].Is("select") || tokens[k + 1].Is("with"));
                    continue;
                }

                if (tokens[k].IsSymbol(")"))
                {
                    subqueries.TryPop(out _);
                    continue;
                }

                var inserts = tokens[k].Is("into") && k > 0 && tokens[k - 1].Is("insert");
                var reads = tokens[k].Is("from") || tokens[k].Is("join") || inserts;
                if (!reads || (subqueries.Count > 0 && !subqueries.Peek()))
                {
                    continue; // TRIM(' ' FROM x) and the like
                }

                var first = k + 1;
                var last = first;
                while (last + 2 < tokens.Count && tokens[last + 1].IsSymbol(".") && tokens[last + 2].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
                {
                    last += 2;
                }

                var parts = Enumerable.Range(0, (last - first) / 2 + 1).Select(p => tokens[first + p * 2]).ToList();
                if (parts.Any(p => p.Kind is not (TokenKind.Identifier or TokenKind.QuotedIdentifier)) || parts.Count > 2 || parts[0].Text.StartsWith('#')
                    || (last + 1 < tokens.Count && ((tokens[last + 1].IsSymbol("(") && !inserts) || tokens[last + 1].IsSymbol("."))))
                {
                    continue;
                }

                var names = parts.Select(p => dialect.Unquote(p.Text)).ToList();
                if (made.Contains(names[^1]) || (names.Count == 2 && (SystemSchemas.Contains(names[0]) || made.Contains(names[0]))))
                {
                    continue;
                }

                var scope = names.Count == 2 ? schemas.Where(s => s.Name.Equals(names[0], StringComparison.OrdinalIgnoreCase)) : schemas;
                if (!scope.SelectMany(s => s.Children).Any(o => o.Name.Equals(names[^1], StringComparison.OrdinalIgnoreCase)))
                {
                    var start = statement.Start + parts[0].Start;
                    found.Add(new SqlInspection(UnknownObject, start, statement.Start + parts[^1].End - start, statement.Text[parts[0].Start..parts[^1].End], null));
                }
            }
        }
    }
}
