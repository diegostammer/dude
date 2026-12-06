using System.Text.Json.Serialization;

namespace Dude.Core.CloudServices;

/// <summary>
/// An Azure cloud: where Microsoft Entra ID signs in and where Azure Resource Manager, Microsoft Fabric, Power BI and
/// the portals of that cloud are. The public cloud and the national clouds are built in; users register others (an
/// Azure Stack Hub, a private cloud) with their own endpoints.
/// </summary>
public sealed record AzureCloud
{
    /// <summary>The cloud's key (AzureCloud, AzureUSGovernment, AzureChinaCloud, or a user's name).</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The Entra ID authority host, e.g. https://login.microsoftonline.com/.</summary>
    public string Authority { get; init; } = string.Empty;

    /// <summary>Azure Resource Manager, e.g. https://management.azure.com/.</summary>
    public string ResourceManager { get; init; } = string.Empty;

    /// <summary>Microsoft Graph, e.g. https://graph.microsoft.com/ (the signed-in user's profile).</summary>
    public string Graph { get; init; } = string.Empty;

    /// <summary>The Fabric REST API, e.g. https://api.fabric.microsoft.com/; empty where Fabric is not offered.</summary>
    public string Fabric { get; init; } = string.Empty;

    /// <summary>The Power BI REST API, e.g. https://api.powerbi.com/; empty where Power BI is not offered.</summary>
    public string PowerBi { get; init; } = string.Empty;

    /// <summary>The Azure portal, e.g. https://portal.azure.com/.</summary>
    public string Portal { get; init; } = string.Empty;

    /// <summary>The Fabric portal, e.g. https://app.fabric.microsoft.com/; empty where Fabric is not offered.</summary>
    public string FabricPortal { get; init; } = string.Empty;

    /// <summary>The host suffix of Azure SQL logical servers, e.g. database.windows.net.</summary>
    public string SqlSuffix { get; init; } = string.Empty;

    /// <summary>The host suffix of Azure Database for PostgreSQL and MySQL servers (after "postgres." or "mysql."), e.g. database.azure.com.</summary>
    public string OpenSourceSuffix { get; init; } = string.Empty;

    /// <summary>The Entra ID application DUDE signs in as (a public client); empty asks the user to register one.</summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>Built-in clouds cannot be changed or removed.</summary>
    [JsonIgnore]
    public bool BuiltIn { get; init; }

    /// <summary>The scope of Azure Resource Manager tokens.</summary>
    [JsonIgnore]
    public string ManagementScope => Slash(ResourceManager) + ".default";

    /// <summary>The scope of Azure SQL (and Fabric and Power BI SQL endpoint) tokens.</summary>
    [JsonIgnore]
    public string SqlScope => $"https://{SqlSuffix}/.default";

    /// <summary>The scope of Azure Database for PostgreSQL and MySQL tokens.</summary>
    [JsonIgnore]
    public string OssrdbmsScope => $"https://ossrdbms-aad.{SqlSuffix}/.default";

    /// <summary>The scope of Fabric REST tokens.</summary>
    [JsonIgnore]
    public string FabricScope => Slash(Fabric) + ".default";

    /// <summary>The scope of Power BI REST tokens.</summary>
    [JsonIgnore]
    public string PowerBiScope => Name switch
    {
        UsGovernment => "https://analysis.usgovcloudapi.net/powerbi/api/.default",
        China => "https://analysis.chinacloudapi.cn/powerbi/api/.default",
        _ => "https://analysis.windows.net/powerbi/api/.default",
    };

    /// <summary>The Fabric Database Hub page (empty where Fabric is not offered).</summary>
    [JsonIgnore]
    public string DatabaseHub => FabricPortal.Length == 0 ? string.Empty : Slash(FabricPortal) + "workloads/fdh/databaseHub";

    /// <summary>A URL with exactly one trailing slash.</summary>
    public static string Slash(string url) => (url ?? string.Empty).TrimEnd('/') + "/";

    /// <summary>The problems that keep this cloud from being saved (empty when it is complete).</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Name.Trim().Length == 0)
        {
            problems.Add(nameof(Name));
        }

        foreach (var (name, value, required) in new[]
        {
            (nameof(Authority), Authority, true), (nameof(ResourceManager), ResourceManager, true), (nameof(Graph), Graph, false),
            (nameof(Fabric), Fabric, false), (nameof(PowerBi), PowerBi, false), (nameof(Portal), Portal, false), (nameof(FabricPortal), FabricPortal, false),
        })
        {
            if ((required || value.Length > 0) && !(Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps))
            {
                problems.Add(name);
            }
        }

        foreach (var (name, value) in new[] { (nameof(SqlSuffix), SqlSuffix), (nameof(OpenSourceSuffix), OpenSourceSuffix) })
        {
            if (value.Trim().Length == 0 || value.Contains('/', StringComparison.Ordinal))
            {
                problems.Add(name);
            }
        }

        return problems;
    }

    public const string Public = "AzureCloud";
    public const string UsGovernment = "AzureUSGovernment";
    public const string China = "AzureChinaCloud";

    /// <summary>The clouds Microsoft runs (endpoints from Microsoft's documentation of the national clouds).</summary>
    public static IReadOnlyList<AzureCloud> BuiltIns { get; } =
    [
        new()
        {
            Name = Public, BuiltIn = true,
            Authority = "https://login.microsoftonline.com/", ResourceManager = "https://management.azure.com/", Graph = "https://graph.microsoft.com/",
            Fabric = "https://api.fabric.microsoft.com/", PowerBi = "https://api.powerbi.com/", Portal = "https://portal.azure.com/",
            FabricPortal = "https://app.fabric.microsoft.com/", SqlSuffix = "database.windows.net", OpenSourceSuffix = "database.azure.com",
        },
        new()
        {
            Name = UsGovernment, BuiltIn = true,
            Authority = "https://login.microsoftonline.us/", ResourceManager = "https://management.usgovcloudapi.net/", Graph = "https://graph.microsoft.us/",
            PowerBi = "https://api.powerbigov.us/", Portal = "https://portal.azure.us/", SqlSuffix = "database.usgovcloudapi.net", OpenSourceSuffix = "database.usgovcloudapi.net",
        },
        new()
        {
            Name = China, BuiltIn = true,
            Authority = "https://login.chinacloudapi.cn/", ResourceManager = "https://management.chinacloudapi.cn/", Graph = "https://microsoftgraph.chinacloudapi.cn/",
            PowerBi = "https://api.powerbi.cn/", Portal = "https://portal.azure.cn/", SqlSuffix = "database.chinacloudapi.cn", OpenSourceSuffix = "database.chinacloudapi.cn",
        },
    ];

    /// <summary>The built-in clouds, then the user's (a user's cloud with a built-in name is ignored).</summary>
    public static IReadOnlyList<AzureCloud> All(IEnumerable<AzureCloud> custom) =>
        [.. BuiltIns, .. (custom ?? []).Where(c => BuiltIns.All(b => b.Name != c.Name)).Select(c => c with { BuiltIn = false })];

    /// <summary>The cloud named <paramref name="name"/> (the public cloud when unknown), with the client id of the settings.</summary>
    public static AzureCloud Find(IEnumerable<AzureCloud> custom, string? name, string clientId)
    {
        var cloud = All(custom).FirstOrDefault(c => c.Name == name) ?? BuiltIns[0];
        return cloud.ClientId.Length > 0 ? cloud : cloud with { ClientId = clientId };
    }
}
