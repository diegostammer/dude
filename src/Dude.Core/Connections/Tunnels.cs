using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Dude.Sdk;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Dude.Core.Connections;

/// <summary>A local endpoint that leads to the database: an SSH forward, a proxy relay or a command's port.</summary>
public interface ITunnel : IAsyncDisposable
{
    /// <summary>Where the driver should connect (usually 127.0.0.1).</summary>
    string Host { get; }

    int Port { get; }

    bool IsAlive { get; }

    /// <summary>A human-readable description, e.g. "SSH bastion → db:5432".</summary>
    string Description { get; }
}

/// <summary>Everything needed to open an SSH tunnel; secrets and decisions are supplied by callbacks.</summary>
public sealed record SshTunnelRequest
{
    public required SshSettings Settings { get; init; }

    /// <summary>Password or key passphrase for hop <c>index</c>, or null.</summary>
    public Func<SshHop, int, string?> Secret { get; init; } = (_, _) => null;

    public SshAgent? Agent { get; init; }

    public SshConfig? Config { get; init; }

    public string HomeDirectory { get; init; } = string.Empty;

    /// <summary>Asked when a host key is unknown (no expected fingerprint): return true to trust it.</summary>
    public Func<string, string, bool> TrustNewHostKey { get; init; } = (_, _) => true;

    /// <summary>Reports the fingerprint seen for each hop, so a first-use key can be remembered.</summary>
    public Action<int, string>? HostKeySeen { get; init; }

    /// <summary>A proxy in front of the first hop.</summary>
    public ProxySettings Proxy { get; init; } = new();

    public string? ProxyPassword { get; init; }
}

/// <summary>Opens tunnels.</summary>
public static class Tunnels
{
    /// <summary>Expands hops with ~/.ssh/config: aliases, users, keys, ports, and ProxyJump hops placed before them.</summary>
    public static IReadOnlyList<SshHop> ResolveHops(IReadOnlyList<SshHop> hops, SshConfig? config)
    {
        ArgumentNullException.ThrowIfNull(hops);
        if (config is null)
        {
            return hops;
        }

        var resolved = new List<SshHop>();
        foreach (var hop in hops)
        {
            var entry = config.Resolve(hop.Host);
            foreach (var jump in entry.ProxyJump)
            {
                var parsed = SshConfig.ParseJump(jump);
                var jumpEntry = config.Resolve(parsed.Host);
                resolved.Add(parsed with
                {
                    Host = jumpEntry.HostName ?? parsed.Host,
                    Port = parsed.Port != 22 ? parsed.Port : jumpEntry.Port ?? 22,
                    User = parsed.User ?? jumpEntry.User,
                    KeyFile = jumpEntry.IdentityFiles.FirstOrDefault(),
                });
            }

            resolved.Add(hop with
            {
                Host = entry.HostName ?? hop.Host,
                Port = hop.Port != 22 ? hop.Port : entry.Port ?? 22,
                User = hop.User ?? entry.User,
                KeyFile = hop.KeyFile ?? (hop.Auth == SshAuth.KeyFile ? entry.IdentityFiles.FirstOrDefault() : null),
            });
        }

        return resolved;
    }

    /// <summary>Connects through every hop and forwards a local port to <paramref name="targetHost"/>:<paramref name="targetPort"/>.</summary>
    public static async Task<ITunnel> OpenSshAsync(SshTunnelRequest request, string targetHost, int targetPort, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hops = ResolveHops(request.Settings.Hops, request.Settings.UseSshConfig ? request.Config : null);
        if (hops.Count == 0)
        {
            throw new ConnectionException("The SSH tunnel has no host.");
        }

        var clients = new List<SshClient>();
        var forwards = new List<ForwardedPortLocal>();
        var relays = new List<ITunnel>();
        ITunnel? relay = null;
        try
        {
            string host = hops[0].Host;
            var port = hops[0].Port;

            // A proxy in front of the first hop goes through DUDE's own relay (the same handshake as for databases).
            if (request.Proxy.Kind != ProxyKind.None)
            {
                relay = OpenProxy(request.Proxy, request.ProxyPassword, host, port);
                relays.Add(relay);
                (host, port) = (relay.Host, relay.Port);
            }

            for (var i = 0; i < hops.Count; i++)
            {
                var hop = hops[i];
                var client = new SshClient(ConnectionInfo(request, hop, i, host, port))
                {
                    KeepAliveInterval = request.Settings.KeepAliveSeconds > 0 ? TimeSpan.FromSeconds(request.Settings.KeepAliveSeconds) : Timeout.InfiniteTimeSpan,
                };
                var index = i;
                var rejected = false;
                client.HostKeyReceived += (_, e) => rejected = !(e.CanTrust = CheckHostKey(request, hop, index, e.FingerPrintSHA256));
                clients.Add(client);
                try
                {
                    await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (SshConnectionException e) when (rejected)
                {
                    throw new ConnectionException(hop.HostKeyFingerprint is null
                        ? $"The host key of {hop.Host} was not trusted."
                        : $"The host key of {hop.Host} does not match the one DUDE trusts. If the server was reinstalled, clear the saved fingerprint.", e);
                }
                catch (SshAuthenticationException e)
                {
                    throw new ConnectionException($"SSH login to {hop.Host} as {hop.User} failed: {e.Message}", e);
                }
                catch (SocketException e)
                {
                    throw new ConnectionException($"Cannot reach the SSH server {hop.Host}:{hop.Port}: {e.Message}", e);
                }
                catch (SshConnectionException e) when (relay is ProxyRelay { LastError: { } proxyError })
                {
                    throw new ConnectionException($"The proxy in front of {hop.Host} failed: {proxyError}", e);
                }

                // Each further hop is reached through a local forward on the previous one.
                var next = i + 1 < hops.Count ? (hops[i + 1].Host, (uint)hops[i + 1].Port) : (targetHost, (uint)targetPort);
                var last = i + 1 == hops.Count;
                var forward = new ForwardedPortLocal("127.0.0.1", last && !request.Settings.ExposeToNetwork ? (uint)request.Settings.LocalPort : 0, next.Item1, next.Item2);
                client.AddForwardedPort(forward);
                forward.Start();
                forwards.Add(forward);
                host = "127.0.0.1";
                port = (int)forward.BoundPort;
            }

            // SSH.NET resolves a forward's bound host by name, which refuses 0.0.0.0: a tunnel open to other machines
            // listens on every interface through DUDE's own relay to the local forward.
            if (request.Settings.ExposeToNetwork)
            {
                var shared = OpenNetworkRelay(request.Settings.LocalPort, port);
                relays.Add(shared);
                port = shared.Port;
            }

            var route = string.Join(" → ", hops.Select(h => h.Host));
            var via = request.Proxy.Kind == ProxyKind.None ? string.Empty : $" (via {request.Proxy.Kind} proxy {request.Proxy.Host}:{request.Proxy.Port})";
            return new SshTunnel(clients, forwards, relays, port, $"SSH {route} → {targetHost}:{targetPort}{via}");
        }
        catch (Exception e)
        {
            Close(clients, forwards);
            foreach (var opened in relays)
            {
                await opened.DisposeAsync().ConfigureAwait(false);
            }

            throw e.Rethrow();
        }
    }

    private static Renci.SshNet.ConnectionInfo ConnectionInfo(SshTunnelRequest request, SshHop hop, int index, string host, int port)
    {
        var user = hop.User ?? throw new ConnectionException($"No SSH user is set for {hop.Host}.");
        var secret = request.Secret(hop, index);
        AuthenticationMethod method = hop.Auth switch
        {
            SshAuth.Password => new PasswordAuthenticationMethod(user, secret ?? string.Empty),
            SshAuth.Agent => new PrivateKeyAuthenticationMethod(user, (request.Agent ?? throw new ConnectionException("No SSH agent is running (SSH_AUTH_SOCK is not set).")).KeySources()),
            _ => new PrivateKeyAuthenticationMethod(user, KeyFiles(request, hop, secret)),
        };
        var info = new Renci.SshNet.ConnectionInfo(host, port, user, method);
        info.Timeout = TimeSpan.FromSeconds(Math.Max(1, request.Settings.TimeoutSeconds));
        return info;
    }

    private static IPrivateKeySource[] KeyFiles(SshTunnelRequest request, SshHop hop, string? passphrase)
    {
        string Expand(string path) => path.StartsWith('~') ? request.HomeDirectory + path[1..] : path;
        var candidates = hop.KeyFile is not null
            ? [Expand(hop.KeyFile)]
            : new[] { "id_ed25519", "id_ecdsa", "id_rsa" }.Select(name => Path.Combine(request.HomeDirectory, ".ssh", name)).Where(File.Exists).ToArray();
        if (candidates.Length == 0)
        {
            throw new ConnectionException($"No SSH key file is set for {hop.Host}, and none was found in ~/.ssh.");
        }

        try
        {
            return [.. candidates.Select(path => passphrase is null ? new PrivateKeyFile(path) : new PrivateKeyFile(path, passphrase))];
        }
        catch (Exception e) when (e is SshPassPhraseNullOrEmptyException or SshException or FileNotFoundException or InvalidOperationException)
        {
            throw new ConnectionException($"Cannot read the SSH key {candidates[0]}: {e.Message}", e);
        }
    }

    private static bool CheckHostKey(SshTunnelRequest request, SshHop hop, int index, string fingerprint)
    {
        var shown = "SHA256:" + fingerprint;
        request.HostKeySeen?.Invoke(index, shown);
        return hop.HostKeyFingerprint is null
            ? request.TrustNewHostKey(hop.Host, shown)
            : string.Equals(hop.HostKeyFingerprint, shown, StringComparison.Ordinal);
    }

    private static void Close(List<SshClient> clients, List<ForwardedPortLocal> forwards)
    {
        foreach (var forward in forwards)
        {
            forward.Dispose();
        }

        foreach (var client in Enumerable.Reverse(clients))
        {
            client.Dispose();
        }
    }

    private sealed class SshTunnel(List<SshClient> clients, List<ForwardedPortLocal> forwards, List<ITunnel> relays, int port, string description) : ITunnel
    {
        private bool _disposed;

        public string Host => "127.0.0.1";

        public int Port => port;

        // Forwards only stop together with their clients, so the clients' state is the tunnel's.
        public bool IsAlive => !_disposed && clients.TrueForAll(c => c.IsConnected);

        public string Description => description;

        public async ValueTask DisposeAsync()
        {
            _disposed = true;
            Close(clients, forwards);
            foreach (var relay in relays)
            {
                await relay.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Relays local connections to <paramref name="targetHost"/>:<paramref name="targetPort"/> through a SOCKS5 or HTTP CONNECT proxy.</summary>
    public static ITunnel OpenProxy(ProxySettings proxy, string? password, string targetHost, int targetPort)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        if (proxy.Kind == ProxyKind.None)
        {
            throw new ArgumentException("No proxy is configured.", nameof(proxy));
        }

        return new ProxyRelay(proxy, password, targetHost, targetPort);
    }

    /// <summary>Relays connections to <paramref name="port"/> on every network interface (any free port when 0) to <paramref name="localPort"/> on this machine.</summary>
    internal static ITunnel OpenNetworkRelay(int port, int localPort) => new ProxyRelay(new ProxySettings(), null, "127.0.0.1", localPort, IPAddress.Any, port);

    /// <summary>How many free ports a tunnel command is started on, when the port it was given is taken before it listens.</summary>
    internal const int PortAttempts = 3;

    /// <summary>
    /// Starts a tunnel command and waits until its local port is ready. A free port can be taken by another program in
    /// the moment before the command listens on it: a command that exits early, on a port of DUDE's choosing that is no
    /// longer free, is started again on another one (each command is approved as it runs, so a changed one is asked for).
    /// </summary>
    /// <param name="localPort">A fixed local port (0 or null takes any free port).</param>
    public static async Task<ITunnel> StartCommandAsync(TunnelCommand tunnel, ICommandRunner runner, ConnectionVariables variables, CancellationToken cancellationToken = default, int? localPort = null)
    {
        ArgumentNullException.ThrowIfNull(tunnel);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(variables);
        for (var attempt = 1; ; attempt++)
        {
            var port = localPort is > 0 ? localPort.Value : FreePort();
            variables["localPort"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var command = variables.Expand(tunnel.Command)!;
            var output = new StringBuilder();
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await runner.ApproveAsync(command, cancellationToken).ConfigureAwait(false);
            var process = runner.Start(command, line =>
            {
                lock (output)
                {
                    output.AppendLine(line);
                }

                if (!string.IsNullOrEmpty(tunnel.ReadyText) && line.Contains(tunnel.ReadyText, StringComparison.OrdinalIgnoreCase))
                {
                    ready.TrySetResult();
                }
            });
            try
            {
                if (await WaitUntilReadyAsync(tunnel, process, port, ready.Task, output, cancellationToken).ConfigureAwait(false))
                {
                    return new CommandTunnel(process, port, command);
                }
            }
            catch
            {
                process.Dispose();
                throw;
            }

            var exitCode = process.ExitCode;
            process.Dispose();
            if (localPort is > 0 || attempt == PortAttempts || !PortTaken(port))
            {
                throw new ConnectionException($"The tunnel command exited (code {exitCode}) before it was ready:\n{Tail(output)}");
            }
        }
    }

    /// <summary>True once the command is ready; false when it exited first.</summary>
    private static async Task<bool> WaitUntilReadyAsync(TunnelCommand tunnel, IRunningCommand process, int port, Task ready, StringBuilder output, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(tunnel.StartTimeoutSeconds);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                return false;
            }

            if (ready.IsCompleted || (string.IsNullOrEmpty(tunnel.ReadyText) && await Accepts(port).ConfigureAwait(false)))
            {
                return true;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new ConnectionException($"The tunnel command was not ready within {tunnel.StartTimeoutSeconds} seconds:\n{Tail(output)}");
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Whether something holds <paramref name="port"/> on this machine's loopback address.</summary>
    private static bool PortTaken(int port)
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            probe.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    /// <summary>A TCP port nobody listens on right now.</summary>
    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<bool> Accepts(int port)
    {
        using var probe = new TcpClient();
        try
        {
            await probe.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static string Tail(StringBuilder output)
    {
        lock (output)
        {
            var lines = output.ToString().TrimEnd().Split('\n');
            return string.Join('\n', lines.TakeLast(10));
        }
    }

    private sealed class CommandTunnel(IRunningCommand process, int port, string command) : ITunnel
    {
        public string Host => "127.0.0.1";

        public int Port => port;

        public bool IsAlive => !process.HasExited;

        public string Description => $"Command tunnel on port {port}: {command}";

        public ValueTask DisposeAsync()
        {
            process.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Accepts local connections and opens each one through the proxy (straight to the target when there is none).</summary>
    private sealed class ProxyRelay : ITunnel
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly ProxySettings _proxy;
        private readonly string? _password;
        private readonly string _targetHost;
        private readonly int _targetPort;

        public ProxyRelay(ProxySettings proxy, string? password, string targetHost, int targetPort, IPAddress? address = null, int port = 0)
        {
            _listener = new TcpListener(address ?? IPAddress.Loopback, port);
            _proxy = proxy;
            _password = password;
            _targetHost = targetHost;
            _targetPort = targetPort;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        public string Host => "127.0.0.1";

        public int Port { get; }

        public bool IsAlive => !_stop.IsCancellationRequested;

        public string Description => _proxy.Kind == ProxyKind.None
            ? $"Relay on port {Port} → {_targetHost}:{_targetPort}"
            : $"{_proxy.Kind} proxy {_proxy.Host}:{_proxy.Port} → {_targetHost}:{_targetPort}";

        /// <summary>Why the last relayed connection failed, if it did.</summary>
        public string? LastError { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            _stop.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            // Disposing stops it: the accept below then throws, as the token is cancelled and the listener stopped.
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

        [SuppressMessage("Design", "CA1031", Justification = "A failed relay closes that one connection; the driver reports the error.")]
        private async Task RelayAsync(TcpClient local)
        {
            using (local)
            using (var remote = new TcpClient())
            {
                try
                {
                    var direct = _proxy.Kind == ProxyKind.None;
                    await remote.ConnectAsync(direct ? _targetHost : _proxy.Host, direct ? _targetPort : _proxy.Port, _stop.Token).ConfigureAwait(false);
                    var stream = remote.GetStream();
                    if (_proxy.Kind == ProxyKind.Socks5)
                    {
                        await ProxyHandshake.Socks5Async(stream, _targetHost, _targetPort, _proxy.User, _password, _stop.Token).ConfigureAwait(false);
                    }
                    else if (_proxy.Kind == ProxyKind.Http)
                    {
                        await ProxyHandshake.HttpConnectAsync(stream, _targetHost, _targetPort, _proxy.User, _password, _stop.Token).ConfigureAwait(false);
                    }

                    var a = local.GetStream().CopyToAsync(stream, _stop.Token);
                    var b = stream.CopyToAsync(local.GetStream(), _stop.Token);
                    await Task.WhenAny(a, b).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // The client sees the connection close; the reason is kept for the error message.
                    LastError = e.Message;
                }
            }
        }
    }
}

/// <summary>Client side of the SOCKS5 (RFC 1928/1929) and HTTP CONNECT handshakes.</summary>
public static class ProxyHandshake
{
    public static async Task Socks5Async(Stream stream, string host, int port, string? user, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var withLogin = !string.IsNullOrEmpty(user);
        await stream.WriteAsync(withLogin ? new byte[] { 5, 2, 0, 2 } : [5, 1, 0], cancellationToken).ConfigureAwait(false);
        var choice = new byte[2];
        await stream.ReadExactlyAsync(choice, cancellationToken).ConfigureAwait(false);
        if (choice[0] != 5 || choice[1] == 0xFF)
        {
            throw new ConnectionException("The SOCKS5 proxy accepts none of DUDE's login methods.");
        }

        if (choice[1] == 2)
        {
            var u = Encoding.UTF8.GetBytes(user ?? string.Empty);
            var p = Encoding.UTF8.GetBytes(password ?? string.Empty);
            await stream.WriteAsync((byte[])[1, (byte)u.Length, .. u, (byte)p.Length, .. p], cancellationToken).ConfigureAwait(false);
            var status = new byte[2];
            await stream.ReadExactlyAsync(status, cancellationToken).ConfigureAwait(false);
            if (status[1] != 0)
            {
                throw new ConnectionException("The SOCKS5 proxy rejected the user name or password.");
            }
        }

        var name = Encoding.ASCII.GetBytes(host);
        await stream.WriteAsync((byte[])[5, 1, 0, 3, (byte)name.Length, .. name, (byte)(port >> 8), (byte)port], cancellationToken).ConfigureAwait(false);
        var reply = new byte[4];
        await stream.ReadExactlyAsync(reply, cancellationToken).ConfigureAwait(false);
        if (reply[1] != 0)
        {
            throw new ConnectionException($"The SOCKS5 proxy could not reach {host}:{port} (reply {reply[1]}).");
        }

        // Skip the bound address: IPv4 (4), domain (length-prefixed) or IPv6 (16), plus the port.
        var skip = reply[3] switch
        {
            1 => 4,
            4 => 16,
            _ => await ReadLengthAsync(stream, cancellationToken).ConfigureAwait(false),
        };
        await stream.ReadExactlyAsync(new byte[skip + 2], cancellationToken).ConfigureAwait(false);
    }

    public static async Task HttpConnectAsync(Stream stream, string host, int port, string? user, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var request = new StringBuilder($"CONNECT {host}:{port} HTTP/1.1\r\nHost: {host}:{port}\r\n");
        if (!string.IsNullOrEmpty(user))
        {
            request.Append("Proxy-Authorization: Basic ").Append(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"))).Append("\r\n");
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes(request.Append("\r\n").ToString()), cancellationToken).ConfigureAwait(false);
        var header = new StringBuilder();
        var one = new byte[1];
        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 0)
            {
                throw new ConnectionException("The HTTP proxy closed the connection.");
            }

            header.Append((char)one[0]);
        }

        var status = header.ToString().Split(' ', 3);
        if (status.Length < 2 || status[1] != "200")
        {
            throw new ConnectionException($"The HTTP proxy refused the connection: {header.ToString().Split("\r\n")[0]}");
        }
    }

    private static async Task<int> ReadLengthAsync(Stream stream, CancellationToken cancellationToken)
    {
        var length = new byte[1];
        await stream.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
        return length[0];
    }
}
