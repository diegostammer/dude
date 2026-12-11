using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Dude.Core.Platform;

namespace Dude.Core.Containers;

/// <summary>What a container is made of.</summary>
public sealed record ContainerSpec(string Name, string Image)
{
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>The port the server listens on inside the container.</summary>
    public int ContainerPort { get; init; }

    /// <summary>The port on this machine (loopback only) that reaches it.</summary>
    public int HostPort { get; init; }

    /// <summary>A named volume (created on first use) mounted at <see cref="VolumeTarget"/>; null keeps the data in the container.</summary>
    public string? Volume { get; init; }

    public string VolumeTarget { get; init; } = string.Empty;

    /// <summary>A memory limit in megabytes (0: none).</summary>
    public int MemoryMb { get; init; }

    public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
}

/// <summary>A container as the engine reports it.</summary>
public sealed record ContainerInfo(string Name, string Image, string State, int? HostPort)
{
    public bool Running => State == "running";

    public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
}

/// <summary>The Docker engine refused a request or cannot be reached.</summary>
public sealed class DockerException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The Docker Engine API (the same socket Testcontainers and the docker CLI use): pulls images, creates, starts, stops
/// and removes containers. DUDE never starts Docker Desktop: when no engine answers, it says so.
/// </summary>
public sealed class DockerEngine(HttpMessageHandler handler, string baseUrl = "http://docker/")
{
    /// <summary>A label DUDE puts on the containers it creates (its value says what they are).</summary>
    public const string KindLabel = "io.github.diegostammer.dude.kind";

    /// <summary>The engine DOCKER_HOST names (unix://, tcp:// or npipe://), else the platform's default socket.</summary>
    public static DockerEngine FromEnvironment(IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
        var host = platform.GetEnvironmentVariable("DOCKER_HOST") is { Length: > 0 } given
            ? given
            : platform.Os == OsFamily.Windows ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock";
        if (host.StartsWith("tcp://", StringComparison.Ordinal))
        {
            return new DockerEngine(new SocketsHttpHandler(), "http://" + host[6..].TrimEnd('/') + "/");
        }

        if (host.StartsWith("npipe://", StringComparison.Ordinal))
        {
            return new DockerEngine(WindowsPipe.Handler(host[8..].Replace('/', '\\').TrimStart('\\')));
        }

        var path = host.StartsWith("unix://", StringComparison.Ordinal) ? host[7..] : host;
        return new DockerEngine(new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        });
    }

    [ExcludeFromCodeCoverage(Justification = "Windows named pipes (the Docker engine on Windows) do not exist on the Linux test machines.")]
    private static class WindowsPipe
    {
        public static SocketsHttpHandler Handler(string name) => new()
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var parts = name.Split('\\', 3);
                var pipe = new NamedPipeClientStream(parts[0], parts[^1], PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
                return pipe;
            },
        };
    }

    /// <summary>Whether an engine answers.</summary>
    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await SendAsync(HttpMethod.Get, "_ping", null, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DockerException)
        {
            return false;
        }
    }

    public async Task<bool> HasImageAsync(string image, CancellationToken cancellationToken = default) =>
        await SendAsync(HttpMethod.Get, $"images/{image}/json", null, cancellationToken, allowNotFound: true).ConfigureAwait(false) is not null;

    /// <summary>Pulls an image, reporting the engine's progress lines.</summary>
    public async Task PullAsync(string image, Action<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        var cut = image.LastIndexOf(':');
        var (name, tag) = cut > image.LastIndexOf('/') ? (image[..cut], image[(cut + 1)..]) : (image, "latest");
        var text = await SendAsync(HttpMethod.Post, $"images/create?fromImage={Uri.EscapeDataString(name)}&tag={Uri.EscapeDataString(tag)}", null, cancellationToken).ConfigureAwait(false);
        foreach (var line in text!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var json = Parse(line);
            if ((string?)json["error"] is { } error)
            {
                throw new DockerException($"{image} could not be pulled: {error}");
            }

            if ((string?)json["status"] is { } status)
            {
                progress?.Invoke(status);
            }
        }
    }

    /// <summary>Creates a container (not started).</summary>
    public async Task CreateAsync(ContainerSpec spec, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var port = $"{spec.ContainerPort}/tcp";
        var host = new JsonObject
        {
            ["PortBindings"] = new JsonObject { [port] = new JsonArray(new JsonObject { ["HostIp"] = "127.0.0.1", ["HostPort"] = spec.HostPort.ToString(CultureInfo.InvariantCulture) }) },
        };
        if (spec.Volume is { Length: > 0 } volume)
        {
            host["Binds"] = new JsonArray($"{volume}:{spec.VolumeTarget}");
        }

        if (spec.MemoryMb > 0)
        {
            host["Memory"] = (long)spec.MemoryMb * 1024 * 1024;
        }

        var body = new JsonObject
        {
            ["Image"] = spec.Image,
            ["Env"] = new JsonArray([.. spec.Environment.Select(e => (JsonNode)$"{e.Key}={e.Value}")]),
            ["ExposedPorts"] = new JsonObject { [port] = new JsonObject() },
            ["Labels"] = new JsonObject([.. spec.Labels.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)l.Value))]),
            ["HostConfig"] = host,
        };
        await SendAsync(HttpMethod.Post, $"containers/create?name={Uri.EscapeDataString(spec.Name)}", body, cancellationToken).ConfigureAwait(false);
    }

    public Task StartAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"containers/{Uri.EscapeDataString(name)}/start", null, cancellationToken);

    public Task StopAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"containers/{Uri.EscapeDataString(name)}/stop?t=10", null, cancellationToken);

    /// <summary>Removes a container (stopping it first); <paramref name="volumes"/> removes its anonymous volumes too.</summary>
    public Task RemoveAsync(string name, bool volumes = false, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"containers/{Uri.EscapeDataString(name)}?force=true&v={(volumes ? "true" : "false")}", null, cancellationToken, allowNotFound: true);

    /// <summary>Removes a named volume (its data is gone).</summary>
    public Task RemoveVolumeAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"volumes/{Uri.EscapeDataString(name)}", null, cancellationToken, allowNotFound: true);

    /// <summary>The container named <paramref name="name"/>, or null when there is none.</summary>
    public async Task<ContainerInfo?> InspectAsync(string name, CancellationToken cancellationToken = default)
    {
        var text = await SendAsync(HttpMethod.Get, $"containers/{Uri.EscapeDataString(name)}/json", null, cancellationToken, allowNotFound: true).ConfigureAwait(false);
        if (text is null)
        {
            return null;
        }

        var json = Parse(text);
        var port = (CloudServices.CloudRest.At(json, "HostConfig", "PortBindings") as JsonObject)?.Select(p => (string?)p.Value![0]!["HostPort"]).FirstOrDefault();
        return new ContainerInfo(((string?)json["Name"] ?? name).TrimStart('/'), (string?)json["Config"]?["Image"] ?? string.Empty, (string?)json["State"]?["Status"] ?? "unknown",
            int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null)
        {
            Labels = Labels(json["Config"]?["Labels"]),
        };
    }

    /// <summary>The containers DUDE created (those with its kind label), running or not.</summary>
    public async Task<IReadOnlyList<ContainerInfo>> ListAsync(CancellationToken cancellationToken = default)
    {
        var filters = Uri.EscapeDataString(new JsonObject { ["label"] = new JsonArray(KindLabel) }.ToJsonString());
        var text = await SendAsync(HttpMethod.Get, $"containers/json?all=true&filters={filters}", null, cancellationToken).ConfigureAwait(false);
        return [.. (Parse(text!) as JsonArray ?? []).OfType<JsonNode>().Select(c => new ContainerInfo(
            ((string?)(c["Names"] as JsonArray)?.FirstOrDefault() ?? string.Empty).TrimStart('/'), (string?)c["Image"] ?? string.Empty, (string?)c["State"] ?? "unknown",
            (int?)(c["Ports"] as JsonArray)?.FirstOrDefault(p => p!["PublicPort"] is not null)?["PublicPort"])
        {
            Labels = Labels(c["Labels"]),
        })];
    }

    private static Dictionary<string, string> Labels(JsonNode? node) =>
        (node as JsonObject ?? []).ToDictionary(l => l.Key, l => (string?)l.Value ?? string.Empty, StringComparer.Ordinal);

    private static JsonNode Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text) ?? new JsonObject();
        }
        catch (System.Text.Json.JsonException)
        {
            return new JsonObject { ["message"] = text };
        }
    }

    private async Task<string?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken, bool allowNotFound = false)
    {
        using var http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(method, baseUrl + path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or SocketException or IOException)
        {
            throw new DockerException($"No Docker engine answers ({e.Message}). Start the Docker engine (DUDE does not start Docker Desktop).", e);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (allowNotFound && response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }

            return response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotModified
                ? text
                : throw new DockerException($"Docker refused the request ({(int)response.StatusCode}): {(string?)Parse(text)["message"] ?? text}");
        }
    }
}
