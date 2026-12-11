using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sql.Completion;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>One signature of a routine: its name, parameters and what it returns.</summary>
public sealed record SignatureInfo(string Name, IReadOnlyList<string> Parameters, string? Returns)
{
    /// <summary>Whether the routine is called with parentheses (CURRENT_TIMESTAMP is not).</summary>
    public bool Parenthesized { get; init; } = true;

    /// <summary>What comes before the parameters: the name and its open parenthesis.</summary>
    public string Head => Name + (Parenthesized ? "(" : string.Empty);

    /// <summary>What comes after the parameters: the close parenthesis and what it returns.</summary>
    public string Tail => (Parenthesized ? ")" : string.Empty) + (Returns is null ? string.Empty : ": " + Returns);

    /// <summary>The signature as written: NAME(parameter, …): returns.</summary>
    public string Text => Head + string.Join(", ", Parameters) + Tail;
}

/// <summary>The signatures of the routine being called at the caret, and which of its parameters the caret is in (0-based).</summary>
public sealed record SignatureHelp(IReadOnlyList<SignatureInfo> Signatures, int Parameter);

/// <summary>What quick info shows about a name.</summary>
public enum QuickInfoKind
{
    Variable,
    Table,
    View,
    Column,
    Routine,
    BuiltIn,
}

/// <summary>Quick info about the name under the pointer: what it is, its full name and its declaration or type.</summary>
public sealed record QuickInfo(QuickInfoKind Kind, string Name, string Detail);

/// <summary>A pair the editor highlights together: brackets, the quotes of a string, or BEGIN/CASE and their END.</summary>
public readonly record struct TextPair(int OpenStart, int OpenLength, int CloseStart, int CloseLength);

/// <summary>
/// Code insight for the SQL editor: parameter info for the routine call at the caret (built-in T-SQL functions and the
/// database's own functions and procedures), quick info about a name (variable, table, column, routine), and the pair
/// of brackets, quotes or block keywords at the caret.
/// </summary>
public static class CodeInsight
{
    private static readonly HashSet<string> NotCalls = new(["in", "values", "exists", "over", "as", "and", "or", "not", "on", "table", "into", "from", "join", "where", "select", "with", "by"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The signatures of the call around <paramref name="caret"/> (a function's parentheses or an EXEC's arguments), or null.</summary>
    public static SignatureHelp? SignatureAt(string script, int caret, SqlDialect dialect, DbObject? database)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(dialect);
        caret = Math.Clamp(caret, 0, script.Length);
        var tokens = SqlLexer.Significant(script[..caret], dialect);
        var depth = 0;
        var commas = 0;
        var i = tokens.Count - 1;
        for (; i >= 0; i--)
        {
            var token = tokens[i];
            if (token.IsSymbol(")"))
            {
                depth++;
            }
            else if (token.IsSymbol("(") && depth-- == 0)
            {
                break;
            }
            else if (depth == 0 && token.IsSymbol(","))
            {
                commas++;
            }
            else if (depth <= 0 && token.IsSymbol(";"))
            {
                break;
            }
        }

        // A function call: the name before the open parenthesis.
        if (i >= 0 && tokens[i].IsSymbol("("))
        {
            return Name(tokens, i - 1, dialect) is { } call && !NotCalls.Contains(call[^1]) && Signatures(call, dialect, database, ObjectKind.Function) is { Count: > 0 } found
                ? new SignatureHelp(found, commas)
                : null;
        }

        // EXEC name arguments: the commas after the procedure's name.
        var start = i + 1;
        var exec = Enumerable.Range(start, tokens.Count - start).LastOrDefault(k => tokens[k].Is("exec") || tokens[k].Is("execute"), -1);
        if (exec < 0)
        {
            return null;
        }

        var at = exec + 1;
        if (at + 1 < tokens.Count && tokens[at].Text.StartsWith('@') && tokens[at + 1].IsSymbol("="))
        {
            at += 2; // EXEC @result = procedure
        }

        var last = at;
        while (last + 2 < tokens.Count && tokens[last + 1].IsSymbol("."))
        {
            last += 2;
        }

        if (last >= tokens.Count || (last == tokens.Count - 1 && !char.IsWhiteSpace(script[caret - 1])))
        {
            return null; // still typing the name
        }

        var parameter = tokens.Skip(last + 1).Count(t => t.IsSymbol(","));
        return Name(tokens, last, dialect) is { } procedure && Signatures(procedure, dialect, database, ObjectKind.Procedure) is { Count: > 0 } signatures
            ? new SignatureHelp(signatures, parameter)
            : null;
    }

    /// <summary>The parts of the dotted name that ends at token <paramref name="end"/> (unquoted), or null.</summary>
    private static List<string>? Name(IReadOnlyList<Token> tokens, int end, SqlDialect dialect)
    {
        if (end < 0 || tokens[end].Kind is not (TokenKind.Identifier or TokenKind.Keyword or TokenKind.QuotedIdentifier))
        {
            return null;
        }

        var parts = new List<string> { dialect.Unquote(tokens[end].Text) };
        for (var k = end - 1; k > 0 && tokens[k].IsSymbol(".") && tokens[k - 1].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.Keyword; k -= 2)
        {
            parts.Insert(0, dialect.Unquote(tokens[k - 1].Text));
        }

        return parts;
    }

    /// <summary>The signatures of a routine: the database's own (functions or procedures), else the built-in ones.</summary>
    private static IReadOnlyList<SignatureInfo> Signatures(List<string> name, SqlDialect dialect, DbObject? database, ObjectKind kind)
    {
        var routines = Routines(database, name).Where(r => kind == ObjectKind.Procedure ? r.Kind == ObjectKind.Procedure : r.Kind != ObjectKind.Procedure).ToList();
        if (routines.Count > 0)
        {
            return [.. routines.Select(Of)];
        }

        return name.Count == 1 || name[^2].Equals("sys", StringComparison.OrdinalIgnoreCase) || name[^2].Equals("dbo", StringComparison.OrdinalIgnoreCase)
            ? TSqlLanguage.Applies(dialect) ? [.. TSqlSignatures.Of(name[^1]).Select(Parse)] : []
            : [];
    }

    private static IEnumerable<DbObject> Routines(DbObject? database, List<string> name) =>
        (database?.Descendants() ?? []).Where(o => o.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate
            && o.Name.Equals(name[^1], StringComparison.OrdinalIgnoreCase)
            && (name.Count == 1 || string.Equals(o.Parent?.Name, name[^2], StringComparison.OrdinalIgnoreCase)));

    /// <summary>The signature of a routine of the database, from its arguments and return type.</summary>
    private static SignatureInfo Of(DbObject routine) =>
        new(Qualified(routine), Split(routine.Routine?.Arguments ?? string.Empty), routine.Routine?.ReturnType);

    /// <summary>A built-in signature entry ("NAME(a, b) returns").</summary>
    internal static SignatureInfo Parse(string entry)
    {
        var open = entry.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
        {
            var space = entry.IndexOf(' ', StringComparison.Ordinal);
            return new SignatureInfo(entry[..space], [], entry[(space + 1)..]) { Parenthesized = false };
        }

        var close = entry.LastIndexOf(')');
        return new SignatureInfo(entry[..open], Split(entry[(open + 1)..close]), entry[(close + 1)..].Trim());
    }

    /// <summary>A parameter list split at its top-level commas (a decimal(10, 2) stays whole).</summary>
    internal static List<string> Split(string arguments)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var k = 0; k < arguments.Length; k++)
        {
            depth += arguments[k] == '(' ? 1 : arguments[k] == ')' ? -1 : 0;
            if (arguments[k] == ',' && depth == 0)
            {
                parts.Add(arguments[start..k].Trim());
                start = k + 1;
            }
        }

        if (arguments.Trim().Length > 0)
        {
            parts.Add(arguments[start..].Trim());
        }

        return parts;
    }

    /// <summary>
    /// The name at <paramref name="offset"/> (the caret on it or just after it), with the qualifiers before it unquoted
    /// ("schema", "name"); null when there is no name there.
    /// </summary>
    public static IReadOnlyList<string>? NameAt(string script, int offset, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = SqlLexer.Significant(script, dialect);
        var at = tokens.ToList().FindIndex(t => t.Start <= offset && offset <= t.End && t.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier);
        return Name(tokens, at, dialect);
    }

    /// <summary>
    /// Quick info about the name at <paramref name="offset"/>: a variable's declared type, a table's or view's
    /// columns, a column's type (through the statement's aliases), or a routine's signature.
    /// </summary>
    public static QuickInfo? QuickInfoAt(string script, int offset, SqlDialect dialect, DbObject? database, string? currentSchema = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = SqlLexer.Significant(script, dialect);
        var at = tokens.ToList().FindIndex(t => t.Start <= offset && offset < t.End);
        if (at < 0)
        {
            return null;
        }

        var token = tokens[at];
        if (token.Text.StartsWith('@'))
        {
            return Variable(tokens, token.Text);
        }

        if (token.Kind is not (TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.Keyword))
        {
            return null;
        }

        // The whole dotted name the token is part of, up to the token.
        var name = Name(tokens, at, dialect)!;
        var call = at + 1 < tokens.Count && tokens[at + 1].IsSymbol("(");
        if (call || (at > 0 && (tokens[at - 1].Is("exec") || tokens[at - 1].Is("execute"))))
        {
            var signatures = Signatures(name, dialect, database, call ? ObjectKind.Function : ObjectKind.Procedure);
            return signatures.Count == 0 ? null : new QuickInfo(Routines(database, name).Any() ? QuickInfoKind.Routine : QuickInfoKind.BuiltIn, signatures[0].Name, string.Join('\n', signatures.Select(s => s.Text)));
        }

        if (database is null)
        {
            return null;
        }

        if (Relation(database, name, currentSchema) is { } relation)
        {
            return Describe(relation);
        }

        // A column: through the qualifier (a table or an alias of the statement), else of a table the statement reads.
        var from = tokens.Take(at).ToList().FindLastIndex(t => t.IsSymbol(";")) + 1;
        var statement = tokens.Skip(from).TakeWhile((t, i) => from + i < at || !t.IsSymbol(";")).ToList();
        var aliases = Aliases(statement, dialect, database, currentSchema);
        var tables = aliases.Values.Distinct().ToList();
        if (name.Count > 1)
        {
            tables = aliases.TryGetValue(name[^2], out var aliased) ? [aliased] : [.. new[] { Relation(database, [.. name.Take(name.Count - 1)], currentSchema) }.OfType<DbObject>()];
        }

        var column = tables.SelectMany(t => t.ChildrenOf(ObjectKind.Column)).FirstOrDefault(c => c.Name.Equals(name[^1], StringComparison.OrdinalIgnoreCase));
        return column is null ? null : new QuickInfo(QuickInfoKind.Column, $"{Qualified(column.Parent!)}.{column.Name}", ColumnText(column));
    }

    /// <summary>A variable's declaration: the type after its first appearance followed by one (DECLARE @x int, @p varchar(10) …).</summary>
    private static QuickInfo? Variable(IReadOnlyList<Token> tokens, string variable)
    {
        for (var k = 0; k + 1 < tokens.Count; k++)
        {
            if (!tokens[k].Text.Equals(variable, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var type = k + 1;
            if (tokens[type].Is("as") && type + 1 < tokens.Count)
            {
                type++;
            }

            if (tokens[type].Kind is TokenKind.Identifier or TokenKind.Keyword && !tokens[type].Is("as") && !tokens[type].Is("from") && !tokens[type].Is("and") && !tokens[type].Is("or") && !tokens[type].Is("is"))
            {
                var text = tokens[type].Text;
                if (type + 3 < tokens.Count && tokens[type + 1].IsSymbol("("))
                {
                    var close = Enumerable.Range(type + 1, tokens.Count - type - 1).FirstOrDefault(n => tokens[n].IsSymbol(")"), -1);
                    text += close < 0 ? string.Empty : "(" + string.Join(", ", tokens.Skip(type + 2).Take(close - type - 2).Where(t => !t.IsSymbol(",")).Select(t => t.Text)) + ")";
                }

                return new QuickInfo(QuickInfoKind.Variable, variable, text);
            }
        }

        return variable.StartsWith("@@", StringComparison.Ordinal) ? new QuickInfo(QuickInfoKind.BuiltIn, variable.ToUpperInvariant(), string.Empty) : null;
    }

    /// <summary>The table or view a (schema.)name means: in its schema, else in the current schema, else in dbo.</summary>
    private static DbObject? Relation(DbObject database, List<string> name, string? currentSchema)
    {
        var relations = database.Descendants().Where(o => o.Kind is ObjectKind.Table or ObjectKind.View && o.Name.Equals(name[^1], StringComparison.OrdinalIgnoreCase)).ToList();
        return name.Count > 1
            ? relations.FirstOrDefault(r => string.Equals(r.Parent?.Name, name[^2], StringComparison.OrdinalIgnoreCase))
            : relations.FirstOrDefault(r => string.Equals(r.Parent?.Name, currentSchema, StringComparison.OrdinalIgnoreCase))
                ?? relations.FirstOrDefault(r => string.Equals(r.Parent?.Name, "dbo", StringComparison.OrdinalIgnoreCase))
                ?? relations.FirstOrDefault();
    }

    /// <summary>The tables a statement reads, by alias and by name (FROM/JOIN/UPDATE/INTO name [AS] alias).</summary>
    private static Dictionary<string, DbObject> Aliases(IReadOnlyList<Token> tokens, SqlDialect dialect, DbObject database, string? currentSchema)
    {
        var found = new Dictionary<string, DbObject>(StringComparer.OrdinalIgnoreCase);
        for (var k = 0; k + 1 < tokens.Count; k++)
        {
            if (!(tokens[k].Is("from") || tokens[k].Is("join") || tokens[k].Is("update") || tokens[k].Is("into") || (tokens[k].IsSymbol(",") && found.Count > 0)))
            {
                continue;
            }

            var end = k + 1;
            while (end + 2 < tokens.Count && tokens[end + 1].IsSymbol("."))
            {
                end += 2;
            }

            if (Name(tokens, end, dialect) is not { } name || Relation(database, name, currentSchema) is not { } relation)
            {
                continue;
            }

            found[name[^1]] = relation;
            var alias = end + 1 < tokens.Count && tokens[end + 1].Is("as") ? end + 2 : end + 1;
            if (alias < tokens.Count && tokens[alias].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
            {
                found[dialect.Unquote(tokens[alias].Text)] = relation;
            }
        }

        return found;
    }

    private static string Qualified(DbObject o) => o.Parent is { Kind: ObjectKind.Schema } schema ? $"{schema.Name}.{o.Name}" : o.Name;

    private static string ColumnText(DbObject column) =>
        column.Column is { } c ? $"{c.DataType} {(c.Nullable ? "NULL" : "NOT NULL")}" : string.Empty;

    private static QuickInfo Describe(DbObject relation) => new(
        relation.Kind == ObjectKind.View ? QuickInfoKind.View : QuickInfoKind.Table,
        Qualified(relation),
        string.Join('\n', relation.ChildrenOf(ObjectKind.Column).Select(c => $"{c.Name} {ColumnText(c)}".TrimEnd())));

    private static readonly HashSet<string> BeginNotBlock = new(["tran", "transaction", "distributed", "dialog", "conversation"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The pair at the caret: the bracket and its match, the quotes of the string or quoted name, or a BEGIN/CASE
    /// keyword and its END (either way round); null when the caret is at none.
    /// </summary>
    public static TextPair? PairAt(string text, int caret, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(dialect);
        if (SqlEditing.MatchingBracket(text, caret, dialect) is { } bracket)
        {
            return new TextPair(bracket.Open, 1, bracket.Close, 1);
        }

        var tokens = SqlLexer.Significant(text, dialect);
        var at = tokens.ToList().FindIndex(t => t.Start <= caret && caret <= t.End && t.Kind is TokenKind.String or TokenKind.QuotedIdentifier or TokenKind.Keyword or TokenKind.Identifier);
        if (at < 0)
        {
            return null;
        }

        var token = tokens[at];
        if (token.Kind is TokenKind.String or TokenKind.QuotedIdentifier)
        {
            var open = token.Text.IndexOfAny(['\'', '"', '[', '`']);
            return token.Unterminated || token.Length - open < 2 ? null : new TextPair(token.Start + open, 1, token.End - 1, 1);
        }

        // BEGIN (not BEGIN TRAN…) and CASE open a block that END closes (not END CONVERSATION).
        var blocks = new List<(int Index, bool Open)>();
        for (var k = 0; k < tokens.Count; k++)
        {
            var next = k + 1 < tokens.Count ? tokens[k + 1] : default;
            if ((tokens[k].Is("begin") && !(next.Kind is TokenKind.Keyword or TokenKind.Identifier && BeginNotBlock.Contains(next.Text))) || tokens[k].Is("case"))
            {
                blocks.Add((k, true));
            }
            else if (tokens[k].Is("end") && !next.Is("conversation"))
            {
                blocks.Add((k, false));
            }
        }

        var position = blocks.FindIndex(b => b.Index == at);
        if (position < 0)
        {
            return null;
        }

        var forward = blocks[position].Open;
        var depth = 0;
        for (var k = position; k >= 0 && k < blocks.Count; k += forward ? 1 : -1)
        {
            depth += blocks[k].Open == forward ? 1 : -1;
            if (depth == 0)
            {
                var (first, second) = forward ? (token, tokens[blocks[k].Index]) : (tokens[blocks[k].Index], token);
                return new TextPair(first.Start, first.Length, second.Start, second.Length);
            }
        }

        return null;
    }
}
