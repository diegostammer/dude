using System.Text.Json.Nodes;
using Dude.Core.CloudServices;
using Dude.Core.Containers;

namespace Dude.Core.Tests;

/// <summary>Azure clouds, linked accounts, resources, portal links, firewall refusals, ARM templates and SQL containers.</summary>
public class AzureModelTests
{
    [Fact]
    [Feature("CONN-0009")]
    public void Built_in_and_registered_clouds_have_their_endpoints_and_scopes()
    {
        var azure = AzureCloud.BuiltIns[0];
        azure.ShouldSatisfyAllConditions(
            c => c.ManagementScope.ShouldBe("https://management.azure.com/.default"),
            c => c.SqlScope.ShouldBe("https://database.windows.net/.default"),
            c => c.OssrdbmsScope.ShouldBe("https://ossrdbms-aad.database.windows.net/.default"),
            c => c.FabricScope.ShouldBe("https://api.fabric.microsoft.com/.default"),
            c => c.PowerBiScope.ShouldBe("https://analysis.windows.net/powerbi/api/.default"),
            c => c.DatabaseHub.ShouldBe("https://app.fabric.microsoft.com/workloads/fdh/databaseHub"),
            c => c.Problems().ShouldBeEmpty());
        var gov = AzureCloud.BuiltIns.Single(c => c.Name == AzureCloud.UsGovernment);
        gov.PowerBiScope.ShouldContain("usgovcloudapi");
        gov.DatabaseHub.ShouldBeEmpty();
        AzureCloud.BuiltIns.Single(c => c.Name == AzureCloud.China).PowerBiScope.ShouldContain("chinacloudapi");

        // A user's cloud joins the built-in ones; one that takes a built-in name is ignored.
        var stack = new AzureCloud { Name = "Stack", Authority = "https://login.stack/", ResourceManager = "https://arm.stack", SqlSuffix = "db.stack", OpenSourceSuffix = "db.stack", ClientId = "own" };
        var all = AzureCloud.All([stack, AzureCloud.BuiltIns[1] with { Authority = "https://evil/" }]);
        all.Count.ShouldBe(4);
        all[^1].ShouldBe(stack with { BuiltIn = false });
        AzureCloud.All(null!).Count.ShouldBe(3);
        AzureCloud.Find([stack], "Stack", "dude").ClientId.ShouldBe("own");
        AzureCloud.Find([stack], "Nowhere", "dude").ShouldSatisfyAllConditions(c => c.Name.ShouldBe(AzureCloud.Public), c => c.ClientId.ShouldBe("dude"));
        AzureCloud.Slash(null!).ShouldBe("/");
        AzureCloud.Slash("https://x//").ShouldBe("https://x/");

        new AzureCloud().Problems().ShouldBe(["Name", "Authority", "ResourceManager", "SqlSuffix", "OpenSourceSuffix"]);
        (stack with { Graph = "http://plain", Fabric = "not a url", SqlSuffix = "a/b" }).Problems().ShouldBe(["Graph", "Fabric", "SqlSuffix"]);
    }

    [Fact]
    [Feature("CONN-0298", "CONN-0299")]
    public void Accounts_name_themselves_and_pick_their_tenant_and_the_active_one()
    {
        var ada = new LinkedAccount { UserName = "ada@contoso.com", HomeTenantId = "home" };
        ada.ToString().ShouldBe("ada@contoso.com");
        (ada with { Cloud = AzureCloud.China }).ToString().ShouldBe("ada@contoso.com (AzureChinaCloud)");
        new LinkedAccount { Kind = AccountKind.GitHub, UserName = "octo" }.ToString().ShouldBe("octo (GitHub)");
        ada.SecretKey.ShouldStartWith("linked-account:");
        ada.TenantOr(null).ShouldBe("home");
        (ada with { DefaultTenantId = "chosen" }).TenantOr(string.Empty).ShouldBe("chosen");
        ada.TenantOr("given").ShouldBe("given");
        new AzureTenant("t1", "Contoso", "contoso.com").ToString().ShouldBe("Contoso (contoso.com)");
        new AzureTenant("t1", "Contoso").ToString().ShouldBe("Contoso (t1)");
        new AzureTenant("t1", "t1").ToString().ShouldBe("t1");
        new AzureTenant("t1", string.Empty).ToString().ShouldBe("t1");

        var octo = new LinkedAccount { Kind = AccountKind.GitHub, UserName = "octo" };
        var grace = new LinkedAccount { UserName = "grace" };
        var settings = new AccountSettings { Accounts = [octo, ada, grace] };
        settings.Active(AccountKind.Microsoft).ShouldBe(ada);
        settings.Active(AccountKind.GitHub).ShouldBe(octo);
        settings.ActiveMicrosoftAccount = grace.Id;
        settings.ActiveGitHubAccount = octo.Id;
        settings.Active(AccountKind.Microsoft).ShouldBe(grace);
        settings.Active(AccountKind.GitHub).ShouldBe(octo);
        new AccountSettings().Active(AccountKind.GitHub).ShouldBeNull();
    }

    [Fact]
    [Feature("CONN-0286", "EXPL-0009")]
    public void Resources_know_their_subscription_group_driver_and_endpoints()
    {
        var sales = new AzureResource(AzureResourceKind.SqlDatabase, "/subscriptions/s1/resourceGroups/rg/providers/Microsoft.Sql/servers/a/databases/sales", "sales", "westeurope")
        {
            Host = "a.database.windows.net",
        };
        (sales.Subscription, sales.ResourceGroup, sales.DriverId, sales.CanConnect, sales.HasFirewall).ShouldBe(("s1", "rg", "sqlserver", true, false));
        var odd = new AzureResource(AzureResourceKind.PostgreSqlServer, "/subscriptions", "x", "y");
        (odd.Subscription, odd.ResourceGroup, odd.DriverId, odd.CanConnect, odd.HasFirewall).ShouldBe((string.Empty, string.Empty, "postgresql", false, true));
        new AzureResource(AzureResourceKind.ArcPostgreSql, "i", "n", "l").DriverId.ShouldBe("postgresql");
        new AzureResource(AzureResourceKind.MySqlServer, "i", "n", "l").ShouldSatisfyAllConditions(r => r.DriverId.ShouldBe("mysql"), r => r.HasFirewall.ShouldBeTrue());
        new AzureResource(AzureResourceKind.SqlServer, "i", "n", "l").HasFirewall.ShouldBeTrue();
        new AzureResource(AzureResourceKind.SqlServer, "i", "n", "l") { Host = string.Empty }.CanConnect.ShouldBeFalse();
        new AzureSubscription("s1", "Production", "t").ToString().ShouldBe("Production (s1)");
        new FabricWorkspace("w", "Sales").ToString().ShouldBe("Sales");
        new FabricItem(FabricItemKind.Warehouse, "w", "i", "n").CanConnect.ShouldBeFalse();
        new FabricItem(FabricItemKind.Warehouse, "w", "i", "n") { Host = "h" }.CanConnect.ShouldBeTrue();

        ArmClient.Endpoint(null, 1433).ShouldBe((null, 1433));
        ArmClient.Endpoint("10.0.0.4,31433", 1433).ShouldBe(("10.0.0.4", 31433));
        ArmClient.Endpoint("pg:6432", 5432).ShouldBe(("pg", 6432));
        ArmClient.Endpoint("host", 1433).ShouldBe(("host", 1433));
        ArmClient.Endpoint("host:abc", 1433).ShouldBe(("host:abc", 1433));
        ArmClient.Endpoint(":5", 1433).ShouldBe((":5", 1433));
    }

    [Fact]
    [Feature("CONN-0310")]
    public void Portal_links_open_resources_items_and_the_database_hub()
    {
        var azure = AzureCloud.BuiltIns[0];
        AzureLinks.Portal(azure, "contoso.com", "/subscriptions/s/resourceGroups/g/providers/Microsoft.Sql/servers/a")
            .ShouldBe("https://portal.azure.com/#@contoso.com/resource/subscriptions/s/resourceGroups/g/providers/Microsoft.Sql/servers/a/overview");
        AzureLinks.Fabric(azure, new FabricItem(FabricItemKind.SqlDatabase, "ws", "db", "n")).ShouldBe("https://app.fabric.microsoft.com/groups/ws/sqldatabases/db");
        AzureLinks.Fabric(azure, new FabricItem(FabricItemKind.Warehouse, "ws", "w", "n"))!.ShouldContain("/datawarehouses/w");
        AzureLinks.Fabric(azure, new FabricItem(FabricItemKind.SqlEndpoint, "ws", "e", "n"))!.ShouldContain("/lakewarehouses/e");
        AzureLinks.Fabric(azure, new FabricItem(FabricItemKind.Datamart, "ws", "d", "n"))!.ShouldContain("/datamarts/d");
        AzureLinks.Fabric(AzureCloud.BuiltIns[1], new FabricItem(FabricItemKind.Datamart, "ws", "d", "n")).ShouldBeNull();
        AzureLinks.DatabaseHub(azure).ShouldBe(azure.DatabaseHub);
        AzureLinks.DatabaseHub(AzureCloud.BuiltIns[2]).ShouldBeNull();
    }

    [Fact]
    [Feature("CONN-0010", "CONN-0297")]
    public void Firewall_refusals_of_azure_servers_are_recognised_with_the_client_address()
    {
        var clouds = AzureCloud.BuiltIns;
        AzureFirewall.IsAzureHost("a.database.windows.net", clouds).ShouldBeTrue();
        AzureFirewall.IsAzureHost("a.postgres.database.azure.com", clouds).ShouldBeTrue();
        AzureFirewall.IsAzureHost("a.mysql.database.chinacloudapi.cn", clouds).ShouldBeTrue();
        AzureFirewall.IsAzureHost("localhost", clouds).ShouldBeFalse();
        AzureFirewall.IsAzureHost("a.x", [new AzureCloud()]).ShouldBeFalse();
        AzureFirewall.IsAzureHost("a.x", null!).ShouldBeFalse();

        var sql = new InvalidOperationException("Cannot open server 'a' requested by the login. Client with IP address '203.0.113.7' is not allowed to access the server.");
        AzureFirewall.Blocked(sql, "a.database.windows.net", clouds).ShouldBe(new FirewallBlock("a.database.windows.net", "203.0.113.7"));
        AzureFirewall.Blocked(new IOException("wrapped", sql), "a.database.windows.net", clouds)!.ClientIp.ShouldBe("203.0.113.7");
        AzureFirewall.Blocked(sql, "localhost", clouds).ShouldBeNull();
        AzureFirewall.Blocked(new IOException("no"), "a.database.windows.net", clouds).ShouldBeNull();
        AzureFirewall.Blocked(new IOException("no pg_hba.conf entry for host \"198.51.100.2\", user \"x\""), "p.postgres.database.azure.com", clouds)!.ClientIp.ShouldBe("198.51.100.2");
        AzureFirewall.Blocked(new IOException("Client with IP address 'unknown' is not allowed to connect to this MySQL server."), "m.mysql.database.azure.com", clouds)
            .ShouldBe(new FirewallBlock("m.mysql.database.azure.com", null));

        AzureFirewall.RuleName("  Ada's laptop (home) ").ShouldBe("Ada-s-laptop--home");
        AzureFirewall.RuleName("!!!").ShouldBe("DUDE-client");
        AzureFirewall.RuleName("a-b_c.d").ShouldBe("a-b_c.d");
        AzureFirewall.RuleName(null!).ShouldBe("DUDE-client");
        AzureFirewall.RuleName(new string('a', 200)).Length.ShouldBe(128);
        AzureFirewall.IsRange("10.0.0.1", "10.0.0.9").ShouldBeTrue();
        AzureFirewall.IsRange("10.0.0.9", "10.0.0.1").ShouldBeFalse();
        AzureFirewall.IsRange("10.0.0.1", "x").ShouldBeFalse();
        AzureFirewall.IsRange("x", "10.0.0.1").ShouldBeFalse();
        AzureFirewall.IsRange("::1", "10.0.0.1").ShouldBeFalse();
        AzureFirewall.IsRange("10.0.0.1", "::1").ShouldBeFalse();
    }

    [Fact]
    [Feature("CONN-0016")]
    public void Datamart_connection_strings_give_the_server_and_database()
    {
        Datamart.Parse("Data Source=abc.datamart.pbidedicated.windows.net,1433;Initial Catalog=Budget").ShouldBe(("abc.datamart.pbidedicated.windows.net", "Budget"));
        Datamart.Parse("server=tcp:abc.datamart.pbidedicated.windows.net; database = b").ShouldBe(("abc.datamart.pbidedicated.windows.net", "b"));
        Datamart.Parse("Address=h;Encrypt=True;noequals").ShouldBe(("h", null));
        Datamart.Parse("abc.datamart.pbidedicated.windows.net").ShouldBe(("abc.datamart.pbidedicated.windows.net", null));
        Datamart.Parse("  ").ShouldBe((null, null));
        Datamart.Parse(null!).ShouldBe((null, null));
        Datamart.Suffix.ShouldStartWith(".datamart");
    }

    [Fact]
    [Feature("PLAT-0001")]
    public void Arm_templates_describe_an_azure_sql_database_and_a_sql_server_vm()
    {
        ArmTemplates.Tier("Basic").ShouldBe("Basic");
        ArmTemplates.Tier("S3").ShouldBe("Standard");
        ArmTemplates.Tier("P2").ShouldBe("Premium");
        ArmTemplates.Tier("GP_Gen5_2").ShouldBe("GeneralPurpose");
        ArmTemplates.Tier("BC_Gen5_2").ShouldBe("BusinessCritical");
        ArmTemplates.Tier("HS_Gen5_2").ShouldBe("Hyperscale");
        ArmTemplates.Tier("odd").ShouldBe("GeneralPurpose");
        ArmTemplates.Tier(null!).ShouldBe("GeneralPurpose");

        var (template, parameters) = ArmTemplates.AzureSqlDatabase(new AzureSqlDatabasePlan("srv", "admin", "Secret-1", "app", "westeurope") { Sku = "S0", ClientIp = "203.0.113.7" });
        var resources = template["resources"]!.AsArray();
        resources.Select(r => (string)r!["type"]!).ShouldBe(["Microsoft.Sql/servers", "Microsoft.Sql/servers/databases", "Microsoft.Sql/servers/firewallRules", "Microsoft.Sql/servers/firewallRules"]);
        ((string)resources[1]!["sku"]!["tier"]!).ShouldBe("Standard");
        ((string)resources[3]!["properties"]!["startIpAddress"]!).ShouldBe("203.0.113.7");
        ((string)template["parameters"]!["adminPassword"]!["type"]!).ShouldBe("securestring");
        ((string)parameters["adminPassword"]!["value"]!).ShouldBe("Secret-1");
        ArmTemplates.AzureSqlDatabase(new AzureSqlDatabasePlan("srv", "a", "p", "d", "l") { AllowAzureServices = false })
            .Template["resources"]!.AsArray().Count.ShouldBe(2);

        var (vm, vmParameters) = ArmTemplates.AzureSqlVm(new AzureSqlVmPlan("sqlvm1", "azureuser", "Vm-secret-1", "eastus") { SqlPassword = "Sql-secret-1", ClientIp = "203.0.113.7" });
        vm["resources"]!.AsArray().Select(r => (string)r!["type"]!).ShouldContain("Microsoft.SqlVirtualMachine/sqlVirtualMachines");
        ((string)vmParameters["offer"]!["value"]!).ShouldBe("sql2022-ws2022");
        ((string)vmParameters["clientIp"]!["value"]!).ShouldBe("203.0.113.7");
        ((string)vm["outputs"]!["host"]!["value"]!).ShouldContain("dnsSettings.fqdn");
        Should.Throw<ArgumentNullException>(() => ArmTemplates.AzureSqlDatabase(null!));
        Should.Throw<ArgumentNullException>(() => ArmTemplates.AzureSqlVm(null!));
    }

    [Fact]
    [Feature("CONN-0309", "PLAT-0001")]
    public void Sql_containers_use_the_documented_images_and_settings()
    {
        SqlContainers.Image(SqlContainerKind.SqlServer, "2019").ShouldBe("mcr.microsoft.com/mssql/server:2019-latest");
        SqlContainers.Image(SqlContainerKind.SqlServer, "1999").ShouldBe("mcr.microsoft.com/mssql/server:2025-latest");
        SqlContainers.Image(SqlContainerKind.AzureSqlDatabase, "2019").ShouldBe(SqlContainers.AzureSqlDatabaseImage);
        SqlContainers.Image(SqlContainerKind.SqlEdge, "2019").ShouldBe(SqlContainers.SqlEdgeReplacementImage);

        var server = SqlContainers.Spec(SqlContainerKind.SqlServer, "2022", "dude-a", 14330, "Pass-word1", " data ", 1536);
        server.ShouldSatisfyAllConditions(
            s => s.Environment["MSSQL_PID"].ShouldBe("Developer"),
            s => s.Environment["MSSQL_MEMORY_LIMIT_MB"].ShouldBe("1536"),
            s => s.Volume.ShouldBe("data"),
            s => s.MemoryMb.ShouldBe(2048),
            s => s.VolumeTarget.ShouldBe("/var/opt/mssql"),
            s => (s.ContainerPort, s.HostPort).ShouldBe((1433, 14330)));
        var azure = SqlContainers.Spec(SqlContainerKind.AzureSqlDatabase, string.Empty, "dude-b", 1, "p", null);
        azure.Environment.ContainsKey("MSSQL_PID").ShouldBeFalse();
        azure.Environment.ContainsKey("MSSQL_MEMORY_LIMIT_MB").ShouldBeFalse();
        azure.Volume.ShouldBeNull();
        azure.MemoryMb.ShouldBe(0);

        foreach (var kind in Enum.GetValues<SqlContainerKind>())
        {
            SqlContainers.KindOf(new ContainerInfo("n", "i", "running", 1) { Labels = new Dictionary<string, string> { [DockerEngine.KindLabel] = SqlContainers.Label(kind) } }).ShouldBe(kind);
        }

        SqlContainers.KindOf(new ContainerInfo("n", "i", "exited", null)).ShouldBeNull();
        new ContainerInfo("n", "i", "exited", null).Running.ShouldBeFalse();
        SqlContainers.StrongEnough("Dude-test-2026").ShouldBeTrue();
        SqlContainers.StrongEnough("short1A").ShouldBeFalse();
        SqlContainers.StrongEnough("alllowercase").ShouldBeFalse();
        SqlContainers.StrongEnough(null!).ShouldBeFalse();
        SqlContainers.IsValidName("dude-sql_1.a").ShouldBeTrue();
        SqlContainers.IsValidName("-x").ShouldBeFalse();
        SqlContainers.IsValidName("a b").ShouldBeFalse();
        SqlContainers.IsValidName(string.Empty).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => SqlContainers.KindOf(null!));
        SqlContainers.Versions.ShouldContain("2017");
        _ = new JsonObject();
    }
}
