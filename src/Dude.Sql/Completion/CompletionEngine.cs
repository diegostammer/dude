using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Completion;

public enum CompletionKind
{
    Keyword,
    Database,
    Schema,
    Table,
    View,
    Column,
    Function,
    Type,
    Alias,
    JoinCondition,
    Snippet,
}

/// <summary>One suggestion: what the list shows, what is inserted, and how it ranks.</summary>
public sealed record CompletionItem(string Label, CompletionKind Kind)
{
    public string InsertText { get; init; } = string.Empty;

    /// <summary>Type, owner table or signature shown next to the label.</summary>
    public string? Detail { get; init; }

    /// <summary>Lower ranks first.</summary>
    public int Rank { get; init; }
}

/// <summary>What completion found around the caret.</summary>
public sealed record CompletionResult(IReadOnlyList<CompletionItem> Items, int ReplaceStart, int ReplaceLength);

/// <summary>A table (or view, CTE, subquery) the statement reads, with the alias it goes by.</summary>
internal sealed record TableReference(string? Schema, string Name, string? Alias, IReadOnlyList<string>? Columns = null)
{
    public string Reference => Alias ?? Name;

    /// <summary>SQL Server's database part (db.schema.table, db..table); null for the current database.</summary>
    public string? Database { get; init; }
}

/// <summary>
/// Context-aware completion from the metadata tree: keywords, schemas, tables, columns of the tables in scope
/// (through their aliases), functions, types, and join conditions from foreign keys. Tables created earlier in the same
/// script count too, before they are executed.
/// </summary>
public sealed class CompletionEngine(SqlDialect dialect)
{
    private static readonly string[] StatementStarts = ["SELECT", "INSERT INTO", "UPDATE", "DELETE FROM", "WITH", "CREATE", "ALTER", "DROP", "TRUNCATE", "EXPLAIN", "BEGIN", "COMMIT", "ROLLBACK", "GRANT", "REVOKE", "COMMENT ON", "VACUUM", "ANALYZE", "COPY", "SET", "SHOW", "CALL", "WAIT FOR LSN"];

    private static readonly string[] ExpressionKeywords = ["AND", "OR", "NOT", "IN", "IS", "NULL", "LIKE", "ILIKE", "BETWEEN", "EXISTS", "CASE", "WHEN", "THEN", "ELSE", "END", "AS", "DISTINCT", "TRUE", "FALSE"];

    private static readonly string[] ClauseKeywords = ["FROM", "WHERE", "GROUP BY", "HAVING", "ORDER BY", "LIMIT", "OFFSET", "JOIN", "LEFT JOIN", "INNER JOIN", "RIGHT JOIN", "FULL JOIN", "CROSS JOIN", "ON", "USING", "UNION", "UNION ALL", "EXCEPT", "INTERSECT", "RETURNING", "WINDOW", "FOR UPDATE"];

    private static readonly HashSet<string> RelationKeywords = new(StringComparer.OrdinalIgnoreCase) { "from", "join", "update", "into", "table", "truncate", "describe" };

    /// <summary>The databases of the server (SQL Server's three-part names reach their tables).</summary>
    private List<DbObject> _databases = [];

    public CompletionResult Complete(string script, int caret, DbObject? database, string? currentSchema = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        caret = Math.Clamp(caret, 0, script.Length);
        int start, end;
        if (_tSql)
        {
            // SQL Server: the statement around the caret inside its GO batch; USE switches the database the names come from.
            (start, end) = TSqlStatementAround(script, caret);
            database = UsedDatabase(script[..start], database);
            _databases = database?.Parent?.ChildrenOf(ObjectKind.Database).ToList() ?? [];
        }
        else
        {
            var statement = ScriptSplitter.StatementAt(script, caret, dialect);
            start = statement is not null && statement.Start <= caret ? statement.Start : caret;
            end = statement is not null && statement.Start <= caret ? Math.Max(statement.End, caret) : caret;
        }

        var text = script[start..end];
        var local = caret - start;
        var tokens = SqlLexer.Tokenize(text, dialect);

        // The word being typed (possibly quoted) and the qualifier before it ("alias." / "schema.table.").
        var prefixToken = tokens.LastOrDefault(t => t.Start < local && t.End >= local && t.Kind is TokenKind.Identifier or TokenKind.Keyword or TokenKind.QuotedIdentifier or TokenKind.ServerVariable);
        if (prefixToken.Kind == TokenKind.ServerVariable)
        {
            // @@[scope.]system_variable or @user_variable (those set elsewhere in the script); in SQL Server @@functions
            // and the batch's @variables.
            var typed = text[prefixToken.Start..local];
            var variables = typed.StartsWith("@@", StringComparison.Ordinal)
                ? _tSql ? [.. TSqlLanguage.SystemFunctions.Select(f => new CompletionItem(f, CompletionKind.Function) { InsertText = f, Detail = "system function", Rank = 0 })] : SystemVariables(typed)
                : _tSql && BatchBounds(script, caret) is var (batchStart, batchEnd)
                    ? UserVariables(script[batchStart..batchEnd], start + prefixToken.Start - batchStart)
                    : UserVariables(script, prefixToken.Start + start);
            return new CompletionResult(Filter(variables, typed), start + prefixToken.Start, caret - start - prefixToken.Start);
        }

        var prefix = prefixToken.Text is null ? string.Empty : text[prefixToken.Start..local];
        var replaceStart = prefixToken.Text is null ? caret : start + prefixToken.Start;
        var before = tokens.Where(t => t.End <= (prefixToken.Text is null ? local : prefixToken.Start) && !t.IsTrivia).ToList();
        var qualifier = Qualifier(before);
        var references = References(SqlLexer.Significant(text, dialect));
        var created = CreatedTables(script[..start]);
        var schemas = database?.ChildrenOf(ObjectKind.Schema).ToList() ?? [];
        var items = new List<CompletionItem>();
        if (_tSql && before.Count > 1 && before[^1].IsSymbol(".") && TSqlQualifier(qualifier, before, database, ref schemas) is var (parts, databaseSchemas))
        {
            qualifier = parts;
            items.AddRange(databaseSchemas.Select(x => new CompletionItem(x.Name, CompletionKind.Schema) { InsertText = Name(x.Name) + ".", Rank = 0 }));
        }

        if (qualifier.Count > 0)
        {
            AddQualified(items, qualifier, references, created, schemas);
        }
        else if (items.Count == 0)
        {
            // (After "db." the items are the database's schemas.)
            var context = LastKeyword(before);
            if (before.Count == 0)
            {
                items.AddRange((_mySql ? MySqlLanguage.StatementStarts(dialect) : _tSql ? TSqlLanguage.StatementStarts(dialect) : StatementStarts).Select(k => Keyword(k, 0)));
            }
            else if (_mySql && MySqlContext(before, schemas, currentSchema) is { } special)
            {
                items.AddRange(special);
            }
            else if (_tSql && TSqlContext(before, schemas, currentSchema, database, script, caret) is { } tsql)
            {
                items.AddRange(tsql);
            }
            else if (before.Count > 1 && before[^1].IsSymbol("(") && (before[^2].Is("from") || before[^2].Is("join") || before[^2].Is("in") || before[^2].Is("exists") || before[^2].Is("as")))
            {
                // "FROM (", "IN (", "AS (": a subquery starts here.
                items.AddRange(new[] { "SELECT", "WITH", "VALUES" }.Select(k => Keyword(k, 0)));
            }
            else if (before[^1].Is("do") && before.Any(t => t.Is("conflict")))
            {
                // ON CONFLICT DO …: PostgreSQL 19 adds DO SELECT (return the existing row).
                items.AddRange(new[] { "NOTHING", "UPDATE SET", "SELECT" }.Select(k => Keyword(k, 0)));
            }
            else if (before.Count == 2 && before[0].Is("wait") && before[1].Is("for"))
            {
                items.Add(Keyword("LSN", 0)); // PostgreSQL 19: WAIT FOR LSN '…'
            }
            else if (context is not null && RelationKeywords.Contains(context) && !IsAfterRelation(before))
            {
                AddRelations(items, schemas, created, currentSchema);
                items.AddRange(schemas.Where(s => !s.IsSystem).Select(s => new CompletionItem(s.Name, CompletionKind.Schema) { InsertText = Name(s.Name) + ".", Rank = 3 }));
            }
            else if (context is "on" && before[^1].Is("on"))
            {
                AddJoinConditions(items, references, schemas);
                AddColumns(items, references, created, schemas, qualify: true);
            }
            else if (InsertColumnList(before) is { } insertTarget)
            {
                AddColumns(items, [insertTarget], created, schemas, qualify: false);
            }
            else
            {
                AddColumns(items, references, created, schemas, qualify: references.Count > 1);
                items.AddRange(references.Where(r => r.Alias is not null).Select(r => new CompletionItem(r.Alias!, CompletionKind.Alias) { InsertText = r.Alias! + ".", Detail = r.Name, Rank = 2 }));
                AddFunctions(items, schemas);
                items.AddRange((_mySql ? MySqlLanguage.Available(MySqlLanguage.Expressions.Concat(MySqlLanguage.Clauses), dialect)
                    : _tSql ? TSqlLanguage.Available(TSqlLanguage.Expressions.Concat(TSqlLanguage.Clauses), dialect)
                    : ExpressionKeywords.Concat(ClauseKeywords)).Select(k => Keyword(k, 6)));
                if (_tSql)
                {
                    // Statements need no terminator: the next one may start here.
                    items.AddRange(TSqlLanguage.StatementStarts(dialect).Select(k => Keyword(k, 7)));
                }
            }
        }

        var filtered = Filter(items, Unquote(prefix));
        return new CompletionResult(filtered, replaceStart, caret - replaceStart);
    }

    private readonly bool _mySql = MySqlLanguage.Applies(dialect);

    private readonly bool _tSql = TSqlLanguage.Applies(dialect);

    private static readonly HashSet<string> SetScopes = new(StringComparer.OrdinalIgnoreCase) { "global", "session", "local", "persist", "persist_only" };

    private CompletionItem Keyword(string keyword, int rank) => new(keyword, CompletionKind.Keyword) { InsertText = keyword, Rank = rank };

    /// <summary>System variables after "@@" or "@@global." (the scope typed is kept).</summary>
    private List<CompletionItem> SystemVariables(string typed)
    {
        var dot = typed.IndexOf('.', StringComparison.Ordinal);
        var scope = dot > 0 && SetScopes.Contains(typed[2..dot]) ? typed[..(dot + 1)] : "@@";
        return [.. MySqlLanguage.Variables(dialect).Select(v => new CompletionItem(scope + v, CompletionKind.Keyword) { InsertText = scope + v, Detail = "system variable", Rank = 0 })];
    }

    /// <summary>User variables (@name) written elsewhere in the script (in SQL Server: in the batch, except the one being typed).</summary>
    private List<CompletionItem> UserVariables(string script, int at) =>
        [.. SqlLexer.Tokenize(script, dialect)
            .Where(t => t.Kind == TokenKind.ServerVariable && t.Start != at && !t.Text.StartsWith("@@", StringComparison.Ordinal))
            .Select(t => new CompletionItem(t.Text, CompletionKind.Keyword) { InsertText = t.Text, Detail = _tSql ? "variable" : "user variable", Rank = 0 })];

    /// <summary>MySQL contexts: USE, CALL, SHOW, SET and data types; null elsewhere.</summary>
    private List<CompletionItem>? MySqlContext(List<Token> before, List<DbObject> schemas, string? currentSchema)
    {
        var last = before[^1];
        if (before.Count == 1 && last.Is("use"))
        {
            return [.. schemas.Where(s => !s.IsSystem).Select(s => new CompletionItem(s.Name, CompletionKind.Schema) { InsertText = Name(s.Name), Rank = 0 })];
        }

        if (before.Count == 1 && last.Is("call"))
        {
            var routines = schemas.Where(s => !s.IsSystem)
                .SelectMany(s => s.Children.Where(c => c.Kind == ObjectKind.Procedure)
                    .Select(p => new CompletionItem(p.Name, CompletionKind.Function)
                    {
                        InsertText = (string.Equals(s.Name, currentSchema, StringComparison.Ordinal) ? string.Empty : Name(s.Name) + ".") + Name(p.Name) + "(",
                        Detail = s.Name,
                        Rank = string.Equals(s.Name, currentSchema, StringComparison.Ordinal) ? 0 : 1,
                    }));
            return [.. routines, .. schemas.Where(s => !s.IsSystem).Select(s => new CompletionItem(s.Name, CompletionKind.Schema) { InsertText = Name(s.Name) + ".", Rank = 3 })];
        }

        // INSERT INTO t … ON DUPLICATE KEY UPDATE: the target's columns.
        var duplicate = before.FindIndex(t => t.Is("duplicate"));
        if (duplicate > 0 && duplicate + 2 < before.Count && before[duplicate + 2].Is("update") && before.FindIndex(t => t.Is("into")) is var into and >= 0
            && ParseName(before, into + 1).Reference is { } target)
        {
            var columns = new List<CompletionItem>();
            AddColumns(columns, [target], new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase), schemas, qualify: false);
            return columns;
        }

        if (before.Count == 1 && last.Is("show"))
        {
            return [.. MySqlLanguage.Available(MySqlLanguage.ShowTargets, dialect).Select(k => Keyword(k, 0))];
        }

        if (before[0].Is("set") && (before.Count == 1 || (before.Count == 2 && SetScopes.Contains(last.Text))))
        {
            var words = before.Count == 1 ? MySqlLanguage.Available(MySqlLanguage.SetWords, dialect).Select(k => Keyword(k, 1)) : [];
            return [.. MySqlLanguage.Variables(dialect).Select(v => new CompletionItem(v, CompletionKind.Keyword) { InsertText = v, Detail = "system variable", Rank = 0 }), .. words];
        }

        return TypePosition(before) ? [.. MySqlLanguage.DataTypes(dialect).Select(t => new CompletionItem(t.ToUpperInvariant(), CompletionKind.Type) { InsertText = t.ToUpperInvariant(), Rank = 0 })] : null;
    }

    // ---- SQL Server ----------------------------------------------------------------------------------------------

    /// <summary>The GO batch around <paramref name="caret"/>: from after the separator line above it to before the one below it.</summary>
    private (int Start, int End) BatchBounds(string script, int caret)
    {
        var separator = dialect.BatchSeparator!;
        var start = 0;
        var end = script.Length;
        var lineStart = 0;
        while (lineStart <= script.Length)
        {
            var lineEnd = script.IndexOf('\n', lineStart);
            lineEnd = lineEnd < 0 ? script.Length : lineEnd;
            var words = script[lineStart..lineEnd].Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            var isSeparator = words.Length > 0 && words[0].Equals(separator, StringComparison.OrdinalIgnoreCase)
                && (words.Length == 1 || words[1].StartsWith("--", StringComparison.Ordinal) || words[1].All(char.IsAsciiDigit));
            if (isSeparator && lineEnd < caret)
            {
                start = Math.Min(lineEnd + 1, script.Length);
            }
            else if (isSeparator && lineStart > caret)
            {
                end = lineStart;
                break;
            }

            lineStart = lineEnd + 1;
        }

        return (start, end);
    }

    /// <summary>The T-SQL statement around the caret: within its batch, the statement it is in or follows (empty at the batch start).</summary>
    private (int Start, int End) TSqlStatementAround(string script, int caret)
    {
        var (batchStart, batchEnd) = BatchBounds(script, caret);
        var statement = TSqlStatements.At(script[batchStart..batchEnd], caret - batchStart, dialect);
        return statement is null || batchStart + statement.Start > caret
            ? (caret, caret)
            : (batchStart + statement.Start, Math.Max(batchStart + statement.End, caret));
    }

    /// <summary>The database of the last USE before the statement, when the metadata has it (a sibling of <paramref name="database"/>).</summary>
    private DbObject? UsedDatabase(string earlier, DbObject? database)
    {
        var tokens = SqlLexer.Significant(earlier, dialect);
        var use = tokens.Select((t, i) => (Token: t, Index: i)).LastOrDefault(x => x.Token.Is("use") && x.Index + 1 < tokens.Count);
        if (use.Token.Text is null || database?.Parent is not { } parent)
        {
            return database;
        }

        var name = dialect.Unquote(tokens[use.Index + 1].Text);
        return parent.ChildrenOf(ObjectKind.Database).FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) ?? database;
    }

    /// <summary>
    /// Three- and four-part names: "db.schema." and "server.db.schema." name a schema of a database, "db.." its default
    /// schema (dbo); the database's schemas replace <paramref name="schemas"/> when the metadata has that database.
    /// </summary>
    /// <returns>The qualifier left to resolve against <paramref name="schemas"/>, and the schemas to offer after "db." (else none).</returns>
    private (List<string> Qualifier, List<DbObject> DatabaseSchemas) TSqlQualifier(List<string> qualifier, List<Token> before, DbObject? database, ref List<DbObject> schemas)
    {
        var databases = database?.Parent?.ChildrenOf(ObjectKind.Database).ToList() ?? (database is null ? [] : [database]);
        DbObject? Named(string name) => databases.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

        // "db.." (two dots): the database's default schema.
        if (before.Count > 2 && before[^2].IsSymbol(".") && IsName(before[^3]))
        {
            schemas = Named(dialect.Unquote(before[^3].Text))?.ChildrenOf(ObjectKind.Schema).ToList() ?? schemas;
            return (["dbo"], []);
        }

        var known = schemas;
        bool IsSchema(string name) => known.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));

        // "server.db.schema." and "db.schema.": a schema of a database the metadata knows.
        if (qualifier.Count >= 3 && Named(qualifier[^3]) is { } third)
        {
            schemas = [.. third.ChildrenOf(ObjectKind.Schema)];
            return (qualifier[^2..], []);
        }

        if (qualifier.Count >= 2 && !IsSchema(qualifier[^2]) && Named(qualifier[^2]) is { } second)
        {
            schemas = [.. second.ChildrenOf(ObjectKind.Schema)];
            return (qualifier[^1..], []);
        }

        // "db.": its schemas.
        return qualifier.Count == 1 && !IsSchema(qualifier[0]) && Named(qualifier[0]) is { } only
            ? ([], [.. only.ChildrenOf(ObjectKind.Schema)])
            : (qualifier.Count > 2 ? qualifier[^2..] : qualifier, []);
    }

    /// <summary>SQL Server contexts: USE, EXEC, SET, data types; null elsewhere.</summary>
    private List<CompletionItem>? TSqlContext(List<Token> before, List<DbObject> schemas, string? currentSchema, DbObject? database, string script, int caret)
    {
        var last = before[^1];
        if (before.Count == 1 && last.Is("use"))
        {
            var databases = database?.Parent?.ChildrenOf(ObjectKind.Database).ToList() ?? (database is null ? [] : [database]);
            return [.. databases.Select(d => new CompletionItem(d.Name, CompletionKind.Database) { InsertText = Name(d.Name), Rank = 0 })];
        }

        if ((last.Is("exec") || last.Is("execute")) && !(before.Count > 1 && before[^2].Is("with")))
        {
            var routines = schemas.Where(s => !s.IsSystem)
                .SelectMany(s => s.Children.Where(c => c.Kind == ObjectKind.Procedure)
                    .Select(p => new CompletionItem(p.Name, CompletionKind.Function)
                    {
                        InsertText = (string.Equals(s.Name, currentSchema, StringComparison.OrdinalIgnoreCase) ? string.Empty : Name(s.Name) + ".") + Name(p.Name),
                        Detail = s.Name,
                        Rank = string.Equals(s.Name, currentSchema, StringComparison.OrdinalIgnoreCase) ? 0 : 1,
                    }));
            var system = TSqlLanguage.Procedures(dialect).Select(p => new CompletionItem(p, CompletionKind.Function) { InsertText = p, Detail = "system procedure", Rank = 2 });
            return [.. routines, .. system, .. schemas.Where(s => !s.IsSystem).Select(s => new CompletionItem(s.Name, CompletionKind.Schema) { InsertText = Name(s.Name) + ".", Rank = 3 })];
        }

        if (before.Count == 1 && last.Is("set"))
        {
            var (batchStart, batchEnd) = BatchBounds(script, caret);
            var variables = Parameters.DeclaredVariables(script[batchStart..batchEnd], dialect)
                .Select(v => new CompletionItem(v, CompletionKind.Keyword) { InsertText = v + " = ", Detail = "variable", Rank = 0 });
            return [.. variables, .. TSqlLanguage.Available(TSqlLanguage.SetOptions, dialect).Select(o => Keyword(o, 1))];
        }

        var declaring = before[0].Is("declare");
        var typed = TypePosition(before)
            || (last.Kind == TokenKind.ServerVariable && ((declaring && (before[^2].Is("declare") || before[^2].IsSymbol(","))) || IsRoutineHeader(before)))
            || (declaring && before.Any(t => t.Is("table")) && Depth(before) == 1 && IsName(last) && !NotColumns.Contains(last.Text) && (before[^2].IsSymbol("(") || before[^2].IsSymbol(",")));
        return typed
            ? [.. TSqlLanguage.DataTypes(dialect).Select(t => new CompletionItem(t.ToUpperInvariant(), CompletionKind.Type) { InsertText = t.ToUpperInvariant(), Rank = 0 })]
            : null;
    }

    /// <summary>The caret is in the parameter list of a CREATE/ALTER PROCEDURE or FUNCTION (before its AS).</summary>
    private static bool IsRoutineHeader(List<Token> before) =>
        (before[0].Is("create") || before[0].Is("alter")) && before.Take(4).Any(t => t.Is("procedure") || t.Is("proc") || t.Is("function")) && !before.Any(t => t.Is("as"));

    /// <summary>
    /// The caret is where a data type goes: after a column name in CREATE TABLE ( … ) or ALTER TABLE … ADD / MODIFY /
    /// CHANGE, after CAST( … AS, after RETURNS, or after a DECLAREd name.
    /// </summary>
    private static bool TypePosition(List<Token> before)
    {
        var last = before[^1];
        var previous = before.Count > 1 ? before[^2] : default;
        if (last.Is("as") && before.FindLastIndex(t => t.Is("cast")) is var cast and >= 0 && before.Skip(cast).Count(t => t.IsSymbol("(")) > before.Skip(cast).Count(t => t.IsSymbol(")")))
        {
            return true;
        }

        if (last.Is("returns"))
        {
            return true;
        }

        if (last.Kind is not (TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.Keyword) || NotColumns.Contains(last.Text))
        {
            return false;
        }

        // A name right after "(" or "," of CREATE TABLE's column list, after ADD [COLUMN] / MODIFY [COLUMN] / CHANGE [COLUMN] old,
        // after DECLARE.
        var third = before.Count > 2 ? before[^3] : default;
        var fourth = before.Count > 3 ? before[^4] : default;
        var inList = before[0].Is("create") && before.Any(t => t.Is("table")) && (previous.IsSymbol("(") || previous.IsSymbol(",")) && Depth(before) == 1;
        var altering = before[0].Is("alter")
            && (previous.Is("add") || previous.Is("modify") || (previous.Is("column") && (third.Is("add") || third.Is("modify")))
                || third.Is("change") || (third.Is("column") && fourth.Is("change")));
        return inList || altering || previous.Is("declare");
    }

    /// <summary>Words after "(" / "," / ADD that start something other than a column.</summary>
    private static readonly HashSet<string> NotColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "index", "key", "constraint", "primary", "unique", "foreign", "fulltext", "spatial", "column", "partition", "check",
    };

    private static int Depth(List<Token> tokens) => tokens.Count(t => t.IsSymbol("(")) - tokens.Count(t => t.IsSymbol(")"));

    private string Name(string name) => dialect.QuoteIfNeeded(name);

    private string Unquote(string text) => text.Length > 0 && text[0] == dialect.IdentifierOpenQuote ? text.TrimStart(dialect.IdentifierOpenQuote).TrimEnd(dialect.IdentifierCloseQuote) : text;

    /// <summary>Names before a trailing dot: "a." → [a]; "s.t." → [s, t]; empty when the caret does not follow a dot.</summary>
    private List<string> Qualifier(List<Token> before)
    {
        var parts = new List<string>();
        var i = before.Count - 1;
        while (i >= 1 && before[i].IsSymbol(".") && before[i - 1].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.Keyword)
        {
            parts.Insert(0, dialect.Unquote(before[i - 1].Text));
            i -= 2;
        }

        return parts;
    }

    private static string? LastKeyword(List<Token> before)
    {
        var depth = 0;
        for (var i = before.Count - 1; i >= 0; i--)
        {
            var token = before[i];
            if (token.IsSymbol(")"))
            {
                depth++;
            }
            else if (token.IsSymbol("("))
            {
                if (depth == 0)
                {
                    // Inside parentheses opened after a relation keyword ("FROM (" is a subquery): no relation context.
                    return null;
                }

                depth--;
            }
            else if (depth == 0 && token.Kind == TokenKind.Keyword && !token.Is("only"))
            {
                // ONLY ("FROM ONLY t", "UPDATE ONLY t") qualifies the table; the clause keyword is the one before it.
                return token.Text.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>The caret follows "FROM t " (alias position), not a place for another table name.</summary>
    private static bool IsAfterRelation(List<Token> before) => before[^1].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier;

    /// <summary>"INSERT INTO t (" with the caret inside the column list: the target table.</summary>
    private TableReference? InsertColumnList(List<Token> before)
    {
        var open = before.FindLastIndex(t => t.IsSymbol("("));
        if (open < 2 || before.Skip(open).Any(t => t.IsSymbol(")")))
        {
            return null;
        }

        var into = before.FindLastIndex(open, t => t.Is("into"));
        return into < 0 || open - into > 4 ? null : ParseName(before, into + 1).Reference;
    }

    private void AddQualified(List<CompletionItem> items, List<string> qualifier, List<TableReference> references, Dictionary<string, List<string>> created, List<DbObject> schemas)
    {
        var last = qualifier[^1];
        var reference = qualifier.Count == 1 ? references.FirstOrDefault(r => string.Equals(r.Reference, last, StringComparison.OrdinalIgnoreCase)) : null;
        if (reference is not null)
        {
            AddColumns(items, [reference], created, schemas, qualify: false);
            return;
        }

        var schema = schemas.FirstOrDefault(s => string.Equals(s.Name, qualifier[0], StringComparison.OrdinalIgnoreCase));
        if (schema is not null && qualifier.Count == 1)
        {
            items.AddRange(schema.Children.Where(c => c.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable)
                .Select(c => Relation(c, 0)));
            items.AddRange(schema.Children.Where(c => c.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate).Select(Function));
            return;
        }

        // "schema.table." or an unaliased "table.": columns of that table.
        var table = qualifier.Count == 2 ? new TableReference(qualifier[0], qualifier[1], null) : new TableReference(null, last, null);
        AddColumns(items, [table], created, schemas, qualify: false);
    }

    private CompletionItem Relation(DbObject node, int rank) => new(node.Name, node.Kind == ObjectKind.Table || node.Kind == ObjectKind.ForeignTable ? CompletionKind.Table : CompletionKind.View)
    {
        InsertText = Name(node.Name),
        Detail = node.Ancestor(ObjectKind.Schema)!.Name,
        Rank = rank,
    };

    private CompletionItem Function(DbObject node) => new(node.Name, CompletionKind.Function)
    {
        InsertText = Name(node.Name) + "(",
        Detail = node.Routine is null ? null : $"({node.Routine.Arguments}) → {node.Routine.ReturnType}",
        Rank = 4,
    };

    private void AddRelations(List<CompletionItem> items, List<DbObject> schemas, Dictionary<string, List<string>> created, string? currentSchema)
    {
        foreach (var schema in schemas.Where(s => !s.IsSystem))
        {
            var local = string.Equals(schema.Name, currentSchema, StringComparison.Ordinal);
            foreach (var relation in schema.Children.Where(c => c.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable))
            {
                var item = Relation(relation, local ? 0 : 1);
                items.Add(local ? item : item with { InsertText = $"{Name(schema.Name)}.{Name(relation.Name)}" });
            }
        }

        items.AddRange(created.Keys.Select(name => new CompletionItem(name, CompletionKind.Table) { InsertText = name.StartsWith('@') ? name : Name(name), Detail = "created in this script", Rank = 0 }));
    }

    private void AddColumns(List<CompletionItem> items, IEnumerable<TableReference> references, Dictionary<string, List<string>> created, List<DbObject> currentSchemas, bool qualify)
    {
        foreach (var reference in references)
        {
            var schemas = reference.Database is { } named && _databases.FirstOrDefault(d => string.Equals(d.Name, named, StringComparison.OrdinalIgnoreCase)) is { } other
                ? [.. other.ChildrenOf(ObjectKind.Schema)]
                : currentSchemas;
            var names = reference.Columns
                ?? (created.TryGetValue(reference.Name, out var createdColumns) ? createdColumns : null)
                ?? FindTable(schemas, reference.Schema, reference.Name)?.ChildrenOf(ObjectKind.Column).Select(c => c.Name).ToList()
                ?? [];
            var table = FindTable(schemas, reference.Schema, reference.Name);
            foreach (var name in names)
            {
                var column = table?.Find(ObjectKind.Column, name);
                items.Add(new CompletionItem(name, CompletionKind.Column)
                {
                    InsertText = qualify ? $"{Name(reference.Reference)}.{Name(name)}" : Name(name),
                    Detail = column?.Column is { } details ? $"{reference.Reference} · {details.DataType}" : reference.Reference,
                    Rank = 1,
                });
            }
        }
    }

    private void AddFunctions(List<CompletionItem> items, List<DbObject> schemas)
    {
        items.AddRange(schemas.Where(s => !s.IsSystem).SelectMany(s => s.Children.Where(c => c.Kind is ObjectKind.Function or ObjectKind.Aggregate)).Select(Function));
        items.AddRange((_mySql ? MySqlLanguage.Functions(dialect) : _tSql ? TSqlLanguage.Functions(dialect) : dialect.Functions).Select(f => new CompletionItem(f, CompletionKind.Function) { InsertText = f + "(", Detail = "built-in", Rank = 5 }));
    }

    /// <summary>Join conditions from foreign keys between the table just joined and the tables already in scope.</summary>
    private void AddJoinConditions(List<CompletionItem> items, List<TableReference> references, List<DbObject> schemas)
    {
        if (references.Count < 2)
        {
            return;
        }

        var joined = references[^1];
        foreach (var other in references.Take(references.Count - 1))
        {
            foreach (var (from, to) in new[] { (joined, other), (other, joined) })
            {
                var table = FindTable(schemas, from.Schema, from.Name);
                foreach (var key in table?.ChildrenOf(ObjectKind.ForeignKey).Where(k => string.Equals(k.Key!.ReferencedTable, to.Name, StringComparison.OrdinalIgnoreCase)) ?? [])
                {
                    var condition = string.Join(" AND ", key.Key!.Columns.Zip(key.Key.ReferencedColumns, (a, b) => $"{Name(from.Reference)}.{Name(a)} = {Name(to.Reference)}.{Name(b)}"));
                    items.Add(new CompletionItem(condition, CompletionKind.JoinCondition) { InsertText = condition, Detail = key.Name, Rank = 0 });
                }
            }
        }
    }

    private static DbObject? FindTable(List<DbObject> schemas, string? schema, string name) =>
        schemas.Where(s => schema is null || string.Equals(s.Name, schema, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Children)
            .FirstOrDefault(c => c.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Tables, views and CTEs the statement reads, with aliases.</summary>
    private List<TableReference> References(IReadOnlyList<Token> tokens)
    {
        var references = new List<TableReference>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Is("with") || (token.IsSymbol(",") && references.Count > 0 && references[^1].Columns is not null && i + 2 < tokens.Count && tokens[i + 2].Is("as")))
            {
                // CTE: [RECURSIVE] name [ (columns) ] AS ( SELECT a, b … )
                var at = i + 1 < tokens.Count && tokens[i + 1].Is("recursive") ? i + 2 : i + 1;
                if (at < tokens.Count && (tokens[at].Kind == TokenKind.Identifier || tokens[at].Kind == TokenKind.QuotedIdentifier))
                {
                    var name = dialect.Unquote(tokens[at].Text);
                    var body = tokens.Skip(at + 1).SkipWhile(t => !t.IsSymbol("(")).Skip(1).ToList();
                    references.Add(new TableReference(null, name, null, SelectColumns(body)));
                }

                continue;
            }

            if (!(RelationKeywords.Contains(token.Text) && token.Kind == TokenKind.Keyword) || i + 1 >= tokens.Count || tokens[i + 1].IsSymbol("("))
            {
                continue;
            }

            var (reference, next) = ParseName(tokens, i + 1);
            if (reference is null)
            {
                continue;
            }

            // Optional alias: [AS] alias.
            if (next < tokens.Count && tokens[next].Is("as"))
            {
                next++;
            }

            if (next < tokens.Count && tokens[next].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
            {
                reference = reference with { Alias = dialect.Unquote(tokens[next].Text) };
            }

            var cte = references.FirstOrDefault(r => r.Columns is not null && string.Equals(r.Name, reference.Name, StringComparison.OrdinalIgnoreCase));
            references.Add(cte is null ? reference : reference with { Columns = cte.Columns });
        }

        // Comma-separated FROM lists: "FROM a x, b y".
        return references;
    }

    private (TableReference? Reference, int Next) ParseName(IReadOnlyList<Token> tokens, int index)
    {
        if (index < tokens.Count && tokens[index].Is("only"))
        {
            index++;
        }

        // A name, or in SQL Server a table variable (@t).
        if (index >= tokens.Count || !(IsName(tokens[index]) || (_tSql && tokens[index].Kind == TokenKind.ServerVariable)))
        {
            return (null, index);
        }

        // name[.name…]: the last two parts are the schema and the table (SQL Server's db.schema.table and db..table too).
        var parts = new List<string> { dialect.Unquote(tokens[index].Text) };
        var next = index + 1;
        while (next < tokens.Count && tokens[next].IsSymbol("."))
        {
            if (next + 1 < tokens.Count && IsName(tokens[next + 1]))
            {
                parts.Add(dialect.Unquote(tokens[next + 1].Text));
                next += 2;
            }
            else if (next + 1 < tokens.Count && tokens[next + 1].IsSymbol("."))
            {
                parts.Add(string.Empty);
                next++;
            }
            else
            {
                return (null, next + 1); // "schema." still being typed: not a table yet
            }
        }

        var schema = parts.Count > 1 && parts[^2].Length > 0 ? parts[^2] : null;
        return (new TableReference(schema, parts[^1], null) { Database = parts.Count > 2 ? parts[^3] : null }, next);
    }

    private static bool IsName(Token token) => token.Kind == TokenKind.Identifier || token.Kind == TokenKind.QuotedIdentifier || token.Kind == TokenKind.Keyword;

    /// <summary>Output column names of a SELECT list: aliases, or the last part of plain column references.</summary>
    private List<string> SelectColumns(List<Token> body)
    {
        var columns = new List<string>();
        var depth = 0;
        Token? lastName = null;
        foreach (var token in body.SkipWhile(t => t.Is("select") || t.Is("distinct")))
        {
            if (token.IsSymbol("("))
            {
                depth++;
            }
            else if (token.IsSymbol(")"))
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }
            else if (depth == 0 && (token.IsSymbol(",") || token.Is("from")))
            {
                if (lastName is { } name)
                {
                    columns.Add(dialect.Unquote(name.Text));
                }

                lastName = null;
                if (token.Is("from"))
                {
                    break;
                }

                continue;
            }

            if (depth == 0 && token.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
            {
                lastName = token;
            }
        }

        if (lastName is { } final)
        {
            columns.Add(dialect.Unquote(final.Text));
        }

        return columns;
    }

    /// <summary>CREATE TABLE statements earlier in the script: table name → column names.</summary>
    private Dictionary<string, List<string>> CreatedTables(string earlier)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var statements = ScriptSplitter.Split(earlier, dialect).Where(s => !s.IsClientCommand);
        foreach (var statement in _tSql ? statements.SelectMany(b => TSqlStatements.Split(b.Text, dialect)) : statements)
        {
            var tokens = SqlLexer.Significant(statement.Text, dialect);
            if (_tSql && TSqlCreatedTable(tokens) is var (name, selected))
            {
                result[name] = selected;
                continue;
            }

            var table = tokens.ToList().FindIndex(t => t.Is("table"));
            if (tokens.Count < 4 || !(tokens[0].Is("create") || (_tSql && tokens[0].Is("declare"))) || table < 0)
            {
                continue;
            }

            var nameIndex = table + 1;
            while (nameIndex < tokens.Count && (tokens[nameIndex].Is("if") || tokens[nameIndex].Is("not") || tokens[nameIndex].Is("exists")))
            {
                nameIndex++;
            }

            var (reference, next) = ParseName(tokens, nameIndex);
            if (_tSql && tokens[0].Is("declare") && table == 2)
            {
                // DECLARE @t TABLE (…): the variable names the table.
                (reference, next) = (new TableReference(null, tokens[1].Text, null), 3);
            }

            if (reference is null || next >= tokens.Count || !tokens[next].IsSymbol("("))
            {
                continue;
            }

            var columns = new List<string>();
            var depth = 0;
            var expectName = true;
            foreach (var token in tokens.Skip(next + 1))
            {
                if (token.IsSymbol("("))
                {
                    depth++;
                }
                else if (token.IsSymbol(")"))
                {
                    if (depth-- == 0)
                    {
                        break;
                    }
                }
                else if (depth == 0 && token.IsSymbol(","))
                {
                    expectName = true;
                }
                else if (expectName && depth == 0)
                {
                    expectName = false;
                    if (!(token.Is("constraint") || token.Is("primary") || token.Is("foreign") || token.Is("unique") || token.Is("check") || token.Is("exclude")))
                    {
                        columns.Add(dialect.Unquote(token.Text));
                    }
                }
            }

            result[reference.Name] = columns;
        }

        return result;
    }

    /// <summary>SELECT … INTO #t FROM …: the new table and the columns of its select list; null for other statements.</summary>
    private (string Name, List<string> Columns)? TSqlCreatedTable(IReadOnlyList<Token> tokens)
    {
        var into = tokens.ToList().FindIndex(t => t.Is("into"));
        if (!tokens[0].Is("select") || into < 2 || into + 1 >= tokens.Count || !IsName(tokens[into + 1]))
        {
            return null;
        }

        return (dialect.Unquote(tokens[into + 1].Text), SelectColumns([.. tokens.Take(into)]));
    }

    /// <summary>Keeps items that start with the prefix (ranked first) or contain it, best first; removes duplicates.</summary>
    private static List<CompletionItem> Filter(List<CompletionItem> items, string prefix) =>
        [.. items
            .Where(i => prefix.Length == 0 || i.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(i => i with { Rank = i.Rank + (prefix.Length == 0 || i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? 0 : 10) })
            .DistinctBy(i => (i.Kind, i.InsertText))
            .OrderBy(i => i.Rank)
            .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)];
}
