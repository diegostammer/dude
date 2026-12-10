using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql.Tests;

/// <summary>
/// The sign-in proxy against a scripted server: the greeting and handshake it rewrites, the rounds of a client plugin,
/// TLS to the server, Unix sockets, and every way a sign-in fails, as MySqlConnector would see it.
/// </summary>
public sealed class MySqlAuthProxyTests
{
    private const uint Protocol41 = 0x0200;
    private const uint SecureConnection = 0x8000;
    private const uint PluginAuth = 0x0008_0000;
    private const uint LengthEncodedAuth = 0x0020_0000;
    private const uint ConnectWithDb = 0x0008;
    private const uint Ssl = 0x0800;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Packets the tests build ---------------------------------------------------------------------

    /// <summary>A protocol-10 greeting with <paramref name="plugin"/> (NUL-terminated unless <paramref name="terminated"/> is false).</summary>
    internal static byte[] Greeting(bool tls, string plugin = "caching_sha2_password", bool terminated = true)
    {
        var capabilities = Protocol41 | SecureConnection | PluginAuth | LengthEncodedAuth | (tls ? Ssl : 0);
        using var output = new MemoryStream();
        output.WriteByte(10);
        output.Write("9.1.0-test\0"u8);
        output.Write(BitConverter.GetBytes(42)); // connection id
        output.Write("abcdefgh"u8); // scramble, first part
        output.WriteByte(0);
        output.Write(BitConverter.GetBytes((ushort)capabilities));
        output.WriteByte(255); // character set
        output.Write(BitConverter.GetBytes((ushort)2)); // status
        output.Write(BitConverter.GetBytes((ushort)(capabilities >> 16)));
        output.WriteByte(21); // scramble length
        output.Write(new byte[10]);
        output.Write("ijklmnopqrst\0"u8); // scramble, second part (13 bytes)
        output.Write(Encoding.ASCII.GetBytes(plugin));
        if (terminated)
        {
            output.WriteByte(0);
        }

        return output.ToArray();
    }

    /// <summary>A client's HandshakeResponse41 with a database and connection attributes.</summary>
    internal static byte[] Response(string user = "dude", uint extra = ConnectWithDb | PluginAuth, byte[]? auth = null, string database = "shop")
    {
        using var output = new MemoryStream();
        output.Write(BitConverter.GetBytes(Protocol41 | SecureConnection | LengthEncodedAuth | extra));
        output.Write(BitConverter.GetBytes(16 * 1024 * 1024));
        output.WriteByte(255);
        output.Write(new byte[23]);
        output.Write(Encoding.UTF8.GetBytes(user + "\0"));
        auth ??= [1, 2, 3];
        output.WriteByte((byte)auth.Length);
        output.Write(auth);
        if ((extra & ConnectWithDb) != 0)
        {
            output.Write(Encoding.UTF8.GetBytes(database + "\0"));
        }

        if ((extra & PluginAuth) != 0)
        {
            output.Write("caching_sha2_password\0"u8);
        }

        output.Write([5, 1, (byte)'k', 2, (byte)'v', (byte)'v']); // attributes
        return output.ToArray();
    }

    private static byte[] Switch(string plugin, byte[] data, bool terminated = true) =>
        [0xFE, .. Encoding.ASCII.GetBytes(plugin), .. terminated ? new byte[] { 0 } : [], .. data];

    private static readonly byte[] Ok = [0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00];

    // ---- A scripted exchange and server ---------------------------------------------------------------

    /// <summary>A client plugin that answers from a script, and records what it saw.</summary>
    private sealed class ScriptedExchange(Func<byte[], byte[]?> answer, string plugin = "dude_test_client") : IMySqlAuthExchange
    {
        public List<string> Seen { get; } = [];

        public bool Disposed { get; private set; }

        public string Plugin => plugin;

        public byte[]? Next(byte[] server)
        {
            Seen.Add(Encoding.UTF8.GetString(server));
            return answer(server);
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class Scope : IDisposable
    {
        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    /// <summary>A server on loopback that runs <paramref name="script"/> on its first connection.</summary>
    private static (int Port, Task Done) Server(Func<Stream, Task> script)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return (port, RunAsync());

        async Task RunAsync()
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                await script(client.GetStream());
            }
            finally
            {
                listener.Stop();
            }
        }
    }

    private static ConnectionSettings Settings(int port, TlsMode tls = TlsMode.Disable, string host = "127.0.0.1") => new()
    {
        DriverId = "mysql",
        Host = host,
        Port = port,
        User = "dude",
        Tls = new TlsSettings { Mode = tls },
    };

    /// <summary>Connects like MySqlConnector: reads the greeting, sends <paramref name="response"/>, returns the greeting and the outcome.</summary>
    private static async Task<(MySqlPacket Greeting, MySqlPacket Outcome, Stream Stream, TcpClient Client)> ClientAsync(int port, byte[]? response = null)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, Ct);
        var stream = client.GetStream();
        var greeting = await MySqlPacket.ReadAsync(stream, Ct);
        await MySqlPacket.WriteAsync(stream, 1, response ?? Response(), Ct);
        var outcome = await MySqlPacket.ReadAsync(stream, Ct);
        return (greeting, outcome, stream, client);
    }

    private static string ErrorText(MySqlPacket packet)
    {
        packet.Header.ShouldBe((byte)0xFF);
        BinaryPrimitives.ReadUInt16LittleEndian(packet.Payload.AsSpan(1)).ShouldBe((ushort)1045);
        Encoding.ASCII.GetString(packet.Payload, 3, 6).ShouldBe("#28000");
        return Encoding.UTF8.GetString(packet.Payload, 9, packet.Payload.Length - 9);
    }

    private static Task<IDisposable?> NoScope(CancellationToken token) => Task.FromResult<IDisposable?>(null);

    // ---- Tests ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Signs_in_over_several_rounds_then_passes_the_bytes_both_ways()
    {
        byte[]? rewritten = null;
        var (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
            var response = await MySqlPacket.ReadAsync(server, Ct);
            response.Sequence.ShouldBe((byte)1);
            rewritten = response.Payload;
            await MySqlPacket.WriteAsync(server, 2, Switch("dude_test_client", "first"u8.ToArray()), Ct);
            (await MySqlPacket.ReadAsync(server, Ct)).ShouldBe(new MySqlPacket(3, "answer-1"u8.ToArray()), new PacketComparer());
            await MySqlPacket.WriteAsync(server, 4, (byte[])[0x01, .. "quiet"u8], Ct); // nothing answers this one
            await MySqlPacket.WriteAsync(server, 5, (byte[])[0x01, .. "second"u8], Ct);
            (await MySqlPacket.ReadAsync(server, Ct)).ShouldBe(new MySqlPacket(6, "answer-2"u8.ToArray()), new PacketComparer());
            await MySqlPacket.WriteAsync(server, 7, Ok, Ct);

            // Then the session: a query and its answer pass through unchanged.
            (await MySqlPacket.ReadAsync(server, Ct)).Payload.ShouldBe([0x03, .. "SELECT 1"u8]);
            await MySqlPacket.WriteAsync(server, 1, "result"u8.ToArray(), Ct);
        });

        var exchange = new ScriptedExchange(data => Encoding.UTF8.GetString(data) switch
        {
            "first" => "answer-1"u8.ToArray(),
            "second" => "answer-2"u8.ToArray(),
            _ => null,
        });
        var scope = new Scope();
        await using (var proxy = MySqlAuthProxy.Start(Settings(port, TlsMode.Prefer), () => exchange, _ => Task.FromResult<IDisposable?>(scope)))
        {
            var (greeting, outcome, stream, client) = await ClientAsync(proxy.Port);
            using (client)
            {
                new MySqlGreeting(greeting.Payload).SupportsTls.ShouldBeFalse();
                outcome.ShouldBe(new MySqlPacket(2, Ok), new PacketComparer());
                await MySqlPacket.WriteAsync(stream, 0, (byte[])[0x03, .. "SELECT 1"u8], Ct);
                (await MySqlPacket.ReadAsync(stream, Ct)).Payload.ShouldBe("result"u8.ToArray());
            }

            await done;
        }

        exchange.Seen.ShouldBe(["first", "quiet", "second"]);
        exchange.Disposed.ShouldBeTrue();
        scope.Disposed.ShouldBe(1);

        // The server got the client's user, database and attributes, no password, and the server's own default plugin.
        var expected = MySqlHandshake.Rewrite(Response(), "caching_sha2_password", tls: false);
        rewritten.ShouldBe(expected);
    }

    private sealed class PacketComparer : IEqualityComparer<MySqlPacket>
    {
        public bool Equals(MySqlPacket x, MySqlPacket y) => x.Sequence == y.Sequence && x.Payload.AsSpan().SequenceEqual(y.Payload);

        public int GetHashCode(MySqlPacket obj) => obj.Sequence;
    }

    [Fact]
    public async Task A_second_switch_starts_a_new_exchange_and_a_refusal_reaches_the_client()
    {
        var (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: true, terminated: false), Ct);
            await MySqlPacket.ReadAsync(server, Ct);
            await MySqlPacket.WriteAsync(server, 2, Switch("dude_test_client", [], terminated: false), Ct);
            await MySqlPacket.WriteAsync(server, 3, Switch("dude_test_client", "again"u8.ToArray()), Ct);
            await MySqlPacket.WriteAsync(server, 4, MySqlPacket.Error("Access denied for user 'dude'"), Ct);
        });

        List<ScriptedExchange> exchanges = [];
        await using var proxy = MySqlAuthProxy.Start(Settings(port, TlsMode.Disable), () =>
        {
            exchanges.Add(new ScriptedExchange(_ => null));
            return exchanges[^1];
        }, NoScope);
        var (greeting, outcome, _, client) = await ClientAsync(proxy.Port);
        client.Dispose();
        await done;
        new MySqlGreeting(greeting.Payload).Plugin.ShouldBe("caching_sha2_password");
        ErrorText(outcome).ShouldBe("Access denied for user 'dude'");
        outcome.Sequence.ShouldBe((byte)2);
        exchanges.Count.ShouldBe(2);
        exchanges.ShouldAllBe(e => e.Disposed);
        exchanges[0].Seen.ShouldBe([string.Empty]);
        exchanges[1].Seen.ShouldBe(["again"]);
    }

    public static TheoryData<string, byte[]> Refusals => new()
    {
        { "signs in with other_client, not dude_test_client", Switch("other_client", []) },
        { "unexpected packet during the sign-in (0x01)", [0x01, 0x02] },
        { "unexpected packet during the sign-in (0x02)", [0x02] },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task What_the_server_asks_for_that_the_exchange_cannot_answer_is_refused(string reason, byte[] packet)
    {
        var (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
            await MySqlPacket.ReadAsync(server, Ct);
            await MySqlPacket.WriteAsync(server, 2, packet, Ct);
        });

        await using var proxy = MySqlAuthProxy.Start(Settings(port), () => new ScriptedExchange(_ => null), NoScope);
        var (_, outcome, _, client) = await ClientAsync(proxy.Port);
        client.Dispose();
        await done;
        ErrorText(outcome).ShouldContain(reason);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 9, 1, 2 })]
    public async Task A_server_that_is_not_mysql_protocol_10_is_refused(byte[] greeting)
    {
        var (port, done) = Server(server => MySqlPacket.WriteAsync(server, 0, greeting, Ct));
        await using var proxy = MySqlAuthProxy.Start(Settings(port), () => new ScriptedExchange(_ => null), NoScope);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, Ct);
        ErrorText(await MySqlPacket.ReadAsync(client.GetStream(), Ct)).ShouldContain("protocol 10");
        await done;
    }

    [Fact]
    public async Task An_exchange_that_gives_up_is_a_refusal_but_closing_the_proxy_is_not()
    {
        // The exchange cancels on its own: the client hears why.
        var (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
            await MySqlPacket.ReadAsync(server, Ct);
            await MySqlPacket.WriteAsync(server, 2, Switch("dude_test_client", []), Ct);
        });
        await using (var proxy = MySqlAuthProxy.Start(Settings(port), () => new ScriptedExchange(_ => throw new OperationCanceledException("gave up")), NoScope))
        {
            var (_, outcome, _, client) = await ClientAsync(proxy.Port);
            client.Dispose();
            ErrorText(outcome).ShouldBe("gave up");
            await done;
        }

        // Closing the proxy while a sign-in waits for the server ends it quietly.
        var waiting = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
            await MySqlPacket.ReadAsync(server, Ct);
            waiting.SetResult();
            await release.Task;
        });
        var closing = MySqlAuthProxy.Start(Settings(port), () => new ScriptedExchange(_ => null), NoScope);
        using var quiet = new TcpClient();
        await quiet.ConnectAsync(IPAddress.Loopback, closing.Port, Ct);
        var stream = quiet.GetStream();
        await MySqlPacket.ReadAsync(stream, Ct);
        await MySqlPacket.WriteAsync(stream, 1, Response(), Ct);
        await waiting.Task;
        await closing.DisposeAsync();
        release.SetResult();
        await done;
        (await stream.ReadAsync(new byte[16], Ct)).ShouldBe(0, "the proxy closed the connection without an error packet");
    }

    /// <summary>A client that sends its handshake response and is gone when the proxy answers.</summary>
    private sealed class GoneClient : Stream
    {
        private readonly MemoryStream _input = new();

        public GoneClient(byte[] response)
        {
            MySqlPacket.WriteAsync(_input, 1, response, CancellationToken.None).GetAwaiter().GetResult();
            _input.Position = 0;
        }

        public int Writes { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _input.Read(buffer, offset, count);

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (++Writes > 1)
            {
                throw new IOException("The client is gone.");
            }
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_client_that_went_away_does_not_hear_the_error()
    {
        var (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
            await MySqlPacket.ReadAsync(server, Ct);
            await MySqlPacket.WriteAsync(server, 2, (byte[])[0x07], Ct); // the error the client is no longer there for
        });

        await using var proxy = MySqlAuthProxy.Start(Settings(port), () => new ScriptedExchange(_ => null), NoScope);
        await using var client = new GoneClient(Response());
        await proxy.ServeAsync(client); // the failed write is taken quietly
        client.Writes.ShouldBe(2);
        await done;
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_a_refusal()
    {
        var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        var port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();
        await using var proxy = MySqlAuthProxy.Start(Settings(port), () => new ScriptedExchange(_ => null), NoScope);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, Ct);
        ErrorText(await MySqlPacket.ReadAsync(client.GetStream(), Ct)).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Unix_sockets_reach_the_server_and_named_pipes_are_refused()
    {
        var folder = Directory.CreateTempSubdirectory("dude-sock").FullName;
        try
        {
            var path = Path.Combine(folder, "mysqld.sock");
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen();
            var serve = Task.Run(async () =>
            {
                using var accepted = await listener.AcceptAsync(Ct);
                await using var server = new NetworkStream(accepted);
                await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
                await MySqlPacket.ReadAsync(server, Ct);
                await MySqlPacket.WriteAsync(server, 2, Ok, Ct);
            }, Ct);

            var socket = Settings(0) with { Transport = Transport.Socket, SocketPath = path, Host = string.Empty };
            await using (var proxy = MySqlAuthProxy.Start(socket, () => new ScriptedExchange(_ => null), NoScope))
            {
                var (_, outcome, _, client) = await ClientAsync(proxy.Port);
                client.Dispose();
                outcome.Payload.ShouldBe(Ok);
            }

            await serve;

            // A socket file that is not there.
            await using (var proxy = MySqlAuthProxy.Start(socket with { SocketPath = Path.Combine(folder, "none.sock") }, () => new ScriptedExchange(_ => null), NoScope))
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, proxy.Port, Ct);
                ErrorText(await MySqlPacket.ReadAsync(client.GetStream(), Ct)).ShouldNotBeEmpty();
            }

            // The default socket, and a named pipe.
            foreach (var (pipe, reason) in new[] { ((string?)null, string.Empty), (@"\\.\pipe\mysql", "named pipe") })
            {
                await using var proxy = MySqlAuthProxy.Start(socket with { SocketPath = pipe }, () => new ScriptedExchange(_ => null), NoScope);
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, proxy.Port, Ct);
                ErrorText(await MySqlPacket.ReadAsync(client.GetStream(), Ct)).ShouldContain(reason);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_data_source_that_requires_tls_refuses_a_server_without_it()
    {
        var (port, done) = Server(async server =>
        {
            await MySqlPacket.WriteAsync(server, 0, Greeting(tls: false), Ct);
            await Task.Delay(500, Ct);
        });
        await using var proxy = MySqlAuthProxy.Start(Settings(port, TlsMode.Require), () => new ScriptedExchange(_ => null), NoScope);
        var (_, outcome, _, client) = await ClientAsync(proxy.Port);
        client.Dispose();
        ErrorText(outcome).ShouldContain("does not support TLS");
        await done;
    }

    /// <summary>A TLS server: greeting with TLS, the SSL request, then TLS with <paramref name="certificate"/> and an OK.</summary>
    private static (int Port, Task Done) TlsServer(X509Certificate2 certificate, Action<byte[]>? sawResponse = null, bool expectFailure = false) => Server(async server =>
    {
        await MySqlPacket.WriteAsync(server, 0, Greeting(tls: true), Ct);
        var request = await MySqlPacket.ReadAsync(server, Ct);
        request.Sequence.ShouldBe((byte)1);
        (BinaryPrimitives.ReadUInt32LittleEndian(request.Payload) & Ssl).ShouldBe(Ssl);
        request.Payload.Length.ShouldBe(32);
        await using var ssl = new SslStream(server);
        if (expectFailure)
        {
            // With TLS 1.3 the server may finish its side before the client refuses the certificate; either way nothing follows.
            await Should.ThrowAsync<Exception>(async () =>
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, Ct);
                await MySqlPacket.ReadAsync(ssl, Ct);
            });
            return;
        }

        await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, Ct);
        var response = await MySqlPacket.ReadAsync(ssl, Ct);
        response.Sequence.ShouldBe((byte)2);
        sawResponse?.Invoke(response.Payload);
        await MySqlPacket.WriteAsync(ssl, 3, Ok, Ct);
    });

    [Fact]
    public async Task The_proxy_speaks_tls_to_the_server_as_the_data_source_asks()
    {
        using var pki = new TestPki();
        var issued = pki.Issue("localhost");
        using var serverCertificate = X509CertificateLoader.LoadPkcs12(issued.Certificate.Export(X509ContentType.Pkcs12), null);
        var client = pki.Issue("dude", client: true);
        File.WriteAllText(Path.Combine(pki.Folder, "client.pem"), client.CertificatePem);
        File.WriteAllText(Path.Combine(pki.Folder, "client.key"), client.KeyPem);

        // Required (no verification), with a client certificate; verify-ca and verify-full with the authority.
        foreach (var tls in new[]
        {
            new TlsSettings { Mode = TlsMode.Require, ClientCertificate = Path.Combine(pki.Folder, "client.pem"), ClientKey = Path.Combine(pki.Folder, "client.key") },
            new TlsSettings { Mode = TlsMode.VerifyCa, RootCertificate = pki.AuthorityFile, MinimumProtocol = "1.2" },
            new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = pki.AuthorityFile },
            new TlsSettings { Mode = TlsMode.Allow },
        })
        {
            byte[]? response = null;
            var (port, done) = TlsServer(serverCertificate, r => response = r);
            await using var proxy = MySqlAuthProxy.Start(Settings(port, host: "localhost") with { Tls = tls }, () => new ScriptedExchange(_ => null), NoScope);
            var (_, outcome, _, connection) = await ClientAsync(proxy.Port);
            connection.Dispose();
            outcome.Payload.ShouldBe(Ok, tls.Mode.ToString());
            await done;
            (BinaryPrimitives.ReadUInt32LittleEndian(response) & Ssl).ShouldBe(Ssl);
        }

        // Verify-full without the authority: the server's certificate is refused and the client hears it.
        var (refusedPort, refused) = TlsServer(serverCertificate, expectFailure: true);
        await using (var proxy = MySqlAuthProxy.Start(Settings(refusedPort, TlsMode.VerifyFull, host: "localhost"), () => new ScriptedExchange(_ => null), NoScope))
        {
            var (_, outcome, _, connection) = await ClientAsync(proxy.Port);
            connection.Dispose();
            ErrorText(outcome).ShouldNotBeEmpty();
        }

        await refused;
    }

    [Fact]
    public void Client_certificates_load_from_pem_encrypted_pem_or_pkcs12()
    {
        using var pki = new TestPki();
        var issued = pki.Issue("dude", client: true);
        var pem = Path.Combine(pki.Folder, "client.pem");
        var key = Path.Combine(pki.Folder, "client.key");
        var encrypted = Path.Combine(pki.Folder, "client-encrypted.key");
        var pfx = Path.Combine(pki.Folder, "client.pfx");
        File.WriteAllText(pem, issued.CertificatePem);
        File.WriteAllText(key, issued.KeyPem);
        File.WriteAllText(encrypted, issued.Certificate.GetRSAPrivateKey()!.ExportEncryptedPkcs8PrivateKeyPem("secret"u8,
            new System.Security.Cryptography.PbeParameters(System.Security.Cryptography.PbeEncryptionAlgorithm.Aes256Cbc, System.Security.Cryptography.HashAlgorithmName.SHA256, 1000)));
        File.WriteAllBytes(pfx, issued.Certificate.Export(X509ContentType.Pkcs12, "pfx-secret"));

        MySqlAuthProxy.ClientCertificate(new TlsSettings()).ShouldBeNull();
        using var fromPem = MySqlAuthProxy.ClientCertificate(new TlsSettings { ClientCertificate = pem, ClientKey = key })!;
        using var fromEncrypted = MySqlAuthProxy.ClientCertificate(new TlsSettings { ClientCertificate = pem, ClientKey = encrypted, ClientKeyPassword = "secret" })!;
        using var fromPfx = MySqlAuthProxy.ClientCertificate(new TlsSettings { ClientCertificate = pfx, ClientKeyPassword = "pfx-secret" })!;
        foreach (var certificate in new[] { fromPem, fromEncrypted, fromPfx })
        {
            certificate.HasPrivateKey.ShouldBeTrue();
            certificate.Thumbprint.ShouldBe(issued.Certificate.Thumbprint);
        }
    }

    [Theory]
    [InlineData("1.3", SslProtocols.Tls13)]
    [InlineData(" 1.2 ", SslProtocols.Tls12 | SslProtocols.Tls13)]
    [InlineData(null, SslProtocols.None)]
    [InlineData("1.1", SslProtocols.None)]
    public void Tls_versions_start_at_the_minimum(string? minimum, SslProtocols expected) => MySqlAuthProxy.Protocols(minimum).ShouldBe(expected);

    [Fact]
    public void The_handshake_keeps_what_the_client_sent_but_the_password()
    {
        // Without a database and a plugin name, and with TLS.
        var plain = Response(extra: 0, auth: []);
        var rewritten = MySqlHandshake.Rewrite(plain, "mysql_native_password", tls: true);
        var capabilities = BinaryPrimitives.ReadUInt32LittleEndian(rewritten);
        (capabilities & Ssl).ShouldBe(Ssl);
        (capabilities & PluginAuth).ShouldBe(PluginAuth);
        Encoding.ASCII.GetString(rewritten).ShouldContain("dude\0\0mysql_native_password\0");
        MySqlHandshake.SslRequest(rewritten).ShouldBe(rewritten[..32]);

        // Authentication data of every length encoding is dropped.
        foreach (var length in new[] { 250, 300, 70_000 })
        {
            var auth = new byte[length];
            var response = Response(auth: [], extra: ConnectWithDb);
            var userEnd = Array.IndexOf(response, (byte)0, 32) + 1;
            byte[] prefix = length < 0xFB ? [(byte)length]
                : length <= ushort.MaxValue ? [0xFC, (byte)length, (byte)(length >> 8)]
                : [0xFD, (byte)length, (byte)(length >> 8), (byte)(length >> 16)];
            byte[] withAuth = [.. response[..userEnd], .. prefix, .. auth, .. response[(userEnd + 1)..]];
            MySqlHandshake.Rewrite(withAuth, "p", tls: false).ShouldBe(MySqlHandshake.Rewrite(response, "p", tls: false));
        }

        byte[] eight = [.. plain[..(Array.IndexOf(plain, (byte)0, 32) + 1)], 0xFE, 1, 0, 0, 0, 0, 0, 0, 0, 0xAA, .. plain[(Array.IndexOf(plain, (byte)0, 32) + 2)..]];
        MySqlHandshake.Rewrite(eight, "p", tls: false).ShouldBe(MySqlHandshake.Rewrite(plain, "p", tls: false));

        // A client without length-encoded authentication data is not one the proxy can rewrite.
        var old = Response();
        BinaryPrimitives.WriteUInt32LittleEndian(old, Protocol41 | SecureConnection);
        Should.Throw<NotSupportedException>(() => MySqlHandshake.Rewrite(old, "p", tls: false));
    }

    [Fact]
    public void Packets_have_a_header_byte_even_when_empty()
    {
        new MySqlPacket(0, []).Header.ShouldBe((byte)0);
        new MySqlPacket(0, [0xFE]).Header.ShouldBe((byte)0xFE);
        var greeting = new MySqlGreeting(Greeting(tls: true));
        greeting.SupportsTls.ShouldBeTrue();
        new MySqlGreeting(greeting.WithoutTls()).SupportsTls.ShouldBeFalse();
    }
}
