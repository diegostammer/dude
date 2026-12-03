namespace Dude.Drivers.PostgreSql;

/// <summary>Cheap lexical checks on statement text (leading keywords, ignoring comments), for transaction handling.</summary>
internal static class SqlText
{
    private static readonly HashSet<string> TransactionControl = new(StringComparer.OrdinalIgnoreCase)
    {
        "begin", "start", "commit", "end", "rollback", "abort", "savepoint", "release", "prepare",
    };

    private static readonly HashSet<string> Modifying = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "merge", "create", "alter", "drop", "truncate", "grant", "revoke", "comment", "copy",
        "call", "do", "lock", "refresh", "reindex", "cluster", "security", "import", "reassign", "rename",
    };

    /// <summary>The first words of a statement (lower case), skipping whitespace, comments and parentheses.</summary>
    public static IReadOnlyList<string> LeadingWords(string sql, int count = 3)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var words = new List<string>(count);
        var i = 0;
        while (i < sql.Length && words.Count < count)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c) || c == '(')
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
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_'))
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

    /// <summary>BEGIN, COMMIT, ROLLBACK, SAVEPOINT and friends: the user manages the transaction.</summary>
    public static bool IsTransactionControl(string sql)
    {
        var words = LeadingWords(sql, 2);
        if (words.Count == 0)
        {
            return false;
        }

        // "PREPARE name AS …" is a prepared statement; only "PREPARE TRANSACTION" ends a transaction.
        return words[0] == "prepare" ? words.Count > 1 && words[1] == "transaction" : TransactionControl.Contains(words[0]);
    }

    /// <summary>Changes data or structure (Smart transaction mode opens a transaction for these).</summary>
    public static bool IsModifying(string sql)
    {
        var words = LeadingWords(sql, 1);
        if (words.Count == 0)
        {
            return false;
        }

        if (Modifying.Contains(words[0]))
        {
            return true;
        }

        // WITH … INSERT/UPDATE/DELETE/MERGE, and SELECT … INTO new_table.
        var text = sql.ToLowerInvariant();
        return words[0] switch
        {
            "with" => ContainsWord(text, "insert") || ContainsWord(text, "update") || ContainsWord(text, "delete") || ContainsWord(text, "merge"),
            "select" => ContainsWord(text, "into"),
            _ => false,
        };
    }

    /// <summary>Statements PostgreSQL refuses inside a transaction block.</summary>
    public static bool CannotRunInTransaction(string sql)
    {
        var words = LeadingWords(sql, 3);
        if (words.Count == 0)
        {
            return false;
        }

        var text = sql.ToLowerInvariant();
        return words[0] switch
        {
            "vacuum" => true,
            "create" or "drop" => words.Count > 1 && (words[1] is "database" or "tablespace" || (words[1] == "index" && ContainsWord(text, "concurrently")) || (words[1] == "subscription")),
            "alter" => words.Count > 1 && (words[1] == "system" || (words[1] == "database" && ContainsWord(text, "tablespace"))),
            "reindex" => ContainsWord(text, "concurrently") || (words.Count > 1 && words[1] is "database" or "system"),
            _ => false,
        };
    }

    /// <summary>Mentions the search path (SET search_path, SET SCHEMA), so the current schema must be re-read.</summary>
    public static bool ChangesSchema(string sql) =>
        sql.Contains("search_path", StringComparison.OrdinalIgnoreCase) || ContainsWord(sql.ToLowerInvariant(), "schema") && LeadingWords(sql, 1) is ["set" or "reset"];

    /// <summary>The text may create or change data types (CREATE/ALTER TYPE, DOMAIN, EXTENSION), which Npgsql must reload to read.</summary>
    public static bool DefinesTypes(string sql)
    {
        var lower = sql.ToLowerInvariant();
        return (ContainsWord(lower, "create") || ContainsWord(lower, "alter"))
            && (ContainsWord(lower, "type") || ContainsWord(lower, "domain") || ContainsWord(lower, "extension"));
    }

    private static bool ContainsWord(string lowerText, string word)
    {
        var index = 0;
        while ((index = lowerText.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            var before = index == 0 || !IsWordChar(lowerText[index - 1]);
            var after = index + word.Length >= lowerText.Length || !IsWordChar(lowerText[index + word.Length]);
            if (before && after)
            {
                return true;
            }

            index += word.Length;
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int SkipBlockComment(string sql, int start)
    {
        var depth = 0;
        var i = start;
        while (i < sql.Length)
        {
            if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                depth++;
                i += 2;
            }
            else if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/')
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

        return i;
    }
}
