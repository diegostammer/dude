using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dude.Core.CloudServices;
using Dude.Testing.Azure;

namespace Dude.Core.Tests;

/// <summary>Azure Resource Manager, Fabric and Power BI through their REST APIs (against the local stub).</summary>
public class AzureResourcesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(AzureWorld World, LinkedAccount Ada)> SignedIn()
    {
        var world = new AzureWorld();
        var ada = await world.Accounts.AddMicrosoftAsync("Stub", SignInMethod.DeviceCode, world.Show, Ct);
        return (world, ada);
    }

    [Fact]
    [Feature("CONN-0286", "EXPL-0009", "PLAT-0002")]
    public async Task Every_database_resource_of_a_subscription_is_listed_page_by_page()
    {
        var (world, ada) = await SignedIn();
        using var _ = world;
        world.Stub.PageSize = 1;
        var arm = world.Accounts.Arm(ada, AzureStub.Contoso);
        var problems = new List<string>();
        var resources = await arm.ResourcesAsync("sub-prod", problems, Ct);
        problems.ShouldBeEmpty();
        resources.Select(r => (r.Kind, r.Name)).ShouldBe(
        [
            (AzureResourceKind.SqlServer, "contoso-sql"), (AzureResourceKind.DedicatedSqlPool, "archive"), (AzureResourceKind.DedicatedSqlPool, "history"),
            (AzureResourceKind.SqlDatabase, "notes"), (AzureResourceKind.SqlDatabase, "sales"), (AzureResourceKind.ManagedInstance, "contoso-mi"),
            (AzureResourceKind.SynapseWorkspace, "bare-syn"), (AzureResourceKind.SynapseSqlPool, "small"), (AzureResourceKind.SynapseWorkspace, "contoso-syn"), (AzureResourceKind.SynapseSqlPool, "dwpool"),
            (AzureResourceKind.PostgreSqlServer, "contoso-pg"), (AzureResourceKind.MySqlServer, "contoso-my"), (AzureResourceKind.ArcSqlManagedInstance, "arc-sql"),
            (AzureResourceKind.ArcPostgreSql, "arc-pg"),
        ]);
        var sales = resources.Single(r => r.Name == "sales");
        sales.ShouldSatisfyAllConditions(
            r => r.Host.ShouldBe("contoso-sql.database.windows.net"),
            r => r.Database.ShouldBe("sales"),
            r => r.AdminLogin.ShouldBe("sqladmin"),
            r => r.Detail.ShouldBe("GP_S_Gen5_1 · Online"),
            r => r.ParentId.ShouldBe(resources[0].Id),
            r => r.Subscription.ShouldBe("sub-prod"),
            r => r.ResourceGroup.ShouldBe("rg-data"));
        resources.Single(r => r.Name == "dwpool").Host.ShouldBe("contoso-syn.sql.azuresynapse.net");
        resources.Single(r => r.Name == "contoso-syn").Host.ShouldBe("contoso-syn-ondemand.sql.azuresynapse.net");
        resources.Single(r => r.Name == "arc-sql").ShouldSatisfyAllConditions(r => r.Host.ShouldBe("10.0.0.4"), r => r.Port.ShouldBe(31433), r => r.Detail.ShouldBe("Ready"),
            r => r.Endpoint.ShouldBe("10.0.0.4:31433"));
        resources.Single(r => r.Name == "bare-syn").Endpoint.ShouldBeNull();
        resources.Single(r => r.Name == "arc-pg").ShouldSatisfyAllConditions(r => r.Host.ShouldBe("10.0.0.5"), r => r.Port.ShouldBe(5432));
        resources.Single(r => r.Name == "contoso-my").Database.ShouldBeNull();
        resources.Single(r => r.Name == "notes").Detail.ShouldBe("Online");
        resources.Single(r => r.Name == "small").ShouldSatisfyAllConditions(r => r.Host.ShouldBeNull(), r => r.Detail.ShouldBeEmpty());

        // Unregistered providers list nothing (their refusal is kept); other refusals stop the listing.
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("Microsoft.Synapse/workspaces$"), _ => StubAnswer.Json(409, new JsonObject { ["error"] = new JsonObject { ["code"] = "MissingSubscriptionRegistration", ["message"] = "not registered" } })));
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("Microsoft.AzureArcData/sqlManagedInstances$"), _ => StubAnswer.Json(404, new JsonObject { ["message"] = "no provider" })));
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("Microsoft.DBforMySQL/flexibleServers$"), _ => StubAnswer.Json(400, new JsonObject { ["error"] = new JsonObject { ["code"] = "NoRegisteredProviderFound" } })));
        (await arm.ResourcesAsync("sub-prod", problems, Ct)).ShouldNotContain(r => r.Kind == AzureResourceKind.SynapseWorkspace);
        problems.Count.ShouldBe(3);
        problems[0].ShouldContain("not registered");
        problems.ShouldContain(p => p.Contains("NoRegisteredProviderFound", StringComparison.Ordinal));
        (await arm.ResourcesAsync("sub-prod", null, Ct)).ShouldNotBeEmpty();
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("Microsoft.Sql/managedInstances$"), _ => StubAnswer.Json(403, new JsonObject { ["error"] = new JsonObject { ["message"] = "AuthorizationFailed" } })));
        (await Should.ThrowAsync<CloudServiceException>(() => arm.ResourcesAsync("sub-prod", null, Ct))).Status.ShouldBe(HttpStatusCode.Forbidden);
        world.Stub.Overrides.Clear();

        // A server is found by its host name in any subscription.
        (await arm.FindServerAsync("CONTOSO-PG.postgres.database.azure.com", Ct))!.Kind.ShouldBe(AzureResourceKind.PostgreSqlServer);
        (await arm.FindServerAsync("nowhere.database.windows.net", Ct)).ShouldBeNull();
        (await arm.TenantsAsync(Ct)).Count.ShouldBe(2);
        (await arm.LocationsAsync("sub-prod", Ct)).ShouldBe([("westeurope", "West Europe"), ("eastus", "East US")]);
        (await arm.ResourceGroupsAsync("sub-prod", Ct)).ShouldBe(["rg-data"]);
    }

    [Fact]
    [Feature("CONN-0010", "CONN-0297")]
    public async Task Firewall_rules_are_added_to_sql_postgresql_and_mysql_servers()
    {
        var (world, ada) = await SignedIn();
        using var _ = world;
        world.Stub.RunningPolls = 1;
        var arm = world.Accounts.Arm(ada, null);
        var resources = await arm.ResourcesAsync("sub-prod", null, Ct);
        foreach (var server in resources.Where(r => r.HasFirewall))
        {
            await arm.AddFirewallRuleAsync(server, "Ada laptop", "203.0.113.7", "203.0.113.7", Ct);
            var rule = world.Stub.Resource($"{server.Id}/firewallRules/Ada laptop").ShouldNotBeNull();
            ((string)rule["properties"]!["startIpAddress"]!).ShouldBe("203.0.113.7");
        }

        world.Stub.Requests.ShouldContain(r => r.Method == "PUT" && r.Path.Contains("Microsoft.DBforMySQL", StringComparison.Ordinal) && r.Path.Contains(ArmClient.MySqlApi, StringComparison.Ordinal));
        (await Should.ThrowAsync<CloudServiceException>(() => arm.AddFirewallRuleAsync(resources.Single(r => r.Kind == AzureResourceKind.ManagedInstance), "r", "1.1.1.1", "1.1.1.1", Ct)))
            .Message.ShouldContain("no firewall");
        await Should.ThrowAsync<ArgumentNullException>(() => arm.AddFirewallRuleAsync(null!, "r", "a", "b", Ct));
    }

    [Fact]
    [Feature("PLAT-0001", "PLAT-0002", "XFER-0051")]
    public async Task Templates_arc_instances_and_managed_instance_links_go_through_resource_manager()
    {
        var (world, ada) = await SignedIn();
        using var _ = world;
        var arm = world.Accounts.Arm(ada, null);
        await arm.EnsureResourceGroupAsync("sub-prod", "rg-new", "westeurope", Ct);
        (await arm.ResourceGroupsAsync("sub-prod", Ct)).ShouldContain("rg-new");

        var (template, parameters) = ArmTemplates.AzureSqlDatabase(new AzureSqlDatabasePlan("newsrv", "admin", "Secret-1", "app", "westeurope"));
        var deployment = await arm.DeployAsync("sub-prod", "rg-new", "dude-sql", template, parameters, Ct);
        deployment.ShouldSatisfyAllConditions(d => d.State.ShouldBe("Succeeded"), d => d.Outputs["host"].ShouldBe("newsrv.database.windows.net"));
        (await arm.ResourcesAsync("sub-prod", null, Ct)).ShouldContain(r => r.Name == "app" && r.Kind == AzureResourceKind.SqlDatabase);

        // A failed deployment reports Azure's error (or the whole answer when there is no error part).
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("deployments/dude-vm$"), _ => StubAnswer.Json(200, new JsonObject
        {
            ["properties"] = new JsonObject { ["provisioningState"] = "Failed", ["error"] = new JsonObject { ["message"] = "SkuNotAvailable" } },
        })));
        var vm = ArmTemplates.AzureSqlVm(new AzureSqlVmPlan("vm", "u", "p", "eastus"));
        (await Should.ThrowAsync<CloudServiceException>(() => arm.DeployAsync("sub-prod", "rg-new", "dude-vm", vm.Template, vm.Parameters, Ct))).Message.ShouldContain("SkuNotAvailable");
        world.Stub.Overrides.Add(("GET", "arm.", new Regex("deployments/dude-vm$"), _ => StubAnswer.Json(200, new JsonObject { ["name"] = "dude-vm" })));
        (await Should.ThrowAsync<CloudServiceException>(() => arm.DeployAsync("sub-prod", "rg-new", "dude-vm", vm.Template, vm.Parameters, Ct))).Message.ShouldContain("ended Unknown");
        world.Stub.Overrides.Clear();
        (await arm.DeployAsync("sub-prod", "rg-new", "dude-vm2", vm.Template, vm.Parameters, Ct)).Outputs["host"].ShouldBe("vm.eastus.cloudapp.azure.com");
        (await arm.DeployAsync("sub-prod", "rg-new", "dude-empty", new JsonObject(), new JsonObject(), Ct)).Outputs.ShouldBeEmpty();

        // Arc-enabled SQL Managed Instance and PostgreSQL: created in a custom location, then deleted.
        await arm.CreateArcInstanceAsync(new ArcInstancePlan("sub-prod", "rg-data", "arc-new", "eastus", "/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.ExtendedLocation/customLocations/k8s", "arcadmin", "Secret-1")
        {
            Tier = "BusinessCritical",
            Cores = 4,
        }, Ct);
        var created = world.Stub.Resource("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.AzureArcData/sqlManagedInstances/arc-new").ShouldNotBeNull();
        ((string)created["sku"]!["tier"]!).ShouldBe("BusinessCritical");
        ((string)created["extendedLocation"]!["type"]!).ShouldBe("CustomLocation");
        await arm.CreateArcInstanceAsync(new ArcInstancePlan("sub-prod", "rg-data", "arc-pg2", "eastus", "cl", "postgres", "Secret-1") { PostgreSql = true }, Ct);
        world.Stub.Resource("/subscriptions/sub-prod/resourceGroups/rg-data/providers/Microsoft.AzureArcData/postgresInstances/arc-pg2")!["sku"].ShouldBeNull();
        var resources = await arm.ResourcesAsync("sub-prod", null, Ct);
        resources.Single(r => r.Name == "arc-new").ShouldSatisfyAllConditions(r => r.Host.ShouldBeNull(), r => r.Detail.ShouldBeNull());
        await arm.DeleteAsync(resources.Single(r => r.Name == "arc-new"), Ct);
        await arm.DeleteAsync(resources.Single(r => r.Name == "app"), Ct);
        (await arm.ResourcesAsync("sub-prod", null, Ct)).ShouldNotContain(r => r.Name == "arc-new" || r.Name == "app");
        await Should.ThrowAsync<ArgumentNullException>(() => arm.CreateArcInstanceAsync(null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => arm.DeleteAsync(null!, Ct));

        // The Managed Instance link: certificates both ways, the distributed availability group, failover.
        var mi = resources.Single(r => r.Kind == AzureResourceKind.ManagedInstance);
        (await arm.EndpointCertificateAsync(mi, Ct)).ShouldBe("0x3082ABCDEF");
        await arm.TrustCertificateAsync(mi, "sql-box", "0x30AA", Ct);
        ((string)world.Stub.Resource($"{mi.Id}/serverTrustCertificates/sql-box")!["properties"]!["publicBlob"]!).ShouldBe("0x30AA");
        await arm.CreateLinkAsync(mi, new ManagedInstanceLinkPlan
        {
            LinkName = "link1",
            AvailabilityGroup = "AG_sales",
            InstanceAvailabilityGroup = "MI_AG_sales",
            SourceEndpoint = "TCP://box:5022",
            Databases = ["sales"],
            Synchronous = true,
        }, Ct);
        var link = world.Stub.Resource($"{mi.Id}/distributedAvailabilityGroups/link1")!["properties"]!;
        ((string)link["replicationMode"]!, (string)link["databases"]![0]!["databaseName"]!).ShouldBe(("Sync", "sales"));
        await arm.CreateLinkAsync(mi, new ManagedInstanceLinkPlan { LinkName = "link2", AvailabilityGroup = "a", InstanceAvailabilityGroup = "b", SourceEndpoint = "c", Databases = [] }, Ct);
        ((string)world.Stub.Resource($"{mi.Id}/distributedAvailabilityGroups/link2")!["properties"]!["replicationMode"]!).ShouldBe("Async");
        await arm.FailoverLinkAsync(mi, "link1", forced: false, Ct);
        await arm.FailoverLinkAsync(mi, "link1", forced: true, Ct);
        world.Stub.Requests.Where(r => r.Path.Contains("/failover", StringComparison.Ordinal)).Select(r => (string)JsonNode.Parse(r.Body)!["failoverType"]!).ShouldBe(["Planned", "ForcedAllowDataLoss"]);
        world.Stub.Remove($"{mi.Id}/endpointCertificates/DATABASE_MIRRORING");
        world.Stub.Put($"{mi.Id}/endpointCertificates/DATABASE_MIRRORING", new JsonObject { ["properties"] = new JsonObject() });
        (await Should.ThrowAsync<CloudServiceException>(() => arm.EndpointCertificateAsync(mi, Ct))).Message.ShouldContain("did not give");
        await Should.ThrowAsync<ArgumentNullException>(() => arm.EndpointCertificateAsync(null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => arm.TrustCertificateAsync(null!, "n", "b", Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => arm.CreateLinkAsync(null!, null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => arm.CreateLinkAsync(mi, null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => arm.FailoverLinkAsync(null!, "l", false, Ct));
    }

    [Fact]
    [Feature("CONN-0287", "CONN-0311", "CONN-0016")]
    public async Task Fabric_workspaces_items_and_power_bi_datamarts_are_listed_created_and_deleted()
    {
        var (world, ada) = await SignedIn();
        using var _ = world;
        world.Stub.PageSize = 1;
        world.Stub.RunningPolls = 2;
        var fabric = world.Accounts.Fabric(ada, null).ShouldNotBeNull();
        (await fabric.WorkspacesAsync(Ct)).ShouldBe([new FabricWorkspace("ws-sales", "Sales")]);
        world.Stub.Put("/v1/workspaces/ws-two", new JsonObject { ["id"] = "ws-two", ["displayName"] = "Two" });
        (await fabric.WorkspacesAsync(Ct)).Count.ShouldBe(2);
        var items = await fabric.ItemsAsync("ws-sales", Ct);
        items.ShouldBe(
        [
            new FabricItem(FabricItemKind.SqlDatabase, "ws-sales", "db-orders", "orders") { Host = "orders-x1.database.fabric.microsoft.com", Database = "orders-db0001" },
            new FabricItem(FabricItemKind.Warehouse, "ws-sales", "wh-1", "SalesWarehouse") { Host = "x1.datawarehouse.fabric.microsoft.com", Database = "SalesWarehouse" },
            new FabricItem(FabricItemKind.SqlEndpoint, "ws-sales", "ep-1", "Lakehouse") { Host = "x1.datawarehouse.fabric.microsoft.com", Database = "Lakehouse" },
        ]);

        var created = await fabric.CreateSqlDatabaseAsync("ws-sales", "inventory", "Stock levels", Ct);
        created.ShouldSatisfyAllConditions(i => i.Name.ShouldBe("inventory"), i => i.Kind.ShouldBe(FabricItemKind.SqlDatabase));
        ((string)JsonNode.Parse(world.Stub.Requests.Last(r => r.Method == "POST" && r.Host.StartsWith("fabric.", StringComparison.Ordinal)).Body)!["description"]!).ShouldBe("Stock levels");
        (await fabric.ItemsAsync("ws-sales", Ct)).Count(i => i.Kind == FabricItemKind.SqlDatabase).ShouldBe(2);
        await fabric.CreateSqlDatabaseAsync("ws-sales", "nodescription", null, Ct);
        await fabric.DeleteSqlDatabaseAsync("ws-sales", created.Id, Ct);
        (await fabric.ItemsAsync("ws-sales", Ct)).ShouldNotContain(i => i.Id == created.Id);

        // Items still being provisioned have no properties, so no endpoint yet.
        world.Stub.Put("/v1/workspaces/ws-two/sqlDatabases/db-new", new JsonObject { ["id"] = "db-new", ["type"] = "SQLDatabase", ["displayName"] = "new", ["workspaceId"] = "ws-two" });
        world.Stub.Put("/v1/workspaces/ws-two/warehouses/wh-new", new JsonObject { ["id"] = "wh-new", ["type"] = "Warehouse", ["displayName"] = "newwh", ["workspaceId"] = "ws-two" });
        (await fabric.ItemsAsync("ws-two", Ct)).ShouldAllBe(i => i.Host == null && !i.CanConnect);
        (await Should.ThrowAsync<CloudServiceException>(() => fabric.DeleteSqlDatabaseAsync("ws-sales", created.Id, Ct))).Status.ShouldBe(HttpStatusCode.NotFound);

        // An operation that ends without the created item.
        world.Stub.Overrides.Add(("POST", "fabric.", new Regex("sqlDatabases$"), _ => new StubAnswer(201, "null")));
        (await Should.ThrowAsync<CloudServiceException>(() => fabric.CreateSqlDatabaseAsync("ws-sales", "x", null, Ct))).Message.ShouldContain("did not return");

        var powerBi = world.Accounts.PowerBi(ada, null).ShouldNotBeNull();
        (await powerBi.WorkspacesAsync(Ct)).ShouldBe([new FabricWorkspace("grp-1", "Finance")]);
        world.Stub.Put("/v1.0/myorg/groups/grp-1/datamarts/dm-2", new JsonObject { ["id"] = "dm-2", ["name"] = "Plain", ["server"] = "plain.datamart.pbidedicated.windows.net" });
        world.Stub.Put("/v1.0/myorg/groups/grp-1/datamarts/dm-3", new JsonObject { ["id"] = "dm-3", ["name"] = "Unknown" });
        (await powerBi.DatamartsAsync("grp-1", Ct)).ShouldBe(
        [
            new FabricItem(FabricItemKind.Datamart, "grp-1", "dm-1", "Budget") { Host = "abc123.datamart.pbidedicated.windows.net", Database = "budget-db" },
            new FabricItem(FabricItemKind.Datamart, "grp-1", "dm-2", "Plain") { Host = "plain.datamart.pbidedicated.windows.net", Database = "Plain" },
            new FabricItem(FabricItemKind.Datamart, "grp-1", "dm-3", "Unknown") { Host = null, Database = "Unknown" },
        ]);

        // Clouds without Fabric or Power BI have no clients for them.
        world.Settings.Clouds[0] = AzureWorld.StubCloud with { Fabric = string.Empty, PowerBi = string.Empty };
        world.Accounts.Fabric(ada, null).ShouldBeNull();
        world.Accounts.PowerBi(ada, null).ShouldBeNull();
    }

    private sealed class Scripted(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    [Fact]
    [Feature("CONN-0286")]
    public async Task Rest_answers_errors_and_long_running_operations_are_read_the_way_each_service_writes_them()
    {
        CloudRest Rest(Func<HttpRequestMessage, HttpResponseMessage> answer, int polls = 5) =>
            new(new Scripted(answer), "https://svc", "Svc", _ => Task.FromResult("t")) { Delay = (_, _) => Task.CompletedTask, MaxPolls = polls };

        var rest = Rest(_ => Json(HttpStatusCode.OK, "{}"));
        rest.BaseUrl.ShouldBe("https://svc/");
        rest.Url("a/b").ShouldBe(new Uri("https://svc/a/b"));
        rest.Url("https://other/x").ShouldBe(new Uri("https://other/x"));
        rest.Url("/rooted").ShouldBe(new Uri("https://svc/rooted"));
        (await rest.GetAsync("x", Ct)).ToJsonString().ShouldBe("{}");
        (await Rest(_ => Json(HttpStatusCode.OK, string.Empty)).GetAsync("x", Ct)).ToJsonString().ShouldBe("{}");
        (await Rest(_ => Json(HttpStatusCode.OK, "{}")).ListAsync("x", Ct)).ShouldBeEmpty();

        // Errors: ARM's error.message, Fabric's message, error codes, text that is not JSON, an empty body.
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.BadRequest, "{\"errorCode\":\"InvalidInput\"}")).GetAsync("x", Ct))).Message.ShouldEndWith("InvalidInput");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"C\"}}")).GetAsync("x", Ct))).Message.ShouldEndWith(": C");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.BadRequest, "{\"other\":1}")).GetAsync("x", Ct))).Message.ShouldEndWith("{\"other\":1}");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.BadRequest, "{\"error\":{}}")).GetAsync("x", Ct))).Message.ShouldEndWith("{}");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.BadRequest, "[1]")).GetAsync("x", Ct))).Message.ShouldEndWith("[1]");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.BadGateway, "<html/>")).GetAsync("x", Ct))).Message.ShouldEndWith("<html/>");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => Json(HttpStatusCode.NotFound, string.Empty)).GetAsync("x", Ct))).Message.ShouldEndWith("Not Found");
        (await Should.ThrowAsync<CloudServiceException>(() => Rest(_ => throw new HttpRequestException("dns")).GetAsync("x", Ct))).Message.ShouldContain("cannot be reached");

        // Long-running operations: 202 with Location, polled "Running" without a status, failure, never ending.
        var polls = 0;
        var accepted = Rest(r => r.Method == HttpMethod.Put
            ? Json(HttpStatusCode.Accepted, string.Empty, ("Location", "https://svc/op"), ("Retry-After", "soon"))
            : ++polls < 2 ? Json(HttpStatusCode.Accepted, string.Empty, ("Retry-After", "1")) : Json(HttpStatusCode.OK, "{\"properties\":{\"provisioningState\":\"Succeeded\"}}"));
        (await accepted.SendAndWaitAsync(HttpMethod.Put, "x", new JsonObject(), Ct))!["properties"].ShouldNotBeNull();
        var empty = Rest(r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.Accepted, string.Empty, ("Location", "https://svc/op")) : Json(HttpStatusCode.OK, string.Empty));
        (await empty.SendAndWaitAsync(HttpMethod.Put, "x", null, Ct)).ShouldBeNull();
        var failed = Rest(r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.Created, "{}", ("Azure-AsyncOperation", "https://svc/op")) : Json(HttpStatusCode.OK, "{\"status\":\"Failed\",\"error\":{\"message\":\"Quota\"}}"));
        (await Should.ThrowAsync<CloudServiceException>(() => failed.SendAndWaitAsync(HttpMethod.Put, "x", null, Ct))).Message.ShouldContain("failed: Quota");
        var canceled = Rest(r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.Created, "{}", ("Azure-AsyncOperation", "https://svc/op")) : Json(HttpStatusCode.OK, "{\"status\":\"Canceled\"}"));
        (await Should.ThrowAsync<CloudServiceException>(() => canceled.SendAndWaitAsync(HttpMethod.Put, "x", null, Ct))).Message.ShouldContain("canceled");
        var endless = Rest(r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.Created, "{}", ("Azure-AsyncOperation", "https://svc/op")) : Json(HttpStatusCode.OK, "{\"status\":\"InProgress\"}"), polls: 2);
        (await Should.ThrowAsync<CloudServiceException>(() => endless.SendAndWaitAsync(HttpMethod.Put, "x", null, Ct))).Message.ShouldContain("did not end in time");
        var cancelled = Rest(r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.Created, "{}", ("Azure-AsyncOperation", "https://svc/op")) : Json(HttpStatusCode.OK, "{\"status\":\"Cancelled\"}"));
        await Should.ThrowAsync<CloudServiceException>(() => cancelled.SendAndWaitAsync(HttpMethod.Put, "x", null, Ct));
        var same = Rest(r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.Accepted, string.Empty, ("Location", "https://svc/op")) : Json(HttpStatusCode.OK, "{\"status\":\"Succeeded\"}", ("Location", "https://svc/op")));
        (await same.SendAndWaitAsync(HttpMethod.Put, "x", null, Ct))!["status"]!.ToString().ShouldBe("Succeeded");
        new CloudServiceException("m").Status.ShouldBeNull();
    }
}
