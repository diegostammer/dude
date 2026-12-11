using Dude.Sdk.Servers;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Server profiles from probe facts: every engine edition, with the features each one has and lacks.</summary>
public sealed class ProbeTests
{
    private static readonly string[] AllCatalog =
    [
        "sequences", "tables.temporal_type", "tables.is_node", "tables.is_memory_optimized", "tables.ledger_type", "tables.is_external",
        "indexes.has_filter", "column_store_segments", "databases.containment", "databases.is_query_store_on", "database_scoped_configurations",
        "columns.is_hidden", "columns.generated_always_type", "dm_os_host_info", "dm_exec_query_profiles", "dm_exec_query_statistics_xml",
        "server_triggers", "assemblies", "partition_functions", "availability_groups", "security_policies",
    ];

    private static ServerProfile Build(string version, int? engine, Dictionary<string, string>? extra = null, string[]? catalog = null)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["product_version"] = version,
            ["product_level"] = "RTM",
            ["product_update_level"] = "CU27",
            ["edition"] = "Developer Edition (64-bit)",
            ["spid"] = "57",
            ["collation"] = "SQL_Latin1_General_CP1_CI_AS",
        };
        if (engine is { } e)
        {
            properties["engine_edition"] = e.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        foreach (var (key, value) in extra ?? [])
        {
            properties[key] = value;
        }

        return SqlServerProbe.Build(new ServerFacts(properties, new HashSet<string>(catalog ?? AllCatalog, StringComparer.OrdinalIgnoreCase)));
    }

    [Fact]
    [Feature("CONN-0303")]
    public void Sql_server_on_premises_has_server_objects_agent_and_its_versions_syntax()
    {
        var p = Build("16.0.4315.2", 3, new() { ["sysadmin"] = "1", ["hadr_enabled"] = "1", ["clustered"] = "1", ["full_text_installed"] = "1" });
        p.Product.ShouldBe("SQL Server");
        p.Version.ShouldBe(new Version(16, 0, 4315, 2));
        p.VersionText.ShouldBe("2022 RTM-CU27 (16.0.4315.2)");
        p.Flavor.ShouldBeNull();
        p.Edition.ShouldBe("Developer Edition (64-bit)");
        p.Settings.ShouldNotContainKey("spid");
        p.Settings["collation"].ShouldBe("SQL_Latin1_General_CP1_CI_AS");
        foreach (var feature in new[] { "server-objects", "backup-to-disk", "agent", "hadr", "failover-cluster", "sysadmin", "full-text", "greatest-least", "ledger", "sequences" })
        {
            p.Supports(feature).ShouldBeTrue(feature);
        }

        foreach (var feature in new[] { "json-type", "service-objectives", "elastic-jobs", "geo-replication", "contained-users", "entra-id" })
        {
            p.Supports(feature).ShouldBeFalse(feature);
        }
    }

    [Fact]
    public void Old_versions_get_only_their_syntax_and_catalog()
    {
        var p = Build("10.50.6000.34", 3, catalog: ["databases.containment"]);
        p.VersionText.ShouldBe("2008 R2 RTM-CU27 (10.50.6000.34)");
        p.Supports("offset-fetch").ShouldBeFalse();
        p.Supports("sequences").ShouldBeFalse();
        p.Supports("contained-databases").ShouldBeTrue();
        p.Supports("contained-users").ShouldBeFalse();
        Build("11.0.7001.0", 3, new() { ["containment"] = "PARTIAL" }).Supports("contained-users").ShouldBeTrue();
        Build("11.0.7001.0", 3).Supports("offset-fetch").ShouldBeTrue();
        Build("17.0.1000.7", 3).Supports("json-type").ShouldBeTrue();
    }

    [Fact]
    [Feature("CONN-0303")]
    public void Express_and_edge_have_no_agent()
    {
        var express = Build("16.0.1000.6", SqlServerProbe.Express);
        express.Supports("agent").ShouldBeFalse();
        express.Supports("server-objects").ShouldBeTrue();
        var edge = Build("15.0.2000.1552", SqlServerProbe.AzureSqlEdge);
        edge.Flavor.ShouldBe("Azure SQL Edge");
        edge.Supports("agent").ShouldBeFalse();
        edge.Supports("backup-to-disk").ShouldBeTrue();
        edge.VersionText.ShouldBe("2019 RTM-CU27 (15.0.2000.1552)");
    }

    [Fact]
    [Feature("CONN-0303")]
    public void Azure_sql_database_is_cloud_with_the_newest_syntax_and_no_server_objects()
    {
        var p = Build("12.0.2000.8", SqlServerProbe.AzureSqlDatabase);
        p.Flavor.ShouldBe("Azure SQL Database");
        p.VersionText.ShouldBe("12.0.2000.8", "the version number tells no release");
        p.Supports("json-type").ShouldBeTrue();
        foreach (var feature in new[] { "service-objectives", "elastic-jobs", "geo-replication", "contained-users", "entra-id" })
        {
            p.Supports(feature).ShouldBeTrue(feature);
        }

        foreach (var feature in new[] { "server-objects", "backup-to-disk", "agent" })
        {
            p.Supports(feature).ShouldBeFalse(feature);
        }
    }

    [Fact]
    [Feature("CONN-0303")]
    public void Managed_instance_has_agent_and_server_objects_but_no_disk_backups()
    {
        var p = Build("12.0.2000.8", SqlServerProbe.AzureManagedInstance);
        p.Flavor.ShouldBe("Azure SQL Managed Instance");
        p.Supports("agent").ShouldBeTrue();
        p.Supports("server-objects").ShouldBeTrue();
        p.Supports("backup-to-disk").ShouldBeFalse();
        p.Supports("entra-id").ShouldBeTrue();
        p.Supports("service-objectives").ShouldBeFalse();
        p.Supports("greatest-least").ShouldBeTrue();
    }

    [Theory]
    [Feature("CONN-0303")]
    [InlineData(SqlServerProbe.AzureSynapse, "Azure Synapse Analytics", true)]
    [InlineData(SqlServerProbe.AzureSynapseServerless, "Azure Synapse serverless SQL pool", false)]
    [InlineData(SqlServerProbe.Fabric, "Microsoft Fabric", false)]
    public void Warehouses_get_only_what_their_catalog_proves(int engine, string flavor, bool objectives)
    {
        var p = Build("12.0.2000.8", engine, catalog: ["sequences"]);
        p.Flavor.ShouldBe(flavor);
        p.Supports("offset-fetch").ShouldBeFalse();
        p.Supports("sequences").ShouldBeTrue();
        p.Supports("agent").ShouldBeFalse();
        p.Supports("server-objects").ShouldBeFalse();
        p.Supports("service-objectives").ShouldBe(objectives);
        p.Supports("entra-id").ShouldBeTrue();
    }

    [Fact]
    public void Managed_services_are_recognised_by_their_markers()
    {
        Build("13.0.5000.0", 3, new() { ["version"] = "Babelfish for Aurora PostgreSQL with SQL Server Compatibility - 12.0.2000.8" }).Flavor.ShouldBe("Babelfish for PostgreSQL");
        Build("15.0.4000.0", 3, new() { ["rds"] = "1" }).Flavor.ShouldBe("Amazon RDS for SQL Server");
        Build("15.0.4000.0", 3, new() { ["version"] = "Microsoft SQL Server 2019", ["rds"] = "0" }).Flavor.ShouldBeNull();
        var unknown = Build("", null);
        unknown.Version.ShouldBe(new Version(0, 0));
        unknown.Supports("agent").ShouldBeTrue("an unknown edition is treated as SQL Server");
    }

    [Theory]
    [InlineData("9.0.5000", "2005")]
    [InlineData("10.0.6000", "2008")]
    [InlineData("10.50.6000", "2008 R2")]
    [InlineData("11.0.7001", "2012")]
    [InlineData("12.0.6024", "2014")]
    [InlineData("13.0.5026", "2016")]
    [InlineData("14.0.3456", "2017")]
    [InlineData("15.0.4382", "2019")]
    [InlineData("16.0.4315", "2022")]
    [InlineData("17.0.1000", "2025")]
    [InlineData("8.0.2039", null)]
    [InlineData("18.0.1", null)]
    public void Names_releases(string version, string? release) => SqlServerProbe.ReleaseName(Version.Parse(version)).ShouldBe(release);

    [Fact]
    public void The_host_reads_missing_values_as_empty()
    {
        var properties = new Dictionary<string, string>();
        SqlServerProbe.Host(properties, ["Linux", null, "6.8"]);
        properties.ShouldBe(new Dictionary<string, string> { ["host_platform"] = "Linux", ["host_distribution"] = string.Empty, ["host_release"] = "6.8" });
        SqlServerProbe.Host(properties, [null, "Ubuntu", null]);
        (properties["host_platform"], properties["host_distribution"], properties["host_release"]).ShouldBe((string.Empty, "Ubuntu", string.Empty));
    }

    [Fact]
    public void Version_texts_name_the_release_and_patch_level()
    {
        var v = new Version(14, 0, 3456, 2);
        SqlServerProbe.VersionText(v, "RTM", "CU31", "14.0.3456.2", cloud: false).ShouldBe("2017 RTM-CU31 (14.0.3456.2)");
        SqlServerProbe.VersionText(v, "SP1", null, "14.0.3456.2", cloud: false).ShouldBe("2017 SP1 (14.0.3456.2)");
        SqlServerProbe.VersionText(v, null, "", "14.0.3456.2", cloud: false).ShouldBe("2017 (14.0.3456.2)");
        SqlServerProbe.VersionText(new Version(8, 0), "SP4", null, "8.00.2039", cloud: false).ShouldBe("8.00.2039");
    }
}
