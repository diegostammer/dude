using Dude.Sdk.Servers;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>What the probe read from a server, before it is turned into a <see cref="ServerProfile"/>.</summary>
/// <param name="Version">The server's VERSION().</param>
/// <param name="Variables">System variables the probe asked for (and the server has), by name.</param>
/// <param name="Catalog">information_schema tables and their columns ("TABLES", "COLUMNS.SRS_ID", …), upper case.</param>
/// <param name="PerformanceTables">performance_schema tables found, plus "sys" when the sys schema exists.</param>
internal sealed record ServerFacts(string Version, IReadOnlyDictionary<string, string> Variables, IReadOnlySet<string> Catalog, IReadOnlySet<string> PerformanceTables);

/// <summary>Reads product, flavour, version, settings and feature availability when a session opens.</summary>
internal static class MySqlServerProbe
{
    /// <summary>System variables read into the profile; flavour markers are matched by prefix as well.</summary>
    internal static readonly string[] VariableNames =
    [
        "version", "version_comment", "version_compile_os", "sql_mode", "lower_case_table_names", "character_set_server",
        "collation_server", "max_connections", "time_zone", "system_time_zone", "default_storage_engine", "storage_engine",
        "innodb_version", "performance_schema", "basedir", "hostname", "have_ssl", "tx_isolation", "transaction_isolation",
        "autocommit", "event_scheduler", "wsrep_on", "in_transaction", "aurora_version", "memsql_version", "aad_auth_only",
        "explain_json_format_version", "disconnect_on_expired_password", "lower_case_file_system",
    ];

    /// <summary>information_schema tables whose presence (and columns) the inspector and monitor depend on.</summary>
    internal static readonly string[] CatalogTables =
    [
        "CHECK_CONSTRAINTS", "COLUMNS", "STATISTICS", "PARAMETERS", "EVENTS", "PARTITIONS", "TRIGGERS", "TABLE_CONSTRAINTS",
        "INNODB_TRX", "INNODB_LOCKS", "INNODB_LOCK_WAITS", "PROCESSLIST",
    ];

    /// <summary>Features read from information_schema: the feature, then the table (or TABLE.COLUMN) that proves it.</summary>
    internal static readonly (string Feature, string Proof)[] CatalogFeatures =
    [
        ("check-constraints", "CHECK_CONSTRAINTS"),
        ("check-constraint-tables", "CHECK_CONSTRAINTS.TABLE_NAME"),
        ("check-constraint-levels", "CHECK_CONSTRAINTS.LEVEL"),
        ("constraint-enforcement", "TABLE_CONSTRAINTS.ENFORCED"),
        ("generated-columns", "COLUMNS.GENERATION_EXPRESSION"),
        ("spatial-srid", "COLUMNS.SRS_ID"),
        ("visible-indexes", "STATISTICS.IS_VISIBLE"),
        ("ignored-indexes", "STATISTICS.IGNORED"),
        ("functional-indexes", "STATISTICS.EXPRESSION"),
        ("index-comments", "STATISTICS.INDEX_COMMENT"),
        ("routine-parameters", "PARAMETERS"),
        ("events", "EVENTS"),
        ("partitions", "PARTITIONS"),
        ("trigger-order", "TRIGGERS.ACTION_ORDER"),
        ("innodb-transactions", "INNODB_TRX"),
        ("innodb-lock-waits", "INNODB_LOCK_WAITS"),
        ("processlist", "PROCESSLIST"),
    ];

    /// <summary>Syntax that only the version can tell: the feature, the first MySQL version, the first MariaDB version (null: never).</summary>
    internal static readonly (string Feature, Version? MySql, Version? MariaDb)[] VersionFeatures =
    [
        ("explain-json", new(5, 6, 5), new(10, 1)),
        ("explain-tree", new(8, 0, 16), null),
        ("explain-analyze", new(8, 0, 18), new(10, 1)),
        ("roles", new(8, 0), new(10, 0, 5)),
        ("invisible-columns", new(8, 0, 23), new(10, 3, 3)),
        ("show-create-user", new(5, 7, 6), new(10, 2)),
        ("alter-user", new(5, 7, 6), new(10, 2)),
        ("password-expiry", new(5, 6, 6), new(10, 4, 3)),
        ("sequences", null, new(10, 3)),
        ("system-versioning", null, new(10, 3, 4)),
        ("common-table-expressions", new(8, 0), new(10, 2, 1)),
        ("window-functions", new(8, 0), new(10, 2)),
        ("json-type", new(5, 7, 8), null),
        ("descending-indexes", new(8, 0), new(10, 8)),
    ];

    public static async Task<ServerProfile> ReadAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        string version;
        await using (var command = new MySqlCommand("SELECT VERSION()", connection))
        {
            version = (string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
        }

        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var names = string.Join(", ", VariableNames.Select(n => "'" + n + "'"));
        foreach (var row in await RowsAsync(connection,
            $"SHOW VARIABLES WHERE Variable_name IN ({names}) OR Variable_name LIKE 'azure%' OR Variable_name LIKE 'cloudsql%' OR Variable_name LIKE 'tidb\\_%'",
            cancellationToken).ConfigureAwait(false))
        {
            variables[row[0]] = row[1];
        }

        foreach (var row in await RowsAsync(connection, "SHOW SESSION STATUS LIKE 'Ssl_cipher'", cancellationToken).ConfigureAwait(false))
        {
            variables["ssl_cipher"] = row[1];
        }

        var catalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tables = string.Join(", ", CatalogTables.Select(t => "'" + t + "'"));
        foreach (var row in await RowsAsync(connection,
            $"SELECT UPPER(TABLE_NAME), UPPER(COLUMN_NAME) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = 'information_schema' AND UPPER(TABLE_NAME) IN ({tables})",
            cancellationToken).ConfigureAwait(false))
        {
            catalog.Add(row[0]);
            catalog.Add(row[0] + "." + row[1]);
        }

        var performance = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in await RowsAsync(connection,
            "SELECT TABLE_SCHEMA, LOWER(TABLE_NAME) FROM information_schema.TABLES WHERE (TABLE_SCHEMA = 'performance_schema' AND LOWER(TABLE_NAME) IN " +
            "('data_locks', 'data_lock_waits', 'processlist', 'threads', 'metadata_locks')) OR (TABLE_SCHEMA = 'sys' AND TABLE_NAME = 'version')",
            cancellationToken).ConfigureAwait(false))
        {
            performance.Add(row[0] == "sys" ? "sys" : row[1]);
        }

        return Build(new ServerFacts(version, variables, catalog, performance));
    }

    /// <summary>Turns what the probe read into the profile: product, flavour, version, settings and features.</summary>
    internal static ServerProfile Build(ServerFacts facts)
    {
        var variables = facts.Variables;
        var comment = variables.GetValueOrDefault("version_comment") ?? string.Empty;
        var mariaDb = facts.Version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase);

        // Some proxies (and MariaDB 10 on the wire) put a "5.5.5-" compatibility prefix before the real version.
        var versionText = mariaDb && facts.Version.StartsWith("5.5.5-", StringComparison.Ordinal) ? facts.Version[6..] : facts.Version;
        var version = ServerProfile.ParseVersion(versionText);
        var settings = new Dictionary<string, string>(variables, StringComparer.OrdinalIgnoreCase) { ["version"] = facts.Version };
        var features = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (feature, proof) in CatalogFeatures)
        {
            if (facts.Catalog.Contains(proof))
            {
                features.Add(feature);
            }
        }

        foreach (var (feature, mySql, mariaDbVersion) in VersionFeatures)
        {
            var first = mariaDb ? mariaDbVersion : mySql;
            if (first is not null && version >= first)
            {
                features.Add(feature);
            }
        }

        var performanceOn = variables.GetValueOrDefault("performance_schema") is "ON" or "1";
        if (performanceOn)
        {
            features.Add("performance-schema");
            if (facts.PerformanceTables.Contains("data_locks") && facts.PerformanceTables.Contains("data_lock_waits") && facts.PerformanceTables.Contains("threads"))
            {
                features.Add("data-locks");
            }

            if (facts.PerformanceTables.Contains("processlist"))
            {
                features.Add("performance-processlist");
            }
        }

        if (facts.PerformanceTables.Contains("sys"))
        {
            features.Add("sys-schema");
        }

        if (variables.ContainsKey("in_transaction"))
        {
            features.Add("in-transaction-variable");
        }

        if (variables.ContainsKey("transaction_isolation"))
        {
            features.Add("transaction-isolation-variable");
        }

        if (variables.GetValueOrDefault("wsrep_on") is "ON")
        {
            features.Add("galera");
        }

        return new ServerProfile
        {
            Product = mariaDb ? "MariaDB" : "MySQL",
            Version = version,
            VersionText = versionText,
            Flavor = DetectFlavor(facts.Version, comment, variables, mariaDb),
            Edition = comment.Length == 0 ? null : comment,
            Features = features,
            Settings = settings,
        };
    }

    /// <summary>The compatible product or managed service, from the version text, the version comment and marker variables.</summary>
    internal static string? DetectFlavor(string version, string comment, IReadOnlyDictionary<string, string> variables, bool mariaDb)
    {
        bool Has(string prefix) => variables.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        if (version.Contains("TiDB", StringComparison.OrdinalIgnoreCase) || Has("tidb_"))
        {
            return "TiDB";
        }

        if (Has("memsql_version") || comment.Contains("SingleStore", StringComparison.OrdinalIgnoreCase))
        {
            return "SingleStore";
        }

        if (version.Contains("PlanetScale", StringComparison.OrdinalIgnoreCase) || comment.Contains("PlanetScale", StringComparison.OrdinalIgnoreCase))
        {
            return "PlanetScale";
        }

        if (version.Contains("Vitess", StringComparison.OrdinalIgnoreCase))
        {
            return "Vitess";
        }

        if (Has("aurora_version"))
        {
            return "Amazon Aurora MySQL";
        }

        if (variables.GetValueOrDefault("basedir") is { } basedir && basedir.StartsWith("/rdsdbbin/", StringComparison.Ordinal))
        {
            return mariaDb ? "Amazon RDS for MariaDB" : "Amazon RDS for MySQL";
        }

        if (Has("azure") || Has("aad_auth_only"))
        {
            return mariaDb ? "Azure Database for MariaDB" : "Azure Database for MySQL";
        }

        if (Has("cloudsql") || comment.Contains("(Google)", StringComparison.Ordinal))
        {
            return "Google Cloud SQL for MySQL";
        }

        if (comment.Contains("Percona XtraDB Cluster", StringComparison.OrdinalIgnoreCase))
        {
            return "Percona XtraDB Cluster";
        }

        return comment.Contains("Percona", StringComparison.OrdinalIgnoreCase) ? "Percona Server" : null;
    }

    internal static async Task<List<string[]>> RowsAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var rows = new List<string[]>();
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? string.Empty : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)!;
            }

            rows.Add(row);
        }

        return rows;
    }
}
