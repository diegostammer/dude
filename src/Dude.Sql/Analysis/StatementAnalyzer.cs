using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Analysis;

/// <summary>What a statement does, as far as guards and transactions care.</summary>
public enum StatementKind
{
    Empty,

    /// <summary>Reads only: SELECT, VALUES, TABLE, SHOW, EXPLAIN (without ANALYZE).</summary>
    Query,

    /// <summary>Changes rows: INSERT, UPDATE, DELETE, MERGE, COPY … FROM, SELECT … INTO.</summary>
    DataChange,

    /// <summary>Changes structure or permissions: CREATE, ALTER, DROP, TRUNCATE, GRANT, REVOKE, COMMENT, …</summary>
    Structure,

    /// <summary>BEGIN, COMMIT, ROLLBACK, SAVEPOINT, …</summary>
    Transaction,

    /// <summary>Anything else: SET, CALL, DO, VACUUM, LOCK, …</summary>
    Other,
}

/// <summary>Why a statement deserves a confirmation.</summary>
public enum Danger
{
    /// <summary>UPDATE or DELETE without WHERE.</summary>
    NoWhere,

    /// <summary>UPDATE or DELETE whose WHERE is always true (WHERE TRUE, 1=1, x = x).</summary>
    AlwaysTrueWhere,

    /// <summary>DROP of a database object.</summary>
    Drop,

    /// <summary>TRUNCATE.</summary>
    Truncate,

    /// <summary>ALTER … DROP (a column, constraint, …).</summary>
    AlterDrop,

    /// <summary>ALTER DATABASE: changes a whole database (its state, recovery, files, users' access).</summary>
    AlterDatabase,

    /// <summary>SHUTDOWN: stops the server.</summary>
    Shutdown,

    /// <summary>KILL: ends another session (and rolls its work back).</summary>
    Kill,
}

/// <summary>The result of analyzing one statement.</summary>
public sealed record StatementInfo(StatementKind Kind, string? Verb)
{
    public IReadOnlyList<Danger> Dangers { get; init; } = [];

    /// <summary>The main table an UPDATE/DELETE/INSERT/TRUNCATE/DROP TABLE targets, as written.</summary>
    public string? Target { get; init; }

    public bool Modifies => Kind is StatementKind.DataChange or StatementKind.Structure;

    public bool IsDangerous => Dangers.Count > 0;
}

/// <summary>
/// Classifies statements and finds dangerous ones (for safe mode and production protection). In dialects whose
/// statements need no terminators (SQL Server) a batch is analyzed statement by statement: it changes what its most
/// consequential statement changes, and carries the dangers of all of them.
/// </summary>
public static class StatementAnalyzer
{
    /// <summary>T-SQL statements that only steer a batch (variables, control flow, cursors, messages).</summary>
    private static readonly HashSet<string> Steering = new(StringComparer.OrdinalIgnoreCase)
    {
        "set", "declare", "print", "if", "else", "while", "begin", "end", "return", "break", "continue", "goto", "open", "fetch", "close",
        "deallocate", "raiserror", "throw", "waitfor", "use",
    };

    private static readonly HashSet<string> QueryVerbs = new(StringComparer.OrdinalIgnoreCase) { "select", "values", "table", "show", "explain", "describe", "desc" };
    private static readonly HashSet<string> DataVerbs = new(StringComparer.OrdinalIgnoreCase) { "insert", "update", "delete", "merge", "copy", "upsert", "replace", "load" };
    private static readonly HashSet<string> StructureVerbs = new(StringComparer.OrdinalIgnoreCase) { "create", "alter", "drop", "truncate", "grant", "revoke", "comment", "rename", "reindex", "cluster", "refresh", "security", "import", "reassign" };
    private static readonly HashSet<string> TransactionVerbs = new(StringComparer.OrdinalIgnoreCase) { "begin", "start", "commit", "end", "rollback", "abort", "savepoint", "release", "xa" };

    public static StatementInfo Analyze(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        var statements = dialect.OptionalTerminators ? TSqlStatements.Split(sql, dialect) : [];
        return statements.Count > 1 ? Combine([.. statements.Select(s => AnalyzeOne(s.Text, dialect))]) : AnalyzeOne(sql, dialect);
    }

    /// <summary>
    /// A batch's analysis from its statements': the kind and verb of the most consequential one (structure, then data
    /// changes, other actions, transaction control, queries, and last the steering statements), every danger, and the
    /// target of the first dangerous statement.
    /// </summary>
    private static StatementInfo Combine(List<StatementInfo> infos)
    {
        static int Weight(StatementInfo info) => info.Kind switch
        {
            StatementKind.Structure => 6,
            StatementKind.DataChange => 5,
            StatementKind.Other when !Steering.Contains(info.Verb!) => 4,
            StatementKind.Transaction => 3,
            StatementKind.Query => 2,
            _ => 1,
        };

        var main = infos.OrderByDescending(Weight).First();
        var dangerous = infos.FirstOrDefault(i => i.IsDangerous);
        return main with
        {
            Dangers = [.. infos.SelectMany(i => i.Dangers).Distinct()],
            Target = dangerous?.Target ?? main.Target,
        };
    }

    private static StatementInfo AnalyzeOne(string sql, SqlDialect dialect)
    {
        // Leading parentheses ("(SELECT 1)") do not change what a statement does.
        var tokens = SqlLexer.Significant(sql, dialect).SkipWhile(t => t.IsSymbol("(")).ToList();
        if (tokens.Count == 0)
        {
            return new StatementInfo(StatementKind.Empty, null);
        }

        var verb = tokens[0].Text.ToLowerInvariant();
        if (verb == "with")
        {
            // WITH … the main verb follows the CTE list; a data-modifying CTE makes the whole statement a change.
            var main = MainVerbAfterWith(tokens);
            if (main.Start == tokens[0].Start)
            {
                return new StatementInfo(StatementKind.Other, verb); // incomplete WITH (no main statement yet)
            }

            var changes = tokens.Any(t => t.Kind == TokenKind.Keyword && DataVerbs.Contains(t.Text));
            var info = Analyze(sql[main.Start..], dialect);
            return changes && info.Kind == StatementKind.Query ? info with { Kind = StatementKind.DataChange } : info;
        }

        var kind = verb switch
        {
            _ when dialect.OptionalTerminators && TSqlKind(tokens) is { } tsql => tsql,
            _ when QueryVerbs.Contains(verb) => IsExplainAnalyze(tokens) ? StatementKind.Other : SelectInto(tokens) ? StatementKind.DataChange : StatementKind.Query,
            _ when DataVerbs.Contains(verb) => verb == "copy" && !tokens.Any(t => t.Is("from")) ? StatementKind.Query : StatementKind.DataChange,
            _ when StructureVerbs.Contains(verb) => StatementKind.Structure,
            _ when IsCompoundBlock(tokens) || IsStartOfOther(tokens) => StatementKind.Other,
            _ when TransactionVerbs.Contains(verb) || (verb == "prepare" && tokens.Count > 1 && tokens[1].Is("transaction")) => StatementKind.Transaction,
            _ => StatementKind.Other,
        };

        var dangers = new List<Danger>();
        string? target = null;
        switch (verb)
        {
            case "update" or "delete":
                target = verb == "delete" ? TargetOf(tokens, "from") ?? (dialect.OptionalTerminators ? TargetOf(tokens, "delete") : null) : TargetOf(tokens, "update");
                var where = TopLevelIndex(tokens, "where");
                if (where < 0)
                {
                    dangers.Add(Danger.NoWhere);
                }
                else if (!(where + 2 < tokens.Count && tokens[where + 1].Is("current") && tokens[where + 2].Is("of")) && AlwaysTrue(tokens, where + 1))
                {
                    dangers.Add(Danger.AlwaysTrueWhere);
                }

                break;
            case "drop":
                dangers.Add(Danger.Drop);
                var table = tokens.Count > 2 && tokens[1].Is("temporary") ? 2 : 1; // MySQL: DROP TEMPORARY TABLE
                target = tokens.Count > table + 1 && tokens[table].Is("table") ? Name(tokens, tokens[table + 1].Is("if") ? table + 3 : table + 1) : null;
                break;
            case "truncate":
                dangers.Add(Danger.Truncate);
                target = Name(tokens, tokens.Count > 1 && tokens[1].Is("table") ? 2 : 1);
                break;
            case "alter":
                if (tokens.Count > 2 && tokens[1].Is("database") && !tokens[2].Is("scoped"))
                {
                    dangers.Add(Danger.AlterDatabase);
                    target = tokens[2].Text;
                }
                else if (tokens.Skip(2).Any(t => t.Is("drop")))
                {
                    dangers.Add(Danger.AlterDrop);
                }

                break;
            case "shutdown":
                dangers.Add(Danger.Shutdown);
                break;
            case "kill":
                dangers.Add(Danger.Kill);
                target = tokens.Count > 1 ? tokens[1].Text : null;
                break;
            case "insert" or "merge" or "replace":
                target = TargetOf(tokens, "into");
                break;
        }

        return new StatementInfo(kind, verb) { Dangers = dangers, Target = target };
    }

    /// <summary>The index of <paramref name="word"/> outside parentheses (a subquery's WHERE is not the statement's), or -1.</summary>
    private static int TopLevelIndex(List<Token> tokens, string word)
    {
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            depth += tokens[i].IsSymbol("(") ? 1 : tokens[i].IsSymbol(")") ? -1 : 0;
            if (depth == 0 && tokens[i].Is(word))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// What a T-SQL statement does where its words differ from other dialects': BEGIN opens a block unless a transaction
    /// follows, END closes one, SAVE TRANSACTION is transaction control, BULK INSERT loads rows, EXEC runs a routine; null
    /// for the usual words.
    /// </summary>
    private static StatementKind? TSqlKind(List<Token> tokens)
    {
        var second = tokens.Count > 1 ? tokens[1] : default;
        return tokens[0].Text.ToLowerInvariant() switch
        {
            "begin" => second.Is("tran") || second.Is("transaction") || second.Is("distributed") ? StatementKind.Transaction : StatementKind.Other,
            "end" => StatementKind.Other,
            "save" => StatementKind.Transaction,
            "bulk" => StatementKind.DataChange,
            _ => null,
        };
    }

    private static Token MainVerbAfterWith(List<Token> tokens)
    {
        // Skip "name AS ( … )" groups at depth 0 until a verb appears outside parentheses.
        var depth = 0;
        foreach (var token in tokens.Skip(1))
        {
            if (token.IsSymbol("("))
            {
                depth++;
            }
            else if (token.IsSymbol(")"))
            {
                depth--;
            }
            else if (depth == 0 && token.Kind == TokenKind.Keyword && (QueryVerbs.Contains(token.Text) || DataVerbs.Contains(token.Text)))
            {
                return token;
            }
        }

        return tokens[0];
    }

    private static bool IsExplainAnalyze(List<Token> tokens) => tokens[0].Is("explain") && tokens.Take(6).Any(t => t.Is("analyze") || t.Is("analyse"));

    /// <summary>SELECT … INTO a table; MySQL's SELECT … INTO @variable only sets variables.</summary>
    private static bool SelectInto(List<Token> tokens)
    {
        var into = tokens.FindIndex(t => t.Is("into"));
        return tokens[0].Is("select") && into > 0 && !(into + 1 < tokens.Count && tokens[into + 1].Kind == TokenKind.ServerVariable);
    }

    /// <summary>MariaDB's BEGIN NOT ATOMIC … END: a compound statement, not a transaction.</summary>
    private static bool IsCompoundBlock(List<Token> tokens) => tokens.Count > 2 && tokens[0].Is("begin") && tokens[1].Is("not") && tokens[2].Is("atomic");

    /// <summary>START that does not start a transaction (MySQL's START REPLICA, START GROUP_REPLICATION).</summary>
    private static bool IsStartOfOther(List<Token> tokens) => tokens[0].Is("start") && tokens.Count > 1 && !tokens[1].Is("transaction");

    private static string? TargetOf(List<Token> tokens, string keyword)
    {
        var index = tokens.FindIndex(t => t.Is(keyword));
        if (index < 0)
        {
            return null;
        }

        var start = index + 1;
        if (start < tokens.Count && tokens[start].Is("only"))
        {
            start++;
        }

        if (start + 1 < tokens.Count && tokens[start].Is("top"))
        {
            // T-SQL: UPDATE TOP (10) t, DELETE TOP (10) FROM t.
            start += tokens[start + 1].IsSymbol("(") ? tokens.Skip(start).TakeWhile(t => !t.IsSymbol(")")).Count() + 1 : 2;
            if (start < tokens.Count && tokens[start].Is("percent"))
            {
                start++;
            }
        }

        return Name(tokens, start);
    }

    /// <summary>A possibly qualified name starting at <paramref name="index"/> ("a.b.c").</summary>
    private static string? Name(List<Token> tokens, int index)
    {
        if (index >= tokens.Count || !IsNamePart(tokens[index]))
        {
            return null;
        }

        var name = tokens[index].Text;
        while (index + 2 < tokens.Count && tokens[index + 1].IsSymbol(".") && IsNamePart(tokens[index + 2]))
        {
            name += "." + tokens[index + 2].Text;
            index += 2;
        }

        return name;
    }

    private static bool IsNamePart(Token token) => token.Kind == TokenKind.Identifier || token.Kind == TokenKind.QuotedIdentifier || token.Kind == TokenKind.Keyword;

    /// <summary>WHERE TRUE, WHERE 1=1, WHERE 'a'='a', WHERE x = x, WHERE NOT FALSE (the whole condition).</summary>
    private static bool AlwaysTrue(List<Token> tokens, int start)
    {
        var condition = tokens.Skip(start).TakeWhile(t => !t.IsSymbol(";") && !t.Is("returning")).ToList();
        if (condition.Count == 1)
        {
            return condition[0].Is("true") || (condition[0].Kind == TokenKind.Number && condition[0].Text != "0");
        }

        if (condition.Count == 2 && condition[0].Is("not"))
        {
            return condition[1].Is("false");
        }

        return condition.Count == 3 && condition[1].Text is "=" && string.Equals(condition[0].Text, condition[2].Text, StringComparison.OrdinalIgnoreCase) && condition[0].Kind == condition[2].Kind;
    }
}
