namespace Dude.Drivers.MySql;

/// <summary>Cheap lexical checks on statement text (leading keywords, ignoring comments), for transaction handling.</summary>
internal static class MySqlText
{
    private static readonly HashSet<string> TransactionControl = new(StringComparer.OrdinalIgnoreCase)
    {
        "begin", "start", "commit", "rollback", "savepoint", "release", "xa",
    };

    private static readonly HashSet<string> Modifying = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "replace", "load", "call", "do", "handler", "import",
    };

    /// <summary>
    /// Statements that commit the open transaction themselves (MySQL's implicit commit), and SET, which may change the
    /// next transaction's characteristics and so must run before one starts.
    /// </summary>
    private static readonly HashSet<string> NoTransaction = new(StringComparer.OrdinalIgnoreCase)
    {
        "create", "alter", "drop", "rename", "truncate", "grant", "revoke", "lock", "unlock", "analyze", "optimize", "repair",
        "check", "checksum", "flush", "reset", "install", "uninstall", "cache", "set",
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
            else if ((c == '-' && i + 2 < sql.Length && sql[i + 1] == '-' && char.IsWhiteSpace(sql[i + 2])) || c == '#')
            {
                var end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end + 1;
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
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

    /// <summary>START TRANSACTION, BEGIN, COMMIT, ROLLBACK, SAVEPOINT, XA: the user manages the transaction.</summary>
    public static bool IsTransactionControl(string sql)
    {
        var words = LeadingWords(sql, 2);
        return words.Count > 0 && TransactionControl.Contains(words[0]) && !(words[0] == "begin" && words.Count > 1 && words[1] == "not");
    }

    /// <summary>Changes data (Smart transaction mode opens a transaction for these).</summary>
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

        var text = sql.ToLowerInvariant();
        return words[0] switch
        {
            "with" => ContainsWord(text, "insert") || ContainsWord(text, "update") || ContainsWord(text, "delete"),
            "select" => ContainsWord(text, "for") && ContainsWord(text, "update"),
            _ => false,
        };
    }

    /// <summary>DDL and administration statements commit on their own, and SET goes before a transaction: none is opened for them.</summary>
    public static bool StartsNoTransaction(string sql)
    {
        var words = LeadingWords(sql, 1);
        return words.Count > 0 && NoTransaction.Contains(words[0]);
    }

    /// <summary>USE, or dropping a database, changes the current database.</summary>
    public static bool ChangesDatabase(string sql)
    {
        var words = LeadingWords(sql, 2);
        return words.Count > 0 && (words[0] == "use" || (words[0] == "drop" && words.Count > 1 && words[1] is "database" or "schema"));
    }

    /// <summary>SHOW WARNINGS, SHOW ERRORS and GET DIAGNOSTICS read the diagnostics themselves.</summary>
    public static bool IsDiagnostics(string sql)
    {
        var words = LeadingWords(sql, 3);
        // SHOW COUNT(*) WARNINGS stops at the parenthesis: COUNT is only ever followed by WARNINGS or ERRORS.
        return words.Count > 1 && ((words[0] == "show" && words[1] is "warnings" or "errors" or "count") || (words[0] == "get" && words[1] is "diagnostics" or "current" or "stacked"));
    }

    /// <summary>The server's summary for a statement that changed rows, e.g. "UPDATE 3".</summary>
    public static string? CommandTag(string sql, long rows)
    {
        var words = LeadingWords(sql, 1);
        return words.Count > 0 && Modifying.Contains(words[0]) && words[0] is not ("call" or "do" or "handler" or "import")
            ? $"{words[0].ToUpperInvariant()} {rows}"
            : null;
    }

    /// <summary>Whether <paramref name="word"/> occurs as a whole word in <paramref name="lowerText"/>.</summary>
    private static bool ContainsWord(string lowerText, string word)
    {
        // Spaces around the text give every occurrence a character before and after it.
        var text = " " + lowerText + " ";
        var index = 0;
        while ((index = text.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            if (!IsWordChar(text[index - 1]) && !IsWordChar(text[index + word.Length]))
            {
                return true;
            }

            index += word.Length;
        }

        return false;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}
