using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dude.Core.CloudServices;

/// <summary>A cloud service refused or failed a request; the message is shown to the user as is (no token in it).</summary>
public sealed class CloudServiceException(string message, HttpStatusCode? status = null, Exception? inner = null) : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;
}

/// <summary>
/// A thin JSON client of one REST service (Azure Resource Manager, Fabric, Power BI, GitHub): bearer tokens, list
/// pages, and long-running operations polled until they end. The base URL comes from the cloud definition, so tests
/// point it at a local stub.
/// </summary>
public sealed class CloudRest(HttpMessageHandler handler, string baseUrl, string service, Func<CancellationToken, Task<string>> token)
{
    /// <summary>Waits between polls of a long-running operation (tests wait no time).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    /// <summary>How many times a long-running operation is polled before DUDE gives up.</summary>
    public int MaxPolls { get; init; } = 360;

    public string BaseUrl { get; } = AzureCloud.Slash(baseUrl);

    /// <summary>The absolute URL of <paramref name="path"/> (absolute URLs, such as next links, are kept).</summary>
    public Uri Url(string path) => Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme.StartsWith("http", StringComparison.Ordinal)
        ? absolute
        : new Uri(BaseUrl + path.TrimStart('/'));

    public async Task<JsonNode> GetAsync(string path, CancellationToken cancellationToken = default) =>
        (await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false)).Body ?? new JsonObject();

    /// <summary>Every item of a list, following nextLink (ARM), continuationUri (Fabric) or @odata.nextLink (Power BI).</summary>
    public async Task<IReadOnlyList<JsonNode>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        var items = new List<JsonNode>();
        string? next = path;
        while (next is not null)
        {
            var page = await GetAsync(next, cancellationToken).ConfigureAwait(false);
            items.AddRange((page["value"] as JsonArray ?? []).OfType<JsonNode>());
            next = (string?)page["nextLink"] ?? (string?)page["continuationUri"] ?? (string?)page["@odata.nextLink"];
        }

        return items;
    }

    /// <summary>Sends a request and, for a long-running operation (201/202 with a status URL), waits until it ends.</summary>
    public async Task<JsonNode?> SendAndWaitAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken = default)
    {
        var (status, headers, json) = await SendAsync(method, path, body, cancellationToken).ConfigureAwait(false);
        var operation = Header(headers, "Azure-AsyncOperation") ?? (status == HttpStatusCode.Accepted ? Header(headers, "Location") : null);
        if (operation is null)
        {
            return json;
        }

        for (var poll = 0; poll < MaxPolls; poll++)
        {
            await Delay(RetryAfter(headers), cancellationToken).ConfigureAwait(false);
            (status, headers, var state) = await SendAsync(HttpMethod.Get, operation, null, cancellationToken).ConfigureAwait(false);
            var text = ((string?)At(state, "status") ?? (string?)At(state, "properties", "provisioningState") ?? (status == HttpStatusCode.Accepted ? "Running" : "Succeeded"))
                .ToLowerInvariant();
            switch (text)
            {
                case "succeeded":
                    // Fabric keeps the created item at <operation>/result; ARM returns it (or nothing) at the end.
                    return Header(headers, "Location") is { } result && result != operation
                        ? (await SendAsync(HttpMethod.Get, result, null, cancellationToken).ConfigureAwait(false)).Body
                        : state;
                case "failed" or "canceled" or "cancelled":
                    throw new CloudServiceException($"{service}: the operation {text}: {ErrorText(state!)}");
            }
        }

        throw new CloudServiceException($"{service}: the operation did not end in time.");
    }

    /// <summary>Sends one request; a refusal becomes a <see cref="CloudServiceException"/> with the service's message.</summary>
    public async Task<(HttpStatusCode Status, HttpResponseHeaders Headers, JsonNode? Body)> SendAsync(HttpMethod method, string path, JsonNode? body,
        CancellationToken cancellationToken = default)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(method, Url(path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token(cancellationToken).ConfigureAwait(false));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new CloudServiceException($"{service} cannot be reached: {e.Message}", null, e);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            JsonNode? json;
            try
            {
                json = text.Trim().Length == 0 ? null : JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                json = new JsonObject { ["message"] = text };
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new CloudServiceException($"{service} refused the request ({(int)response.StatusCode}): {(json is null ? response.ReasonPhrase : ErrorText(json))}", response.StatusCode);
            }

            return (response.StatusCode, response.Headers, json);
        }
    }

    /// <summary>The message of an error answer: ARM's error.message, Fabric's message, else the whole text.</summary>
    internal static string ErrorText(JsonNode json) => json switch
    {
        JsonObject { } o when o["error"] is JsonObject error => (string?)error["message"] ?? (string?)error["code"] ?? error.ToJsonString(),
        JsonObject { } o when o["error"] is JsonValue code => (string?)o["error_description"] ?? code.ToString(),
        JsonObject { } o => (string?)o["message"] ?? (string?)o["errorCode"] ?? o.ToJsonString(),
        _ => json.ToJsonString(),
    };

    /// <summary>The node at <paramref name="path"/> under <paramref name="node"/>, or null where any step is missing.</summary>
    internal static JsonNode? At(JsonNode? node, params string[] path)
    {
        foreach (var name in path)
        {
            if (node is not JsonObject parent)
            {
                return null;
            }

            node = parent[name];
        }

        return node;
    }

    private static string? Header(HttpResponseHeaders headers, string name) => headers.TryGetValues(name, out var values) ? values.First() : null;

    private static TimeSpan RetryAfter(HttpResponseHeaders headers) =>
        Header(headers, "Retry-After") is { } seconds && int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? TimeSpan.FromSeconds(Math.Min(value, 30))
            : TimeSpan.FromSeconds(2);
}
