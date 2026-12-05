using System.Net;
using System.Net.Sockets;
using Dude.Sdk.Connections;
using MySqlConnector;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Connecting a live server: TLS modes and certificates, Unix sockets, authentication plugins and expired passwords.</summary>
public abstract class ConnectionTests(ServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void RequireTls()
    {
        server.Require();
        if (!server.HasTls)
        {
            Assert.Skip($"{server.Image} has no TLS library the test client accepts (yaSSL, TLS 1.0).");
        }
    }

    private static async Task<string> CipherAsync(MySqlSession session) => (string)(await RowsAsync(session, "SHOW SESSION STATUS LIKE 'Ssl_cipher'"))[0][1]!;

    private ConnectionSettings Local(TlsSettings tls) => server.Settings with { Host = "localhost", Tls = tls };

    [Fact]
    [Feature("CONN-0232")]
    public async Task Tls_modes_encrypt_and_verify_the_server_certificate()
    {
        RequireTls();
        await using (var plain = await server.OpenAsync(server.Settings with { Tls = new TlsSettings { Mode = TlsMode.Disable } }))
        {
            (await CipherAsync(plain)).ShouldBeEmpty();
        }

        Dude.Sdk.Servers.ServerProfile profile;
        await using (var required = await server.OpenAsync(server.Settings with { Tls = new TlsSettings { Mode = TlsMode.Require } }))
        {
            (await CipherAsync(required)).ShouldNotBeEmpty();
            required.Server.Settings["ssl_cipher"].ShouldNotBeEmpty();
            profile = required.Server;
        }

        // The data source's CA file: MySqlConnector checks the chain, verify-full the name too.
        await using (var verified = await server.OpenAsync(Local(new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = server.Pki.AuthorityFile })))
        {
            (await CipherAsync(verified)).ShouldNotBeEmpty();
        }

        await using (var byAddress = await server.OpenAsync(server.Settings with
        {
            Host = "127.0.0.1",
            Tls = new TlsSettings { Mode = TlsMode.VerifyCa, RootCertificate = server.Pki.AuthorityFile },
        }))
        {
            (await CipherAsync(byAddress)).ShouldNotBeEmpty("verify-ca ignores the name");
        }

        // MariaDB 11.4 and later prove an unverified certificate with the password (its fingerprint, signed with the
        // password hash), which MySqlConnector accepts in place of the chain.
        if (profile.Product == "MariaDB" && profile.AtLeast(11, 4))
        {
            return;
        }

        await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(server.Settings with
        {
            Host = "127.0.0.1",
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = server.Pki.AuthorityFile },
        }));
        await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(Local(new TlsSettings { Mode = TlsMode.VerifyFull })), "the system store does not know the test CA");
    }

    [Fact]
    [Feature("CONN-0232")]
    public async Task Trusted_authorities_are_checked_by_dude_itself()
    {
        RequireTls();
        using var other = new TestPki("Other CA");
        var trusted = new TlsSettings { Mode = TlsMode.VerifyFull, UseSystemTrustStore = false, TrustedCertificates = [server.Pki.AuthorityFile], MinimumProtocol = "1.2" };
        await using (var session = await server.OpenAsync(Local(trusted)))
        {
            (await CipherAsync(session)).ShouldNotBeEmpty();
        }

        await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(Local(trusted with { TrustedCertificates = [other.AuthorityFile] })));
        await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(Local(trusted with { TrustedCertificates = [other.AuthorityFile], RootCertificate = other.AuthorityFile })));
    }

    [Fact]
    [Feature("CONN-0232")]
    public async Task Tls_version_and_cipher_list_are_honoured()
    {
        RequireTls();
        var tls13 = server.AtLeast(new Version(8, 0), new Version(10, 4));
        var settings = server.Settings with { Tls = new TlsSettings { Mode = TlsMode.Require, MinimumProtocol = tls13 ? "1.3" : "1.2" } };
        // MySQL 5.7's images (OpenSSL 1.0) offer no ECDHE key exchange, only DHE.
        var tls12Suite = server.IsMariaDb ? "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256" : "TLS_DHE_RSA_WITH_AES_128_GCM_SHA256";
        settings = settings.WithProperty("tls_cipher_list", tls13 ? "TLS_AES_128_GCM_SHA256" : tls12Suite);
        await using var session = await server.OpenAsync(settings);
        (await RowsAsync(session, "SHOW SESSION STATUS LIKE 'Ssl_version'"))[0][1].ShouldBe(tls13 ? "TLSv1.3" : "TLSv1.2");
        (await CipherAsync(session)).ShouldBe(tls13 ? "TLS_AES_128_GCM_SHA256" : server.IsMariaDb ? "ECDHE-RSA-AES128-GCM-SHA256" : "DHE-RSA-AES128-GCM-SHA256");
    }

    [Fact]
    [Feature("CONN-0232")]
    public async Task Client_certificates_authenticate_accounts_that_require_them()
    {
        RequireTls();
        var (certificate, certificatePem, keyPem) = server.Pki.Issue("dude-client", client: true);
        certificate.Dispose();
        var certificateFile = Path.Combine(server.Pki.Folder, "client.crt");
        var keyFile = Path.Combine(server.Pki.Folder, "client.key");
        await File.WriteAllTextAsync(certificateFile, certificatePem, Ct);
        await File.WriteAllTextAsync(keyFile, keyPem, Ct);
        await using var root = await server.OpenAsync();
        await RunAsync(root, "DROP USER 'x509_user'@'%'");
        await OkAsync(root, "CREATE USER 'x509_user'@'%' IDENTIFIED BY 'cert-pass-1' REQUIRE X509");
        try
        {
            var settings = server.Settings with { User = "x509_user", Password = "cert-pass-1", Database = null, Tls = new TlsSettings { Mode = TlsMode.Require } };
            await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(settings));
            await using var session = await server.OpenAsync(settings with { Tls = settings.Tls with { ClientCertificate = certificateFile, ClientKey = keyFile } });
            (await CipherAsync(session)).ShouldNotBeEmpty();
        }
        finally
        {
            await RunAsync(root, "DROP USER 'x509_user'@'%'");
        }
    }

    [Fact]
    [Feature("CONN-0242")]
    public async Task Caching_sha2_password_works_with_tls_or_the_servers_rsa_key()
    {
        server.Require();
        if (server.IsMariaDb || !server.AtLeast(new Version(8, 0), null))
        {
            Assert.Skip("caching_sha2_password is MySQL 8's plugin.");
        }

        await using var root = await server.OpenAsync();
        await RunAsync(root, "DROP USER 'sha_user'@'%'");
        await OkAsync(root, "CREATE USER 'sha_user'@'%' IDENTIFIED WITH caching_sha2_password BY 'sha-pass-1'");
        try
        {
            var plain = server.Settings with { User = "sha_user", Password = "sha-pass-1", Database = null, Tls = new TlsSettings { Mode = TlsMode.Disable } };

            // FLUSH PRIVILEGES empties the server's cache of verified passwords, so each login below needs the full exchange
            // (on loopback MySqlConnector fetches the key by itself; elsewhere a key or retrieval is required).
            await OkAsync(root, "FLUSH PRIVILEGES");
            // The server's public key from a file encrypts the password without TLS.
            var key = (string)(await RowsAsync(root, "SHOW STATUS LIKE 'Caching_sha2_password_rsa_public_key'"))[0][1]!;
            var keyFile = Path.Combine(server.Pki.Folder, "server-rsa.pem");
            await File.WriteAllTextAsync(keyFile, key, Ct);
            await using (var withKey = await server.OpenAsync(plain.WithProperty("server_rsa_public_key_file", keyFile)))
            {
                (await RowsAsync(withKey, "SELECT CURRENT_USER()"))[0][0].ShouldBe("sha_user@%");
            }

            await OkAsync(root, "FLUSH PRIVILEGES");
            await using (var retrieved = await server.OpenAsync(plain.WithProperty("allow_public_key_retrieval", "true")))
            {
                retrieved.IsOpen.ShouldBeTrue();
            }

            await using var secure = await server.OpenAsync(plain with { Tls = new TlsSettings { Mode = TlsMode.Require } });
            secure.IsOpen.ShouldBeTrue();
        }
        finally
        {
            await RunAsync(root, "DROP USER 'sha_user'@'%'");
        }
    }

    [Fact]
    [Feature("CONN-0154")]
    public async Task An_expired_password_is_reported_and_can_be_replaced_while_connecting()
    {
        await using var root = await server.OpenAsync();
        if (!root.Server.Supports("password-expiry"))
        {
            Assert.Skip($"{root.Server.DisplayName} cannot expire passwords.");
        }

        await RunAsync(root, "DROP USER 'old_user'@'%'");
        await OkAsync(root, "CREATE USER 'old_user'@'%' IDENTIFIED BY 'old-pass-1'");
        await OkAsync(root, "ALTER USER 'old_user'@'%' PASSWORD EXPIRE");
        try
        {
            var settings = server.Settings with { User = "old_user", Password = "old-pass-1", Database = null };
            var expired = await Should.ThrowAsync<PasswordExpiredException>(() => server.OpenAsync(settings));
            expired.Message.ShouldContain("old_user");
            if (root.Server.Settings.GetValueOrDefault("disconnect_on_expired_password") == "ON")
            {
                // MySQL closes the session at login; a replacement cannot be set by this client.
                (await Should.ThrowAsync<PasswordExpiredException>(() => server.OpenAsync(settings with { NewPassword = "new-pass-1" }))).Message.ShouldContain("administrator");
                return;
            }

            await using (var changed = await server.OpenAsync(settings with { NewPassword = "new-pass-1" }))
            {
                (await RowsAsync(changed, "SELECT 1"))[0][0].ShouldNotBeNull("the session works after the change");
            }

            await using var again = await server.OpenAsync(settings with { Password = "new-pass-1" });
            again.IsOpen.ShouldBeTrue();
            await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(settings));
        }
        finally
        {
            await RunAsync(root, "DROP USER 'old_user'@'%'");
        }
    }

    [Fact]
    [Feature("CONN-0094")]
    public async Task Connects_through_a_unix_socket()
    {
        server.Require();
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            Assert.Skip("Unix sockets are tested on Linux and macOS.");
        }

        // The server's own socket is inside the container: a local socket forwards to its TCP port, so the client side is a real Unix socket.
        var path = Path.Combine(server.Pki.Folder, "my.sock");
        using var forwarder = new SocketForwarder(path, server.Port);
        await using var session = await server.OpenAsync(server.Settings with { Transport = Transport.Socket, SocketPath = path });
        (await RowsAsync(session, "SELECT DATABASE()"))[0][0].ShouldBe("shop");
        forwarder.Accepted.ShouldBe(1);
        await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(server.Settings with { Transport = Transport.Socket, SocketPath = path + ".missing" }));
    }

    /// <summary>Accepts Unix socket connections and copies their bytes to and from a local TCP port.</summary>
    private sealed class SocketForwarder : IDisposable
    {
        private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _path;
        private int _accepted;

        public SocketForwarder(string path, int port)
        {
            _path = path;
            _listener.Bind(new UnixDomainSocketEndPoint(path));
            _listener.Listen(4);
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    Socket client;
                    try
                    {
                        client = await _listener.AcceptAsync(_stop.Token);
                    }
                    catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                    {
                        return;
                    }

                    Interlocked.Increment(ref _accepted);
                    var upstream = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    await upstream.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port));
                    _ = PumpAsync(client, upstream);
                    _ = PumpAsync(upstream, client);
                }
            });
        }

        public int Accepted => _accepted;

        private async Task PumpAsync(Socket from, Socket to)
        {
            var buffer = new byte[16384];
            try
            {
                int read;
                while ((read = await from.ReceiveAsync(buffer, _stop.Token)) > 0)
                {
                    await to.SendAsync(buffer.AsMemory(0, read), _stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
            finally
            {
                to.Dispose();
                from.Dispose();
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Dispose();
            _stop.Dispose();
            File.Delete(_path);
        }
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlConnectionTests(MySqlFixture server) : ConnectionTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbConnectionTests(MariaDbFixture server) : ConnectionTests(server);
