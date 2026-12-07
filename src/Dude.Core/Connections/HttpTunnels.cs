using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace Dude.Core.Connections;

/// <summary>
/// A tunnel through DUDE's script on a web server (dude-tunnel.php): the database connection's bytes go to the script
/// over HTTP, and the script passes them on to a database server only the web server can reach.
/// </summary>
public sealed record HttpTunnelSettings
{
    public bool Enabled { get; init; }

    /// <summary>The script's address (http or https).</summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>Sends and receives the bytes as base64 text, which firewalls that inspect requests let through.</summary>
    public bool Base64 { get; init; }

    /// <summary>The user name for HTTP basic authentication in front of the script (its password is a secret).</summary>
    public string? User { get; init; }

    /// <summary>Checks the certificate of an https server (off accepts any certificate).</summary>
    public bool VerifyCertificate { get; init; } = true;
}

/// <summary>Everything needed to use an HTTP tunnel: its settings, its secrets and the proxy for its requests.</summary>
public sealed record HttpTunnelRequest
{
    public required HttpTunnelSettings Settings { get; init; }

    /// <summary>The token the script was saved with.</summary>
    public string? Token { get; init; }

    /// <summary>The password for HTTP basic authentication.</summary>
    public string? Password { get; init; }

    /// <summary>A proxy the tunnel's requests go through (SOCKS5 or HTTP).</summary>
    public ProxySettings Proxy { get; init; } = new();

    public string? ProxyPassword { get; init; }

    /// <summary>How long checking the script may take.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>Opens HTTP tunnels and writes the script they use.</summary>
public static class HttpTunnels
{
    /// <summary>The name the script is saved under by default.</summary>
    public const string ScriptName = "dude-tunnel.php";

    /// <summary>
    /// DUDE's tunnel script with its token and allow-list filled in. <paramref name="allowed"/> are "host:port" entries
    /// (see <see cref="Allowed"/>).
    /// </summary>
    public static string Script(string token, IEnumerable<string> allowed)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        ArgumentNullException.ThrowIfNull(allowed);
        using var stream = typeof(HttpTunnels).Assembly.GetManifestResourceStream("Dude.Core.Connections.dude-tunnel.php")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Replace("__DUDE_TOKEN__", Php(token), StringComparison.Ordinal)
            .Replace("__DUDE_ALLOW__", string.Join(", ", allowed.Select(a => "'" + Php(a) + "'")), StringComparison.Ordinal);
    }

    /// <summary>An allow-list entry for a host and port: "host:port", or "[address]:port" for an IPv6 address.</summary>
    public static string Allowed(string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        var name = host.Trim().Trim('[', ']').ToLowerInvariant();
        return (name.Contains(':', StringComparison.Ordinal) ? $"[{name}]" : name) + ":" + port.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A new random token (256 bits, URL-safe base64).</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Text in a single-quoted PHP string.</summary>
    private static string Php(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);

    /// <summary>
    /// Asks the script whether it may connect to <paramref name="host"/>:<paramref name="port"/> and can: returns what
    /// the script says about itself ("PHP 8.3.1"), or throws a <see cref="ConnectionException"/> saying what failed.
    /// </summary>
    public static async Task<string> CheckAsync(HttpTunnelRequest request, string host, int port, CancellationToken cancellationToken = default)
    {
        using var channel = Channel(request);
        return await channel.CheckAsync(host, port, request.Timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the script, then relays local connections through it to <paramref name="host"/>:<paramref name="port"/>.</summary>
    public static async Task<ITunnel> OpenAsync(HttpTunnelRequest request, string host, int port, CancellationToken cancellationToken = default)
    {
        var channel = Channel(request);
        try
        {
            await channel.CheckAsync(host, port, request.Timeout, cancellationToken).ConfigureAwait(false);
            return new HttpTunnel(channel, host, port);
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    private static TunnelChannel Channel(HttpTunnelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = request.Settings;
        if (!Uri.TryCreate(settings.Url.Trim(), UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            throw new ConnectionException($"The HTTP tunnel's address is not an http or https URL: '{settings.Url}'.");
        }

        if (string.IsNullOrEmpty(request.Token))
        {
            throw new ConnectionException("The HTTP tunnel has no token: save the tunnel script to make one.");
        }

        return new TunnelChannel(Client(request), url, request);
    }

    [SuppressMessage("Security", "CA5359", Justification = "The user turned the certificate check off for this tunnel (a server they trust, with a self-signed certificate).")]
    [SuppressMessage("Reliability", "CA2000", Justification = "The client owns the handler and disposes it.")]
    private static HttpClient Client(HttpTunnelRequest request)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = request.Proxy.Kind != ProxyKind.None,
            UseCookies = false,
            ConnectTimeout = request.Timeout,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(50),
        };
        if (request.Proxy.Kind != ProxyKind.None)
        {
            var scheme = request.Proxy.Kind == ProxyKind.Socks5 ? "socks5" : "http";
            handler.Proxy = new WebProxy(new Uri($"{scheme}://{request.Proxy.Host}:{request.Proxy.Port.ToString(CultureInfo.InvariantCulture)}"))
            {
                Credentials = string.IsNullOrEmpty(request.Proxy.User) ? null : new NetworkCredential(request.Proxy.User, request.ProxyPassword),
            };
        }

        if (!request.Settings.VerifyCertificate)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        return new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    /// <summary>The script refused a request: its "DUDE error" answer.</summary>
    private sealed class RefusedException(string message) : Exception(message);

    /// <summary>The requests to one script, with its token, encoding and login.</summary>
    private sealed class TunnelChannel(HttpClient http, Uri url, HttpTunnelRequest request) : IDisposable
    {
        /// <summary>How long a send or receive may take (the script waits up to 20 seconds for bytes to receive).</summary>
        public static readonly TimeSpan Poll = TimeSpan.FromSeconds(60);

        private readonly AuthenticationHeaderValue? _login = string.IsNullOrEmpty(request.Settings.User)
            ? null
            : new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{request.Settings.User}:{request.Password}")));

        public Uri Url => url;

        public bool Base64 => request.Settings.Base64;

        /// <summary>What the script says about itself ("8.3.1", its PHP version) once it found the target allowed and reachable.</summary>
        public async Task<string> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken)
        {
            try
            {
                var (status, _) = await PostAsync([("a", "check"), ("h", host), ("p", Number(port))], null, timeout, cancellationToken).ConfigureAwait(false);
                return status[Math.Min(3, status.Length)..];
            }
            catch (RefusedException e)
            {
                throw new ConnectionException($"The HTTP tunnel script at {url} refused: {e.Message}");
            }
        }

        /// <summary>
        /// Posts the fields (and bytes) with the token; returns the status line after "DUDE " and the bytes answered.
        /// Throws <see cref="RefusedException"/> when the script answers an error, a <see cref="ConnectionException"/>
        /// when the server cannot be reached or something else answers.
        /// </summary>
        public async Task<(string Status, byte[] Data)> PostAsync(IReadOnlyList<(string Name, string Value)> fields, ReadOnlyMemory<byte>? data, TimeSpan? timeout, CancellationToken cancellationToken)
        {
            List<(string Name, string Value)> all = [("t", request.Token!), .. fields];
            HttpContent content;
            if (Base64)
            {
                all.Add(("e", "1"));
                if (data is { } encoded)
                {
                    all.Add(("d", Convert.ToBase64String(encoded.Span)));
                }

                content = new FormUrlEncodedContent(all.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
            }
            else
            {
                // Raw bytes go as a form part of their own (multipart), not percent-encoded.
                var form = new MultipartFormDataContent();
                foreach (var (name, value) in all)
                {
                    form.Add(new StringContent(value), name);
                }

                if (data is { } bytes)
                {
                    form.Add(new ReadOnlyMemoryContent(bytes), "d");
                }

                content = form;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout is { } after)
            {
                limit.CancelAfter(after);
            }

            using var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            message.Headers.Authorization = _login;
            byte[] body;
            HttpStatusCode code;
            try
            {
                using var response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, limit.Token).ConfigureAwait(false);
                code = response.StatusCode;
                body = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new ConnectionException(e.InnerException is AuthenticationException
                    ? $"The certificate of {url.Host} was not accepted ({e.InnerException.Message}). Turn the certificate check off only for a server you trust."
                    : $"Cannot reach the HTTP tunnel script at {url}: {e.Message}", e);
            }
            catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                throw new ConnectionException($"The HTTP tunnel script at {url} did not answer within {timeout!.Value.TotalSeconds:0} seconds.", e);
            }

            var end = Array.IndexOf(body, (byte)'\n');
            if (end < 5 || !body.AsSpan(0, 5).SequenceEqual("DUDE "u8))
            {
                throw new ConnectionException(code switch
                {
                    HttpStatusCode.Unauthorized => "The web server of the HTTP tunnel refused the user name and password (HTTP 401).",
                    HttpStatusCode.ProxyAuthenticationRequired => "The proxy refused the user name and password (HTTP 407).",
                    _ => $"{url} does not answer as DUDE's tunnel script (HTTP {(int)code}). Check the address, and that the script is uploaded there.",
                });
            }

            var status = Encoding.UTF8.GetString(body, 5, end - 5);
            if (status.StartsWith("error ", StringComparison.Ordinal))
            {
                throw new RefusedException(status[6..]);
            }

            var rest = body[(end + 1)..];
            return (status, Base64 ? Convert.FromBase64String(Encoding.ASCII.GetString(rest)) : rest);
        }

        public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        public void Dispose() => http.Dispose();
    }

    /// <summary>Accepts local connections and relays each one through the script.</summary>
    private sealed class HttpTunnel : ITunnel
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly TunnelChannel _channel;
        private readonly string _targetHost;
        private readonly int _targetPort;

        public HttpTunnel(TunnelChannel channel, string targetHost, int targetPort)
        {
            (_channel, _targetHost, _targetPort) = (channel, targetHost, targetPort);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        public string Host => "127.0.0.1";

        public int Port { get; }

        public bool IsAlive => !_stop.IsCancellationRequested;

        public string Description => $"HTTP tunnel {_channel.Url} → {_targetHost}:{_targetPort}";

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            _channel.Dispose();
            _stop.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (true)
            {
                TcpClient local;
                try
                {
                    local = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = RelayAsync(local);
            }
        }

        [SuppressMessage("Design", "CA1031", Justification = "A failed relay closes that one connection, which the driver reports.")]
        private async Task RelayAsync(TcpClient local)
        {
            var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            using (local)
            {
                var stream = local.GetStream();
                var open = OpenAsync(id, connection.Token);
                var down = DownAsync(id, stream, connection.Token);
                var up = UpAsync(id, stream, connection.Token);
                try
                {
                    // The open request lasts as long as the connection on the web server; it ends first only when refused.
                    await await Task.WhenAny(open, down, up).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The local connection closes: the driver sees it drop.
                }

                await connection.CancelAsync().ConfigureAwait(false);
                await CloseAsync(id).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Opens the connection on the web server. Only a refusal ends it: when the request itself fails (a proxy that
        /// cuts long requests), the connection on the web server goes on, and receiving finds out whether it did.
        /// </summary>
        private async Task OpenAsync(string id, CancellationToken cancellationToken)
        {
            try
            {
                await _channel.PostAsync([("a", "open"), ("id", id), ("h", _targetHost), ("p", TunnelChannel.Number(_targetPort))], null, null, cancellationToken).ConfigureAwait(false);
            }
            catch (ConnectionException)
            {
            }

            // Waits until the relay ends (quietly: the relay's end is not this task's failure).
            await Task.WhenAny(Task.Delay(System.Threading.Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        }

        /// <summary>The database server's bytes to the local connection, until the script says the connection closed.</summary>
        private async Task DownAsync(string id, NetworkStream stream, CancellationToken cancellationToken)
        {
            long from = 0;
            var failures = 0;
            while (true)
            {
                string status;
                byte[] data;
                try
                {
                    (status, data) = await _channel.PostAsync([("a", "recv"), ("id", id), ("s", TunnelChannel.Number(from))], null, TunnelChannel.Poll, cancellationToken).ConfigureAwait(false);
                }
                catch (ConnectionException) when (++failures < 3)
                {
                    // Receiving again is safe: the script keeps the bytes until a receive asks past them.
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * failures), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                failures = 0;
                var parts = status.Split(' ');
                if (parts[0] == "closed")
                {
                    return;
                }

                if (parts[0] == "data")
                {
                    await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                    from = long.Parse(parts[1], CultureInfo.InvariantCulture);
                }
            }
        }

        /// <summary>The local connection's bytes to the script, in order, until the driver closes it.</summary>
        private async Task UpAsync(string id, NetworkStream stream, CancellationToken cancellationToken)
        {
            var buffer = new byte[256 * 1024];
            long seq = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await _channel.PostAsync([("a", "send"), ("id", id), ("s", TunnelChannel.Number(seq++))], buffer.AsMemory(0, read), TunnelChannel.Poll, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Tells the script the connection is closed (when it can still be reached).</summary>
        [SuppressMessage("Design", "CA1031", Justification = "Closing is a courtesy: the script closes idle connections by itself.")]
        private async Task CloseAsync(string id)
        {
            try
            {
                await _channel.PostAsync([("a", "close"), ("id", id)], null, TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The web server is gone, or the tunnel was disposed: the script ends the connection when it is idle.
            }
        }
    }
}
