using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Networks;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using Testcontainers.PostgreSql;

namespace Dude.Integration.Tests;

/// <summary>
/// DUDE's HTTP tunnel script on a real web server (php:8-apache) on a private network with PostgreSQL ("db", not
/// published): the script allows db:5432 and nowhere:5432 (a host that does not exist).
/// </summary>
public sealed class HttpTunnelFixture : IAsyncLifetime
{
    public const string Token = "dude-integration-token-0123456789";
    public const string DbPassword = "dude-test";

    private readonly string _id = Guid.NewGuid().ToString("N")[..10];
    private INetwork _network = null!;

    public PostgreSqlContainer Db { get; private set; } = null!;

    public PhpTunnelServer Php { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        _network = new NetworkBuilder().WithName($"dude-test-net-{_id}").Build();
        await _network.CreateAsync();
        Db = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-tdb-{_id}")
            .WithNetwork(_network).WithNetworkAliases("db")
            .WithDatabase("shop").WithUsername("dude").WithPassword(DbPassword)
            .Build();
        var script = HttpTunnels.Script(Token, [HttpTunnels.Allowed("db", 5432), HttpTunnels.Allowed("nowhere", 5432)]);
        await Task.WhenAll(Db.StartAsync(), Task.Run(async () => Php = await PhpTunnelServer.StartAsync(script, _network)));
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(Db.DisposeAsync().AsTask(), Php.DisposeAsync().AsTask());
        await _network.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class HttpTunnelCollection : ICollectionFixture<HttpTunnelFixture>
{
    public const string Name = "http-tunnel";
}

[Collection(HttpTunnelCollection.Name)]
public sealed class HttpTunnelTests(HttpTunnelFixture net)
{
    private readonly SessionSecretStore _secrets = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConnectionManager Manager(Func<string, ProxyChoice?>? defaultProxy = null)
    {
        var platform = new HostPlatform();
        var runner = new ShellCommandRunner(platform);
        return new ConnectionManager(
            new DriverRegistry().Register(PostgresDriver.Instance),
            new CredentialResolver(_secrets, new SessionSecretStore(), platform, runner),
            runner, platform, _secrets)
        {
            DefaultProxy = defaultProxy ?? (_ => null),
        };
    }

    /// <summary>A data source of "db:5432" (only the web server reaches it) through the script at <paramref name="url"/>.</summary>
    private DataSource Tunnelled(string? url = null, string? token = HttpTunnelFixture.Token, bool base64 = false, string? user = null, string? password = null)
    {
        var source = new DataSource
        {
            Name = "tunnelled",
            Host = "db",
            Port = 5432,
            Database = "shop",
            User = "dude",
            Tls = new TlsSettings { Mode = TlsMode.Disable },
            HttpTunnel = new HttpTunnelSettings { Enabled = true, Url = url ?? net.Php.Url, Base64 = base64, User = user },
        };
        _secrets.Set(source.SecretKey, HttpTunnelFixture.DbPassword);
        Store(ConnectionManager.HttpTunnelTokenKey(source), token);
        Store(ConnectionManager.HttpTunnelPasswordKey(source), password);
        return source;
    }

    private void Store(string key, string? value)
    {
        if (value is null)
        {
            _secrets.Delete(key);
        }
        else
        {
            _secrets.Set(key, value);
        }
    }

    private static async Task<List<object?[]>> RowsAsync(Connection connection, string sql)
    {
        var rows = new List<object?[]>();
        await foreach (var e in connection.Session.ExecuteAsync(sql, null, Ct))
        {
            switch (e)
            {
                case RowsChunk chunk:
                    rows.AddRange(chunk.Rows);
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return rows;
    }

    private static async Task<object?> ScalarAsync(Connection connection, string sql) => (await RowsAsync(connection, sql))[0][0];

    private async Task<string> FailureAsync(DataSource source, ConnectionManager? manager = null)
    {
        await using var own = Manager();
        return (await Should.ThrowAsync<ConnectionException>(() => (manager ?? own).OpenAsync(source, cancellationToken: Ct))).Message;
    }

    [Fact]
    [Feature("CONN-0204", "CONN-0248")]
    public async Task A_database_only_the_web_server_reaches_is_queried_through_the_script()
    {
        await using var manager = Manager();
        var source = Tunnelled();
        (await manager.CheckHttpTunnelAsync(source, cancellationToken: Ct)).ShouldStartWith("8.");
        (await manager.CheckHttpTunnelAsync(source with { Port = null }, cancellationToken: Ct)).ShouldStartWith("8."); // the driver's default port
        await using var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        connection.Tunnels.Single().Description.ShouldBe($"HTTP tunnel {net.Php.Url} → db:5432");
        connection.Tunnels.Single().IsAlive.ShouldBeTrue();

        // Many rows stream back through it, and a large value goes up and back down.
        var rows = await RowsAsync(connection, "SELECT g, repeat('x', 100) FROM generate_series(1, 50000) g");
        rows.Count.ShouldBe(50000);
        rows[^1][0].ShouldBe(50000);
        (await ScalarAsync(connection, $"SELECT length('{new string('y', 600_000)}')")).ShouldBe(600_000);

        // A connection with nothing to say for longer than the script waits stays open.
        await Task.Delay(TimeSpan.FromSeconds(22), Ct);
        (await ScalarAsync(connection, "SELECT 'still there'")).ShouldBe("still there");
    }

    [Fact]
    [Feature("CONN-0248")]
    public async Task Base64_bodies_carry_the_same_bytes()
    {
        await using var manager = Manager();
        await using var connection = await manager.OpenAsync(Tunnelled(base64: true), cancellationToken: Ct);
        var rows = await RowsAsync(connection, "SELECT g, md5(g::text) FROM generate_series(1, 20000) g");
        rows.Count.ShouldBe(20000);
        (await ScalarAsync(connection, $"SELECT md5('{new string('z', 300_000)}') = md5(repeat('z', 300000))")).ShouldBe(true);
    }

    [Fact]
    [Feature("CONN-0204")]
    public async Task A_wrong_token_or_address_and_a_host_not_allowed_are_refused()
    {
        (await FailureAsync(Tunnelled(token: "not-the-token"))).ShouldContain("refused the token");
        (await FailureAsync(Tunnelled(token: null))).ShouldContain("has no token");
        (await FailureAsync(Tunnelled(url: "ftp://example.test/dude-tunnel.php"))).ShouldContain("not an http or https URL");
        (await FailureAsync(Tunnelled(url: "not a url"))).ShouldContain("not an http or https URL");
        (await FailureAsync(Tunnelled(url: net.Php.Url.Replace("dude-tunnel.php", "missing.php", StringComparison.Ordinal)))).ShouldContain("does not answer as DUDE's tunnel script (HTTP 404)");
        (await FailureAsync(Tunnelled() with { Port = 5433 })).ShouldContain("db:5433 is not on the allow-list");
        (await FailureAsync(Tunnelled() with { Host = "nowhere" })).ShouldContain("cannot connect to nowhere:5432");

        // Nothing listens: the web server cannot be reached.
        var closed = Tunnels.FreePort();
        (await FailureAsync(Tunnelled(url: $"http://127.0.0.1:{closed}/dude-tunnel.php"))).ShouldContain("Cannot reach the HTTP tunnel script");

        // A server that never answers: the connect timeout applies.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;
        (await FailureAsync(Tunnelled(url: $"http://127.0.0.1:{port}/dude-tunnel.php") with { ConnectTimeoutSeconds = 1 })).ShouldContain("did not answer within 1 seconds");

        // The script itself answers only DUDE's posts.
        using var http = new HttpClient();
        using var get = await http.GetAsync(net.Php.Url, Ct);
        get.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
        (await get.Content.ReadAsStringAsync(Ct)).ShouldStartWith("DUDE error This is the HTTP tunnel script of DUDE");
    }

    [Fact]
    [Feature("CONN-0248")]
    public async Task Basic_authentication_in_front_of_the_script()
    {
        (await FailureAsync(Tunnelled(url: net.Php.SecureUrl))).ShouldContain("refused the user name and password (HTTP 401)");
        (await FailureAsync(Tunnelled(url: net.Php.SecureUrl, user: PhpTunnelServer.User, password: "wrong"))).ShouldContain("HTTP 401");
        await using var manager = Manager();
        await using var connection = await manager.OpenAsync(Tunnelled(url: net.Php.SecureUrl, user: PhpTunnelServer.User, password: PhpTunnelServer.Password), cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 'behind a login'")).ShouldBe("behind a login");
    }

    [Fact]
    [Feature("CONN-0248")]
    public async Task The_requests_go_through_an_http_or_socks5_proxy()
    {
        // The data source's own HTTP proxy, with a login.
        await using var http = new MiniProxy(socks: false, credentials: "proxy-user:proxy-pass");
        var viaHttp = Tunnelled() with { Proxy = new ProxySettings { Kind = ProxyKind.Http, Host = "127.0.0.1", Port = http.Port, User = "proxy-user" } };
        _secrets.Set(ConnectionManager.ProxySecretKey(viaHttp), "proxy-pass");
        await using (var manager = Manager())
        {
            await using var connection = await manager.OpenAsync(viaHttp, cancellationToken: Ct);
            (await ScalarAsync(connection, "SELECT 'via http'")).ShouldBe("via http");
            http.Uses.ShouldBeGreaterThan(0);
        }

        _secrets.Set(ConnectionManager.ProxySecretKey(viaHttp), "wrong");
        (await FailureAsync(viaHttp)).ShouldContain("The proxy refused the user name and password (HTTP 407)");

        // The global proxy (SOCKS5 here) for the web server's host, when the data source has none.
        await using var socks = new MiniProxy(socks: true);
        string? asked = null;
        await using (var manager = Manager(host =>
        {
            asked = host;
            return new ProxyChoice(new ProxySettings { Kind = ProxyKind.Socks5, Host = "127.0.0.1", Port = socks.Port }, null);
        }))
        {
            await using var connection = await manager.OpenAsync(Tunnelled() with { ConnectTimeoutSeconds = 0 }, cancellationToken: Ct);
            (await ScalarAsync(connection, "SELECT 'via socks'")).ShouldBe("via socks");
        }

        asked.ShouldBe(net.Php.Host, "the default proxy is asked for the web server, not the database");
        socks.Uses.ShouldBeGreaterThan(0);
    }

    [Fact]
    [Feature("CONN-0248")]
    public async Task An_https_address_checks_the_certificate_unless_told_not_to()
    {
        await using var tls = new TlsFront(net.Php.Host, net.Php.Port);
        var url = $"https://localhost:{tls.Port}/dude-tunnel.php";
        (await FailureAsync(Tunnelled(url: url))).ShouldContain("The certificate of localhost was not accepted");

        var trusting = Tunnelled(url: url);
        trusting = trusting with { HttpTunnel = trusting.HttpTunnel with { VerifyCertificate = false } };
        await using var manager = Manager();
        await using var connection = await manager.OpenAsync(trusting, cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 'over tls'")).ShouldBe("over tls");
    }

    [Fact]
    [Feature("CONN-0204")]
    public async Task A_dropped_tunnel_fails_the_session_and_a_new_connection_works_again()
    {
        await using var relay = new TcpRelay(net.Php.Host, net.Php.Port);
        await using var manager = Manager();
        var source = Tunnelled(url: $"http://127.0.0.1:{relay.Port}/dude-tunnel.php");
        var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 1")).ShouldBe(1);

        // The web server goes away: the relayed connection closes, and the session fails.
        relay.Refusing = true;
        relay.Cut();
        await Should.ThrowAsync<Exception>(async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                await ScalarAsync(connection, "SELECT 1");
                await Task.Delay(250, Ct);
            }
        });

        // Back again: reconnecting works.
        relay.Refusing = false;
        connection = await manager.ReconnectAsync(connection, cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 2")).ShouldBe(2);
        await connection.DisposeAsync();
    }

    [Fact]
    [Feature("CONN-0204")]
    public async Task Requests_cut_on_the_way_are_made_again_and_the_session_goes_on()
    {
        // A proxy or load balancer that drops long requests: the open and receive requests in flight are cut, the
        // connection on the web server goes on, and receiving again picks up where it was.
        await using var relay = new TcpRelay(net.Php.Host, net.Php.Port);
        await using var manager = Manager();
        await using var connection = await manager.OpenAsync(Tunnelled(url: $"http://127.0.0.1:{relay.Port}/dude-tunnel.php"), cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 1")).ShouldBe(1);
        await Task.Delay(500, Ct); // the receive request waits on the web server
        relay.Cut();
        await Task.Delay(1000, Ct);
        (await ScalarAsync(connection, "SELECT 2")).ShouldBe(2);
    }

    [Fact]
    [Feature("CONN-0204")]
    public async Task A_local_connection_its_client_closes_ends_its_relay()
    {
        var source = Tunnelled();
        var request = new HttpTunnelRequest { Settings = source.HttpTunnel, Token = HttpTunnelFixture.Token };
        await using var tunnel = await HttpTunnels.OpenAsync(request, "db", 5432, Ct);
        using (var client = new System.Net.Sockets.TcpClient())
        {
            await client.ConnectAsync(tunnel.Host, tunnel.Port, Ct);
            await Task.Delay(500, Ct);
        }

        // The tunnel stays for the next connection.
        await Task.Delay(500, Ct);
        tunnel.IsAlive.ShouldBeTrue();
        using var again = new System.Net.Sockets.TcpClient();
        await again.ConnectAsync(tunnel.Host, tunnel.Port, Ct);
        again.Connected.ShouldBeTrue();
    }

    [Fact]
    [Feature("CONN-0204")]
    public async Task A_connection_the_database_server_ends_closes_through_the_tunnel()
    {
        await using var manager = Manager();
        var connection = await manager.OpenAsync(Tunnelled(), cancellationToken: Ct);
        await Should.ThrowAsync<Exception>(() => ScalarAsync(connection, "SELECT pg_terminate_backend(pg_backend_pid())"));
        connection = await manager.ReconnectAsync(connection, cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 'again'")).ShouldBe("again");
        await connection.DisposeAsync();
    }

    [Fact]
    [Feature("CONN-0204")]
    public void The_saved_script_holds_the_token_and_the_allowed_hosts()
    {
        var script = HttpTunnels.Script("to'k\\en", [HttpTunnels.Allowed(" DB.example ", 5432), HttpTunnels.Allowed("[::1]", 3306), HttpTunnels.Allowed("fe80::1", 1433)]);
        script.ShouldStartWith("<?php");
        script.ShouldContain("$DUDE_TOKEN = 'to\\'k\\\\en';");
        script.ShouldContain("$DUDE_ALLOW = array('db.example:5432', '[::1]:3306', '[fe80::1]:1433');");
        script.ShouldContain("GNU General Public License");
        var token = HttpTunnels.NewToken();
        token.Length.ShouldBe(43);
        token.ShouldMatch("^[A-Za-z0-9_-]+$");
        HttpTunnels.NewToken().ShouldNotBe(token);
        Should.Throw<ArgumentException>(() => HttpTunnels.Script(string.Empty, []));
        Should.Throw<ArgumentNullException>(() => HttpTunnels.Script("token", null!));
        Should.Throw<ArgumentNullException>(() => HttpTunnels.Allowed(null!, 1));
        Should.Throw<ArgumentNullException>(() => ConnectionManager.HttpTunnelTokenKey(null!));
        Should.Throw<ArgumentNullException>(() => ConnectionManager.HttpTunnelPasswordKey(null!));
    }

    [Fact]
    public async Task Checking_needs_a_data_source_and_a_request()
    {
        await using var manager = Manager();
        await Should.ThrowAsync<ArgumentNullException>(() => manager.CheckHttpTunnelAsync(null!, cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => HttpTunnels.CheckAsync(null!, "db", 5432, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => HttpTunnels.OpenAsync(null!, "db", 5432, Ct));
    }
}
