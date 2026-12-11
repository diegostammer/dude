using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Dude.Testing;

/// <summary>
/// A TCP relay between a client and a database server that a test can break, as a network failure would: every
/// connection at once (<see cref="Cut"/>), or a connection when its client sends a chosen text (<see cref="CutOnText"/>).
/// The client connects to 127.0.0.1:<see cref="Port"/>.
/// </summary>
public sealed class TcpRelay : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _host;
    private readonly int _port;
    private readonly List<Socket> _sockets = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accepting;

    public TcpRelay(string host, int port)
    {
        (_host, _port) = (host, port);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>When set, a connection is cut (instead of passing the data on) once its client sends these bytes.</summary>
    public byte[]? CutOnBytes { get; set; }

    /// <summary>When set, new connections are closed at once (with <see cref="Cut"/>, the server looks gone).</summary>
    public bool Refusing { get; set; }

    /// <summary>Cuts a connection when its client sends <paramref name="text"/>, as UTF-16 (SQL Server's TDS) or UTF-8 (PostgreSQL).</summary>
    public void CutOnText(string text, bool utf16) => CutOnBytes = (utf16 ? Encoding.Unicode : Encoding.UTF8).GetBytes(text);

    /// <summary>Closes every relayed connection: the client sees its connection drop.</summary>
    public void Cut()
    {
        lock (_sockets)
        {
            foreach (var socket in _sockets)
            {
                socket.Close();
            }

            _sockets.Clear();
        }
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptSocketAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            if (Refusing)
            {
                client.Close();
                continue;
            }

            var server = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await server.ConnectAsync(_host, _port, _stop.Token);
            lock (_sockets)
            {
                _sockets.Add(client);
                _sockets.Add(server);
            }

            _ = PumpAsync(client, server, watch: true);
            _ = PumpAsync(server, client, watch: false);
        }
    }

    private async Task PumpAsync(Socket from, Socket to, bool watch)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var count = await from.ReceiveAsync(buffer, SocketFlags.None, _stop.Token);
                if (count == 0 || (watch && CutOnBytes is { } bytes && buffer.AsSpan(0, count).IndexOf(bytes) >= 0))
                {
                    break;
                }

                await to.SendAsync(buffer.AsMemory(0, count), SocketFlags.None, _stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }

        from.Close();
        to.Close();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        Cut();
        _stop.Dispose();
    }
}
