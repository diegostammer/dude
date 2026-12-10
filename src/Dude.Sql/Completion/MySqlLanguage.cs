using Dude.Sdk.Dialects;

namespace Dude.Sql.Completion;

/// <summary>
/// The words of MySQL and MariaDB by server version: statements, functions, data types, SHOW targets and system
/// variables, for completion. Each entry reads "WORDS|mysql|mariadb", where a version is the first release with the
/// word, "-" means never, a version after "-" is the release that removed it, and an empty field means every version.
/// A dialect not tied to a server (no product) offers the words of both products; without a version, every version's.
/// </summary>
public static class MySqlLanguage
{
    /// <summary>Statements offered at the start of a statement.</summary>
    internal static readonly string[] Statements =
    [
        "SELECT", "INSERT INTO", "INSERT IGNORE INTO", "REPLACE INTO", "UPDATE", "DELETE FROM", "WITH|8.0|10.2.1", "TABLE|8.0.19|-",
        "VALUES|8.0.19|10.3.3", "CREATE", "ALTER", "DROP", "TRUNCATE TABLE", "RENAME TABLE", "EXPLAIN", "EXPLAIN ANALYZE|8.0.18|-",
        "ANALYZE|-|10.1", "ANALYZE TABLE", "OPTIMIZE TABLE", "CHECK TABLE", "REPAIR TABLE", "CHECKSUM TABLE", "DESCRIBE", "SHOW", "USE",
        "SET", "CALL", "DO", "START TRANSACTION", "BEGIN", "BEGIN NOT ATOMIC|-|10.1.1", "COMMIT", "ROLLBACK", "SAVEPOINT",
        "RELEASE SAVEPOINT", "LOCK TABLES", "UNLOCK TABLES", "GRANT", "REVOKE", "FLUSH", "KILL", "LOAD DATA", "PREPARE", "EXECUTE",
        "DEALLOCATE PREPARE", "HANDLER", "HELP", "XA START", "SIGNAL", "INSTALL PLUGIN", "UNINSTALL PLUGIN", "INSTALL COMPONENT|8.0|-",
        "CLONE|8.0.17|-", "RESTART|8.0.4|-", "SHUTDOWN|5.7.9|10.0.4", "IMPORT TABLE|8.0|-", "DELIMITER",
    ];

    /// <summary>What may follow SHOW.</summary>
    internal static readonly string[] ShowTargets =
    [
        "DATABASES", "TABLES", "FULL TABLES", "TABLE STATUS", "COLUMNS FROM", "FULL COLUMNS FROM", "INDEX FROM", "CREATE TABLE", "CREATE VIEW",
        "CREATE PROCEDURE", "CREATE FUNCTION", "CREATE TRIGGER", "CREATE EVENT", "CREATE DATABASE", "CREATE USER|5.7.6|10.2", "PROCESSLIST",
        "FULL PROCESSLIST", "VARIABLES", "GLOBAL VARIABLES", "SESSION VARIABLES", "STATUS", "GLOBAL STATUS", "WARNINGS", "ERRORS", "ENGINES",
        "ENGINE INNODB STATUS", "GRANTS", "PRIVILEGES", "PLUGINS", "TRIGGERS", "EVENTS", "PROCEDURE STATUS", "FUNCTION STATUS", "OPEN TABLES",
        "CHARACTER SET", "COLLATION", "BINARY LOGS", "MASTER STATUS|-8.4|", "BINARY LOG STATUS|8.2|-", "SLAVE STATUS|-8.4|",
        "REPLICA STATUS|8.0.22|10.5.1", "REPLICAS|8.0.22|10.5.1", "PROFILES|5.0.37|", "EXPLAIN FOR|-|10.9", "EXPLAIN|-|10.0", "PACKAGE STATUS|-|10.3.5",
        "CREATE SEQUENCE|-|10.3", "CREATE PACKAGE|-|10.3.5",
    ];

    /// <summary>Operators and expression words.</summary>
    internal static readonly string[] Expressions =
    [
        "AND", "OR", "XOR", "NOT", "IN", "IS", "NULL", "LIKE", "REGEXP", "RLIKE", "SOUNDS LIKE", "BETWEEN", "EXISTS", "CASE", "WHEN", "THEN", "ELSE",
        "END", "AS", "DISTINCT", "TRUE", "FALSE", "DIV", "MOD", "INTERVAL", "BINARY", "COLLATE", "MEMBER OF|8.0.17|-",
    ];

    /// <summary>Clauses.</summary>
    internal static readonly string[] Clauses =
    [
        "FROM", "WHERE", "GROUP BY", "WITH ROLLUP", "HAVING", "ORDER BY", "LIMIT", "OFFSET", "JOIN", "LEFT JOIN", "INNER JOIN", "RIGHT JOIN",
        "CROSS JOIN", "NATURAL JOIN", "STRAIGHT_JOIN", "ON", "USING", "UNION", "UNION ALL", "EXCEPT|8.0.31|10.3", "INTERSECT|8.0.31|10.3",
        "RETURNING|-|10.5", "WINDOW|8.0|10.2", "FOR UPDATE", "FOR SHARE|8.0.1|-", "LOCK IN SHARE MODE", "ON DUPLICATE KEY UPDATE", "INTO OUTFILE",
        "PARTITION",
    ];

    /// <summary>What may follow SET.</summary>
    internal static readonly string[] SetWords =
    [
        "GLOBAL", "SESSION", "PERSIST|8.0|-", "PERSIST_ONLY|8.0|-", "NAMES", "CHARACTER SET", "TRANSACTION", "PASSWORD", "ROLE|8.0|10.0.5",
        "DEFAULT ROLE|8.0|10.1.1", "STATEMENT|-|10.1.2",
    ];

    /// <summary>Functions whose availability depends on the product and version (others: every version of both).</summary>
    internal static readonly string[] VersionedFunctions =
    [
        "any_value|5.7.5|-", "bin_to_uuid|8.0|-", "uuid_to_bin|8.0|-", "is_uuid|8.0|-", "json_array|5.7.8|10.2.3", "json_arrayagg|5.7.22|10.5",
        "json_contains|5.7.8|10.2.3", "json_extract|5.7.8|10.2.3", "json_keys|5.7.8|10.2.3", "json_object|5.7.8|10.2.3",
        "json_objectagg|5.7.22|10.5", "json_set|5.7.8|10.2.3", "json_table|8.0.4|10.6", "json_unquote|5.7.8|10.2.3", "json_valid|5.7.8|10.2.3",
        "json_value|8.0.21|10.2.3", "json_overlaps|8.0.17|10.9", "json_schema_valid|8.0.17|11.1", "json_pretty|5.7.22|10.10",
        "json_detailed|-|10.2.4", "json_normalize|-|10.7", "json_equals|-|10.7", "json_query|-|10.2.3", "json_exists|-|10.2.3",
        "json_merge_patch|5.7.22|10.2.25", "json_search|5.7.8|10.2.3", "json_length|5.7.8|10.2.3", "json_type|5.7.8|10.2.3",
        "json_insert|5.7.8|10.2.3", "json_replace|5.7.8|10.2.3", "json_remove|5.7.8|10.2.3", "json_depth|5.7.8|10.2.3",
        "json_quote|5.7.8|10.2.3", "json_array_append|5.7.9|10.2.3", "regexp_instr|8.0.4|10.0.5", "regexp_like|8.0.4|-",
        "regexp_replace|8.0.4|10.0.5", "regexp_substr|8.0.4|10.0.5", "row_number|8.0|10.2", "rank|8.0|10.2", "dense_rank|8.0|10.2",
        "lag|8.0|10.2", "lead|8.0|10.2", "first_value|8.0|10.2", "last_value|8.0|10.2", "nth_value|8.0|10.2", "ntile|8.0|10.2",
        "percent_rank|8.0|10.2", "cume_dist|8.0|10.2", "password|-8.0.11|", "random_bytes|5.6.17|10.10", "format_bytes|8.0.16|-",
        "format_pico_time|8.0.16|-", "ps_current_thread_id|8.0.16|-", "ps_thread_id|8.0.16|-", "statement_digest|8.0.4|-",
        "statement_digest_text|8.0.4|-", "grouping|8.0.1|-", "roles_graphml|8.0|-", "current_role|8.0|10.0.5", "nextval|-|10.3",
        "lastval|-|10.3", "setval|-|10.3", "sys_guid|-|10.6.1", "natural_sort_key|-|10.7", "sformat|-|10.7", "column_create|-|",
        "column_get|-|", "column_json|-|10.0.1", "decode_histogram|-|10.0.2", "median|-|10.3.3", "percentile_cont|-|10.3.3",
        "percentile_disc|-|10.3.3", "to_char|-|10.6.1", "add_months|-|10.6.1", "chr|-|10.3.1", "uuid_v4|-|11.7", "uuid_v7|-|11.7",
        "vec_fromtext|-|11.7", "vec_totext|-|11.7", "vec_distance|-|11.7", "string_to_vector|9.0|-", "vector_to_string|9.0|-",
        "vector_dim|9.0|-",
    ];

    /// <summary>Data types whose availability depends on the product and version.</summary>
    internal static readonly string[] VersionedTypes =
    [
        "json|5.7.8|10.2.7", "inet6|-|10.5", "inet4|-|10.10", "uuid|-|10.7", "vector|9.0|11.7",
    ];

    /// <summary>System variables offered after @@ and SET.</summary>
    internal static readonly string[] SystemVariables =
    [
        "autocommit", "sql_mode", "max_connections", "character_set_client", "character_set_connection", "character_set_results",
        "character_set_server", "character_set_database", "collation_connection", "collation_server", "collation_database", "time_zone",
        "system_time_zone", "transaction_isolation|5.7.20|11.1.1", "tx_isolation|-8.0|", "transaction_read_only|5.7.20|11.1.1",
        "tx_read_only|-8.0|", "innodb_buffer_pool_size", "innodb_log_file_size", "innodb_redo_log_capacity|8.0.30|-",
        "innodb_flush_log_at_trx_commit", "innodb_file_per_table", "innodb_lock_wait_timeout", "innodb_dedicated_server|8.0.3|-",
        "max_allowed_packet", "wait_timeout", "interactive_timeout", "net_read_timeout", "net_write_timeout", "version", "version_comment",
        "version_compile_os", "hostname", "port", "socket", "datadir", "basedir", "tmpdir", "foreign_key_checks", "unique_checks",
        "sql_safe_updates", "sql_select_limit", "max_execution_time|5.7.8|-", "max_statement_time|-|10.1.1", "lower_case_table_names",
        "default_storage_engine", "sync_binlog", "log_bin", "binlog_format", "binlog_row_image", "server_id", "server_uuid|5.6|-",
        "gtid_mode|5.6.5|-", "gtid_strict_mode|-|10.0.8", "gtid_current_pos|-|10.0.2", "read_only", "super_read_only|5.7.8|-",
        "event_scheduler", "performance_schema", "long_query_time", "slow_query_log", "slow_query_log_file", "general_log",
        "general_log_file", "log_error", "sort_buffer_size", "join_buffer_size", "tmp_table_size", "max_heap_table_size",
        "table_open_cache", "thread_cache_size", "explicit_defaults_for_timestamp|5.6.6|10.1.8", "default_authentication_plugin|5.6.6-8.4|-",
        "authentication_policy|8.0.27|-", "group_concat_max_len", "last_insert_id", "identity", "insert_id", "error_count", "warning_count",
        "timestamp", "pseudo_thread_id", "optimizer_switch", "optimizer_trace", "cte_max_recursion_depth|8.0.3|-",
        "max_recursive_iterations|-|10.2.2", "wsrep_on|-|10.1", "system_versioning_alter_history|-|10.3.4",
        "sql_require_primary_key|8.0.13|-", "require_secure_transport|5.7.8|10.5.2", "admin_port|8.0.14|-", "mysqlx_port|5.7.12|-",
        "skip_name_resolve", "ssl_ca", "ssl_cert", "ssl_key", "tls_version", "have_ssl", "max_user_connections", "open_files_limit",
        "innodb_version", "innodb_strict_mode", "default_tmp_storage_engine", "big_tables", "sql_log_bin", "sql_notes", "sql_warnings",
        "sql_auto_is_null", "sql_big_selects", "sql_quote_show_create", "div_precision_increment", "lc_time_names", "lc_messages",
        "local_infile", "secure_file_priv", "init_connect", "query_cache_type|-8.0|", "query_cache_size|-8.0|",
        "histogram_generation_max_mem_size|8.0.2|-", "generated_random_password_length|8.0.18|-", "block_encryption_mode",
        "default_password_lifetime|5.7.4|10.4.3", "disconnect_on_expired_password", "session_track_gtids|5.7.6|-",
        "session_track_schema", "session_track_state_change", "session_track_system_variables", "session_track_transaction_info",
        "transaction_alloc_block_size", "updatable_views_with_limit", "windowing_use_high_precision|8.0.2|-", "aria_pagecache_buffer_size|-|",
        "log_slow_verbosity|-|", "use_stat_tables|-|10.0.1", "histogram_size|-|10.0.2",
    ];

    /// <summary>True when <paramref name="dialect"/> is MySQL's or MariaDB's.</summary>
    public static bool Applies(SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Name == "MySQL";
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

    /// <summary>Built-in functions of the dialect's server: the dialect's list less the versions' exceptions.</summary>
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

    /// <summary>System variables of the dialect's server (names without @@).</summary>
    public static IEnumerable<string> Variables(SqlDialect dialect) => Available(SystemVariables, dialect);

    private static readonly Dictionary<string, Entry> FunctionEntries = VersionedFunctions.Select(Parse).ToDictionary(e => e.Word, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Entry> TypeEntries = VersionedTypes.Select(Parse).ToDictionary(e => e.Word, StringComparer.OrdinalIgnoreCase);

    /// <summary>The dialect's words without the versioned ones, plus the versioned ones the server has.</summary>
    private static IEnumerable<string> Words(SqlDialect dialect, IEnumerable<string> words, Dictionary<string, Entry> entries)
    {
        var available = entries.Values.Where(e => Has(e, dialect)).Select(e => e.Word);
        return words.Where(w => !entries.ContainsKey(w)).Concat(available).Order(StringComparer.Ordinal);
    }

    private sealed record Entry(string Word, string MySql, string MariaDb);

    private static Entry Parse(string entry)
    {
        var parts = entry.Split('|');
        return parts.Length == 1 ? new Entry(entry, string.Empty, string.Empty) : new Entry(parts[0], parts[1], parts[2]);
    }

    private static bool Has(Entry entry, SqlDialect dialect) => dialect.Product switch
    {
        null => In(entry.MySql, null) || In(entry.MariaDb, null),
        "MariaDB" => In(entry.MariaDb, dialect.ServerVersion),
        _ => In(entry.MySql, dialect.ServerVersion),
    };

    /// <summary>True when a version range ("", "-", "8.0.4", "-8.0.11", "5.6.6-8.4") holds <paramref name="version"/> (null: any version).</summary>
    private static bool In(string range, Version? version)
    {
        if (range == "-")
        {
            return false;
        }

        var dash = range.IndexOf('-', StringComparison.Ordinal);
        var since = dash < 0 ? range : range[..dash];
        var until = dash < 0 ? string.Empty : range[(dash + 1)..];
        if (version is null)
        {
            return true;
        }

        var current = Normal(version);
        return (since.Length == 0 || current >= Normal(Version.Parse(since))) && (until.Length == 0 || current < Normal(Version.Parse(until)));
    }

    private static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
