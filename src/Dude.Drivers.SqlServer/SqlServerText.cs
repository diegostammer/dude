using System.Text.RegularExpressions;

namespace Dude.Drivers.SqlServer;

/// <summary>Cheap lexical checks on T-SQL text (leading keywords, ignoring comments), for transactions and result metadata.</summary>
internal static partial class SqlServerText
{
    /// <summary>Statements that change data or structure (T-SQL DDL is transactional, so it counts).</summary>
    private static readonly HashSet<string> Modifying = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "merge", "truncate", "bulk", "exec", "execute", "create", "alter", "drop", "grant", "revoke", "deny",
        "enable", "disable", "sp_rename",
    };

    /// <summary>Statements that never run inside a user transaction.</summary>
    private static readonly HashSet<string> NoTransaction = ["backup", "restore", "reconfigure", "use", "set", "dbcc", "checkpoint", "kill", "shutdown"];

    private static readonly HashSet<string> Defining = ["create", "alter", "drop"];

    /// <summary>Objects whose CREATE, ALTER and DROP refuse a user transaction (the words after the verb).</summary>
    private static readonly HashSet<string> DefinesServerObject = ["database", "fulltext", "availability", "endpoint", "login", "server"];

    /// <summary>The first words of a statement (lower case), skipping whitespace, comments (nested ones too), parentheses and semicolons.</summary>
    public static IReadOnlyList<string> LeadingWords(string sql, int count = 3)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var words = new List<string>(count);
        var i = 0;
        while (i < sql.Length && words.Count < count)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c) || c is '(' or ';')
            {
                i++;
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                var end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end + 1;
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i = SkipBlockComment(sql, i);
            }
            else if (char.IsLetter(c) || c is '_' or '#' or '@')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '#' or '@' or '$'))
                {
                    i++;
                }

                words.Add(sql[start..i].ToLowerInvariant());
            }
            else
            {
                break;
            }
        }

        return words;
    }

    /// <summary>The index after a /* … */ comment starting at <paramref name="start"/>; T-SQL comments nest.</summary>
    private static int SkipBlockComment(string sql, int start)
    {
        var depth = 0;
        var i = start;
        while (i < sql.Length - 1)
        {
            if (sql[i] == '/' && sql[i + 1] == '*')
            {
                depth++;
                i += 2;
            }
            else if (sql[i] == '*' && sql[i + 1] == '/')
            {
                depth--;
                i += 2;
                if (depth == 0)
                {
                    return i;
                }
            }
            else
            {
                i++;
            }
        }

        return sql.Length;
    }

    /// <summary>BEGIN TRAN[SACTION], BEGIN DISTRIBUTED TRAN, COMMIT, ROLLBACK, SAVE TRAN: the user manages the transaction.</summary>
    public static bool IsTransactionControl(string sql)
    {
        var words = LeadingWords(sql, 2);
        if (words.Count == 0)
        {
            return false;
        }

        var second = words.Count > 1 ? words[1] : string.Empty;
        return words[0] switch
        {
            "commit" or "rollback" => true,
            "begin" or "save" => second is "tran" or "transaction" or "distributed",
            _ => false,
        };
    }

    /// <summary>Changes data or structure (Smart transaction mode opens a transaction for these).</summary>
    public static bool IsModifying(string sql)
    {
        var words = LeadingWords(sql, 1);
        return words.Count > 0 && Modifying.Contains(words[0]);
    }

    /// <summary>Statements SQL Server refuses inside a user transaction (database creation and options, backups, RECONFIGURE).</summary>
    public static bool StartsNoTransaction(string sql)
    {
        var words = LeadingWords(sql, 2);
        if (words.Count == 0)
        {
            return true;
        }

        var second = words.Count > 1 ? words[1] : string.Empty;
        return NoTransaction.Contains(words[0]) || (Defining.Contains(words[0]) && DefinesServerObject.Contains(second));
    }

    /// <summary>A query whose result may be edited: it reads its rows' source tables and keys (SqlClient's key information).</summary>
    public static bool IsQuery(string sql)
    {
        var words = LeadingWords(sql, 1);
        return words.Count > 0 && words[0] is "select" or "with";
    }

    /// <summary>The text may begin, end or change how transactions work (anywhere in a batch, not only at its start).</summary>
    public static bool TouchesTransactions(string sql) => TransactionWords().IsMatch(sql);

    [GeneratedRegex(@"\b(TRAN|TRANSACTION|COMMIT|ROLLBACK|IMPLICIT_TRANSACTIONS|XACT_ABORT)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TransactionWords();

    /// <summary>The 1-based character position where line <paramref name="line"/> (1-based) of <paramref name="sql"/> starts, or null beyond the text.</summary>
    public static int? LineStart(string sql, int line)
    {
        if (line < 1)
        {
            return null;
        }

        var start = 0;
        for (var i = 1; i < line; i++)
        {
            var end = sql.IndexOf('\n', start);
            if (end < 0)
            {
                return null;
            }

            start = end + 1;
        }

        return start + 1;
    }
}
