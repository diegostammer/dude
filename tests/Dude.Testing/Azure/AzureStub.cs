using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;

namespace Dude.Testing.Azure;

/// <summary>
/// A local stand-in for Microsoft's cloud services, written from their public REST documentation (no SDK code): the
/// Entra ID authority (OpenID configuration, device code, authorisation code and refresh token grants), Azure Resource
/// Manager (a generic resource store: list by subscription or parent, PUT, DELETE, long-running operations, template
/// deployments), Microsoft Fabric, Power BI and GitHub's device flow. Requests reach it through <see cref="Router"/>,
/// which keeps the host they were meant for in a header, so the code under test uses its usual https URLs.
/// </summary>
public sealed partial class AzureStub : IDisposable
{
    public const string Authority = "https://login.stub.test/";
    public const string ArmUrl = "https://arm.stub.test/";
    public const string Graph = "https://graph.stub.test/";
    public const string FabricUrl = "https://fabric.stub.test/";
    public const string PowerBiUrl = "https://powerbi.stub.test/";
    public const string Portal = "https://portal.stub.test/";
    public const string FabricPortal = "https://app.fabric.stub.test/";
    public const string GitHubHost = "github.stub.test";
    public const string Contoso = "11111111-1111-1111-1111-111111111111";
    public const string Fabrikam = "22222222-2222-2222-2222-222222222222";
    public const string ClientId = "33333333-3333-3333-3333-333333333333";

    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, JsonObject> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, JsonNode> _operations = new(StringComparer.Ordinal);
    private int _sequence;

    public AzureStub()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Url = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(Url);
        _listener.Start();
        _ = Task.Run(ServeAsync);
        Seed();
    }

    /// <summary>Where the stub listens.</summary>
    public string Url { get; }

    /// <summary>The user the next sign-in signs in as, and their home tenant.</summary>
    public (string User, string Oid, string Tenant) NextUser { get; set; } = ("ada@contoso.com", "aaaaaaaa-0000-0000-0000-000000000001", Contoso);

    /// <summary>Items per list page (paging is exercised when it is small).</summary>
    public int PageSize { get; set; } = 100;

    /// <summary>Every request: method, host, path and query, body.</summary>
    public ConcurrentQueue<(string Method, string Host, string Path, string Body)> Requests { get; } = new();

    /// <summary>Answers that replace the stub's own for requests matching (method, host, path regex).</summary>
    public List<(string Method, string Host, Regex Path, Func<StubRequest, StubAnswer> Answer)> Overrides { get; } = [];

    /// <summary>How many polls a long-running operation stays "Running".</summary>
    public int RunningPolls { get; set; }

    /// <summary>The GitHub device flow answers "authorization_pending" this many times before the token.</summary>
    public int GitHubPending { get; set; } = 1;

    /// <summary>The GitHub user the token belongs to.</summary>
    public string GitHubLogin { get; set; } = "octo-ada";

    /// <summary>A handler that sends every request for a stubbed host to the stub (others pass through).</summary>
    public HttpMessageHandler Router => new StubRouter(this);

    /// <summary>The ARM resource with this id (null when there is none).</summary>
    public JsonObject? Resource(string id) => _resources.TryGetValue(Key(id), out var item) ? item : null;

    /// <summary>Adds (or replaces) an item at <paramref name="path"/> (an ARM id, a Fabric or Power BI item path).</summary>
    public JsonObject Put(string path, JsonObject item)
    {
        item["id"] ??= path;
        _resources[Key(path)] = item;
        return item;
    }

    public bool Remove(string path) => _resources.TryRemove(Key(path), out _);

    /// <summary>The items whose path starts with <paramref name="prefix"/>.</summary>
    public IReadOnlyList<(string Path, JsonObject Item)> Under(string prefix) =>
        [.. _resources.Where(r => r.Key.StartsWith(Key(prefix), StringComparison.OrdinalIgnoreCase)).Select(r => (r.Key, r.Value))];

    private static string Key(string path) => "/" + path.Split('?')[0].Trim('/').ToLowerInvariant();

    /// <summary>An access token as the stub issues them: who, which tenant, which scope.</summary>
    public static string Token(string tenant, string scope, string user) => $"at|{tenant}|{scope}|{user}";

    /// <summary>The tenant a bearer token was issued for.</summary>
    public static string? TenantOf(string? authorization) => authorization?.Split('|') is [_, var tenant, _, _] ? tenant : null;

    /// <summary>Every URL a browser was asked to open (sign-in pages, portals).</summary>
    public ConcurrentQueue<string> Browsed { get; } = new();

    /// <summary>
    /// The system browser: records the URL and, for a sign-in page of the stub's authority, follows its redirect back to
    /// the local address the application listens on (as a user signing in would). False when <paramref name="works"/> is.
    /// </summary>
    public bool Browse(string url, bool works = true)
    {
        Browsed.Enqueue(url);
        if (works && url.StartsWith(Authority, StringComparison.Ordinal))
        {
            _ = Task.Run(async () =>
            {
                using var http = new HttpClient(Router);
                using var answer = await http.GetAsync(new Uri(url)).ConfigureAwait(false);
                using var local = new HttpClient();
                using var back = await local.GetAsync(answer.Headers.Location).ConfigureAwait(false);
            });
        }

        return works;
    }

    public void Dispose() => _listener.Close();

    private void Seed()
    {
        string Sql(string subscription, string group) => $"/subscriptions/{subscription}/resourceGroups/{group}/providers";
        var prod = Sql("sub-prod", "rg-data");
        Put($"{prod}/Microsoft.Sql/servers/contoso-sql", Arm("contoso-sql", "westeurope", new JsonObject { ["fullyQualifiedDomainName"] = "contoso-sql.database.windows.net", ["administratorLogin"] = "sqladmin", ["version"] = "12.0" }));
        Put($"{prod}/Microsoft.Sql/servers/contoso-sql/databases/master", Arm("master", "westeurope", new JsonObject { ["status"] = "Online" }));
        Put($"{prod}/Microsoft.Sql/servers/contoso-sql/databases/sales", Arm("sales", "westeurope", new JsonObject { ["status"] = "Online" }, new JsonObject { ["name"] = "GP_S_Gen5_1", ["tier"] = "GeneralPurpose" }, "v12.0,user,vcore"));
        Put($"{prod}/Microsoft.Sql/servers/contoso-sql/databases/archive", Arm("archive", "westeurope", new JsonObject { ["status"] = "Online" }, new JsonObject { ["name"] = "DW100c", ["tier"] = "DataWarehouse" }));
        Put($"{prod}/Microsoft.Sql/servers/contoso-sql/databases/notes", Arm("notes", "westeurope", new JsonObject { ["status"] = "Online" }, null, "v12.0,user"));
        Put($"{prod}/Microsoft.Sql/servers/contoso-sql/databases/history", Arm("history", "westeurope", new JsonObject { ["status"] = "Paused" }, new JsonObject { ["name"] = "DW100c", ["tier"] = "DataWarehouse" }, "v12.0,user,datawarehouse"));
        Put($"{prod}/Microsoft.Sql/managedInstances/contoso-mi", Arm("contoso-mi", "westeurope", new JsonObject { ["fullyQualifiedDomainName"] = "contoso-mi.abc123.database.windows.net", ["administratorLogin"] = "miadmin", ["state"] = "Ready" }));
        Put($"{prod}/Microsoft.Sql/managedInstances/contoso-mi/endpointCertificates/DATABASE_MIRRORING", new JsonObject { ["name"] = "DATABASE_MIRRORING", ["properties"] = new JsonObject { ["publicBlob"] = "0x3082ABCDEF" } });
        Put($"{prod}/Microsoft.Synapse/workspaces/contoso-syn", Arm("contoso-syn", "westeurope", new JsonObject
        {
            ["sqlAdministratorLogin"] = "synadmin",
            ["connectivityEndpoints"] = new JsonObject { ["sql"] = "contoso-syn.sql.azuresynapse.net", ["sqlOnDemand"] = "contoso-syn-ondemand.sql.azuresynapse.net" },
        }));
        Put($"{prod}/Microsoft.Synapse/workspaces/bare-syn", Arm("bare-syn", "westeurope", new JsonObject()));
        Put($"{prod}/Microsoft.Synapse/workspaces/bare-syn/sqlPools/small", Arm("small", "westeurope", new JsonObject()));
        Put($"{prod}/Microsoft.Synapse/workspaces/contoso-syn/sqlPools/dwpool", Arm("dwpool", "westeurope", new JsonObject { ["status"] = "Online" }, new JsonObject { ["name"] = "DW100c" }));
        Put($"{prod}/Microsoft.DBforPostgreSQL/flexibleServers/contoso-pg", Arm("contoso-pg", "westeurope", new JsonObject { ["fullyQualifiedDomainName"] = "contoso-pg.postgres.database.azure.com", ["administratorLogin"] = "pgadmin", ["version"] = "16" }));
        Put($"{prod}/Microsoft.DBforMySQL/flexibleServers/contoso-my", Arm("contoso-my", "westeurope", new JsonObject { ["fullyQualifiedDomainName"] = "contoso-my.mysql.database.azure.com", ["administratorLogin"] = "myadmin", ["version"] = "8.0.21" }));
        Put($"{prod}/Microsoft.AzureArcData/sqlManagedInstances/arc-sql", Arm("arc-sql", "eastus", new JsonObject
        {
            ["admin"] = "arcadmin",
            ["k8sRaw"] = new JsonObject { ["status"] = new JsonObject { ["state"] = "Ready", ["endpoints"] = new JsonObject { ["primary"] = "10.0.0.4,31433" } } },
        }));
        Put($"{prod}/Microsoft.AzureArcData/postgresInstances/arc-pg", Arm("arc-pg", "eastus", new JsonObject
        {
            ["admin"] = "postgres",
            ["k8sRaw"] = new JsonObject { ["status"] = new JsonObject { ["state"] = "Ready", ["primaryEndpoint"] = "10.0.0.5:5432" } },
        }));
        Put($"/subscriptions/sub-prod/resourcegroups/rg-data", new JsonObject { ["name"] = "rg-data", ["location"] = "westeurope" });
        var lab = Sql("sub-lab", "rg-lab");
        Put($"{lab}/Microsoft.Sql/servers/fabrikam-sql", Arm("fabrikam-sql", "eastus", new JsonObject { ["fullyQualifiedDomainName"] = "fabrikam-sql.database.windows.net", ["administratorLogin"] = "labadmin", ["version"] = "12.0" }));

        Put("/v1/workspaces/ws-sales", new JsonObject { ["id"] = "ws-sales", ["displayName"] = "Sales", ["type"] = "Workspace" });
        Put("/v1/workspaces/ws-sales/sqlDatabases/db-orders", new JsonObject
        {
            ["id"] = "db-orders",
            ["type"] = "SQLDatabase",
            ["displayName"] = "orders",
            ["workspaceId"] = "ws-sales",
            ["properties"] = new JsonObject { ["serverFqdn"] = "orders-x1.database.fabric.microsoft.com,1433", ["databaseName"] = "orders-db0001" },
        });
        Put("/v1/workspaces/ws-sales/warehouses/wh-1", new JsonObject
        {
            ["id"] = "wh-1",
            ["type"] = "Warehouse",
            ["displayName"] = "SalesWarehouse",
            ["workspaceId"] = "ws-sales",
            ["properties"] = new JsonObject { ["connectionString"] = "x1.datawarehouse.fabric.microsoft.com" },
        });
        Put("/v1/workspaces/ws-sales/sqlEndpoints/ep-1", new JsonObject { ["id"] = "ep-1", ["type"] = "SQLEndpoint", ["displayName"] = "Lakehouse", ["workspaceId"] = "ws-sales" });
        Put("/v1/workspaces/ws-sales/sqlEndpoints/ep-1/connectionString", new JsonObject { ["connectionString"] = "x1.datawarehouse.fabric.microsoft.com" });
        Put("/v1.0/myorg/groups/grp-1", new JsonObject { ["id"] = "grp-1", ["name"] = "Finance" });
        Put("/v1.0/myorg/groups/grp-1/datamarts/dm-1", new JsonObject
        {
            ["id"] = "dm-1",
            ["name"] = "Budget",
            ["sqlConnectionString"] = "Data Source=abc123.datamart.pbidedicated.windows.net;Initial Catalog=budget-db",
        });
    }

    /// <summary>An ARM resource body: name, location, properties, an optional sku and kind.</summary>
    public static JsonObject Arm(string name, string location, JsonObject properties, JsonObject? sku = null, string? kind = null)
    {
        var item = new JsonObject { ["name"] = name, ["location"] = location, ["properties"] = properties };
        if (sku is not null)
        {
            item["sku"] = sku;
        }

        if (kind is not null)
        {
            item["kind"] = kind;
        }

        return item;
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var request = new StubRequest(context.Request.HttpMethod, context.Request.Headers["X-Stub-Host"] ?? "unknown", Uri.UnescapeDataString(context.Request.Url!.AbsolutePath),
                HttpUtility.ParseQueryString(context.Request.Url.Query), body, context.Request.Headers["Authorization"]);
            Requests.Enqueue((request.Method, request.Host, context.Request.Url.PathAndQuery, body));
            var custom = Overrides.LastOrDefault(o => o.Method == request.Method && request.Host.StartsWith(o.Host, StringComparison.Ordinal) && o.Path.IsMatch(request.Path));
            var answer = custom.Answer is { } replace ? replace(request) : Answer(request);
            context.Response.StatusCode = answer.Status;
            foreach (var (name, value) in answer.Headers)
            {
                context.Response.Headers[name] = value;
            }

            var bytes = Encoding.UTF8.GetBytes(answer.Body);
            context.Response.ContentType = answer.ContentType;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException)
        {
            // The client went away.
        }
    }

    private StubAnswer Answer(StubRequest r) => r.Host switch
    {
        "login.stub.test" => Login(r),
        GitHubHost => GitHub(r),
        "arm.stub.test" or "fabric.stub.test" or "powerbi.stub.test" => Rest(r),
        _ => StubAnswer.Json(404, new JsonObject { ["error"] = new JsonObject { ["code"] = "UnknownHost", ["message"] = "The stub has no " + r.Host } }),
    };

    // ---- Entra ID ---------------------------------------------------------------------------------

    private StubAnswer Login(StubRequest r)
    {
        var tenant = r.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "organizations";
        var root = $"{Authority}{tenant}/";
        if (r.Path.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
        {
            return StubAnswer.Json(200, new JsonObject
            {
                ["authorization_endpoint"] = root + "oauth2/v2.0/authorize",
                ["token_endpoint"] = root + "oauth2/v2.0/token",
                ["device_authorization_endpoint"] = root + "oauth2/v2.0/devicecode",
                ["issuer"] = $"{Authority}{(tenant is "organizations" or "common" ? "{tenantid}" : tenant)}/v2.0",
            });
        }

        if (r.Path.EndsWith("/oauth2/v2.0/devicecode", StringComparison.Ordinal))
        {
            return StubAnswer.Json(200, new JsonObject
            {
                ["user_code"] = "STUB-CODE",
                ["device_code"] = "device-1",
                ["verification_uri"] = Authority + "device",
                ["expires_in"] = 900,
                ["interval"] = 1,
                ["message"] = $"To sign in, open {Authority}device and enter the code STUB-CODE.",
            });
        }

        if (r.Path.EndsWith("/oauth2/v2.0/authorize", StringComparison.Ordinal))
        {
            var location = $"{r.Query["redirect_uri"]}?code=code-1&state={Uri.EscapeDataString(r.Query["state"] ?? string.Empty)}&session_state=s1";
            return new StubAnswer(302, string.Empty) { Headers = { ["Location"] = location } };
        }

        if (r.Path.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal))
        {
            var form = HttpUtility.ParseQueryString(r.Body);
            var (user, oid, home) = form["grant_type"] == "refresh_token" && form["refresh_token"]?.Split('|') is [_, var u, var o, var t] ? (u, o, t) : NextUser;
            var issued = tenant is "organizations" or "common" ? home : tenant;
            var scope = form["scope"]?.Split(' ').FirstOrDefault(s => s is not ("openid" or "profile" or "offline_access")) ?? string.Empty;
            static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var claims = new JsonObject
            {
                ["aud"] = form["client_id"],
                ["iss"] = $"{Authority}{issued}/v2.0",
                ["iat"] = now,
                ["nbf"] = now,
                ["exp"] = now + 3600,
                ["name"] = user,
                ["oid"] = oid,
                ["preferred_username"] = user,
                ["sub"] = oid,
                ["tid"] = issued,
                ["ver"] = "2.0",
            };
            return StubAnswer.Json(200, new JsonObject
            {
                ["token_type"] = "Bearer",
                ["scope"] = scope,
                ["expires_in"] = 3600,
                ["ext_expires_in"] = 3600,
                ["access_token"] = Token(issued, scope, user),
                ["refresh_token"] = $"rt|{user}|{oid}|{home}",
                ["id_token"] = B64("""{"typ":"JWT","alg":"none"}""") + "." + B64(claims.ToJsonString()) + ".",
                ["client_info"] = B64(new JsonObject { ["uid"] = oid, ["utid"] = home }.ToJsonString()),
            });
        }

        return StubAnswer.Json(404, new JsonObject { ["error"] = "not_found" });
    }

    // ---- GitHub -----------------------------------------------------------------------------------

    private int _gitHubPolls;

    private StubAnswer GitHub(StubRequest r)
    {
        switch (r.Path)
        {
            case "/login/device/code":
                _gitHubPolls = 0;
                return StubAnswer.Json(200, new JsonObject
                {
                    ["device_code"] = "gh-device",
                    ["user_code"] = "GH-1234",
                    ["verification_uri"] = $"https://{GitHubHost}/login/device",
                    ["expires_in"] = 900,
                    ["interval"] = 1,
                });
            case "/login/oauth/access_token":
                return _gitHubPolls++ < GitHubPending
                    ? StubAnswer.Json(200, new JsonObject { ["error"] = "authorization_pending" })
                    : StubAnswer.Json(200, new JsonObject { ["access_token"] = "gho_stub", ["token_type"] = "bearer", ["scope"] = "read:user,gist" });
            case "/api/v3/user":
                return r.Authorization == "Bearer gho_stub"
                    ? StubAnswer.Json(200, new JsonObject { ["login"] = GitHubLogin, ["id"] = 1 })
                    : StubAnswer.Json(401, new JsonObject { ["message"] = "Bad credentials" });
            default:
                return StubAnswer.Json(404, new JsonObject { ["message"] = "Not Found" });
        }
    }

    // ---- ARM, Fabric and Power BI: a generic resource store ----------------------------------------

    private StubAnswer Rest(StubRequest r)
    {
        var path = r.Path;
        if (path.StartsWith("/operations/", StringComparison.Ordinal) || path.StartsWith("/v1/operations/", StringComparison.Ordinal))
        {
            return Operation(path);
        }

        var tenant = TenantOf(r.Authorization);
        if (r.Host.StartsWith("arm.", StringComparison.Ordinal))
        {
            if (Key(path) == "/tenants")
            {
                return Page(r, [Tenant(Contoso, "Contoso", "contoso.onmicrosoft.com"), Tenant(Fabrikam, "Fabrikam", "fabrikam.onmicrosoft.com")]);
            }

            if (Key(path) == "/subscriptions")
            {
                return Page(r, tenant == Fabrikam
                    ? [new JsonObject { ["subscriptionId"] = "sub-lab", ["displayName"] = "Lab", ["tenantId"] = Fabrikam }]
                    : [new JsonObject { ["subscriptionId"] = "sub-prod", ["displayName"] = "Production", ["tenantId"] = Contoso }]);
            }

            if (LocationsPath().IsMatch(path))
            {
                return Page(r, [new JsonObject { ["name"] = "westeurope", ["displayName"] = "West Europe" }, new JsonObject { ["name"] = "eastus", ["displayName"] = "East US" }]);
            }

            if (DeploymentPath().IsMatch(path) && r.Method == "PUT")
            {
                return Deploy(r);
            }
        }

        switch (r.Method)
        {
            case "GET":
                if (Resource(path) is { } item)
                {
                    return StubAnswer.Json(200, item);
                }

                var children = Children(path);
                return children is null
                    ? StubAnswer.Json(404, new JsonObject { ["error"] = new JsonObject { ["code"] = "ResourceNotFound", ["message"] = $"The resource '{path}' was not found." } })
                    : Page(r, children);
            case "PUT":
                var put = (JsonNode.Parse(r.Body) as JsonObject) ?? [];
                put["name"] ??= path.Split('/')[^1];
                put["id"] = path;
                if (put["properties"] is JsonObject properties)
                {
                    properties["provisioningState"] = "Succeeded";
                }

                Put(path, put);
                return Started(r, 201, put);
            case "POST" when r.Host.StartsWith("fabric.", StringComparison.Ordinal):
                var created = (JsonNode.Parse(r.Body) as JsonObject) ?? [];
                var id = $"item-{Interlocked.Increment(ref _sequence)}";
                created["id"] = id;
                created["workspaceId"] = path.Split('/')[3];
                created["properties"] = new JsonObject { ["serverFqdn"] = $"{id}.database.fabric.microsoft.com,1433", ["databaseName"] = $"{created["displayName"]}-{id}" };
                Put($"{path}/{id}", created);
                return Started(r, 202, created);
            case "POST":
                return Started(r, 202, null);
            case "DELETE":
                return Remove(path) ? Started(r, 200, null) : StubAnswer.Json(404, new JsonObject { ["error"] = new JsonObject { ["code"] = "NotFound", ["message"] = "Nothing to delete." } });
            default:
                return StubAnswer.Json(405, new JsonObject { ["message"] = "Method not allowed" });
        }
    }

    private static JsonObject Tenant(string id, string name, string domain) => new() { ["tenantId"] = id, ["displayName"] = name, ["defaultDomain"] = domain };

    /// <summary>The items of a collection: an ARM list by subscription and provider type, or the direct children of a path (null when nothing is there).</summary>
    private List<JsonObject>? Children(string path)
    {
        var key = Key(path);
        var bySubscription = BySubscription().Match(key);
        var pattern = bySubscription.Success
            ? new Regex($"^/subscriptions/{Regex.Escape(bySubscription.Groups[1].Value)}/resourcegroups/[^/]+/providers/{Regex.Escape(bySubscription.Groups[2].Value)}/[^/]+$")
            : new Regex($"^{Regex.Escape(key)}/[^/]+$");
        var found = _resources.Where(r => pattern.IsMatch(r.Key)).OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Value).ToList();
        return found.Count > 0 || bySubscription.Success || key.EndsWith('s') ? found : null;
    }

    private StubAnswer Page(StubRequest r, List<JsonObject> items)
    {
        var skip = int.TryParse(r.Query["skip"], out var given) ? given : 0;
        var page = new JsonObject { ["value"] = new JsonArray([.. items.Skip(skip).Take(PageSize).Select(i => (JsonNode)i.DeepClone())]) };
        if (skip + PageSize < items.Count)
        {
            var next = $"https://{r.Host}{r.Path}?{string.Join('&', r.Query.AllKeys.Where(k => k != "skip").Select(k => $"{k}={r.Query[k]}"))}&skip={skip + PageSize}";
            page[r.Host.StartsWith("fabric.", StringComparison.Ordinal) ? "continuationUri" : r.Host.StartsWith("powerbi.", StringComparison.Ordinal) ? "@odata.nextLink" : "nextLink"] = next;
        }

        return StubAnswer.Json(200, page);
    }

    /// <summary>A long-running operation: 201/202 with a status URL that reports "Running" <see cref="RunningPolls"/> times, then "Succeeded".</summary>
    private StubAnswer Started(StubRequest r, int status, JsonObject? result)
    {
        var id = $"op-{Interlocked.Increment(ref _sequence)}";
        var fabric = r.Host.StartsWith("fabric.", StringComparison.Ordinal);
        var url = fabric ? $"{FabricUrl}v1/operations/{id}" : $"{ArmUrl}operations/{id}";
        _operations[id] = new JsonObject { ["polls"] = RunningPolls, ["result"] = result?.DeepClone(), ["fabric"] = fabric };
        var answer = result is null ? new StubAnswer(status, string.Empty) : StubAnswer.Json(status, result);
        answer.Headers["Retry-After"] = "0";
        answer.Headers[fabric ? "Location" : status == 202 ? "Location" : "Azure-AsyncOperation"] = url;
        return answer;
    }

    private StubAnswer Operation(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var id = parts[parts[0] == "v1" ? 2 : 1];
        if (!_operations.TryGetValue(id, out var operation))
        {
            return StubAnswer.Json(404, new JsonObject { ["error"] = new JsonObject { ["code"] = "NotFound", ["message"] = "No such operation." } });
        }

        if (parts[^1] == "result")
        {
            return StubAnswer.Json(200, operation["result"]!.DeepClone().AsObject());
        }

        var polls = (int)operation["polls"]!;
        if (polls > 0)
        {
            operation["polls"] = polls - 1;
            return StubAnswer.Json(200, new JsonObject { ["status"] = (bool)operation["fabric"]! ? "Running" : "InProgress" });
        }

        var done = StubAnswer.Json(200, new JsonObject { ["status"] = "Succeeded" });
        if ((bool)operation["fabric"]! && operation["result"] is not null)
        {
            done.Headers["Location"] = $"{FabricUrl}v1/operations/{id}/result";
        }

        return done;
    }

    /// <summary>A template deployment: the resources it names that the stub knows how to show (SQL servers and databases) appear, and its outputs are computed.</summary>
    private StubAnswer Deploy(StubRequest r)
    {
        var body = JsonNode.Parse(r.Body)!;
        var parameters = body["properties"]?["parameters"] as JsonObject ?? [];
        string? Value(string name) => (string?)parameters[name]?["value"];
        var parts = r.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var (subscription, group) = (parts[1], parts[3]);
        var outputs = new JsonObject();
        if (Value("serverName") is { } server)
        {
            var root = $"/subscriptions/{subscription}/resourceGroups/{group}/providers/Microsoft.Sql/servers/{server}";
            Put(root, Arm(server, Value("location")!, new JsonObject { ["fullyQualifiedDomainName"] = $"{server}.database.windows.net", ["administratorLogin"] = Value("adminLogin"), ["version"] = "12.0" }));
            Put($"{root}/databases/{Value("databaseName")}", Arm(Value("databaseName")!, Value("location")!, new JsonObject { ["status"] = "Online" }, new JsonObject { ["name"] = Value("sku") }));
            outputs["host"] = new JsonObject { ["type"] = "String", ["value"] = $"{server}.database.windows.net" };
        }
        else if (Value("vmName") is { } vm)
        {
            outputs["host"] = new JsonObject { ["type"] = "String", ["value"] = $"{vm.ToLowerInvariant()}.{Value("location")}.cloudapp.azure.com" };
        }

        var properties = new JsonObject { ["provisioningState"] = "Succeeded", ["template"] = body["properties"]?["template"]?.DeepClone(), ["parameters"] = parameters.DeepClone() };
        if (outputs.Count > 0)
        {
            properties["outputs"] = outputs;
        }

        var deployment = new JsonObject { ["name"] = parts[^1], ["id"] = r.Path, ["properties"] = properties };
        Put(r.Path, deployment);
        return Started(r, 201, deployment);
    }

    [GeneratedRegex("^/subscriptions/([^/]+)/providers/(.+)$")]
    private static partial Regex BySubscription();

    [GeneratedRegex("^/subscriptions/[^/]+/locations$", RegexOptions.IgnoreCase)]
    private static partial Regex LocationsPath();

    [GeneratedRegex("/providers/Microsoft.Resources/deployments/[^/]+$", RegexOptions.IgnoreCase)]
    private static partial Regex DeploymentPath();

    /// <summary>Sends requests for the stub's hosts to the stub, keeping the host in X-Stub-Host; local addresses pass through.</summary>
    private sealed class StubRouter(AzureStub stub) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var target = request.RequestUri!;
            if (target.Host.EndsWith(".stub.test", StringComparison.Ordinal))
            {
                request.Headers.TryAddWithoutValidation("X-Stub-Host", target.Host);
                request.RequestUri = new Uri(stub.Url.TrimEnd('/') + target.PathAndQuery);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}

/// <summary>A request the stub received.</summary>
public sealed record StubRequest(string Method, string Host, string Path, System.Collections.Specialized.NameValueCollection Query, string Body, string? Authorization);

/// <summary>An answer of the stub.</summary>
public sealed record StubAnswer(int Status, string Body)
{
    public Dictionary<string, string> Headers { get; } = new(StringComparer.Ordinal);

    public string ContentType { get; init; } = "application/json";

    public static StubAnswer Json(int status, JsonNode body) => new(status, body.ToJsonString());
}
