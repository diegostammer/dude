using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Dude.Sdk.Connections;

namespace Dude.Core.Connections.Cloud;

/// <summary>A cloud a database can be discovered in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CloudProvider>))]
public enum CloudProvider
{
    Aws,
    Google,
    Azure,
}

/// <summary>
/// A cloud account DUDE lists databases of: an AWS profile (or keys) and its regions, Google Cloud projects, or the
/// Azure subscriptions a Microsoft Entra sign-in sees.
/// </summary>
public sealed record CloudAccount
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public CloudProvider Provider { get; init; }

    public string Name { get; init; } = string.Empty;

    /// <summary>How DUDE signs in (the same settings as a data source's cloud sign-in; new data sources get them).</summary>
    public CloudSignIn SignIn { get; init; } = new();

    /// <summary>AWS regions to look in, comma-separated (empty: the profile's region).</summary>
    public string Regions { get; init; } = string.Empty;

    /// <summary>Google Cloud projects to look in, comma-separated.</summary>
    public string Projects { get; init; } = string.Empty;

    /// <summary>Key of the AWS secret access key of an account that signs in with keys.</summary>
    [JsonIgnore]
    public string SecretKey => $"cloud-account:{Id:N}:aws-secret";
}

/// <summary>A PostgreSQL database found in a cloud account, ready to become a data source.</summary>
public sealed record DiscoveredDatabase(CloudAccount Account, string Region, string Service, string Name, string Host, int Port)
{
    public string? User { get; init; }

    public string? Database { get; init; }

    /// <summary>The server accepts the cloud identity (IAM, Microsoft Entra ID) instead of a password.</summary>
    public bool CloudSignIn { get; init; }

    /// <summary>A data source for this database: TLS required, the account's sign-in when the server takes it.</summary>
    public DataSource ToDataSource(string name)
    {
        var sign = Account.Provider switch
        {
            CloudProvider.Aws => PasswordSource.AwsIam,
            CloudProvider.Google => PasswordSource.GoogleCloud,
            _ => PasswordSource.AzureEntra,
        };
        return new DataSource
        {
            Name = name,
            Folder = "Cloud/" + Account.Name.Replace('/', '-'),
            Host = Host,
            Port = Port,
            User = User,
            Database = Database ?? "postgres",
            Tls = new TlsSettings { Mode = TlsMode.Require },
            PasswordSource = CloudSignIn ? sign : PasswordSource.Saved,
            Cloud = Account.SignIn with { AwsRegion = Account.Provider == CloudProvider.Aws ? Region : Account.SignIn.AwsRegion },
            Comment = $"{Service} · {Region}",
        };
    }
}

/// <summary>
/// Lists the PostgreSQL databases of cloud accounts through the providers' APIs: Amazon RDS and Aurora
/// (DescribeDBInstances, DescribeDBClusters), Google Cloud SQL and AlloyDB, and Azure Database for PostgreSQL flexible
/// servers. Signs in with <see cref="CloudTokens"/>.
/// </summary>
public sealed class CloudDiscovery(CloudTokens tokens)
{
    public const string AzureManagementScope = "https://management.azure.com/.default";
    public const string GoogleCloudScope = "https://www.googleapis.com/auth/cloud-platform";

    /// <summary>The databases of <paramref name="account"/>; <paramref name="secret"/> reads the secret store.</summary>
    public async Task<IReadOnlyList<DiscoveredDatabase>> DiscoverAsync(CloudAccount account, Func<string, string?> secret,
        Func<string, CancellationToken, Task<string?>> askCode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(secret);
        using var http = new HttpClient(tokens.Handler, disposeHandler: false);
        return await CloudTokens.GuardAsync(account.Name, () => account.Provider switch
        {
            CloudProvider.Aws => AwsAsync(account, secret, askCode, http, cancellationToken),
            CloudProvider.Google => GoogleAsync(account, http, cancellationToken),
            _ => AzureAsync(account, http, cancellationToken),
        }).ConfigureAwait(false);
    }

    private static List<string> List(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    private async Task<IReadOnlyList<DiscoveredDatabase>> AwsAsync(CloudAccount account, Func<string, string?> secret,
        Func<string, CancellationToken, Task<string?>> askCode, HttpClient http, CancellationToken cancellationToken)
    {
        var regions = List(account.Regions);
        if (regions.Count == 0)
        {
            regions.Add(account.SignIn.AwsRegion ?? tokens.Region(new DataSource { Host = string.Empty, Cloud = account.SignIn })
                ?? throw new ConnectionException($"{account.Name}: name the AWS regions to look in."));
        }

        var found = new List<DiscoveredDatabase>();
        foreach (var region in regions)
        {
            var credentials = await tokens.AwsCredentialsAsync(account.SignIn, account.Name, () => secret(account.SecretKey), region, askCode, http, cancellationToken).ConfigureAwait(false);
            foreach (var cluster in await RdsAsync(credentials, region, "DescribeDBClusters", "DBCluster", http, cancellationToken).ConfigureAwait(false))
            {
                if (Text(cluster, "Engine")?.Contains("postgres", StringComparison.Ordinal) == true)
                {
                    found.Add(new DiscoveredDatabase(account, region, "Aurora PostgreSQL", Text(cluster, "DBClusterIdentifier")!, Text(cluster, "Endpoint")!,
                        int.Parse(Text(cluster, "Port") ?? "5432", CultureInfo.InvariantCulture))
                    {
                        User = Text(cluster, "MasterUsername"),
                        Database = Text(cluster, "DatabaseName"),
                        CloudSignIn = Text(cluster, "IAMDatabaseAuthenticationEnabled") == "true",
                    });
                }
            }

            foreach (var instance in await RdsAsync(credentials, region, "DescribeDBInstances", "DBInstance", http, cancellationToken).ConfigureAwait(false))
            {
                // Aurora members are reached through their cluster's endpoint, listed above.
                if (Text(instance, "Engine") == "postgres" && Text(instance, "DBClusterIdentifier") is null && instance.Elements().FirstOrDefault(e => e.Name.LocalName == "Endpoint") is { } endpoint)
                {
                    found.Add(new DiscoveredDatabase(account, region, "RDS for PostgreSQL", Text(instance, "DBInstanceIdentifier")!, Text(endpoint, "Address")!,
                        int.Parse(Text(endpoint, "Port") ?? "5432", CultureInfo.InvariantCulture))
                    {
                        User = Text(instance, "MasterUsername"),
                        Database = Text(instance, "DBName"),
                        CloudSignIn = Text(instance, "IAMDatabaseAuthenticationEnabled") == "true",
                    });
                }
            }
        }

        return found;
    }

    /// <summary>Every <paramref name="element"/> an RDS Describe action lists, page by page.</summary>
    private async Task<List<XElement>> RdsAsync(AwsCredentials credentials, string region, string action, string element, HttpClient http, CancellationToken cancellationToken)
    {
        var url = new Uri(tokens.Environment("AWS_ENDPOINT_URL_RDS") ?? tokens.Environment("AWS_ENDPOINT_URL") ?? $"https://rds.{region}.amazonaws.com/");
        var items = new List<XElement>();
        string? marker = null;
        do
        {
            var body = $"Action={action}&Version=2014-10-31" + (marker is null ? string.Empty : "&Marker=" + AwsSigner.Encode(marker));
            const string type = "application/x-www-form-urlencoded; charset=utf-8";
            var headers = AwsSigner.SignHeaders(credentials, region, "rds", "POST", url.AbsolutePath, new Dictionary<string, string>(),
                new Dictionary<string, string> { ["host"] = url.Authority, ["content-type"] = type }, AwsSigner.Hash(body), tokens.Clock.GetUtcNow());
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8) };
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }

            var xml = XDocument.Parse(await SendAsync(http, request, "Amazon RDS", cancellationToken).ConfigureAwait(false));
            items.AddRange(xml.Descendants().Where(e => e.Name.LocalName == element));
            marker = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Marker")?.Value;
        }
        while (!string.IsNullOrEmpty(marker));
        return items;
    }

    private static string? Text(XElement parent, string name) => parent.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

    private async Task<IReadOnlyList<DiscoveredDatabase>> GoogleAsync(CloudAccount account, HttpClient http, CancellationToken cancellationToken)
    {
        var projects = List(account.Projects);
        if (projects.Count == 0)
        {
            throw new ConnectionException($"{account.Name}: name the Google Cloud projects to look in.");
        }

        var token = await tokens.GoogleTokenAsync(tokens.GoogleFile(account.SignIn), GoogleCloudScope, http, cancellationToken).ConfigureAwait(false);
        var found = new List<DiscoveredDatabase>();
        foreach (var project in projects)
        {
            foreach (var instance in await PagesAsync(http, $"https://sqladmin.googleapis.com/v1/projects/{Uri.EscapeDataString(project)}/instances", "items", "pageToken", token, "Cloud SQL", cancellationToken).ConfigureAwait(false))
            {
                if (((string?)instance["databaseVersion"])?.StartsWith("POSTGRES", StringComparison.Ordinal) == true
                    && (instance["ipAddresses"] as JsonArray)?.FirstOrDefault(a => (string?)a!["type"] == "PRIMARY") is { } address)
                {
                    var iam = (instance["settings"]?["databaseFlags"] as JsonArray)?.Any(f => (string?)f!["name"] == "cloudsql.iam_authentication" && (string?)f["value"] == "on") == true;
                    found.Add(new DiscoveredDatabase(account, (string?)instance["region"] ?? string.Empty, "Cloud SQL for PostgreSQL", (string)instance["name"]!, (string)address["ipAddress"]!, 5432)
                    {
                        CloudSignIn = iam,
                    });
                }
            }

            foreach (var instance in await PagesAsync(http, $"https://alloydb.googleapis.com/v1/projects/{Uri.EscapeDataString(project)}/locations/-/clusters/-/instances", "instances", "pageToken", token, "AlloyDB", cancellationToken).ConfigureAwait(false))
            {
                if ((string?)instance["ipAddress"] is { Length: > 0 } ip)
                {
                    // projects/<p>/locations/<region>/clusters/<c>/instances/<i>
                    var name = (string)instance["name"]!;
                    var parts = name.Split('/');
                    var full = parts.Length == 8;
                    found.Add(new DiscoveredDatabase(account, full ? parts[3] : string.Empty, "AlloyDB", full ? $"{parts[5]}/{parts[7]}" : name, ip, 5432) { CloudSignIn = true });
                }
            }
        }

        return found;
    }

    private async Task<IReadOnlyList<DiscoveredDatabase>> AzureAsync(CloudAccount account, HttpClient http, CancellationToken cancellationToken)
    {
        var token = await tokens.AzureTokenAsync(account.SignIn, AzureManagementScope, "azure-management", cancellationToken).ConfigureAwait(false);
        var found = new List<DiscoveredDatabase>();
        foreach (var subscription in await PagesAsync(http, "https://management.azure.com/subscriptions?api-version=2022-12-01", "value", null, token, "Azure", cancellationToken).ConfigureAwait(false))
        {
            var id = (string)subscription["subscriptionId"]!;
            var url = $"https://management.azure.com/subscriptions/{id}/providers/Microsoft.DBforPostgreSQL/flexibleServers?api-version=2022-12-01";
            foreach (var server in await PagesAsync(http, url, "value", null, token, "Azure", cancellationToken).ConfigureAwait(false))
            {
                var properties = server["properties"]!;
                var entra = (string?)properties["authConfig"]?["activeDirectoryAuth"] == "Enabled";
                var passwords = (string?)properties["authConfig"]?["passwordAuth"] != "Disabled";
                found.Add(new DiscoveredDatabase(account, (string?)server["location"] ?? string.Empty, "Azure Database for PostgreSQL", (string)server["name"]!,
                    (string)properties["fullyQualifiedDomainName"]!, 5432)
                {
                    User = (string?)properties["administratorLogin"],
                    CloudSignIn = entra && !passwords,
                });
            }
        }

        return found;
    }

    /// <summary>Every item of a JSON list API, following nextPageToken (Google) or nextLink (Azure).</summary>
    private static async Task<List<JsonNode>> PagesAsync(HttpClient http, string url, string listName, string? pageParameter, string token, string service, CancellationToken cancellationToken)
    {
        var items = new List<JsonNode>();
        string? next = url;
        while (next is not null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var page = JsonNode.Parse(await SendAsync(http, request, service, cancellationToken).ConfigureAwait(false))!;
            items.AddRange((page[listName] as JsonArray ?? []).OfType<JsonNode>());
            next = pageParameter is null
                ? (string?)page["nextLink"]
                // Google's list URLs (the only ones paged by token) have no query of their own.
                : (string?)page["nextPageToken"] is { } pageToken ? url + "?" + pageParameter + "=" + Uri.EscapeDataString(pageToken) : null;
        }

        return items;
    }

    private static async Task<string> SendAsync(HttpClient http, HttpRequestMessage request, string service, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ConnectionException($"{service} cannot be reached: {e.Message}", e);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? text : throw new ConnectionException($"{service} refused the request ({(int)response.StatusCode}): {text}");
        }
    }
}
