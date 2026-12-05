using System.Globalization;
using Dude.Sdk.Dialects;
using Dude.Sql.Completion;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Analysis;

/// <summary>
/// SQL Server's own inspections: Unicode text without the N prefix, ORDER BY where SQL Server rejects it, built-in
/// functions the server does not have or called with the wrong number of arguments, and CREATE statements that must
/// start their batch.
/// </summary>
public static partial class SqlInspections
{
    /// <summary>A string with characters outside ASCII but without N: SQL Server stores it in the database's code page and may lose them.</summary>
    public const string NationalText = "national-text";

    /// <summary>ORDER BY in a subquery, derived table, CTE or view without TOP, OFFSET or FOR XML / FOR JSON (SQL Server error 1033).</summary>
    public const string OrderByInSubquery = "order-by-subquery";

    /// <summary>A built-in function newer than the server (STRING_AGG on SQL Server 2016).</summary>
    public const string FunctionVersion = "function-version";

    /// <summary>A built-in function called with a number of arguments it does not take.</summary>
    public const string ArgumentCount = "argument-count";

    /// <summary>CREATE PROCEDURE, FUNCTION, TRIGGER, VIEW, DEFAULT, RULE or SCHEMA after other statements of its batch.</summary>
    public const string FirstInBatch = "first-in-batch";

    /// <summary>Built-in functions with a fixed number of arguments (minimum, maximum; -1: no maximum).</summary>
    private static readonly Dictionary<string, (int Min, int Max)> Arity = new(StringComparer.OrdinalIgnoreCase)
    {
        ["abs"] = (1, 1),
        ["ascii"] = (1, 1),
        ["char"] = (1, 1),
        ["charindex"] = (2, 3),
        ["choose"] = (2, -1),
        ["concat"] = (2, -1),
        ["concat_ws"] = (3, -1),
        ["datalength"] = (1, 1),
        ["dateadd"] = (3, 3),
        ["datediff"] = (3, 3),
        ["datediff_big"] = (3, 3),
        ["datefromparts"] = (3, 3),
        ["datename"] = (2, 2),
        ["datepart"] = (2, 2),
        ["day"] = (1, 1),
        ["db_name"] = (0, 1),
        ["difference"] = (2, 2),
        ["eomonth"] = (1, 2),
        ["format"] = (2, 3),
        ["getdate"] = (0, 0),
        ["getutcdate"] = (0, 0),
        ["iif"] = (3, 3),
        ["isnull"] = (2, 2),
        ["isnumeric"] = (1, 1),
        ["json_value"] = (2, 2),
        ["left"] = (2, 2),
        ["len"] = (1, 1),
        ["lower"] = (1, 1),
        ["ltrim"] = (1, 1),
        ["month"] = (1, 1),
        ["nchar"] = (1, 1),
        ["newid"] = (0, 0),
        ["nullif"] = (2, 2),
        ["object_id"] = (1, 2),
        ["patindex"] = (2, 2),
        ["power"] = (2, 2),
        ["quotename"] = (1, 2),
        ["replace"] = (3, 3),
        ["replicate"] = (2, 2),
        ["reverse"] = (1, 1),
        ["right"] = (2, 2),
        ["round"] = (2, 3),
        ["rtrim"] = (1, 1),
        ["scope_identity"] = (0, 0),
        ["sign"] = (1, 1),
        ["soundex"] = (1, 1),
        ["space"] = (1, 1),
        ["sqrt"] = (1, 1),
        ["square"] = (1, 1),
        ["string_split"] = (2, 3),
        ["stuff"] = (4, 4),
        ["substring"] = (3, 3),
        ["sysdatetime"] = (0, 0),
        ["translate"] = (3, 3),
        ["unicode"] = (1, 1),
        ["upper"] = (1, 1),
        ["year"] = (1, 1),
    };

    private static void InspectTSql(string batch, int offset, SqlDialect dialect, List<SqlInspection> found)
    {
        var tokens = SqlLexer.Significant(batch, dialect).Where(t => t.Kind != TokenKind.ClientCommand).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.String && token.Text[0] == '\'' && token.Text.Any(c => c > 127))
            {
                found.Add(new SqlInspection(NationalText, offset + token.Start, token.Length, token.Text, "N" + token.Text));
            }

            var call = token.Kind is TokenKind.Keyword or TokenKind.Identifier && i + 1 < tokens.Count && tokens[i + 1].IsSymbol("(") && !(i > 0 && tokens[i - 1].IsSymbol("."));
            if (call && TSqlLanguage.MissingFunctionSince(token.Text, dialect) is { } since)
            {
                found.Add(new SqlInspection(FunctionVersion, offset + token.Start, token.Length, token.Text.ToUpperInvariant(), null) { Detail = TSqlLanguage.ReleaseName(since) });
            }
            else if (call && Arity.TryGetValue(token.Text, out var arity) && Arguments(tokens, i + 1) is { } count && Accepts(token.Text, arity, count, dialect) is { } expected)
            {
                found.Add(new SqlInspection(ArgumentCount, offset + token.Start, token.Length, token.Text.ToUpperInvariant(), null)
                {
                    Detail = expected + "|" + count.ToString(CultureInfo.InvariantCulture),
                });
            }

            if (token.IsSymbol("(") && i + 1 < tokens.Count && tokens[i + 1].Is("select"))
            {
                InspectOrderBy(tokens, i + 1, offset, found);
            }
        }

        var statements = TSqlStatements.Split(batch, dialect);
        foreach (var statement in statements)
        {
            var words = SqlLexer.Significant(statement.Text, dialect).ToList();
            if (statement != statements[0] && TSqlStatements.MustStartBatch(words))
            {
                var head = statement.Text[..words[Math.Min(words.Count - 1, words[1].Is("or") ? 3 : 1)].End];
                found.Add(new SqlInspection(FirstInBatch, offset + statement.Start, head.Length, string.Join(' ', head.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant(), "GO\n" + head));
            }

            // A view's query: ORDER BY at its top level.
            if (words.Count > 2 && (words[0].Is("create") || words[0].Is("alter")) && words.Take(4).Any(w => w.Is("view")) && words.FindIndex(w => w.Is("as")) is var asIndex and > 0)
            {
                InspectOrderBy(words, asIndex + 1, offset + statement.Start, found);
            }
        }
    }

    /// <summary>
    /// The query starting at <paramref name="start"/> (inside parentheses, or a view's body to the end): an ORDER BY at its
    /// level without TOP, OFFSET or FOR XML / FOR JSON there.
    /// </summary>
    private static void InspectOrderBy(IReadOnlyList<Token> tokens, int start, int offset, List<SqlInspection> found)
    {
        var depth = 0;
        Token? order = null;
        var allowed = false;
        for (var i = start; i < tokens.Count && depth >= 0; i++)
        {
            var token = tokens[i];
            depth += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
            if (depth != 0)
            {
                continue;
            }

            allowed |= token.Is("top") || token.Is("offset") || (token.Is("for") && i + 1 < tokens.Count && (tokens[i + 1].Is("xml") || tokens[i + 1].Is("json")));
            if (token.Is("order") && i + 1 < tokens.Count && tokens[i + 1].Is("by"))
            {
                order ??= token;
            }
        }

        if (order is { } o && !allowed)
        {
            found.Add(new SqlInspection(OrderByInSubquery, offset + o.Start, o.Length, "ORDER BY", null));
        }
    }

    /// <summary>The number of arguments of the call whose "(" is at <paramref name="open"/>; null when it does not close.</summary>
    private static int? Arguments(IReadOnlyList<Token> tokens, int open)
    {
        var depth = 0;
        var count = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.IsSymbol("("))
            {
                depth++;
            }
            else if (token.IsSymbol(")") && --depth == 0)
            {
                return i == open + 1 ? 0 : count + 1;
            }
            else if (depth == 1 && token.IsSymbol(","))
            {
                count++;
            }
        }

        return null;
    }

    /// <summary>The expected count ("2", "2-3", "2+") when <paramref name="count"/> arguments do not fit; null when they do.</summary>
    private static string? Accepts(string function, (int Min, int Max) arity, int count, SqlDialect dialect)
    {
        var version = (dialect as TSqlDialect)?.LanguageVersion ?? TSqlDialect.Latest;
        var (min, max) = function.ToLowerInvariant() switch
        {
            "substring" when version >= 17 => (2, 3), // SQL Server 2025: the length is optional
            "ltrim" or "rtrim" when version >= 16 => (1, 2), // SQL Server 2022: the characters to trim
            _ => arity,
        };
        if (count >= min && (max < 0 || count <= max))
        {
            return null;
        }

        return max < 0 ? min.ToString(CultureInfo.InvariantCulture) + "+"
            : min == max ? min.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{min}-{max}");
    }
}
