using System.Globalization;
using Dude.Sdk.Servers;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>What the probe read from a server, before it is turned into a <see cref="ServerProfile"/>.</summary>
/// <param name="Properties">SERVERPROPERTY values, session facts and database options, by name (null values left out).</param>
/// <param name="Catalog">System views found ("sequences", …) and their columns ("tables.temporal_type", …), lower case.</param>
internal sealed record ServerFacts(IReadOnlyDictionary<string, string> Properties, IReadOnlySet<string> Catalog);

/// <summary>Reads product, variant, version, settings and feature availability when a session opens.</summary>
internal static class SqlServerProbe
{
    /// <summary>The engine editions (SERVERPROPERTY('EngineEdition')) of the cloud and embedded variants.</summary>
    internal const int AzureSqlDatabase = 5;
    internal const int AzureSynapse = 6;
    internal const int AzureManagedInstance = 8;
    internal const int AzureSqlEdge = 9;
    internal const int AzureSynapseServerless = 11;
    internal const int Fabric = 12;
    internal const int Express = 4;

    /// <summary>Session and server facts read in one round trip; every one exists from SQL Server 2008 and on Azure.</summary>
    internal const string PropertiesQuery =
        "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)), @@VERSION, CAST(SERVERPROPERTY('Edition') AS nvarchar(128)), " +
        "CAST(SERVERPROPERTY('EngineEdition') AS int), CAST(SERVERPROPERTY('ProductLevel') AS nvarchar(128)), " +
        "CAST(SERVERPROPERTY('ProductUpdateLevel') AS nvarchar(128)), CAST(SERVERPROPERTY('Collation') AS nvarchar(128)), " +
        "CAST(SERVERPROPERTY('IsHadrEnabled') AS int), CAST(SERVERPROPERTY('IsClustered') AS int), CAST(SERVERPROPERTY('ServerName') AS nvarchar(256)), " +
        "CAST(SERVERPROPERTY('InstanceName') AS nvarchar(128)), CAST(SERVERPROPERTY('MachineName') AS nvarchar(128)), " +
        "CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int), CAST(SERVERPROPERTY('IsFullTextInstalled') AS int), @@SPID, DB_NAME(), SCHEMA_NAME(), " +
        "@@LANGUAGE, CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)), " +
        "(SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()), SUSER_SNAME(), USER_NAME(), IS_SRVROLEMEMBER('sysadmin'), " +
        "@@OPTIONS, CAST(DATABASEPROPERTYEX(DB_NAME(), 'Edition') AS nvarchar(128)), CAST(DATABASEPROPERTYEX(DB_NAME(), 'ServiceObjective') AS nvarchar(128)), " +
        "CASE WHEN DB_ID('rdsadmin') IS NULL THEN 0 ELSE 1 END";

    /// <summary>The names of <see cref="PropertiesQuery"/>'s columns, in order.</summary>
    internal static readonly string[] PropertyNames =
    [
        "product_version", "version", "edition", "engine_edition", "product_level", "product_update_level", "server_collation", "hadr_enabled",
        "clustered", "server_name", "instance_name", "machine_name", "integrated_security_only", "full_text_installed", "spid", "database",
        "default_schema", "language", "collation", "compatibility_level", "login", "user", "sysadmin", "options", "database_edition",
        "service_objective", "rds",
    ];

    /// <summary>System views (and their columns) whose presence the inspector, monitor and plans depend on.</summary>
    internal static readonly string[] CatalogViews =
    [
        "tables", "databases", "indexes", "columns", "sequences", "database_scoped_configurations", "dm_os_host_info", "column_store_segments",
        "dm_exec_query_profiles", "server_triggers", "assemblies", "partition_functions", "availability_groups", "security_policies",
        "query_store_runtime_stats", "dm_exec_query_statistics_xml", "external_tables", "database_ledger_transactions",
    ];

    /// <summary>Features read from the catalog: the feature, then the view (or view.column) that proves it.</summary>
    internal static readonly (string Feature, string Proof)[] CatalogFeatures =
    [
        ("sequences", "sequences"),
        ("temporal-tables", "tables.temporal_type"),
        ("graph-tables", "tables.is_node"),
        ("memory-optimized", "tables.is_memory_optimized"),
        ("ledger", "tables.ledger_type"),
        ("external-tables", "tables.is_external"),
        ("filtered-indexes", "indexes.has_filter"),
        ("columnstore", "column_store_segments"),
        ("contained-databases", "databases.containment"),
        ("query-store", "databases.is_query_store_on"),
        ("database-scoped-configuration", "database_scoped_configurations"),
        ("hidden-columns", "columns.is_hidden"),
        ("generated-always", "columns.generated_always_type"),
        ("host-info", "dm_os_host_info"),
        ("live-query-statistics", "dm_exec_query_profiles"),
        ("plan-of-running-query", "dm_exec_query_statistics_xml"),
        ("server-triggers", "server_triggers"),
        ("assemblies", "assemblies"),
        ("partitions", "partition_functions"),
        ("availability-groups", "availability_groups"),
        ("row-level-security", "security_policies"),
    ];

    /// <summary>Syntax that only the version can tell: the feature and the first major version (2012 = 11, 2016 = 13, …).</summary>
    internal static readonly (string Feature, int Major)[] VersionFeatures =
    [
        ("offset-fetch", 11),
        ("throw", 11),
        ("try-convert", 11),
        ("json-functions", 13),
        ("drop-if-exists", 13),
        ("string-split", 13),
        ("create-or-alter", 14),
        ("string-agg", 14),
        ("trim", 14),
        ("graph-match", 14),
        ("greatest-least", 16),
        ("generate-series", 16),
        ("json-type", 17),
        ("vector-type", 17),
        ("regexp-functions", 17),
    ];

    /// <summary>Reads the profile, and this session's id (@@SPID).</summary>
    public static async Task<(ServerProfile Profile, string SessionId)> ReadAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var first = (await RowsAsync(connection, PropertiesQuery, cancellationToken).ConfigureAwait(false))[0];
        for (var i = 0; i < PropertyNames.Length; i++)
        {
            if (first[i] is { } value)
            {
                properties[PropertyNames[i]] = value;
            }
        }

        var catalog = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var views = string.Join(", ", CatalogViews.Select(v => "'" + v + "'"));
        foreach (var row in await RowsAsync(connection,
            $"SELECT o.name, c.name FROM sys.all_objects o LEFT JOIN sys.all_columns c ON c.object_id = o.object_id WHERE o.schema_id = SCHEMA_ID('sys') AND o.name IN ({views})",
            cancellationToken).ConfigureAwait(false))
        {
            catalog.Add(row[0]!);
            if (row[1] is { } column)
            {
                catalog.Add(row[0] + "." + column);
            }
        }

        // Database options and the host, where the version has them (and the login may see them).
        var options = new List<string> { "recovery_model_desc", "is_read_committed_snapshot_on", "snapshot_isolation_state_desc", "is_read_only", "state_desc" };
        if (catalog.Contains("databases.containment"))
        {
            options.Add("containment_desc");
        }

        if (catalog.Contains("databases.is_query_store_on"))
        {
            options.Add("is_query_store_on");
        }

        if (catalog.Contains("databases.is_ledger_on"))
        {
            options.Add("is_ledger_on");
        }

        await TolerantAsync(async () =>
        {
            // The database is found by its name: the Azure SQL Database emulator's master answers DB_ID() with its logical
            // id (5) while sys.databases lists it as 1. A database the login cannot see leaves the options unread.
            var rows = await RowsAsync(connection, $"SELECT {string.Join(", ", options)} FROM sys.databases WHERE name = DB_NAME()", cancellationToken).ConfigureAwait(false);
            foreach (var row in rows.Take(1))
            {
                for (var i = 0; i < options.Count; i++)
                {
                    if (row[i] is { } value)
                    {
                        properties[options[i].Replace("_desc", string.Empty, StringComparison.Ordinal)] = value;
                    }
                }
            }
        }).ConfigureAwait(false);

        if (catalog.Contains("dm_os_host_info"))
        {
            await TolerantAsync(async () =>
            {
                Host(properties, (await RowsAsync(connection, "SELECT host_platform, host_distribution, host_release FROM sys.dm_os_host_info", cancellationToken).ConfigureAwait(false))[0]);
            }).ConfigureAwait(false);
        }

        return (Build(new ServerFacts(properties, catalog)), properties["spid"]);
    }

    /// <summary>The host the server runs on, from sys.dm_os_host_info; a value it leaves NULL reads as empty.</summary>
    internal static void Host(Dictionary<string, string> properties, string?[] row)
    {
        properties["host_platform"] = row[0] ?? string.Empty;
        properties["host_distribution"] = row[1] ?? string.Empty;
        properties["host_release"] = row[2] ?? string.Empty;
    }

    /// <summary>Runs a probe step that needs a permission the login may lack (VIEW SERVER STATE, a database it only partly sees).</summary>
    private static async Task TolerantAsync(Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (SqlException)
        {
        }
    }

    /// <summary>Turns what the probe read into the profile: product, variant, version, settings and features.</summary>
    internal static ServerProfile Build(ServerFacts facts)
    {
        var p = facts.Properties;
        var productVersion = p.GetValueOrDefault("product_version") ?? string.Empty;
        var version = ServerProfile.ParseVersion(productVersion);
        var engine = int.TryParse(p.GetValueOrDefault("engine_edition"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var e) ? e : 0;
        var cloud = engine is AzureSqlDatabase or AzureSynapse or AzureManagedInstance or AzureSynapseServerless or Fabric;
        var features = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (feature, proof) in CatalogFeatures)
        {
            if (facts.Catalog.Contains(proof))
            {
                features.Add(feature);
            }
        }

        // Azure SQL Database and Managed Instance report version 12 but run the newest engine; Synapse and Fabric
        // warehouses speak a narrower T-SQL and get only what their catalog proves.
        var syntaxVersion = engine is AzureSqlDatabase or AzureManagedInstance ? 17 : engine is AzureSynapse or AzureSynapseServerless or Fabric ? 0 : version.Major;
        foreach (var (feature, major) in VersionFeatures)
        {
            if (syntaxVersion >= major)
            {
                features.Add(feature);
            }
        }

        if (!cloud)
        {
            features.Add("server-objects");
            features.Add("backup-to-disk");
        }

        if (engine is not (AzureSqlDatabase or AzureSynapse or AzureSynapseServerless or Fabric or Express or AzureSqlEdge))
        {
            features.Add("agent");
        }

        if (engine == AzureManagedInstance)
        {
            features.Add("server-objects");
        }

        if (engine is AzureSqlDatabase or AzureSynapse)
        {
            features.Add("service-objectives");
        }

        if (engine == AzureSqlDatabase)
        {
            features.Add("elastic-jobs");
            features.Add("geo-replication");
        }

        if (cloud || p.GetValueOrDefault("containment") is "PARTIAL")
        {
            features.Add("contained-users");
        }

        if (cloud)
        {
            features.Add("entra-id");
        }

        if (p.GetValueOrDefault("hadr_enabled") == "1")
        {
            features.Add("hadr");
        }

        if (p.GetValueOrDefault("clustered") == "1")
        {
            features.Add("failover-cluster");
        }

        if (p.GetValueOrDefault("sysadmin") == "1")
        {
            features.Add("sysadmin");
        }

        if (p.GetValueOrDefault("full_text_installed") == "1")
        {
            features.Add("full-text");
        }

        var settings = new Dictionary<string, string>(p, StringComparer.OrdinalIgnoreCase);
        settings.Remove("spid");
        return new ServerProfile
        {
            Product = "SQL Server",
            Version = version,
            VersionText = VersionText(version, p.GetValueOrDefault("product_level"), p.GetValueOrDefault("product_update_level"), productVersion, cloud),
            Flavor = Flavor(engine, p),
            Edition = p.GetValueOrDefault("edition"),
            Features = features,
            Settings = settings,
        };
    }

    /// <summary>The release name of a version: 2008 R2 for 10.50, 2016 for 13, …; null for versions before 2005 or after 2025.</summary>
    internal static string? ReleaseName(Version version) => version.Major switch
    {
        9 => "2005",
        10 => version.Minor >= 50 ? "2008 R2" : "2008",
        11 => "2012",
        12 => "2014",
        13 => "2016",
        14 => "2017",
        15 => "2019",
        16 => "2022",
        17 => "2025",
        _ => null,
    };

    /// <summary>"2022 RTM-CU16 (16.0.4165.4)"; the bare version number for cloud services (whose number tells no release).</summary>
    internal static string VersionText(Version version, string? level, string? update, string productVersion, bool cloud)
    {
        if (cloud || ReleaseName(version) is not { } release)
        {
            return productVersion;
        }

        var patch = string.Join('-', new[] { level, update }.Where(s => !string.IsNullOrEmpty(s)));
        return patch.Length == 0 ? $"{release} ({productVersion})" : $"{release} {patch} ({productVersion})";
    }

    /// <summary>The cloud or embedded variant from the engine edition, or the managed service from its markers; null for SQL Server itself.</summary>
    internal static string? Flavor(int engine, IReadOnlyDictionary<string, string> properties) => engine switch
    {
        AzureSqlDatabase => "Azure SQL Database",
        AzureSynapse => "Azure Synapse Analytics",
        AzureManagedInstance => "Azure SQL Managed Instance",
        AzureSqlEdge => "Azure SQL Edge",
        AzureSynapseServerless => "Azure Synapse serverless SQL pool",
        Fabric => "Microsoft Fabric",
        _ when properties.GetValueOrDefault("version") is { } text && text.Contains("Babelfish", StringComparison.OrdinalIgnoreCase) => "Babelfish for PostgreSQL",
        _ when properties.GetValueOrDefault("rds") == "1" => "Amazon RDS for SQL Server",
        _ => null,
    };

    private static async Task<List<string?[]>> RowsAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var rows = new List<string?[]>();
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = new string?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
            }

            rows.Add(row);
        }

        return rows;
    }
}
