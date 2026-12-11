using System.Globalization;
using System.Text.Json.Nodes;

namespace Dude.Core.CloudServices;

/// <summary>What an Azure resource in the Azure explorer is.</summary>
public enum AzureResourceKind
{
    SqlServer,
    SqlDatabase,
    DedicatedSqlPool,
    ManagedInstance,
    SynapseWorkspace,
    SynapseSqlPool,
    PostgreSqlServer,
    MySqlServer,
    ArcSqlManagedInstance,
    ArcPostgreSql,
}

/// <summary>A storage account of a subscription, with its blob endpoint (https://name.blob.suffix/).</summary>
public sealed record AzureStorageAccount(string Name, string Id, string BlobEndpoint)
{
    /// <summary>The storage suffix of its cloud (core.windows.net), from the blob endpoint.</summary>
    public string Suffix => Uri.TryCreate(BlobEndpoint, UriKind.Absolute, out var url) && url.Host.IndexOf(".blob.", StringComparison.OrdinalIgnoreCase) is > 0 and var at
        ? url.Host[(at + 6)..]
        : "core.windows.net";

    public override string ToString() => Name;
}

/// <summary>A subscription a tenant's account sees.</summary>
public sealed record AzureSubscription(string Id, string Name, string TenantId)
{
    public override string ToString() => $"{Name} ({Id})";
}

/// <summary>
/// An Azure database resource: a server (SQL logical server, managed instance, Synapse workspace, PostgreSQL or MySQL
/// flexible server, Arc-enabled instance) or a database on one. <see cref="Host"/> and <see cref="Port"/> are where a
/// client connects; <see cref="Database"/> the database a connection opens.
/// </summary>
public sealed record AzureResource(AzureResourceKind Kind, string Id, string Name, string Location)
{
    public string? Host { get; init; }

    public int Port { get; init; }

    public string? Database { get; init; }

    public string? AdminLogin { get; init; }

    /// <summary>The server a database belongs to (its resource id).</summary>
    public string? ParentId { get; init; }

    /// <summary>State, edition or tier, as the service reports it.</summary>
    public string? Detail { get; init; }

    /// <summary>The subscription id, from the resource id.</summary>
    public string Subscription => Part("subscriptions");

    /// <summary>The resource group, from the resource id.</summary>
    public string ResourceGroup => Part("resourceGroups");

    /// <summary>The DUDE driver a connection to the resource uses.</summary>
    public string DriverId => Kind switch
    {
        AzureResourceKind.PostgreSqlServer or AzureResourceKind.ArcPostgreSql => "postgresql",
        AzureResourceKind.MySqlServer => "mysql",
        _ => "sqlserver",
    };

    /// <summary>Where clients connect, "host:port" (null while the service shows none, as an Arc instance still being created).</summary>
    public string? Endpoint => CanConnect ? $"{Host}:{Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : null;

    /// <summary>Whether DUDE can open a connection to it (a host is known).</summary>
    public bool CanConnect => Host is { Length: > 0 };

    /// <summary>Whether the server has a firewall DUDE can add rules to.</summary>
    public bool HasFirewall => Kind is AzureResourceKind.SqlServer or AzureResourceKind.PostgreSqlServer or AzureResourceKind.MySqlServer;

    private string Part(string name)
    {
        var parts = Id.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.FindIndex(parts, p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < parts.Length ? parts[at + 1] : string.Empty;
    }
}

/// <summary>An ARM deployment's end: its state and outputs.</summary>
public sealed record AzureDeployment(string Name, string State, IReadOnlyDictionary<string, string> Outputs);

/// <summary>
/// Azure Resource Manager through its REST API (no SDK): tenants, subscriptions, database resources, firewall rules,
/// resource groups, template deployments, Arc data services and Managed Instance links.
/// </summary>
public sealed class ArmClient(CloudRest rest)
{
    public const string SubscriptionsApi = "2022-12-01";
    public const string SqlApi = "2021-11-01";
    public const string SynapseApi = "2021-06-01";
    public const string PostgreSqlApi = "2022-12-01";
    public const string MySqlApi = "2023-12-30";
    public const string ArcApi = "2023-01-15-preview";
    public const string ResourcesApi = "2021-04-01";
    public const string LinkApi = "2023-08-01-preview";
    public const string StorageApi = "2023-01-01";

    /// <summary>The directories the signed-in account can use.</summary>
    public async Task<IReadOnlyList<AzureTenant>> TenantsAsync(CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync($"tenants?api-version={SubscriptionsApi}", cancellationToken).ConfigureAwait(false))
            .Select(t => new AzureTenant((string)t["tenantId"]!, (string?)t["displayName"] ?? (string)t["tenantId"]!, (string?)t["defaultDomain"]))];

    /// <summary>The subscriptions of the tenant the token was issued for.</summary>
    public async Task<IReadOnlyList<AzureSubscription>> SubscriptionsAsync(CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync($"subscriptions?api-version={SubscriptionsApi}", cancellationToken).ConfigureAwait(false))
            .Select(s => new AzureSubscription((string)s["subscriptionId"]!, (string)s["displayName"]!, (string)s["tenantId"]!))];

    /// <summary>
    /// Every database resource of a subscription, servers before their databases. A resource provider that is not
    /// registered in the subscription lists nothing; <paramref name="problems"/> receives the other refusals.
    /// </summary>
    public async Task<IReadOnlyList<AzureResource>> ResourcesAsync(string subscription, ICollection<string>? problems = null, CancellationToken cancellationToken = default)
    {
        var root = $"subscriptions/{subscription}/providers/";
        var found = new List<AzureResource>();
        async Task<IReadOnlyList<JsonNode>> Try(string path)
        {
            try
            {
                return await rest.ListAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (CloudServiceException e) when (e.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.BadRequest)
            {
                problems?.Add(e.Message);
                return [];
            }
        }

        foreach (var server in await Try($"{root}Microsoft.Sql/servers?api-version={SqlApi}").ConfigureAwait(false))
        {
            var sql = Resource(AzureResourceKind.SqlServer, server) with { Host = Text(server, "fullyQualifiedDomainName"), Port = 1433, AdminLogin = Text(server, "administratorLogin"), Database = "master", Detail = Text(server, "version") };
            found.Add(sql);
            foreach (var database in await Try($"{sql.Id}/databases?api-version={SqlApi}").ConfigureAwait(false))
            {
                var name = (string)database["name"]!;
                if (name == "master")
                {
                    continue;
                }

                var warehouse = ((string?)database["kind"])?.Contains("datawarehouse", StringComparison.OrdinalIgnoreCase) == true
                    || (string?)database["sku"]?["tier"] == "DataWarehouse";
                found.Add(Resource(warehouse ? AzureResourceKind.DedicatedSqlPool : AzureResourceKind.SqlDatabase, database) with
                {
                    Host = sql.Host,
                    Port = 1433,
                    Database = name,
                    AdminLogin = sql.AdminLogin,
                    ParentId = sql.Id,
                    Detail = string.Join(" · ", new[] { (string?)database["sku"]?["name"], Text(database, "status") }.Where(t => t is { Length: > 0 })),
                });
            }
        }

        foreach (var instance in await Try($"{root}Microsoft.Sql/managedInstances?api-version={SqlApi}").ConfigureAwait(false))
        {
            found.Add(Resource(AzureResourceKind.ManagedInstance, instance) with
            {
                Host = Text(instance, "fullyQualifiedDomainName"),
                Port = 1433,
                AdminLogin = Text(instance, "administratorLogin"),
                Database = "master",
                Detail = Text(instance, "state"),
            });
        }

        foreach (var workspace in await Try($"{root}Microsoft.Synapse/workspaces?api-version={SynapseApi}").ConfigureAwait(false))
        {
            var endpoints = workspace["properties"]!["connectivityEndpoints"];
            var synapse = Resource(AzureResourceKind.SynapseWorkspace, workspace) with
            {
                Host = (string?)endpoints?["sqlOnDemand"],
                Port = 1433,
                AdminLogin = Text(workspace, "sqlAdministratorLogin"),
                Database = "master",
                Detail = "Built-in",
            };
            found.Add(synapse);
            foreach (var pool in await Try($"{synapse.Id}/sqlPools?api-version={SynapseApi}").ConfigureAwait(false))
            {
                found.Add(Resource(AzureResourceKind.SynapseSqlPool, pool) with
                {
                    Host = (string?)endpoints?["sql"],
                    Port = 1433,
                    Database = (string)pool["name"]!,
                    AdminLogin = synapse.AdminLogin,
                    ParentId = synapse.Id,
                    Detail = string.Join(" · ", new[] { (string?)pool["sku"]?["name"], Text(pool, "status") }.Where(t => t is { Length: > 0 })),
                });
            }
        }

        foreach (var server in await Try($"{root}Microsoft.DBforPostgreSQL/flexibleServers?api-version={PostgreSqlApi}").ConfigureAwait(false))
        {
            found.Add(Resource(AzureResourceKind.PostgreSqlServer, server) with
            {
                Host = Text(server, "fullyQualifiedDomainName"),
                Port = 5432,
                AdminLogin = Text(server, "administratorLogin"),
                Database = "postgres",
                Detail = Text(server, "version"),
            });
        }

        foreach (var server in await Try($"{root}Microsoft.DBforMySQL/flexibleServers?api-version={MySqlApi}").ConfigureAwait(false))
        {
            found.Add(Resource(AzureResourceKind.MySqlServer, server) with
            {
                Host = Text(server, "fullyQualifiedDomainName"),
                Port = 3306,
                AdminLogin = Text(server, "administratorLogin"),
                Detail = Text(server, "version"),
            });
        }

        foreach (var instance in await Try($"{root}Microsoft.AzureArcData/sqlManagedInstances?api-version={ArcApi}").ConfigureAwait(false))
        {
            var (host, port) = Endpoint((string?)CloudRest.At(instance, "properties", "k8sRaw", "status", "endpoints", "primary"), 1433);
            found.Add(Resource(AzureResourceKind.ArcSqlManagedInstance, instance) with
            {
                Host = host,
                Port = port,
                AdminLogin = Text(instance, "admin"),
                Database = "master",
                Detail = (string?)CloudRest.At(instance, "properties", "k8sRaw", "status", "state"),
            });
        }

        foreach (var instance in await Try($"{root}Microsoft.AzureArcData/postgresInstances?api-version={ArcApi}").ConfigureAwait(false))
        {
            var (host, port) = Endpoint((string?)CloudRest.At(instance, "properties", "k8sRaw", "status", "primaryEndpoint"), 5432);
            found.Add(Resource(AzureResourceKind.ArcPostgreSql, instance) with
            {
                Host = host,
                Port = port,
                AdminLogin = Text(instance, "admin"),
                Database = "postgres",
                Detail = (string?)CloudRest.At(instance, "properties", "k8sRaw", "status", "state"),
            });
        }

        return found;
    }

    /// <summary>The server whose host name is <paramref name="host"/>, in any subscription the account sees (null when none).</summary>
    public async Task<AzureResource?> FindServerAsync(string host, CancellationToken cancellationToken = default)
    {
        foreach (var subscription in await SubscriptionsAsync(cancellationToken).ConfigureAwait(false))
        {
            if ((await ResourcesAsync(subscription.Id, null, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(r => r.HasFirewall && string.Equals(r.Host, host, StringComparison.OrdinalIgnoreCase)) is { } server)
            {
                return server;
            }
        }

        return null;
    }

    /// <summary>Adds (or replaces) a firewall rule letting <paramref name="start"/>..<paramref name="end"/> reach the server.</summary>
    public async Task AddFirewallRuleAsync(AzureResource server, string rule, string start, string end, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        var api = server.Kind switch
        {
            AzureResourceKind.SqlServer => SqlApi,
            AzureResourceKind.PostgreSqlServer => PostgreSqlApi,
            AzureResourceKind.MySqlServer => MySqlApi,
            _ => throw new CloudServiceException($"{server.Name} has no firewall rules."),
        };
        await rest.SendAndWaitAsync(HttpMethod.Put, $"{server.Id}/firewallRules/{Uri.EscapeDataString(rule)}?api-version={api}",
            new JsonObject { ["properties"] = new JsonObject { ["startIpAddress"] = start, ["endIpAddress"] = end } }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The storage accounts of a subscription: name, resource id and blob endpoint.</summary>
    public async Task<IReadOnlyList<AzureStorageAccount>> StorageAccountsAsync(string subscription, CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync($"subscriptions/{subscription}/providers/Microsoft.Storage/storageAccounts?api-version={StorageApi}", cancellationToken).ConfigureAwait(false))
            .Select(a => new AzureStorageAccount((string)a["name"]!, (string)a["id"]!, (string?)a["properties"]?["primaryEndpoints"]?["blob"] ?? string.Empty))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The first access key of a storage account (the caller needs the listKeys action on it).</summary>
    public async Task<string> StorageKeyAsync(AzureStorageAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var keys = await rest.SendAndWaitAsync(HttpMethod.Post, $"{account.Id}/listKeys?api-version={StorageApi}", null, cancellationToken).ConfigureAwait(false);
        return (string?)(keys?["keys"] as JsonArray)?.FirstOrDefault()?["value"] ?? throw new CloudServiceException(account.Name);
    }

    /// <summary>The Azure regions of a subscription (name, display name).</summary>
    public async Task<IReadOnlyList<(string Name, string Display)>> LocationsAsync(string subscription, CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync($"subscriptions/{subscription}/locations?api-version={SubscriptionsApi}", cancellationToken).ConfigureAwait(false))
            .Select(l => ((string)l["name"]!, (string)l["displayName"]!))];

    /// <summary>The resource groups of a subscription.</summary>
    public async Task<IReadOnlyList<string>> ResourceGroupsAsync(string subscription, CancellationToken cancellationToken = default) =>
        [.. (await rest.ListAsync($"subscriptions/{subscription}/resourcegroups?api-version={ResourcesApi}", cancellationToken).ConfigureAwait(false)).Select(g => (string)g["name"]!)];

    /// <summary>Creates the resource group when it is not there yet.</summary>
    public Task EnsureResourceGroupAsync(string subscription, string group, string location, CancellationToken cancellationToken = default) =>
        rest.SendAndWaitAsync(HttpMethod.Put, $"subscriptions/{subscription}/resourcegroups/{Uri.EscapeDataString(group)}?api-version={ResourcesApi}",
            new JsonObject { ["location"] = location }, cancellationToken);

    /// <summary>Deploys an ARM template into a resource group and waits until the deployment ends.</summary>
    public async Task<AzureDeployment> DeployAsync(string subscription, string group, string name, JsonObject template, JsonObject parameters,
        CancellationToken cancellationToken = default)
    {
        var path = $"subscriptions/{subscription}/resourcegroups/{Uri.EscapeDataString(group)}/providers/Microsoft.Resources/deployments/{Uri.EscapeDataString(name)}?api-version={ResourcesApi}";
        await rest.SendAndWaitAsync(HttpMethod.Put, path, new JsonObject
        {
            ["properties"] = new JsonObject { ["mode"] = "Incremental", ["template"] = template.DeepClone(), ["parameters"] = parameters.DeepClone() },
        }, cancellationToken).ConfigureAwait(false);
        var result = await rest.GetAsync(path, cancellationToken).ConfigureAwait(false);
        var state = (string?)result["properties"]?["provisioningState"] ?? "Unknown";
        if (state != "Succeeded")
        {
            throw new CloudServiceException($"The deployment {name} ended {state}: {CloudRest.ErrorText(result["properties"]?["error"] is { } error ? new JsonObject { ["error"] = error.DeepClone() } : result)}");
        }

        var outputs = (result["properties"]!["outputs"] as JsonObject ?? []).ToDictionary(o => o.Key, o => o.Value!["value"]!.ToString(), StringComparer.Ordinal);
        return new AzureDeployment(name, state, outputs);
    }

    /// <summary>Creates an Arc-enabled SQL Managed Instance or PostgreSQL server in a custom location (a Kubernetes cluster's Arc data controller).</summary>
    public Task CreateArcInstanceAsync(ArcInstancePlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var type = plan.PostgreSql ? "postgresInstances" : "sqlManagedInstances";
        var properties = new JsonObject
        {
            ["admin"] = plan.AdminLogin,
            ["basicLoginInformation"] = new JsonObject { ["username"] = plan.AdminLogin, ["password"] = plan.Password },
        };
        var body = new JsonObject
        {
            ["location"] = plan.Location,
            ["extendedLocation"] = new JsonObject { ["name"] = plan.CustomLocation, ["type"] = "CustomLocation" },
            ["properties"] = properties,
        };
        if (plan.PostgreSql)
        {
            properties["k8sRaw"] = new JsonObject { ["spec"] = new JsonObject { ["scheduling"] = new JsonObject { ["default"] = new JsonObject { ["resources"] = Cores(plan.Cores) } } } };
        }
        else
        {
            properties["licenseType"] = "LicenseIncluded";
            properties["k8sRaw"] = new JsonObject { ["spec"] = new JsonObject { ["scheduling"] = new JsonObject { ["default"] = new JsonObject { ["resources"] = Cores(plan.Cores) } } } };
            body["sku"] = new JsonObject { ["name"] = "vCore", ["tier"] = plan.Tier };
        }

        return rest.SendAndWaitAsync(HttpMethod.Put,
            $"subscriptions/{plan.Subscription}/resourceGroups/{Uri.EscapeDataString(plan.ResourceGroup)}/providers/Microsoft.AzureArcData/{type}/{Uri.EscapeDataString(plan.Name)}?api-version={ArcApi}",
            body, cancellationToken);
    }

    private static JsonObject Cores(int cores) => new()
    {
        ["requests"] = new JsonObject { ["cpu"] = cores.ToString(CultureInfo.InvariantCulture) },
        ["limits"] = new JsonObject { ["cpu"] = cores.ToString(CultureInfo.InvariantCulture) },
    };

    /// <summary>Deletes a resource (an Arc instance) and waits until it is gone.</summary>
    public Task DeleteAsync(AzureResource resource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var api = resource.Kind is AzureResourceKind.ArcSqlManagedInstance or AzureResourceKind.ArcPostgreSql ? ArcApi : SqlApi;
        return rest.SendAndWaitAsync(HttpMethod.Delete, $"{resource.Id}?api-version={api}", null, cancellationToken);
    }

    /// <summary>The public key (hexadecimal blob) of a managed instance's database mirroring endpoint certificate.</summary>
    public async Task<string> EndpointCertificateAsync(AzureResource instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var answer = await rest.GetAsync($"{instance.Id}/endpointCertificates/DATABASE_MIRRORING?api-version={SqlApi}", cancellationToken).ConfigureAwait(false);
        return (string?)CloudRest.At(answer, "properties", "publicBlob") ?? throw new CloudServiceException($"{instance.Name} did not give its endpoint certificate.");
    }

    /// <summary>Lets a managed instance trust the SQL Server's endpoint certificate (its public key, hexadecimal).</summary>
    public Task TrustCertificateAsync(AzureResource instance, string name, string publicBlob, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return rest.SendAndWaitAsync(HttpMethod.Put, $"{instance.Id}/serverTrustCertificates/{Uri.EscapeDataString(name)}?api-version={SqlApi}",
            new JsonObject { ["properties"] = new JsonObject { ["publicBlob"] = publicBlob } }, cancellationToken);
    }

    /// <summary>Creates the Managed Instance link: the instance's side of the distributed availability group.</summary>
    public Task CreateLinkAsync(AzureResource instance, ManagedInstanceLinkPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(plan);
        return rest.SendAndWaitAsync(HttpMethod.Put, $"{instance.Id}/distributedAvailabilityGroups/{Uri.EscapeDataString(plan.LinkName)}?api-version={LinkApi}",
            new JsonObject
            {
                ["properties"] = new JsonObject
                {
                    ["partnerAvailabilityGroupName"] = plan.AvailabilityGroup,
                    ["partnerEndpoint"] = plan.SourceEndpoint,
                    ["instanceAvailabilityGroupName"] = plan.InstanceAvailabilityGroup,
                    ["instanceLinkRole"] = "Secondary",
                    ["replicationMode"] = plan.Synchronous ? "Sync" : "Async",
                    ["seedingMode"] = "Automatic",
                    ["databases"] = new JsonArray([.. plan.Databases.Select(d => (JsonNode)new JsonObject { ["databaseName"] = d })]),
                },
            }, cancellationToken);
    }

    /// <summary>Fails the link over to the managed instance (planned: no data loss; forced: allows it).</summary>
    public Task FailoverLinkAsync(AzureResource instance, string link, bool forced, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return rest.SendAndWaitAsync(HttpMethod.Post, $"{instance.Id}/distributedAvailabilityGroups/{Uri.EscapeDataString(link)}/failover?api-version={LinkApi}",
            new JsonObject { ["failoverType"] = forced ? "ForcedAllowDataLoss" : "Planned" }, cancellationToken);
    }

    private static AzureResource Resource(AzureResourceKind kind, JsonNode node) =>
        new(kind, (string)node["id"]!, (string)node["name"]!, ((string?)node["location"])!);

    private static string? Text(JsonNode node, string property) => (string?)node["properties"]![property];

    /// <summary>"host,port" (SQL Server) or "host:port" (PostgreSQL); the default port when none is given.</summary>
    internal static (string? Host, int Port) Endpoint(string? text, int port)
    {
        if (text is not { Length: > 0 })
        {
            return (null, port);
        }

        var cut = text.LastIndexOfAny([',', ':']);
        return cut > 0 && int.TryParse(text[(cut + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var given) ? (text[..cut], given) : (text, port);
    }
}

/// <summary>What a new Arc-enabled instance gets.</summary>
public sealed record ArcInstancePlan(string Subscription, string ResourceGroup, string Name, string Location, string CustomLocation, string AdminLogin, string Password)
{
    public bool PostgreSql { get; init; }

    /// <summary>GeneralPurpose or BusinessCritical (SQL Managed Instance).</summary>
    public string Tier { get; init; } = "GeneralPurpose";

    public int Cores { get; init; } = 2;
}

/// <summary>The pieces of a Managed Instance link.</summary>
public sealed record ManagedInstanceLinkPlan
{
    public required string LinkName { get; init; }

    /// <summary>The SQL Server's availability group holding the databases.</summary>
    public required string AvailabilityGroup { get; init; }

    /// <summary>The managed instance's availability group (the link creates it).</summary>
    public required string InstanceAvailabilityGroup { get; init; }

    /// <summary>The SQL Server's database mirroring endpoint, TCP://host:port.</summary>
    public required string SourceEndpoint { get; init; }

    public required IReadOnlyList<string> Databases { get; init; }

    public bool Synchronous { get; init; }
}
