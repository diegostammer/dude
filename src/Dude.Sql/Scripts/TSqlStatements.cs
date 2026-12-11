using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Scripts;

/// <summary>
/// The statements of a Transact-SQL batch. T-SQL needs no terminators ("SELECT 1 SELECT 2" is two statements), so a
/// statement ends at a semicolon or where a word that starts a statement stands at its top level: SELECT after a
/// finished query, SET after DECLARE, IF, ELSE, WHILE, BEGIN and END of blocks, and so on, but not SELECT inside INSERT …
/// SELECT, SET inside UPDATE, DELETE in ON DELETE CASCADE, ALTER COLUMN inside ALTER TABLE, nor the words of a CASE.
/// CREATE PROCEDURE, FUNCTION, TRIGGER and VIEW (and their ALTER) take the rest of the batch, MERGE runs to its semicolon.
/// </summary>
public static class TSqlStatements
{
    /// <summary>Words that may start a statement.</summary>
    private static readonly HashSet<string> Starters = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "insert", "update", "delete", "merge", "with", "create", "alter", "drop", "truncate", "declare", "set", "if", "else",
        "while", "begin", "end", "print", "exec", "execute", "return", "break", "continue", "goto", "waitfor", "use", "grant", "revoke",
        "deny", "backup", "restore", "dbcc", "kill", "shutdown", "checkpoint", "reconfigure", "open", "fetch", "close", "deallocate",
        "commit", "rollback", "save", "raiserror", "throw", "bulk", "revert", "enable", "disable", "receive", "send", "readtext",
        "writetext", "updatetext",
    };

    /// <summary>Words naming the kind of object an ALTER or DROP statement works on (ALTER COLUMN and DROP CONSTRAINT are parts of ALTER TABLE).</summary>
    private static readonly HashSet<string> ObjectTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "table", "view", "proc", "procedure", "function", "trigger", "index", "schema", "type", "sequence", "synonym", "database", "user",
        "role", "login", "default", "rule", "assembly", "statistics", "certificate", "credential", "endpoint", "queue", "service",
        "contract", "route", "partition", "fulltext", "external", "event", "availability", "server", "master", "symmetric",
        "asymmetric", "application", "resource", "workload", "xml", "security", "audit", "message", "aggregate", "authorization",
        "search", "broker", "signature", "counter", "cryptographic",
    };

    /// <summary>Words before the IF of DROP … IF EXISTS.</summary>
    private static readonly HashSet<string> IfTargets = new(ObjectTypes.Concat(["column", "constraint"]), StringComparer.OrdinalIgnoreCase);

    /// <summary>Objects whose CREATE (or ALTER) must be first in its batch and runs to its end.</summary>
    private static readonly HashSet<string> BatchObjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "proc", "procedure", "function", "trigger", "view", "default", "rule",
    };

    /// <summary>The statements of <paramref name="batch"/>, with offsets into it.</summary>
    public static IReadOnlyList<ScriptStatement> Split(string batch, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(dialect);
        var significant = SqlLexer.Tokenize(batch, dialect).Where(t => !t.IsTrivia && t.Kind != TokenKind.ClientCommand).ToList();
        var starts = Starts(significant);
        var statements = new List<ScriptStatement>();
        for (var i = 0; i < starts.Count; i++)
        {
            var first = significant[starts[i]];
            var last = significant[(i + 1 < starts.Count ? starts[i + 1] : significant.Count) - 1];
            statements.Add(new ScriptStatement(batch[first.Start..last.End], first.Start, last.End) { Line = ScriptSplitter.LineOf(batch, first.Start) });
        }

        return statements;
    }

    /// <summary>The statement of <paramref name="batch"/> at <paramref name="offset"/>: the one around it, else the one before, else the first; null for an empty batch.</summary>
    public static ScriptStatement? At(string batch, int offset, SqlDialect dialect)
    {
        var statements = Split(batch, dialect);
        return statements.FirstOrDefault(s => s.Contains(offset))
            ?? statements.LastOrDefault(s => s.End <= offset)
            ?? statements.FirstOrDefault();
    }

    /// <summary>Where statements start: indices into <paramref name="tokens"/> (significant tokens), the first always 0 when there are any.</summary>
    internal static List<int> Starts(IReadOnlyList<Token> tokens)
    {
        var starts = new List<int>();
        var state = new State();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (starts.Count == 0 || state.Ended || (state.Depth == 0 && state.Cases == 0 && StartsHere(tokens, i, state)))
            {
                starts.Add(i);
                state = new State { Verb = token.Text.ToLowerInvariant(), First = i };
                state.RestOfBatch = (state.Verb is "create" or "alter") && BatchObject(tokens, i);
            }

            state.Track(tokens, i);
        }

        return starts;
    }

    /// <summary>The statement must be the first of its batch: CREATE [OR ALTER] PROCEDURE, FUNCTION, TRIGGER, VIEW, DEFAULT, RULE or SCHEMA, or ALTER of the first four.</summary>
    public static bool MustStartBatch(IReadOnlyList<Token> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        return tokens.Count > 1 && (((tokens[0].Is("create") || tokens[0].Is("alter")) && BatchObject(tokens, 0)) || (tokens[0].Is("create") && tokens[1].Is("schema")));
    }

    /// <summary>CREATE [OR ALTER] PROCEDURE / FUNCTION / TRIGGER / VIEW / DEFAULT / RULE (or their ALTER) at <paramref name="i"/>.</summary>
    private static bool BatchObject(IReadOnlyList<Token> tokens, int i)
    {
        var at = i + 1 < tokens.Count && tokens[i + 1].Is("or") ? i + 3 : i + 1;
        return at < tokens.Count && BatchObjects.Contains(tokens[at].Text) && tokens[at].Kind == TokenKind.Keyword;
    }

    private sealed class State
    {
        public string Verb { get; init; } = string.Empty;

        public int First { get; init; }

        public int Depth { get; private set; }

        public int Cases { get; private set; }

        /// <summary>A semicolon ended the statement.</summary>
        public bool Ended { get; private set; }

        public bool RestOfBatch { get; set; }

        /// <summary>INSERT has its rows' source (VALUES, SELECT, EXEC, DEFAULT VALUES).</summary>
        public bool SourceSeen { get; private set; }

        /// <summary>The main statement of a WITH (select, insert, update, delete or merge), once reached.</summary>
        public string? Main { get; private set; }

        /// <summary>What the statement does: its main statement after WITH, else its first word.</summary>
        public string Effective => Main ?? Verb;

        /// <summary>UPDATE has its SET.</summary>
        public bool SetSeen { get; private set; }

        /// <summary>GRANT, DENY or REVOKE has reached its TO or FROM.</summary>
        public bool PrincipalSeen { get; private set; }

        public void Track(IReadOnlyList<Token> tokens, int i)
        {
            var token = tokens[i];
            if (token.IsSymbol("("))
            {
                Depth++;
                return;
            }

            if (token.IsSymbol(")"))
            {
                Depth = Math.Max(0, Depth - 1);
                return;
            }

            if (Depth > 0)
            {
                return;
            }

            if (token.IsSymbol(";"))
            {
                Ended = !RestOfBatch;
            }
            else if (token.Is("case"))
            {
                Cases++;
            }
            else if (token.Is("end") && Cases > 0)
            {
                Cases--;
            }
            else if (i > First)
            {
                if (Verb == "with" && Main is null && (token.Is("select") || token.Is("insert") || token.Is("update") || token.Is("delete") || token.Is("merge")))
                {
                    Main = token.Text.ToLowerInvariant();
                    return;
                }

                SourceSeen |= Effective == "insert" && (token.Is("values") || token.Is("select") || token.Is("exec") || token.Is("execute") || token.Is("default"));
                SetSeen |= Effective == "update" && token.Is("set");
                PrincipalSeen |= Verb is "grant" or "deny" or "revoke" && (token.Is("to") || token.Is("from"));
            }
        }
    }

    /// <summary>True when the word at <paramref name="i"/>, at the top level of the current statement, starts the next one.</summary>
    private static bool StartsHere(IReadOnlyList<Token> tokens, int i, State state)
    {
        var token = tokens[i];
        if (token.Kind != TokenKind.Keyword || !Starters.Contains(token.Text) || state.RestOfBatch || state.Effective == "merge")
        {
            return false;
        }

        var previous = tokens[i - 1];
        var next = i + 1 < tokens.Count ? tokens[i + 1] : default;
        var word = token.Text.ToLowerInvariant();
        var granting = state.Verb is "grant" or "deny" or "revoke" && !state.PrincipalSeen;
        var inWith = state.Verb == "with" && state.Main is null;
        var inDefinition = state.Verb is "create" or "alter" or "drop";
        var inserting = state.Effective == "insert" && !state.SourceSeen;
        if (word == "select")
        {
            return !(granting || inWith || inserting
                || previous.Is("union") || previous.Is("all") || previous.Is("except") || previous.Is("intersect") || previous.Is("as") || previous.Is("for"));
        }

        if (word == "insert")
        {
            return !(granting || inWith || previous.Is("bulk") || previous.Is("then") || previous.Is("for") || previous.Is("after") || previous.Is("of") || previous.IsSymbol(","));
        }

        if (word == "update" || word == "delete")
        {
            return !(granting || inWith || next.IsSymbol("(") || previous.Is("then") || previous.Is("for") || previous.Is("after")
                || previous.Is("of") || previous.IsSymbol(",") || (inDefinition && previous.Is("on")));
        }

        if (word == "merge")
        {
            return !(inWith || previous.Is("inner") || previous.Is("left") || previous.Is("right") || previous.Is("full") || previous.Is("outer") || previous.Is("cross"));
        }

        if (word == "with")
        {
            return (next.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier && i + 2 < tokens.Count && (tokens[i + 2].Is("as") || tokens[i + 2].IsSymbol("(")))
                || next.Is("xmlnamespaces");
        }

        if (word == "set")
        {
            return !((state.Effective == "update" && !state.SetSeen) || inDefinition || previous.Is("delete") || previous.Is("update"));
        }

        if (word == "exec" || word == "execute")
        {
            return !(granting || inserting || previous.Is("with") || previous.IsSymbol(","));
        }

        if (word == "alter" || word == "drop")
        {
            return !(granting || (state.Verb == "alter" && !ObjectTypes.Contains(next.Text ?? string.Empty)));
        }

        if (word == "if")
        {
            return !(inDefinition && IfTargets.Contains(previous.Text));
        }

        if (word == "fetch")
        {
            return !(previous.Is("rows") || previous.Is("row"));
        }

        if (word == "rollback")
        {
            return !previous.Is("with");
        }

        if (word == "enable" || word == "disable")
        {
            return next.Is("trigger") && !(inDefinition && previous.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier);
        }

        return !granting;
    }
}
