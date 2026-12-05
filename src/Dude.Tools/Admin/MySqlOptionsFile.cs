namespace Dude.Tools.Admin;

/// <summary>One option of an options file group: <c>name</c> or <c>name = value</c>.</summary>
public sealed record OptionEntry(string Group, string Name, string? Value);

/// <summary>
/// A MySQL or MariaDB options file (my.cnf, my.ini): groups in brackets, options as <c>name</c> or <c>name = value</c>,
/// comments starting with # or ;, and <c>!include</c> / <c>!includedir</c> lines. Editing keeps every other line as it was.
/// </summary>
public sealed class MySqlOptionsFile
{
    private readonly List<string> _lines;

    private MySqlOptionsFile(IEnumerable<string> lines) => _lines = [.. lines];

    public static MySqlOptionsFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1); // the final line end
        }

        return new MySqlOptionsFile(lines);
    }

    /// <summary>Option names are the same with - or _ between words (log-bin is log_bin).</summary>
    public static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Trim().Replace('-', '_').ToLowerInvariant();
    }

    /// <summary>The groups in file order.</summary>
    public IReadOnlyList<string> Groups => [.. _lines.Select(GroupOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The options in file order (the last of a repeated option wins, as for the server).</summary>
    public IReadOnlyList<OptionEntry> Options
    {
        get
        {
            var result = new List<OptionEntry>();
            string? group = null;
            foreach (var line in _lines)
            {
                group = GroupOf(line) ?? group;
                if (group is not null && OptionOf(line) is { } option)
                {
                    result.Add(new OptionEntry(group, option.Name, option.Value));
                }
            }

            return result;
        }
    }

    /// <summary>An option's value in a group: null when absent, "" for a bare flag.</summary>
    public string? Get(string group, string name)
    {
        var key = Normalize(name);
        return Options.LastOrDefault(o => string.Equals(o.Group, group, StringComparison.OrdinalIgnoreCase) && Normalize(o.Name) == key) is { } option
            ? option.Value ?? string.Empty
            : null;
    }

    /// <summary>Sets an option (null value: a bare flag) in place, or adds it at the end of its group (adding the group when new).</summary>
    public void Set(string group, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(name);
        var text = value is null ? name.Trim() : $"{name.Trim()} = {Quote(value)}";
        var indexes = Indexes(group, name);
        if (indexes.Count > 0)
        {
            _lines[indexes[^1]] = text;
            foreach (var index in indexes.Take(indexes.Count - 1).Reverse())
            {
                _lines.RemoveAt(index);
            }

            return;
        }

        var end = EndOf(group);
        if (end < 0)
        {
            if (_lines.Count > 0 && _lines[^1].Trim().Length > 0)
            {
                _lines.Add(string.Empty);
            }

            _lines.Add($"[{group}]");
            _lines.Add(text);
            return;
        }

        // After the group's last non-blank line.
        var at = end;
        while (at > 0 && _lines[at - 1].Trim().Length == 0 && GroupOf(_lines[at - 1]) is null)
        {
            at--;
        }

        _lines.Insert(at, text);
    }

    /// <summary>Removes an option from a group; false when it was not there.</summary>
    public bool Remove(string group, string name)
    {
        var indexes = Indexes(group, name);
        foreach (var index in Enumerable.Reverse(indexes))
        {
            _lines.RemoveAt(index);
        }

        return indexes.Count > 0;
    }

    public override string ToString() => string.Concat(_lines.Select(l => l + "\n"));

    /// <summary>Values with spaces, # or ; are quoted so the rest is not read as a comment.</summary>
    private static string Quote(string value) =>
        value.Length > 0 && (value.Contains('#') || value.Contains(';') || value != value.Trim()) && !(value.StartsWith('"') && value.EndsWith('"'))
            ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
            : value;

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        // An unquoted value ends at a comment.
        var comment = value.IndexOf(" #", StringComparison.Ordinal);
        return (comment < 0 ? value : value[..comment]).TrimEnd();
    }

    /// <summary>The lines setting an option in every section of a group.</summary>
    private List<int> Indexes(string group, string name)
    {
        var key = Normalize(name);
        var result = new List<int>();
        string? current = null;
        for (var i = 0; i < _lines.Count; i++)
        {
            current = GroupOf(_lines[i]) ?? current;
            if (string.Equals(current, group, StringComparison.OrdinalIgnoreCase) && OptionOf(_lines[i]) is { } option && Normalize(option.Name) == key)
            {
                result.Add(i);
            }
        }

        return result;
    }

    /// <summary>Where a group's first section ends (the next header or the end of the file); -1 when the group is absent.</summary>
    private int EndOf(string group)
    {
        var start = _lines.FindIndex(l => string.Equals(GroupOf(l), group, StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            return -1;
        }

        var next = _lines.FindIndex(start + 1, l => GroupOf(l) is not null);
        return next < 0 ? _lines.Count : next;
    }

    private static string? GroupOf(string line)
    {
        var text = line.Trim();
        return text.StartsWith('[') && text.IndexOf(']', StringComparison.Ordinal) is var close and > 1 ? text[1..close].Trim() : null;
    }

    private static (string Name, string? Value)? OptionOf(string line)
    {
        var text = line.Trim();
        if (text.Length == 0 || "#;[!".Contains(text[0], StringComparison.Ordinal))
        {
            return null;
        }

        var equals = text.IndexOf('=', StringComparison.Ordinal);
        return equals < 0 ? (Unquote(text), null) : (text[..equals].Trim(), Unquote(text[(equals + 1)..].Trim()));
    }
}

/// <summary>Where an option belongs in the editor's tabs.</summary>
public enum OptionCategory
{
    General,
    Networking,
    InnoDb,
    Logging,
    Replication,
    Security,
    Performance,
    Other,
}

/// <summary>A server option the editor knows: its category and a short description of what it sets.</summary>
public sealed record KnownOption(string Name, OptionCategory Category, string Description, string? Example = null);

/// <summary>The common server options, by category (others found in a file show under Other).</summary>
public static class MySqlOptionsCatalog
{
    public static IReadOnlyList<KnownOption> Options { get; } =
    [
        new("port", OptionCategory.General, "TCP port the server listens on", "3306"),
        new("bind_address", OptionCategory.General, "Addresses the server listens on", "127.0.0.1"),
        new("socket", OptionCategory.General, "Unix socket file or Windows named pipe"),
        new("datadir", OptionCategory.General, "Data directory"),
        new("basedir", OptionCategory.General, "Installation directory"),
        new("tmpdir", OptionCategory.General, "Directory for temporary files"),
        new("user", OptionCategory.General, "Operating system user the server runs as", "mysql"),
        new("pid_file", OptionCategory.General, "Process id file"),
        new("character_set_server", OptionCategory.General, "Default character set", "utf8mb4"),
        new("collation_server", OptionCategory.General, "Default collation", "utf8mb4_0900_ai_ci"),
        new("default_time_zone", OptionCategory.General, "Default time zone", "+00:00"),
        new("sql_mode", OptionCategory.General, "SQL modes", "STRICT_TRANS_TABLES"),
        new("lower_case_table_names", OptionCategory.General, "How table names are stored and compared", "0"),
        new("max_connections", OptionCategory.Networking, "Most simultaneous client connections", "151"),
        new("max_connect_errors", OptionCategory.Networking, "Failed connects before a host is blocked", "100"),
        new("max_allowed_packet", OptionCategory.Networking, "Largest packet or generated string", "64M"),
        new("skip_name_resolve", OptionCategory.Networking, "Use IP addresses only, no host name lookups"),
        new("wait_timeout", OptionCategory.Networking, "Seconds before an idle connection is closed", "28800"),
        new("interactive_timeout", OptionCategory.Networking, "Idle seconds for interactive clients", "28800"),
        new("net_read_timeout", OptionCategory.Networking, "Seconds to wait for more data from a client", "30"),
        new("innodb_buffer_pool_size", OptionCategory.InnoDb, "Memory for caching table and index data", "1G"),
        new("innodb_buffer_pool_instances", OptionCategory.InnoDb, "Buffer pool regions", "1"),
        new("innodb_log_file_size", OptionCategory.InnoDb, "Size of each redo log file", "48M"),
        new("innodb_redo_log_capacity", OptionCategory.InnoDb, "Disk space for redo log files (8.0.30+)", "100M"),
        new("innodb_flush_log_at_trx_commit", OptionCategory.InnoDb, "Durability of commits: 1 safest, 0 or 2 faster", "1"),
        new("innodb_flush_method", OptionCategory.InnoDb, "How data and logs are flushed", "O_DIRECT"),
        new("innodb_file_per_table", OptionCategory.InnoDb, "Each table in its own tablespace file", "ON"),
        new("innodb_io_capacity", OptionCategory.InnoDb, "Background I/O operations per second", "200"),
        new("innodb_lock_wait_timeout", OptionCategory.InnoDb, "Seconds a transaction waits for a row lock", "50"),
        new("log_error", OptionCategory.Logging, "Error log file"),
        new("slow_query_log", OptionCategory.Logging, "Log slow queries", "ON"),
        new("slow_query_log_file", OptionCategory.Logging, "Slow query log file"),
        new("long_query_time", OptionCategory.Logging, "Seconds after which a query is slow", "10"),
        new("log_queries_not_using_indexes", OptionCategory.Logging, "Also log queries that use no index", "OFF"),
        new("general_log", OptionCategory.Logging, "Log every statement", "OFF"),
        new("general_log_file", OptionCategory.Logging, "General query log file"),
        new("server_id", OptionCategory.Replication, "Unique id of the server in a replication topology", "1"),
        new("log_bin", OptionCategory.Replication, "Binary log base name (turns binary logging on)"),
        new("binlog_format", OptionCategory.Replication, "Binary log format", "ROW"),
        new("binlog_expire_logs_seconds", OptionCategory.Replication, "Seconds before binary logs are purged", "2592000"),
        new("gtid_mode", OptionCategory.Replication, "Global transaction ids", "ON"),
        new("enforce_gtid_consistency", OptionCategory.Replication, "Refuse statements unsafe with GTIDs", "ON"),
        new("relay_log", OptionCategory.Replication, "Relay log base name"),
        new("read_only", OptionCategory.Replication, "Refuse writes from ordinary users", "OFF"),
        new("ssl_ca", OptionCategory.Security, "Certificate authority file"),
        new("ssl_cert", OptionCategory.Security, "Server certificate file"),
        new("ssl_key", OptionCategory.Security, "Server key file"),
        new("require_secure_transport", OptionCategory.Security, "Refuse unencrypted connections", "OFF"),
        new("local_infile", OptionCategory.Security, "Allow LOAD DATA LOCAL", "OFF"),
        new("secure_file_priv", OptionCategory.Security, "Directory for LOAD DATA and SELECT … INTO OUTFILE"),
        new("default_authentication_plugin", OptionCategory.Security, "Plugin for new accounts", "caching_sha2_password"),
        new("table_open_cache", OptionCategory.Performance, "Open tables kept for all threads", "4000"),
        new("thread_cache_size", OptionCategory.Performance, "Threads kept for reuse", "9"),
        new("tmp_table_size", OptionCategory.Performance, "Largest in-memory temporary table", "16M"),
        new("max_heap_table_size", OptionCategory.Performance, "Largest MEMORY table", "16M"),
        new("sort_buffer_size", OptionCategory.Performance, "Memory per sort", "256K"),
        new("join_buffer_size", OptionCategory.Performance, "Memory per join without indexes", "256K"),
        new("performance_schema", OptionCategory.Performance, "Collect performance statistics", "ON"),
    ];

    /// <summary>The category of an option (Other when unknown).</summary>
    public static OptionCategory CategoryOf(string name) =>
        Options.FirstOrDefault(o => o.Name == MySqlOptionsFile.Normalize(name))?.Category ?? OptionCategory.Other;
}
