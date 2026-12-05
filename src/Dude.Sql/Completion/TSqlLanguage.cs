using Dude.Sdk.Dialects;

namespace Dude.Sql.Completion;

/// <summary>
/// The words of SQL Server by version (2008 to 2025) and of Azure SQL, for completion. Each entry reads "WORDS|versions|azure":
/// versions is the first major version with the word on premises (10 is SQL Server 2008, 11 is 2012, 13 is 2016, 16 is
/// 2022, 17 is 2025), "-N" the major version that removed it, "-" never, empty every version; azure is "-" when Azure SQL
/// Database lacks it (server-level statements, SQL Server Agent, files on disk), empty when it has it. Managed Instance
/// speaks the latest on-premises language. A dialect not tied to a server offers every word.
/// </summary>
public static class TSqlLanguage
{
    /// <summary>Statements offered at the start of a statement.</summary>
    internal static readonly string[] Statements =
    [
        "SELECT", "INSERT INTO", "UPDATE", "DELETE FROM", "MERGE", "WITH", "CREATE", "CREATE OR ALTER|13|", "ALTER", "DROP",
        "TRUNCATE TABLE", "DECLARE", "SET", "IF", "ELSE", "WHILE", "BEGIN", "END", "BEGIN TRAN", "BEGIN TRANSACTION", "BEGIN TRY",
        "END TRY", "BEGIN CATCH", "END CATCH", "COMMIT", "ROLLBACK", "SAVE TRANSACTION", "EXEC", "EXECUTE", "PRINT", "RAISERROR",
        "THROW|11|", "RETURN", "BREAK", "CONTINUE", "GOTO", "WAITFOR", "USE||-", "GRANT", "REVOKE", "DENY", "BACKUP DATABASE||-",
        "BACKUP LOG||-", "RESTORE DATABASE||-", "RESTORE LOG||-", "DBCC", "KILL", "SHUTDOWN||-", "CHECKPOINT", "RECONFIGURE||-",
        "OPEN", "FETCH NEXT FROM", "CLOSE", "DEALLOCATE", "BULK INSERT", "UPDATE STATISTICS", "ENABLE TRIGGER", "DISABLE TRIGGER",
        "EXECUTE AS", "REVERT", "SEND ON CONVERSATION", "RECEIVE", "WITH XMLNAMESPACES", "ALTER DATABASE SCOPED CONFIGURATION|13|",
        "CREATE EXTERNAL MODEL|17|", "GO",
    ];

    /// <summary>Clauses.</summary>
    internal static readonly string[] Clauses =
    [
        "FROM", "WHERE", "GROUP BY", "HAVING", "ORDER BY", "OFFSET|11|", "FETCH NEXT|11|", "JOIN", "LEFT JOIN", "INNER JOIN",
        "RIGHT JOIN", "FULL JOIN", "CROSS JOIN", "CROSS APPLY", "OUTER APPLY", "ON", "UNION", "UNION ALL", "EXCEPT", "INTERSECT",
        "OUTPUT", "TOP", "PIVOT", "UNPIVOT", "FOR XML PATH", "FOR XML AUTO", "FOR XML RAW", "FOR JSON PATH|13|", "FOR JSON AUTO|13|",
        "FOR SYSTEM_TIME|13|", "OPTION", "WINDOW|16|", "TABLESAMPLE", "INTO", "WITH (NOLOCK)", "GROUPING SETS", "ROLLUP", "CUBE",
    ];

    /// <summary>Operators and expression words.</summary>
    internal static readonly string[] Expressions =
    [
        "AND", "OR", "NOT", "IN", "IS", "NULL", "LIKE", "BETWEEN", "EXISTS", "CASE", "WHEN", "THEN", "ELSE", "END", "AS", "DISTINCT",
        "ALL", "ANY", "SOME", "COLLATE", "OVER", "PARTITION BY", "WITHIN GROUP", "AT TIME ZONE|13|", "IS DISTINCT FROM|16|",
        "IS NOT DISTINCT FROM|16|",
    ];

    /// <summary>What may follow SET.</summary>
    internal static readonly string[] SetOptions =
    [
        "NOCOUNT ON", "NOCOUNT OFF", "XACT_ABORT ON", "XACT_ABORT OFF", "ANSI_NULLS ON", "QUOTED_IDENTIFIER ON", "QUOTED_IDENTIFIER OFF",
        "ANSI_PADDING ON", "ANSI_WARNINGS ON", "ARITHABORT ON", "CONCAT_NULL_YIELDS_NULL ON", "IMPLICIT_TRANSACTIONS ON",
        "STATISTICS IO ON", "STATISTICS TIME ON", "STATISTICS XML ON", "STATISTICS PROFILE ON", "SHOWPLAN_XML ON", "SHOWPLAN_TEXT ON",
        "SHOWPLAN_ALL ON", "NOEXEC ON", "PARSEONLY ON", "FMTONLY ON|-11|", "IDENTITY_INSERT", "TRANSACTION ISOLATION LEVEL",
        "ROWCOUNT", "TEXTSIZE", "LOCK_TIMEOUT", "DEADLOCK_PRIORITY", "DATEFIRST", "DATEFORMAT", "LANGUAGE", "CONTEXT_INFO",
        "NUMERIC_ROUNDABORT OFF", "FORCEPLAN ON",
    ];

    /// <summary>Functions whose availability depends on the version or on Azure SQL (others: every version).</summary>
    internal static readonly string[] VersionedFunctions =
    [
        "choose|11|", "concat|11|", "datefromparts|11|", "datetime2fromparts|11|", "datetimefromparts|11|", "datetimeoffsetfromparts|11|",
        "eomonth|11|", "first_value|11|", "format|11|", "iif|11|", "lag|11|", "last_value|11|", "lead|11|", "cume_dist|11|", "parse|11|",
        "percent_rank|11|", "percentile_cont|11|", "percentile_disc|11|", "smalldatetimefromparts|11|", "timefromparts|11|",
        "try_cast|11|", "try_convert|11|", "try_parse|11|", "compress|13|", "decompress|13|", "datediff_big|13|", "isjson|13|",
        "json_modify|13|", "json_query|13|", "json_value|13|", "openjson|13|", "session_context|13|", "string_escape|13|",
        "string_split|13|", "concat_ws|14|", "string_agg|14|", "translate|14|", "trim|14|", "approx_count_distinct|15|",
        "approx_percentile_cont|16|", "approx_percentile_disc|16|", "bit_count|16|", "date_bucket|16|", "datetrunc|16|",
        "generate_series|16|", "get_bit|16|", "greatest|16|", "json_array|16|", "json_object|16|", "json_path_exists|16|", "least|16|",
        "left_shift|16|", "right_shift|16|", "set_bit|16|", "base64_decode|17|", "base64_encode|17|", "current_date|17|",
        "edit_distance|17|", "edit_distance_similarity|17|", "jaro_winkler_distance|17|", "jaro_winkler_similarity|17|",
        "json_arrayagg|17|", "json_objectagg|17|", "product|17|", "regexp_count|17|", "regexp_instr|17|", "regexp_like|17|",
        "regexp_matches|17|", "regexp_replace|17|", "regexp_split_to_table|17|", "regexp_substr|17|", "unistr|17|",
        "vector_distance|17|", "vector_norm|17|", "vector_normalize|17|", "vectorproperty|17|", "ai_generate_chunks|17|",
        "ai_generate_embeddings|17|", "vector_search|-|",
    ];

    /// <summary>Data types whose availability depends on the version.</summary>
    internal static readonly string[] VersionedTypes = ["json|17|", "vector|17|"];

    /// <summary>System procedures offered after EXEC.</summary>
    internal static readonly string[] SystemProcedures =
    [
        "sp_help", "sp_helptext", "sp_helpindex", "sp_helpconstraint", "sp_helpdb||-", "sp_helpfile", "sp_helpfilegroup", "sp_helpuser",
        "sp_helprole", "sp_helprolemember", "sp_helprotect", "sp_helplogins||-", "sp_helpserver||-", "sp_who", "sp_who2", "sp_lock",
        "sp_columns", "sp_tables", "sp_stored_procedures", "sp_fkeys", "sp_pkeys", "sp_statistics", "sp_rename", "sp_executesql",
        "sp_configure||-", "sp_spaceused", "sp_depends", "sp_addrolemember", "sp_droprolemember", "sp_addsrvrolemember||-",
        "sp_settriggerorder", "sp_recompile", "sp_refreshview", "sp_refreshsqlmodule", "sp_updatestats",
        "sp_describe_first_result_set|11|", "sp_describe_undeclared_parameters|11|", "sp_getapplock", "sp_releaseapplock",
        "sp_set_session_context|13|", "sp_readerrorlog||-", "sp_cycle_errorlog||-", "sp_add_job||-", "sp_add_jobstep||-",
        "sp_add_jobschedule||-", "sp_start_job||-", "sp_stop_job||-", "sp_help_job||-", "sp_send_dbmail||-", "sp_addlinkedserver||-",
        "sp_addlinkedsrvlogin||-", "sp_testlinkedserver||-", "sp_serveroption||-", "sp_query_store_force_plan|13|",
        "sp_query_store_unforce_plan|13|", "sp_query_store_flush_db|13|", "sp_query_store_remove_query|13|",
        "sp_query_store_reset_exec_stats|13|", "sp_set_firewall_rule|-|", "sp_delete_firewall_rule|-|",
        "sp_set_database_firewall_rule|-|", "sp_delete_database_firewall_rule|-|", "sp_invoke_external_rest_endpoint|17|",
        "sp_change_users_login||-", "sp_validatelogins||-", "sp_procoption||-", "sp_monitor||-", "sp_server_info", "sp_attach_db||-",
        "sp_detach_db||-", "sp_addextendedproperty", "sp_dropextendedproperty", "sp_updateextendedproperty", "sp_create_plan_guide",
        "sp_xml_preparedocument", "sp_xml_removedocument", "sp_execute_external_script|13|-", "sp_estimate_data_compression_savings",
        "sp_add_data_file_recover_suspect_db||-", "sp_dboption|-11|-", "xp_cmdshell||-", "xp_readerrorlog||-", "xp_fixeddrives||-",
        "xp_logininfo||-", "xp_msver||-",
    ];

    /// <summary>System functions written @@name.</summary>
    internal static readonly string[] SystemFunctions =
    [
        "@@ROWCOUNT", "@@ERROR", "@@IDENTITY", "@@TRANCOUNT", "@@VERSION", "@@SPID", "@@SERVERNAME", "@@SERVICENAME", "@@FETCH_STATUS",
        "@@DATEFIRST", "@@LANGUAGE", "@@LANGID", "@@LOCK_TIMEOUT", "@@MAX_CONNECTIONS", "@@MAX_PRECISION", "@@NESTLEVEL", "@@OPTIONS",
        "@@PROCID", "@@REMSERVER", "@@TEXTSIZE", "@@DBTS", "@@CONNECTIONS", "@@CPU_BUSY", "@@IDLE", "@@IO_BUSY", "@@PACKET_ERRORS",
        "@@PACK_RECEIVED", "@@PACK_SENT", "@@TIMETICKS", "@@TOTAL_ERRORS", "@@TOTAL_READ", "@@TOTAL_WRITE", "@@CURSOR_ROWS",
        "@@MICROSOFTVERSION",
    ];

    /// <summary>True when <paramref name="dialect"/> is Transact-SQL.</summary>
    public static bool Applies(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Name == TSqlDialect.DialectName;
    }

    /// <summary>The words of <paramref name="entries"/> the dialect's server has.</summary>
    public static IEnumerable<string> Available(IEnumerable<string> entries, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(dialect);
        return entries.Select(Parse).Where(e => Has(e, dialect)).Select(e => e.Word);
    }

    /// <summary>Statements that may start a statement on the dialect's server.</summary>
    public static IEnumerable<string> StatementStarts(SqlDialect dialect) => Available(Statements, dialect);

    /// <summary>Built-in functions of the dialect's server: the dialect's list less what the version lacks.</summary>
    public static IEnumerable<string> Functions(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return Words(dialect, dialect.Functions, FunctionEntries);
    }

    /// <summary>Data types of the dialect's server.</summary>
    public static IEnumerable<string> DataTypes(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return Words(dialect, dialect.DataTypes, TypeEntries);
    }

    /// <summary>System procedures of the dialect's server.</summary>
    public static IEnumerable<string> Procedures(SqlDialect dialect) => Available(SystemProcedures, dialect);

    /// <summary>
    /// The first major version that has the built-in function <paramref name="name"/>, when the dialect's server lacks it
    /// (STRING_AGG on SQL Server 2016 gives 14); null when the server has it or the name is no versioned function.
    /// </summary>
    public static int? MissingFunctionSince(string name, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dialect);
        return FunctionEntries.TryGetValue(name, out var entry) && !Has(entry, dialect) && entry.Versions.Length > 0 && char.IsAsciiDigit(entry.Versions[0])
            ? int.Parse(entry.Versions, System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>The release name of a SQL Server major version: 10 is "2008", 17 is "2025".</summary>
    public static string ReleaseName(int major) =>
        major is >= 10 and <= 17 ? Releases[major - 10] : major.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] Releases = ["2008", "2012", "2014", "2016", "2017", "2019", "2022", "2025"];

    private static readonly Dictionary<string, Entry> FunctionEntries = VersionedFunctions.Select(Parse).ToDictionary(e => e.Word, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Entry> TypeEntries = VersionedTypes.Select(Parse).ToDictionary(e => e.Word, StringComparer.OrdinalIgnoreCase);

    /// <summary>The dialect's words without the versioned ones, plus the versioned ones the server has.</summary>
    private static IEnumerable<string> Words(SqlDialect dialect, IEnumerable<string> words, Dictionary<string, Entry> entries)
    {
        var available = entries.Values.Where(e => Has(e, dialect)).Select(e => e.Word);
        return words.Where(w => !entries.ContainsKey(w)).Concat(available).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);
    }

    private sealed record Entry(string Word, string Versions, string Azure);

    private static Entry Parse(string entry)
    {
        var parts = entry.Split('|');
        return parts.Length == 1 ? new Entry(entry, string.Empty, string.Empty) : new Entry(parts[0], parts[1], parts[2]);
    }

    /// <summary>
    /// True when the dialect's server has the entry: on Azure SQL Database when its azure field allows it, elsewhere when
    /// the language version is in its range; a dialect not tied to a server has every word.
    /// </summary>
    private static bool Has(Entry entry, SqlDialect dialect)
    {
        var tsql = dialect as TSqlDialect;
        if (tsql?.IsAzureSqlDatabase == true)
        {
            return entry.Azure != "-";
        }

        var version = tsql?.LanguageVersion;
        if (version is null)
        {
            return true;
        }

        if (entry.Versions == "-")
        {
            return false;
        }

        var dash = entry.Versions.IndexOf('-', StringComparison.Ordinal);
        var since = dash < 0 ? entry.Versions : entry.Versions[..dash];
        var until = dash < 0 ? string.Empty : entry.Versions[(dash + 1)..];
        return (since.Length == 0 || version >= int.Parse(since, System.Globalization.CultureInfo.InvariantCulture))
            && (until.Length == 0 || version < int.Parse(until, System.Globalization.CultureInfo.InvariantCulture));
    }
}
