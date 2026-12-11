using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Dude.Testing;

/// <summary>
/// A small proxy for tests: SOCKS5 (CONNECT, no login), or HTTP (CONNECT and plain requests in absolute form), which
/// asks for Basic credentials when it has some. Clients connect to 127.0.0.1:<see cref="Port"/>.
/// </summary>
public sealed class MiniProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly bool _socks;
    private readonly string? _credentials;
    private int _uses;

    /// <param name="socks">SOCKS5 (true) or HTTP (false).</param>
    /// <param name="credentials">"user:password" an HTTP proxy asks for, or null.</param>
    public MiniProxy(bool socks, string? credentials = null)
    {
        _socks = socks;
        _credentials = credentials is null ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));
        _listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>How many connections went through to a target.</summary>
    public int Uses => _uses;

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                if (_socks)
                {
                    await SocksAsync(stream);
                }
                else
                {
                    await HttpAsync(stream);
                }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or EndOfStreamException or ObjectDisposedException)
            {
            }
        }
    }

    private async Task SocksAsync(NetworkStream stream)
    {
        var head = new byte[2];
        await stream.ReadExactlyAsync(head, _stop.Token);
        await stream.ReadExactlyAsync(new byte[head[1]], _stop.Token);
        await stream.WriteAsync(new byte[] { 5, 0 }, _stop.Token);
        var request = new byte[4];
        await stream.ReadExactlyAsync(request, _stop.Token);
        string host;
        switch (request[3])
        {
            case 1:
                var v4 = new byte[4];
                await stream.ReadExactlyAsync(v4, _stop.Token);
                host = new IPAddress(v4).ToString();
                break;
            case 4:
                var v6 = new byte[16];
                await stream.ReadExactlyAsync(v6, _stop.Token);
                host = new IPAddress(v6).ToString();
                break;
            default:
                var length = new byte[1];
                await stream.ReadExactlyAsync(length, _stop.Token);
                var name = new byte[length[0]];
                await stream.ReadExactlyAsync(name, _stop.Token);
                host = Encoding.ASCII.GetString(name);
                break;
        }

        var port = new byte[2];
        await stream.ReadExactlyAsync(port, _stop.Token);
        using var remote = new TcpClient();
        await remote.ConnectAsync(host, (port[0] << 8) | port[1], _stop.Token);
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, _stop.Token);
        Interlocked.Increment(ref _uses);
        await PipeAsync(stream, remote.GetStream());
    }

    private async Task HttpAsync(NetworkStream stream)
    {
        var head = await ReadHeadAsync(stream);
        if (head is null)
        {
            return;
        }

        var lines = head.Split("\r\n");
        var request = lines[0].Split(' ');
        if (_credentials is not null && !lines.Contains($"Proxy-Authorization: Basic {_credentials}", StringComparer.OrdinalIgnoreCase))
        {
            // The request's body is read past, then the client asks again on the same connection.
            var length = lines.FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) is { } header
                ? int.Parse(header[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture)
                : 0;
            await stream.ReadExactlyAsync(new byte[length], _stop.Token);
            await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"dude\"\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), _stop.Token);
            await HttpAsync(stream);
            return;
        }

        using var remote = new TcpClient();
        if (request[0] == "CONNECT")
        {
            var target = request[1].Split(':');
            await remote.ConnectAsync(target[0], int.Parse(target[1], System.Globalization.CultureInfo.InvariantCulture), _stop.Token);
            await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), _stop.Token);
        }
        else
        {
            // A plain request names the whole URL: it goes to that server with the path only.
            var url = new Uri(request[1]);
            await remote.ConnectAsync(url.Host, url.Port, _stop.Token);
            var forwarded = new StringBuilder($"{request[0]} {url.PathAndQuery} {request[2]}\r\n");
            foreach (var line in lines.Skip(1).Where(l => !l.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)))
            {
                forwarded.Append(line).Append("\r\n");
            }

            await remote.GetStream().WriteAsync(Encoding.ASCII.GetBytes(forwarded.Append("\r\n").ToString()), _stop.Token);
        }

        Interlocked.Increment(ref _uses);
        await PipeAsync(stream, remote.GetStream());
    }

    /// <summary>The request line and headers (without the blank line), or null at the end of the stream.</summary>
    private async Task<string?> ReadHeadAsync(NetworkStream stream)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(one, _stop.Token) == 0)
            {
                return null;
            }

            head.Append((char)one[0]);
        }

        return head.ToString()[..^4];
    }

    private async Task PipeAsync(NetworkStream a, NetworkStream b)
    {
        await Task.WhenAny(a.CopyToAsync(b, _stop.Token), b.CopyToAsync(a, _stop.Token));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        _stop.Dispose();
    }
}
