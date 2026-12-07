using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>One packet of the MySQL client/server protocol: its sequence number and payload.</summary>
internal readonly record struct MySqlPacket(byte Sequence, byte[] Payload)
{
    public byte Header => Payload.Length == 0 ? (byte)0 : Payload[0];

    /// <summary>Reads one packet; an end of stream before it is complete throws <see cref="EndOfStreamException"/>.</summary>
    public static async Task<MySqlPacket> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var payload = new byte[header[0] | (header[1] << 8) | (header[2] << 16)];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return new MySqlPacket(header[3], payload);
    }

    public static async Task WriteAsync(Stream stream, byte sequence, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        var packet = new byte[payload.Length + 4];
        packet[0] = (byte)payload.Length;
        packet[1] = (byte)(payload.Length >> 8);
        packet[2] = (byte)(payload.Length >> 16);
        packet[3] = sequence;
        payload.Span.CopyTo(packet.AsSpan(4));
        await stream.WriteAsync(packet, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An error packet (as a server sends it) with SQL state 28000, which clients show as the message.</summary>
    public static byte[] Error(string message)
    {
        var text = Encoding.UTF8.GetBytes(message);
        var payload = new byte[9 + text.Length];
        payload[0] = 0xFF;
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(1), 1045); // ER_ACCESS_DENIED_ERROR
        "#28000"u8.CopyTo(payload.AsSpan(3));
        text.CopyTo(payload.AsSpan(9));
        return payload;
    }
}

/// <summary>The server's greeting (protocol 10): what the proxy reads from it and the copy it hands to the client.</summary>
internal sealed class MySqlGreeting
{
    private const uint ClientSsl = 0x0800;

    private readonly byte[] _payload;
    private readonly int _lowFlags;

    public MySqlGreeting(byte[] payload)
    {
        _payload = payload;
        if (payload.Length == 0 || payload[0] != 10)
        {
            throw new InvalidDataException("The server's greeting is not MySQL protocol 10.");
        }

        var end = Array.IndexOf(payload, (byte)0, 1); // server version
        _lowFlags = end + 1 + 4 + 8 + 1; // connection id, scramble part 1, filler
        Capabilities = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(_lowFlags))
            | ((uint)BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(_lowFlags + 2 + 1 + 2)) << 16);
        var scrambleLength = payload[_lowFlags + 2 + 1 + 2 + 2];
        var plugin = _lowFlags + 2 + 1 + 2 + 2 + 1 + 10 + Math.Max(13, scrambleLength - 8);
        var pluginEnd = Array.IndexOf(payload, (byte)0, plugin);
        Plugin = Encoding.ASCII.GetString(payload, plugin, (pluginEnd < 0 ? payload.Length : pluginEnd) - plugin);
    }

    public uint Capabilities { get; }

    /// <summary>The server's default authentication plugin.</summary>
    public string Plugin { get; }

    public bool SupportsTls => (Capabilities & ClientSsl) != 0;

    /// <summary>The greeting for the client on this computer: TLS is the proxy's business, so the client is told there is none.</summary>
    public byte[] WithoutTls()
    {
        var copy = (byte[])_payload.Clone();
        copy[_lowFlags + 1] &= unchecked((byte)~(ClientSsl >> 8));
        return copy;
    }
}

/// <summary>The client's handshake response (HandshakeResponse41), rewritten for the server by the proxy.</summary>
internal static class MySqlHandshake
{
    public const uint ClientSsl = 0x0800;
    private const uint ConnectWithDb = 0x0008;
    private const uint PluginAuth = 0x0008_0000;
    private const uint LengthEncodedAuth = 0x0020_0000;

    /// <summary>The fixed part: capabilities, packet size, character set and filler.</summary>
    private const int Fixed = 32;

    /// <summary>
    /// The response with no authentication data and <paramref name="plugin"/> as the client's plugin (the server then
    /// switches to the account's own plugin), TLS announced when <paramref name="tls"/>; everything else as the client sent it.
    /// </summary>
    public static byte[] Rewrite(byte[] response, string plugin, bool tls)
    {
        var capabilities = BinaryPrimitives.ReadUInt32LittleEndian(response);
        if ((capabilities & LengthEncodedAuth) == 0)
        {
            throw new NotSupportedException("The client's handshake response has no length-encoded authentication data.");
        }

        var userEnd = Array.IndexOf(response, (byte)0, Fixed) + 1;
        var (authLength, size) = LengthEncoded(response, userEnd);
        var position = userEnd + size + (int)authLength;
        var database = Array.Empty<byte>();
        if ((capabilities & ConnectWithDb) != 0)
        {
            var end = Array.IndexOf(response, (byte)0, position) + 1;
            database = response[position..end];
            position = end;
        }

        if ((capabilities & PluginAuth) != 0)
        {
            position = Array.IndexOf(response, (byte)0, position) + 1;
        }

        using var output = new MemoryStream();
        var head = response[..userEnd];
        BinaryPrimitives.WriteUInt32LittleEndian(head, (tls ? capabilities | ClientSsl : capabilities & ~ClientSsl) | PluginAuth);
        output.Write(head);
        output.WriteByte(0); // no authentication data
        output.Write(database);
        output.Write(Encoding.ASCII.GetBytes(plugin));
        output.WriteByte(0);
        output.Write(response.AsSpan(position));
        return output.ToArray();
    }

    /// <summary>The SSL request: the fixed part of the rewritten response, sent before TLS starts.</summary>
    public static byte[] SslRequest(byte[] rewritten) => rewritten[..Fixed];

    private static (ulong Value, int Size) LengthEncoded(byte[] data, int at) => data[at] switch
    {
        < 0xFB => (data[at], 1),
        0xFC => (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 1)), 3),
        0xFD => (data[at + 1] | ((ulong)data[at + 2] << 8) | ((ulong)data[at + 3] << 16), 4),
        _ => (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at + 1)), 9),
    };
}

/// <summary>One sign-in exchange of a client authentication plugin: it answers what the server sends, round after round.</summary>
internal interface IMySqlAuthExchange : IDisposable
{
    /// <summary>The client plugin's name, as the server asks for it.</summary>
    string Plugin { get; }

    /// <summary>The answer to the server's data (the first time, the data of its switch request); null sends nothing.</summary>
    byte[]? Next(byte[] server);
}

/// <summary>
/// A proxy on this computer's loopback address for the sign-in methods MySqlConnector cannot answer (exchanges of
/// several rounds: LDAP SASL, MySQL's Kerberos plugin). MySqlConnector connects to it without TLS; the proxy connects to
/// the server, with TLS as the data source asks, signs in with DUDE's own client plugin, hands the server's OK to
/// MySqlConnector and then passes the bytes both ways. Each connection signs in again (a cancel opens its own).
/// </summary>
internal sealed class MySqlAuthProxy : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly ConnectionSettings _settings;
    private readonly Func<IMySqlAuthExchange> _exchange;
    private readonly Func<CancellationToken, Task<IDisposable?>> _prepare;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private readonly Task _accepting;

    private MySqlAuthProxy(ConnectionSettings settings, Func<IMySqlAuthExchange> exchange, Func<CancellationToken, Task<IDisposable?>> prepare)
    {
        _settings = settings;
        _exchange = exchange;
        _prepare = prepare;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    /// <summary>The local port MySqlConnector connects to.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>
    /// Starts a proxy for <paramref name="settings"/>; <paramref name="prepare"/> runs around each sign-in (the Kerberos
    /// environment) and may return a scope to dispose after it.
    /// </summary>
    public static MySqlAuthProxy Start(ConnectionSettings settings, Func<IMySqlAuthExchange> exchange, Func<CancellationToken, Task<IDisposable?>> prepare) =>
        new(settings, exchange, prepare);

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                lock (_connections)
                {
                    _connections.Add(ServeAsync(client));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            await ServeAsync(client.GetStream()).ConfigureAwait(false);
        }
    }

    /// <summary>Serves one client connection: the greeting, the sign-in, then the session's bytes.</summary>
    internal async Task ServeAsync(Stream toClient)
    {
        var token = _stop.Token;
        byte clientSequence = 0;
        Stream? server = null;
        string? refusal = null;
        try
        {
            server = await ConnectAsync(token).ConfigureAwait(false);
            var greeting = new MySqlGreeting((await MySqlPacket.ReadAsync(server, token).ConfigureAwait(false)).Payload);
            await MySqlPacket.WriteAsync(toClient, 0, greeting.WithoutTls(), token).ConfigureAwait(false);
            var response = await MySqlPacket.ReadAsync(toClient, token).ConfigureAwait(false);
            clientSequence = (byte)(response.Sequence + 1);
            var tls = UseTls(greeting);
            var rewritten = MySqlHandshake.Rewrite(response.Payload, greeting.Plugin, tls);
            byte sequence = 1;
            if (tls)
            {
                await MySqlPacket.WriteAsync(server, sequence++, MySqlHandshake.SslRequest(rewritten), token).ConfigureAwait(false);
                server = await TlsAsync(server, token).ConfigureAwait(false);
            }

            await MySqlPacket.WriteAsync(server, sequence, rewritten, token).ConfigureAwait(false);
            var outcome = await SignInAsync(server, token).ConfigureAwait(false);
            await MySqlPacket.WriteAsync(toClient, clientSequence, outcome.Payload, token).ConfigureAwait(false);
            if (outcome.Header == 0x00)
            {
                await PumpAsync(toClient, server, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The proxy closes.
        }
        catch (Exception e)
        {
            refusal = e.Message;
        }
        finally
        {
            server?.Dispose();
        }

        if (refusal is not null)
        {
            // The client shows the reason as the server's refusal.
            await TryAsync(() => MySqlPacket.WriteAsync(toClient, clientSequence, MySqlPacket.Error(refusal), CancellationToken.None)).ConfigureAwait(false);
        }
    }

    private static async Task TryAsync(Func<Task> write)
    {
        try
        {
            await write().ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The client went away first.
        }
    }

    /// <summary>
    /// Answers the server until it accepts (OK) or refuses (an error) the sign-in, with DUDE's client plugin for the
    /// account; the last packet is returned for the client.
    /// </summary>
    private async Task<MySqlPacket> SignInAsync(Stream server, CancellationToken token)
    {
        var scope = await _prepare(token).ConfigureAwait(false);
        IMySqlAuthExchange? exchange = null;
        try
        {
            while (true)
            {
                var packet = await MySqlPacket.ReadAsync(server, token).ConfigureAwait(false);
                if (packet.Header is 0x00 or 0xFF)
                {
                    return packet;
                }

                byte[]? answer;
                if (packet.Header == 0xFE)
                {
                    var nameEnd = Array.IndexOf(packet.Payload, (byte)0, 1);
                    var name = Encoding.ASCII.GetString(packet.Payload, 1, (nameEnd < 0 ? packet.Payload.Length : nameEnd) - 1);
                    exchange?.Dispose();
                    exchange = _exchange();
                    if (name != exchange.Plugin)
                    {
                        throw new AuthenticationException(
                            $"The account {_settings.User} signs in with {name}, not {exchange.Plugin}: choose the authentication that matches the account.");
                    }

                    answer = exchange.Next(nameEnd < 0 ? [] : packet.Payload[(nameEnd + 1)..]);
                }
                else if (packet.Header == 0x01 && exchange is not null)
                {
                    answer = exchange.Next(packet.Payload[1..]);
                }
                else
                {
                    throw new InvalidDataException($"The server sent an unexpected packet during the sign-in (0x{packet.Header:X2}).");
                }

                if (answer is not null)
                {
                    await MySqlPacket.WriteAsync(server, (byte)(packet.Sequence + 1), answer, token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            exchange?.Dispose();
            scope?.Dispose();
        }
    }

    /// <summary>TLS when the data source asks for it: "prefer" and "allow" only when the server offers it.</summary>
    private bool UseTls(MySqlGreeting greeting) => _settings.Tls.Mode switch
    {
        TlsMode.Disable => false,
        TlsMode.Allow or TlsMode.Prefer => greeting.SupportsTls,
        _ => greeting.SupportsTls ? true : throw new AuthenticationException("The server does not support TLS, which the data source requires."),
    };

    private async Task<Stream> TlsAsync(Stream server, CancellationToken token)
    {
        var tls = _settings.Tls;
        var roots = MySqlTls.Roots(tls);
        var ssl = new SslStream(server, leaveInnerStreamOpen: false);
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = _settings.Host,
            EnabledSslProtocols = Protocols(tls.MinimumProtocol),
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                tls.Mode is not (TlsMode.VerifyCa or TlsMode.VerifyFull) || MySqlTls.Verify(certificate, errors, tls, roots),
        };
        if (ClientCertificate(tls) is { } certificate)
        {
            options.ClientCertificates = [certificate];
        }

        try
        {
            await ssl.AuthenticateAsClientAsync(options, token).ConfigureAwait(false);
        }
        catch
        {
            ssl.Dispose();
            throw;
        }

        return ssl;
    }

    /// <summary>TLS versions from a minimum version ("1.2", "1.3"); none lets the operating system choose.</summary>
    internal static SslProtocols Protocols(string? minimum) => minimum?.Trim() switch
    {
        "1.3" => SslProtocols.Tls13,
        "1.2" => SslProtocols.Tls12 | SslProtocols.Tls13,
        _ => SslProtocols.None,
    };

    /// <summary>The client certificate: PEM with its key file (encrypted when a password is set), or PKCS#12.</summary>
    internal static X509Certificate2? ClientCertificate(TlsSettings tls) =>
        tls.ClientCertificate is not { Length: > 0 } file ? null
        : tls.ClientKey is not { Length: > 0 } key ? X509CertificateLoader.LoadPkcs12FromFile(file, tls.ClientKeyPassword)
        : tls.ClientKeyPassword is { Length: > 0 } password ? X509Certificate2.CreateFromEncryptedPemFile(file, password, key)
        : X509Certificate2.CreateFromPemFile(file, key);

    private async Task<Stream> ConnectAsync(CancellationToken token)
    {
        if (_settings.Transport == Transport.Socket)
        {
            var path = _settings.SocketPath ?? MySqlUrl.DefaultSocket;
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                throw new NotSupportedException("LDAP SASL and Kerberos sign-in go over TCP or a Unix socket, not a named pipe.");
            }

            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), token).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            return new NetworkStream(socket, ownsSocket: true);
        }

        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(_settings.Host, _settings.PortOr(MySqlUrl.DefaultPort), token).ConfigureAwait(false);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }

        return new NetworkStream(tcp.Client, ownsSocket: true);
    }

    private static async Task PumpAsync(Stream client, Stream server, CancellationToken token)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            await Task.WhenAny(client.CopyToAsync(server, done.Token), server.CopyToAsync(client, done.Token)).ConfigureAwait(false);
        }
        finally
        {
            done.Cancel();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _accepting.ConfigureAwait(false);
        _listener.Stop();
        Task[] connections;
        lock (_connections)
        {
            connections = [.. _connections];
        }

        await Task.WhenAll(connections).ConfigureAwait(false);
        _stop.Dispose();
    }
}
