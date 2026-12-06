using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Dude.Core.Connections.Cloud;

namespace Dude.Core.CloudServices;

/// <summary>An object store DUDE browses: Azure Blob Storage or an S3-compatible service.</summary>
public enum StorageKind
{
    AzureBlob,
    S3,
}

/// <summary>How DUDE signs requests to an Azure storage account.</summary>
public enum StorageAuth
{
    /// <summary>The account's access key (Shared Key).</summary>
    AccountKey,

    /// <summary>A shared access signature (an account SAS lists containers, a container SAS only its blobs).</summary>
    SharedAccessSignature,

    /// <summary>A linked Microsoft account: the account and its key are found through Azure Resource Manager.</summary>
    MicrosoftAccount,
}

/// <summary>Where a store is and how to sign in to it.</summary>
public sealed record StorageEndpoint
{
    public StorageKind Kind { get; init; }

    /// <summary>The Azure storage account name.</summary>
    public string Account { get; init; } = string.Empty;

    /// <summary>The cloud's storage suffix (core.windows.net, core.usgovcloudapi.net, core.chinacloudapi.cn).</summary>
    public string Suffix { get; init; } = "core.windows.net";

    /// <summary>The account key (base64), for Shared Key.</summary>
    public string AccountKey { get; init; } = string.Empty;

    /// <summary>A shared access signature (its query string, with or without "?").</summary>
    public string Sas { get; init; } = string.Empty;

    /// <summary>The S3 endpoint ("https://host:port"; path-style requests).</summary>
    public string Endpoint { get; init; } = string.Empty;

    public string Region { get; init; } = "us-east-1";

    public string AccessKey { get; init; } = string.Empty;

    public string SecretKey { get; init; } = string.Empty;

    /// <summary>The blob service of the account, or the S3 endpoint, without a trailing slash.</summary>
    public string ServiceUrl => Kind == StorageKind.AzureBlob ? $"https://{Account.Trim().ToLowerInvariant()}.blob.{Suffix.Trim().Trim('.')}" : Endpoint.Trim().TrimEnd('/');

    /// <summary>A container (bucket) as SQL Server names it in BACKUP TO URL and in its credentials.</summary>
    public string ContainerUrl(string container) => Kind == StorageKind.AzureBlob
        ? $"{ServiceUrl}/{container}"
        : $"s3://{new Uri(ServiceUrl).Authority}/{container}";

    /// <summary>An object (blob) as SQL Server names it.</summary>
    public string ObjectUrl(string container, string name) => $"{ContainerUrl(container)}/{name}";

    /// <summary>The SAS without its leading "?".</summary>
    public string SasQuery => Sas.Trim().TrimStart('?');
}

/// <summary>A blob or object: its name, size and when it last changed.</summary>
public sealed record StorageItem(string Name, long Size, DateTimeOffset Modified);

/// <summary>
/// A small REST client of Azure Blob Storage (Shared Key or SAS, x-ms-version 2021-08-06) and of S3-compatible stores
/// (Signature Version 4, path-style): containers listed and made, blobs listed, uploaded and downloaded. Written from
/// the services' public REST documentation.
/// </summary>
public sealed class ObjectStorage(HttpMessageHandler handler, StorageEndpoint endpoint)
{
    public const string AzureVersion = "2021-08-06";

    private static readonly Dictionary<string, string> NoQuery = [];

    /// <summary>The time requests are signed at (tests fix it).</summary>
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    public StorageEndpoint Endpoint { get; } = endpoint;

    private bool Azure => Endpoint.Kind == StorageKind.AzureBlob;

    /// <summary>The containers (buckets) of the account.</summary>
    public async Task<IReadOnlyList<string>> ContainersAsync(CancellationToken cancellationToken = default)
    {
        if (!Azure)
        {
            var buckets = await XmlAsync(HttpMethod.Get, string.Empty, NoQuery, cancellationToken).ConfigureAwait(false);
            return [.. buckets.Descendants().Where(e => e.Name.LocalName == "Bucket").Select(b => Child(b, "Name"))];
        }

        var names = new List<string>();
        string? marker = null;
        do
        {
            var query = new Dictionary<string, string> { ["comp"] = "list" };
            if (marker is not null)
            {
                query["marker"] = marker;
            }

            var page = await XmlAsync(HttpMethod.Get, string.Empty, query, cancellationToken).ConfigureAwait(false);
            names.AddRange(page.Descendants("Container").Select(c => Child(c, "Name")));
            marker = page.Root!.Element("NextMarker")?.Value is { Length: > 0 } next ? next : null;
        }
        while (marker is not null);
        return names;
    }

    /// <summary>The blobs (objects) of a container, by name.</summary>
    public async Task<IReadOnlyList<StorageItem>> ItemsAsync(string container, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(container);
        var items = new List<StorageItem>();
        string? marker = null;
        do
        {
            var query = Azure
                ? new Dictionary<string, string> { ["restype"] = "container", ["comp"] = "list" }
                : new Dictionary<string, string> { ["list-type"] = "2" };
            if (marker is not null)
            {
                query[Azure ? "marker" : "continuation-token"] = marker;
            }

            var page = await XmlAsync(HttpMethod.Get, container, query, cancellationToken).ConfigureAwait(false);
            if (Azure)
            {
                items.AddRange(page.Descendants("Blob").Select(b => new StorageItem(Child(b, "Name"),
                    long.Parse(b.Element("Properties")!.Element("Content-Length")!.Value, CultureInfo.InvariantCulture),
                    DateTimeOffset.Parse(b.Element("Properties")!.Element("Last-Modified")!.Value, CultureInfo.InvariantCulture))));
                marker = page.Root!.Element("NextMarker")?.Value is { Length: > 0 } next ? next : null;
            }
            else
            {
                items.AddRange(page.Descendants().Where(e => e.Name.LocalName == "Contents").Select(c => new StorageItem(Child(c, "Key"),
                    long.Parse(Child(c, "Size"), CultureInfo.InvariantCulture), DateTimeOffset.Parse(Child(c, "LastModified"), CultureInfo.InvariantCulture))));
                marker = page.Root!.Elements().FirstOrDefault(e => e.Name.LocalName == "NextContinuationToken")?.Value;
            }
        }
        while (marker is not null);
        return [.. items.OrderBy(i => i.Name, StringComparer.Ordinal)];
    }

    /// <summary>Makes a container (bucket).</summary>
    public async Task CreateContainerAsync(string container, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Put, container, Azure ? new Dictionary<string, string> { ["restype"] = "container" } : NoQuery, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a blob (a block blob on Azure) from a stream of known length.</summary>
    public async Task UploadAsync(string container, string name, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var body = new StreamContent(content);
        body.Headers.ContentLength = content.Length;
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await SendAsync(HttpMethod.Put, $"{container}/{name}", NoQuery, body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a blob into a stream.</summary>
    public async Task DownloadAsync(string container, string name, Stream target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var response = await SendAsync(HttpMethod.Get, $"{container}/{name}", NoQuery, null, cancellationToken).ConfigureAwait(false);
        await response.Content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a blob (object).</summary>
    public async Task DeleteAsync(string container, string name, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Delete, $"{container}/{name}", NoQuery, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A service SAS for a container, signed with the account key: what SQL Server's credential for BACKUP TO URL holds
    /// (read, add, create, write, delete and list, over HTTPS).
    /// </summary>
    public static string ContainerSas(string account, string accountKey, string container, DateTimeOffset start, DateTimeOffset expiry, string permissions = "racwdl")
    {
        ArgumentNullException.ThrowIfNull(account);
        var (st, se) = (Iso(start), Iso(expiry));
        var toSign = string.Join('\n', permissions, st, se, $"/blob/{account.ToLowerInvariant()}/{container}", string.Empty, string.Empty, "https", AzureVersion, "c",
            string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(accountKey), Encoding.UTF8.GetBytes(toSign)));
        return $"sv={AzureVersion}&st={Uri.EscapeDataString(st)}&se={Uri.EscapeDataString(se)}&sr=c&sp={permissions}&spr=https&sig={Uri.EscapeDataString(signature)}";
    }

    private static string Iso(DateTimeOffset moment) => moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Child(XElement element, string name) => element.Elements().First(e => e.Name.LocalName == name).Value;

    private async Task<XDocument> XmlAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(method, path, query, null, cancellationToken).ConfigureAwait(false);
        return XDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Signs and sends a request; a refusal becomes a <see cref="CloudServiceException"/> with the service's message.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string> query, HttpContent? body, CancellationToken cancellationToken)
    {
        var encodedPath = "/" + string.Join('/', path.Split('/').Select(AwsSigner.Encode));
        var service = new Uri(Endpoint.ServiceUrl);
        var request = new HttpRequestMessage(method, (string?)null) { Content = body };
        var now = Clock();
        string queryText;
        if (Azure)
        {
            var sas = Endpoint.SasQuery;
            queryText = string.Join('&', query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}").Concat(sas.Length > 0 ? [sas] : []));
            request.Headers.Add("x-ms-version", AzureVersion);
            request.Headers.Add("x-ms-date", now.UtcDateTime.ToString("R", CultureInfo.InvariantCulture));
            if (method == HttpMethod.Put && body is not null)
            {
                request.Headers.Add("x-ms-blob-type", "BlockBlob");
            }

            if (sas.Length == 0)
            {
                request.Headers.TryAddWithoutValidation("Authorization", SharedKey(method, encodedPath, query, request, body));
            }
        }
        else
        {
            queryText = string.Join('&', query.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{AwsSigner.Encode(p.Key)}={AwsSigner.Encode(p.Value)}"));
            const string Unsigned = "UNSIGNED-PAYLOAD";
            var host = service.IsDefaultPort ? service.Host : service.Authority;
            var signed = AwsSigner.SignHeaders(new AwsCredentials(Endpoint.AccessKey, Endpoint.SecretKey), Endpoint.Region, "s3", method.Method, encodedPath, query,
                new Dictionary<string, string> { ["host"] = host, ["x-amz-content-sha256"] = Unsigned }, Unsigned, now);
            foreach (var (name, value) in signed)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        request.RequestUri = new Uri(service.GetLeftPart(UriPartial.Authority) + encodedPath + (queryText.Length > 0 ? "?" + queryText : string.Empty));
        using var http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new CloudServiceException(Refusal(response.StatusCode, text), response.StatusCode);
        }
    }

    /// <summary>The service's own message (Code: Message) of an error body, or the HTTP status.</summary>
    internal static string Refusal(HttpStatusCode status, string body)
    {
        try
        {
            var root = XDocument.Parse(body).Root!;
            string? Field(string name) => root.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
            return $"{Field("Code")}: {Field("Message")?.Split('\n')[0]}".Trim(' ', ':');
        }
        catch (System.Xml.XmlException)
        {
            return $"{(int)status} {status}";
        }
    }

    /// <summary>The Shared Key Authorization header of a request (string-to-sign of the Blob service, 2009-09-19 and later).</summary>
    private string SharedKey(HttpMethod method, string path, IReadOnlyDictionary<string, string> query, HttpRequestMessage request, HttpContent? body)
    {
        var length = body?.Headers.ContentLength is > 0 and var l ? l.ToString(CultureInfo.InvariantCulture) : string.Empty;
        var headers = string.Concat(request.Headers.Where(h => h.Key.StartsWith("x-ms-", StringComparison.OrdinalIgnoreCase))
            .OrderBy(h => h.Key.ToLowerInvariant(), StringComparer.Ordinal).Select(h => $"{h.Key.ToLowerInvariant()}:{string.Join(',', h.Value)}\n"));
        var account = Endpoint.Account.Trim().ToLowerInvariant();
        var resource = $"/{account}{path}" + string.Concat(query.OrderBy(p => p.Key.ToLowerInvariant(), StringComparer.Ordinal).Select(p => $"\n{p.Key.ToLowerInvariant()}:{p.Value}"));
        var toSign = string.Join('\n', method.Method, string.Empty, string.Empty, length, string.Empty, body is null ? string.Empty : body.Headers.ContentType!.ToString(),
            string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty) + "\n" + headers + resource;
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(Endpoint.AccountKey.Trim()), Encoding.UTF8.GetBytes(toSign)));
        return $"SharedKey {account}:{signature}";
    }
}
