using Dude.Sdk.Servers;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>Reads version, flavour, settings and feature availability when a session opens.</summary>
internal static class ServerProbe
{
    /// <summary>Features by the first PostgreSQL version that has them.</summary>
    internal static readonly (string Feature, int Major, int Minor)[] VersionFeatures =
    [
        ("wait-events", 9, 6),
        ("blocking-pids", 9, 6),
        ("identity-columns", 10, 0),
        ("declarative-partitioning", 10, 0),
        ("backend-type", 10, 0),
        ("logical-replication", 10, 0),
        ("procedures", 11, 0),
        ("covering-indexes", 11, 0),
        ("generated-columns", 12, 0),
        ("explain-settings", 12, 0),
        ("explain-wal", 13, 0),
        ("multiranges", 14, 0),
        ("merge", 15, 0),
        ("explain-generic-plan", 16, 0),
        ("json-table", 17, 0),
        ("direct-ssl", 17, 0),
        ("virtual-generated-columns", 18, 0),
        ("uuidv7", 18, 0),
    ];

    internal static readonly (string Marker, string Flavor)[] VersionTextFlavors =
    [
        ("CockroachDB", "CockroachDB"),
        ("-YB-", "YugabyteDB"),
        ("Redshift", "Amazon Redshift"),
        ("Greenplum", "Greenplum"),
        ("EnterpriseDB", "EDB Postgres Advanced Server"),
        ("openGauss", "openGauss"),
        ("GaussDB", "GaussDB"),
        ("PolarDB", "PolarDB for PostgreSQL"),
        ("Fujitsu Enterprise Postgres", "Fujitsu Enterprise Postgres"),
    ];

    public static async Task<ServerProfile> ReadAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        string versionText;
        string serverVersion;
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = new NpgsqlCommand(
            "SELECT version(), current_setting('server_version'), current_setting('server_encoding'), current_setting('client_encoding'), " +
            "current_setting('TimeZone'), current_setting('DateStyle'), current_setting('max_connections'), current_setting('is_superuser')",
            connection))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            versionText = reader.GetString(0);
            serverVersion = reader.GetString(1);
            settings["server_encoding"] = reader.GetString(2);
            settings["client_encoding"] = reader.GetString(3);
            settings["TimeZone"] = reader.GetString(4);
            settings["DateStyle"] = reader.GetString(5);
            settings["max_connections"] = reader.GetString(6);
            settings["is_superuser"] = reader.GetString(7);
        }

        settings["version"] = versionText;
        var version = ServerProfile.ParseVersion(serverVersion);
        var features = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (feature, major, minor) in VersionFeatures)
        {
            if (version >= new Version(major, minor))
            {
                features.Add(feature);
            }
        }

        var flavor = DetectFlavor(versionText);
        var extensions = await ScalarListAsync(connection, "SELECT extname FROM pg_extension", cancellationToken).ConfigureAwait(false);
        foreach (var extension in extensions)
        {
            features.Add("extension:" + extension);
        }

        if (flavor is null && await ExistsAsync(connection, "SELECT 1 FROM pg_proc WHERE proname = 'aurora_version'", cancellationToken).ConfigureAwait(false))
        {
            flavor = "Amazon Aurora PostgreSQL";
        }

        if (flavor is null && await ExistsAsync(connection, "SELECT 1 FROM pg_settings WHERE name LIKE 'alloydb%'", cancellationToken).ConfigureAwait(false))
        {
            flavor = "AlloyDB";
        }

        if (flavor is null && await ExistsAsync(connection, "SELECT 1 FROM pg_settings WHERE name LIKE 'neon.%'", cancellationToken).ConfigureAwait(false))
        {
            flavor = "Neon";
        }

        flavor ??= extensions.Contains("timescaledb") ? "TimescaleDB" : extensions.Contains("citus") ? "Citus" : null;
        return new ServerProfile
        {
            Product = "PostgreSQL",
            Version = version,
            VersionText = serverVersion,
            Flavor = flavor,
            Features = features,
            Settings = settings,
        };
    }

    internal static string? DetectFlavor(string versionText) =>
        VersionTextFlavors.FirstOrDefault(f => versionText.Contains(f.Marker, StringComparison.OrdinalIgnoreCase)).Flavor;

    private static async Task<bool> ExistsAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    private static async Task<HashSet<string>> ScalarListAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}
