using System.Net;
using System.Net.Sockets;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using Renci.SshNet;

namespace Dude.Integration.Tests;

[Collection(NetworkCollection.Name)]
public class ConnectionManagerTests(NetworkFixture net) : IDisposable
{
    private readonly SessionSecretStore _secrets = new();
    private readonly string _work = Directory.CreateTempSubdirectory("dude-work").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private sealed class HomePlatform(string home) : IPlatform
    {
        private readonly HostPlatform _host = new();

        public OsFamily Os => _host.Os;

        public string AppDirectory => _host.AppDirectory;

        public string HomeDirectory => home;

        public string? GetEnvironmentVariable(string name) => _host.GetEnvironmentVariable(name);

        public bool FileExists(string path) => File.Exists(path);
    }

    private ConnectionManager Manager(Func<string, string, bool>? trust = null, SshAgent? agent = null, SshConfig? config = null, Func<DataSource, bool>? confirm = null, Action<DataSource, int, string>? seen = null)
    {
        var platform = new HomePlatform(net.Home);
        var runner = new ShellCommandRunner(platform);
        return new ConnectionManager(
            new DriverRegistry().Register(PostgresDriver.Instance),
            new CredentialResolver(_secrets, new SessionSecretStore(), platform, runner),
            runner, platform, _secrets)
        {
            TrustNewHostKey = trust ?? ((_, _) => true),
            Agent = agent,
            SshConfig = config,
            WorkspaceDirectory = _work,
            ConfirmScriptConnection = confirm ?? (_ => false),
            HostKeySeen = seen,
        };
    }

    /// <summary>A data source reaching the database directly through its published port.</summary>
    private DataSource Direct(string name = "direct") => Saved(new DataSource
    {
        Name = name,
        Host = net.Db.Hostname,
        Port = net.Db.GetMappedPublicPort(5432),
        Database = "shop",
        User = "dude",
        Tls = new TlsSettings { Mode = TlsMode.Disable },
    });

    /// <summary>A data source reaching "db:5432" through SSH (the database is only on the private network).</summary>
    private DataSource ThroughSsh(params SshHop[] hops) => Saved(new DataSource
    {
        Name = "tunneled",
        Host = "db",
        Port = 5432,
        Database = "shop",
        User = "dude",
        Tls = new TlsSettings { Mode = TlsMode.Disable },
        Ssh = new SshSettings { Enabled = true, Hops = hops, UseSshConfig = false },
    });

    private SshHop BastionHop(SshAuth auth = SshAuth.Password) => new()
    {
        Host = net.BastionHost,
        Port = net.BastionPort,
        User = NetworkFixture.SshUser,
        Auth = auth,
        KeyFile = auth == SshAuth.KeyFile ? net.PlainKey : null,
    };

    private DataSource Saved(DataSource source)
    {
        _secrets.Set(source.SecretKey, NetworkFixture.DbPassword);
        return source;
    }

    private static async Task<object?> ScalarAsync(Connection connection, string sql)
    {
        object? value = null;
        await foreach (var e in connection.Session.ExecuteAsync(sql, null, Ct))
        {
            switch (e)
            {
                case RowsChunk chunk:
                    value = chunk.Rows[0][0];
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return value;
    }

    [Fact]
    [Feature("CONN-0125", "CONN-0110", "CONN-0132", "CONN-0061", "CONN-0133", "CONN-0255", "CONN-0331", "CONN-0065", "CONN-0185", "EXEC-0162")]
    public async Task Opens_with_type_defaults_schema_startup_script_and_hooks()
    {
        await using var manager = Manager();
        await using (var setup = await manager.OpenAsync(Direct(), cancellationToken: Ct))
        {
            await ScalarAsync(setup, "CREATE SCHEMA IF NOT EXISTS app");
        }

        var marker = Path.Combine(_work, "hooks.txt");
        var source = Direct("orders") with
        {
            ConnectionType = ConnectionTypes.Production,
            IsolationLevel = IsolationLevel.RepeatableRead,
            DefaultSchema = "app",
            StartupScript = "SET application_name = 'dude-${datasource.name}'",
            Hooks = new ConnectionHooks
            {
                BeforeConnect = $"echo before >> {marker}",
                AfterConnect = $"echo after >> {marker}",
                BeforeDisconnect = $"echo leaving >> {marker}",
                AfterDisconnect = $"echo gone >> {marker}",
            },
        };
        var opened = 0;
        manager.OpenChanged += (_, _) => opened++;
        var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        manager.IsConnected(source.Id).ShouldBeTrue();
        connection.Session.TransactionMode.ShouldBe(TransactionMode.Manual, "production connections use manual commit");
        connection.Session.CurrentSchema.ShouldBe("app");
        (await ScalarAsync(connection, "SELECT current_setting('application_name')")).ShouldBe("dude-orders");
        (await ScalarAsync(connection, "SHOW transaction_isolation")).ShouldBe("repeatable read");
        await using (var failing = await manager.OpenAsync(Direct("failing") with { StartupScript = "DO $$ BEGIN RAISE NOTICE 'hello'; END $$; SELECT 1/0" }, cancellationToken: Ct))
        {
            failing.StartupMessages.ShouldContain(m => m.Code == "22012", "the startup script's error is reported, not fatal");
        }

        await using (var noticing = await manager.OpenAsync(Direct("noticing") with { StartupScript = "DO $$ BEGIN RAISE NOTICE 'hello'; END $$" }, cancellationToken: Ct))
        {
            noticing.StartupMessages.ShouldContain(m => m.Text == "hello");
        }

        File.ReadAllLines(marker).ShouldBe(["before", "after"]);

        await manager.DisconnectAsync(source.Id);
        manager.IsConnected(source.Id).ShouldBeFalse();
        File.ReadAllLines(marker).ShouldBe(["before", "after", "leaving", "gone"]);
        opened.ShouldBe(6, "orders, failing and noticing each open and close");
        await connection.DisposeAsync(); // already closed: nothing happens
    }

    [Fact]
    [Feature("CONN-0044", "CONN-0200")]
    public async Task Tests_connections_with_copyable_diagnostics()
    {
        await using var manager = Manager();
        var ok = await manager.TestAsync(Direct(), cancellationToken: Ct);
        ok.Succeeded.ShouldBeTrue();
        ok.Summary.ShouldStartWith("Connected to PostgreSQL 18");
        ok.Diagnostics.ShouldContain("server_encoding = UTF8");
        manager.Open.ShouldBeEmpty("a test closes its connection");

        var wrong = Direct() with { Id = Guid.NewGuid() };
        _secrets.Set(wrong.SecretKey, "wrong-password");
        var failed = await manager.TestAsync(wrong, cancellationToken: Ct);
        failed.Succeeded.ShouldBeFalse();
        failed.Diagnostics.ShouldContain("28P01");
        failed.Diagnostics.ShouldNotContain("wrong-password");

        var throughBadSsh = ThroughSsh(BastionHop() with { Port = Tunnels.FreePort() });
        var unreachable = await manager.TestAsync(throughBadSsh, cancellationToken: Ct);
        unreachable.Succeeded.ShouldBeFalse();
        unreachable.Diagnostics.ShouldContain("caused by");
    }

    [Fact]
    [Feature("PLAT-0021", "CONN-0192")]
    public async Task Refuses_commands_from_untrusted_workspaces_and_unconfirmed_scripts()
    {
        await using var manager = Manager();
        var withHook = Direct() with { Hooks = new ConnectionHooks { BeforeConnect = "echo hi" } };
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(withHook, trusted: false, cancellationToken: Ct))).Message.ShouldContain("not trusted");
        await (await manager.OpenAsync(Direct(), trusted: false, cancellationToken: Ct)).DisposeAsync();

        var guarded = Direct() with { ConfirmScriptConnections = true };
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(guarded, scripted: true, cancellationToken: Ct))).Message.ShouldContain("not confirmed");
        await using var allowing = Manager(confirm: _ => true);
        await (await allowing.OpenAsync(guarded, scripted: true, cancellationToken: Ct)).DisposeAsync();
        await (await manager.OpenAsync(guarded, cancellationToken: Ct)).DisposeAsync();
    }

    [Fact]
    [Feature("CONN-0060", "ADMN-0008", "CONN-0130", "EXEC-0012", "CONN-0182", "CONN-0127")]
    public async Task Keeps_alive_disconnects_idle_sessions_and_rolls_back_forgotten_transactions()
    {
        await using var manager = Manager();
        var events = new List<ConnectionEvent>();
        manager.Background += (_, e) => events.Add(e);
        var t0 = DateTimeOffset.UtcNow;

        var idle = await manager.OpenAsync(Direct("idle") with { IdleDisconnectMinutes = 10 }, cancellationToken: Ct);
        idle.Touch(t0);
        await manager.TickAsync(t0.AddMinutes(9), Ct);
        manager.IsConnected(idle.Source.Id).ShouldBeTrue();
        await manager.TickAsync(t0.AddMinutes(10), Ct);
        manager.IsConnected(idle.Source.Id).ShouldBeFalse();
        events.ShouldContain(e => e.Kind == ConnectionEvent.IdleDisconnect);

        var tx = await manager.OpenAsync(Direct("tx") with { IdleTransactionMinutes = 4, KeepAliveSeconds = 0 }, cancellationToken: Ct);
        await ScalarAsync(tx, "BEGIN");
        tx.Touch(t0);
        await manager.TickAsync(t0.AddMinutes(2), Ct);
        events.ShouldContain(e => e.Kind == ConnectionEvent.IdleTransactionWarning);
        tx.Session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await manager.TickAsync(t0.AddMinutes(4), Ct);
        events.ShouldContain(e => e.Kind == ConnectionEvent.IdleTransactionRolledBack);
        tx.Session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await manager.TickAsync(t0.AddMinutes(5), Ct);

        var watched = await manager.OpenAsync(Direct("watched") with { KeepAliveSeconds = 60 }, cancellationToken: Ct);
        await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(61), Ct);
        watched.IsStale.ShouldBeFalse();
        await using (var killer = await manager.OpenAsync(Direct("killer"), cancellationToken: Ct))
        {
            await ScalarAsync(killer, $"SELECT pg_terminate_backend({watched.Session.SessionId})");
        }

        await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(200), Ct);
        watched.IsStale.ShouldBeTrue();
        events.ShouldContain(e => e.Kind == ConnectionEvent.Lost && e.Message.Contains("watched"));
        await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(400), Ct);
        events.Count(e => e.Kind == ConnectionEvent.Lost).ShouldBe(1, "a lost connection is reported once");
        var fresh = await manager.ReconnectAsync(watched, cancellationToken: Ct);
        (await ScalarAsync(fresh, "SELECT 1")).ShouldBe(1);
        manager.Open.ShouldNotContain(watched);
        await manager.DisconnectAllAsync();
        manager.Open.ShouldBeEmpty();
    }

    [Fact]
    [Feature("CONN-0029", "CONN-0068", "CONN-0162", "CONN-0136")]
    public async Task Tunnels_through_ssh_with_a_password()
    {
        await using var manager = Manager();
        var source = ThroughSsh(BastionHop());
        _secrets.Set(source.SshSecretKey(0), NetworkFixture.SshPassword);
        var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        connection.Tunnels.Single().Description.ShouldContain("→ db:5432");
        var tunnel = connection.Tunnels.Single();
        tunnel.IsAlive.ShouldBeTrue();
        (await ScalarAsync(connection, "SELECT current_database()")).ShouldBe("shop");
        connection.Touch();
        (DateTimeOffset.UtcNow - connection.LastUsed).ShouldBeLessThan(TimeSpan.FromMinutes(1));
        await manager.DisconnectAsync(source.Id);
        tunnel.IsAlive.ShouldBeFalse();

        // A tunnel open to the network works the same way.
        await using (var exposed = await manager.OpenAsync(source with { Ssh = source.Ssh with { ExposeToNetwork = true } }, cancellationToken: Ct))
        {
            (await ScalarAsync(exposed, "SELECT 40 + 2")).ShouldBe(42);
        }

        _secrets.Set(source.SshSecretKey(0), "wrong");
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(source, cancellationToken: Ct))).Message.ShouldContain("SSH login");
    }

    [Fact]
    [Feature("CONN-0027", "CONN-0202")]
    public async Task Tunnels_through_a_jump_chain_with_key_files()
    {
        await using var manager = Manager();
        var inner = new SshHop { Host = "inner", User = NetworkFixture.SshUser, Auth = SshAuth.KeyFile, KeyFile = net.ProtectedKey };
        var source = ThroughSsh(BastionHop(SshAuth.KeyFile), inner);
        _secrets.Set(source.SshSecretKey(1), NetworkFixture.KeyPassphrase);
        await using (var connection = await manager.OpenAsync(source, cancellationToken: Ct))
        {
            connection.Tunnels.Single().Description.ShouldContain($"{net.BastionHost} → inner → db:5432");
            (await ScalarAsync(connection, "SELECT 40 + 2")).ShouldBe(42);
        }

        // With the tunnel closed (an open one would be shared), a new connection must read the key again.
        _secrets.Delete(source.SshSecretKey(1));
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(source, cancellationToken: Ct))).Message.ShouldContain("Cannot read the SSH key");
    }

    [Fact]
    [Feature("CONN-0028")]
    public async Task Follows_ssh_config_aliases_and_proxy_jumps()
    {
        var config = new SshConfig($"""
            Host jumpbox
                HostName {net.BastionHost}
                Port {net.BastionPort}
                User {NetworkFixture.SshUser}
                IdentityFile {net.PlainKey}
            Host deep
                HostName inner
                User {NetworkFixture.SshUser}
                ProxyJump jumpbox
                IdentityFile {net.PlainKey}
            """);
        await using var manager = Manager(config: config);
        var source = ThroughSsh(new SshHop { Host = "deep" }) with { Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "deep" }], UseSshConfig = true } };
        await using var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 'via config'")).ShouldBe("via config");
    }

    [Fact]
    public async Task Signs_in_with_keys_held_by_an_ssh_agent()
    {
        var socket = Path.Combine(net.Home, "agent.sock");
        var started = NetworkFixture.Run("ssh-agent", "-a", socket);
        var pid = started.Split("SSH_AGENT_PID=")[1].Split(';')[0];
        try
        {
            var add = new System.Diagnostics.ProcessStartInfo("ssh-add", net.PlainKey) { RedirectStandardError = true, UseShellExecute = false };
            add.Environment["SSH_AUTH_SOCK"] = socket;
            using (var process = System.Diagnostics.Process.Start(add)!)
            {
                await process.WaitForExitAsync(Ct);
                process.ExitCode.ShouldBe(0);
            }

            var agent = SshAgent.FromEnvironment(name => name == "SSH_AUTH_SOCK" ? socket : null, windows: false)!;
            agent.ListIdentities().Single().Comment.ShouldBe("plain");
            await using var manager = Manager(agent: agent);
            await using var connection = await manager.OpenAsync(ThroughSsh(BastionHop(SshAuth.Agent)), cancellationToken: Ct);
            (await ScalarAsync(connection, "SELECT 'agent'")).ShouldBe("agent");

            await using var noAgent = Manager();
            (await Should.ThrowAsync<ConnectionException>(() => noAgent.OpenAsync(ThroughSsh(BastionHop(SshAuth.Agent)), cancellationToken: Ct))).Message.ShouldContain("No SSH agent");
        }
        finally
        {
            NetworkFixture.Run("kill", pid);
        }
    }

    [Fact]
    [Feature("CONN-0201")]
    public async Task Reaches_the_first_ssh_hop_through_a_socks5_proxy()
    {
        // SOCKS5 (ssh -D through the bastion) leads to the inner SSH server, which forwards to the database.
        await using var socks = await OpenSshSocksAsync();
        var socksPort = socks.Port;
        await using var manager = Manager();
        var inner = new SshHop { Host = "inner", User = NetworkFixture.SshUser, Auth = SshAuth.KeyFile, KeyFile = net.PlainKey };
        var viaSocks = ThroughSsh(inner) with { Proxy = new ProxySettings { Kind = ProxyKind.Socks5, Host = "127.0.0.1", Port = socksPort } };
        await using (var connection = await manager.OpenAsync(viaSocks, cancellationToken: Ct))
        {
            (await ScalarAsync(connection, "SELECT 'ssh over socks'")).ShouldBe("ssh over socks");
        }

    }

    [Fact]
    public async Task Reaches_the_first_ssh_hop_through_an_http_proxy()
    {
        await using var manager = Manager();
        await using var http = new TinyConnectProxy("dude:secret");
        var viaHttp = ThroughSsh(BastionHop(SshAuth.KeyFile)) with { Proxy = new ProxySettings { Kind = ProxyKind.Http, Host = "127.0.0.1", Port = http.Port, User = "dude" } };
        _secrets.Set(ConnectionManager.ProxySecretKey(viaHttp), "secret");
        await using var overHttp = await manager.OpenAsync(viaHttp, cancellationToken: Ct);
        (await ScalarAsync(overHttp, "SELECT 'ssh over http'")).ShouldBe("ssh over http");
    }

    [Fact]
    [Feature("ADMN-0038", "CONN-0179")]
    public async Task Verifies_ssh_host_keys()
    {
        string? seen = null;
        await using var asking = Manager(trust: (host, fingerprint) =>
        {
            seen = fingerprint;
            return false;
        });
        var source = ThroughSsh(BastionHop());
        _secrets.Set(source.SshSecretKey(0), NetworkFixture.SshPassword);
        (await Should.ThrowAsync<ConnectionException>(() => asking.OpenAsync(source, cancellationToken: Ct))).Message.ShouldContain("host key");
        seen.ShouldStartWith("SHA256:");

        var recorded = new List<(Guid, int, string)>();
        await using var manager = Manager(seen: (s, index, fingerprint) => recorded.Add((s.Id, index, fingerprint)));
        var pinned = source with { Ssh = source.Ssh with { Hops = [BastionHop() with { HostKeyFingerprint = seen }] } };
        _secrets.Set(pinned.SshSecretKey(0), NetworkFixture.SshPassword);
        await (await manager.OpenAsync(pinned, cancellationToken: Ct)).DisposeAsync();
        recorded.ShouldContain((pinned.Id, 0, seen!), "the fingerprint is reported so a first-use key can be saved");

        var changed = source with { Ssh = source.Ssh with { Hops = [BastionHop() with { HostKeyFingerprint = "SHA256:not-the-key" }] } };
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(changed, cancellationToken: Ct))).Message.ShouldContain("does not match");
    }

    [Fact]
    [Feature("CONN-0141", "CONN-0201")]
    public async Task Connects_through_a_socks5_proxy()
    {
        // OpenSSH's dynamic forwarding (ssh -D) through the bastion is a real SOCKS5 server that can resolve "db".
        await using var socks = await OpenSshSocksAsync();
        var socksPort = socks.Port;

        await using var manager = Manager();
        var source = Saved(new DataSource
        {
            Name = "socks",
            Host = "db",
            Port = 5432,
            Database = "shop",
            User = "dude",
            Tls = new TlsSettings { Mode = TlsMode.Disable },
            Proxy = new ProxySettings { Kind = ProxyKind.Socks5, Host = "127.0.0.1", Port = socksPort },
        });
        await using var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        connection.Tunnels.Single().Description.ShouldStartWith("Socks5 proxy");
        (await ScalarAsync(connection, "SELECT 'socks'")).ShouldBe("socks");
    }

    [Fact]
    public async Task Connects_through_an_http_connect_proxy_with_basic_auth()
    {
        await using var proxy = new TinyConnectProxy("dude:secret");
        await using var manager = Manager();
        var source = Saved(Direct("http") with { Proxy = new ProxySettings { Kind = ProxyKind.Http, Host = "127.0.0.1", Port = proxy.Port, User = "dude" } });
        _secrets.Set(ConnectionManager.ProxySecretKey(source), "secret");
        await using var connection = await manager.OpenAsync(source, cancellationToken: Ct);
        (await ScalarAsync(connection, "SELECT 'http'")).ShouldBe("http");
        proxy.Authorized.ShouldBeTrue();

        _secrets.Set(ConnectionManager.ProxySecretKey(source), "wrong");
        await using var failing = Manager();
        await Should.ThrowAsync<Exception>(() => failing.OpenAsync(source, cancellationToken: Ct));
    }

    [Fact]
    [Feature("CONN-0318")]
    public async Task Starts_a_tunnel_command_and_waits_until_it_is_ready()
    {
        var forwarder = Path.Combine(_work, "forward.py");
        File.WriteAllText(forwarder, $$"""
            import socket, sys, threading
            target = ("{{net.Db.Hostname}}", {{net.Db.GetMappedPublicPort(5432)}})
            server = socket.socket(); server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            server.bind(("127.0.0.1", int(sys.argv[1]))); server.listen()
            print("tunnel ready", flush=True)
            def pipe(a, b):
                try:
                    while (data := a.recv(65536)): b.sendall(data)
                except OSError: pass
                finally: a.close(); b.close()
            while True:
                client, _ = server.accept(); remote = socket.create_connection(target)
                threading.Thread(target=pipe, args=(client, remote), daemon=True).start()
                threading.Thread(target=pipe, args=(remote, client), daemon=True).start()
            """);
        await using var manager = Manager();
        var source = Saved(Direct("command") with
        {
            Host = "ignored-by-the-tunnel",
            Tunnel = new TunnelCommand { Enabled = true, Command = $"python3 -u {forwarder} ${{localPort}}", ReadyText = "tunnel ready" },
        });
        await using (var connection = await manager.OpenAsync(source, cancellationToken: Ct))
        {
            connection.Tunnels.Single().IsAlive.ShouldBeTrue();
            (await ScalarAsync(connection, "SELECT 'command tunnel'")).ShouldBe("command tunnel");
        }

        var crashing = source with { Id = Guid.NewGuid(), Tunnel = new TunnelCommand { Enabled = true, Command = "echo boom; exit 7" } };
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(crashing, cancellationToken: Ct))).Message.ShouldContain("boom");
        var silent = source with { Id = Guid.NewGuid(), Tunnel = new TunnelCommand { Enabled = true, Command = "sleep 30", ReadyText = "never", StartTimeoutSeconds = 1 } };
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(silent, cancellationToken: Ct))).Message.ShouldContain("not ready within 1 seconds");
        var portOnly = source with { Id = Guid.NewGuid(), Tunnel = new TunnelCommand { Enabled = true, Command = $"python3 -u {forwarder} ${{localPort}}" } };
        _secrets.Set(portOnly.SecretKey, NetworkFixture.DbPassword);
        await using var byPort = await manager.OpenAsync(portOnly, cancellationToken: Ct);
        (await ScalarAsync(byPort, "SELECT 1")).ShouldBe(1);
    }

    /// <summary>Starts OpenSSH's SOCKS5 server (ssh -N -D) through the bastion and waits until it listens.</summary>
    private async Task<SocksServer> OpenSshSocksAsync()
    {
        var port = Tunnels.FreePort();
        var info = new System.Diagnostics.ProcessStartInfo("ssh") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[]
        {
            "-N", "-D", $"127.0.0.1:{port}", "-p", net.BastionPort.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", net.PlainKey,
            "-o", "StrictHostKeyChecking=no", "-o", "UserKnownHostsFile=/dev/null", "-o", "BatchMode=yes", $"{NetworkFixture.SshUser}@{net.BastionHost}",
        })
        {
            info.ArgumentList.Add(argument);
        }

        var process = System.Diagnostics.Process.Start(info)!;
        for (var i = 0; i < 100; i++)
        {
            using var probe = new TcpClient();
            try
            {
                await probe.ConnectAsync(IPAddress.Loopback, port, Ct);
                return new SocksServer(process, port);
            }
            catch (SocketException)
            {
                await Task.Delay(100, Ct);
            }
        }

        process.Kill();
        throw new InvalidOperationException("ssh -D did not start: " + await process.StandardError.ReadToEndAsync(Ct));
    }

    private sealed class SocksServer(System.Diagnostics.Process process, int port) : IAsyncDisposable
    {
        public int Port => port;

        public async ValueTask DisposeAsync()
        {
            process.Kill();
            await process.WaitForExitAsync();
            process.Dispose();
        }
    }

    /// <summary>A minimal HTTP CONNECT proxy that requires Basic authentication.</summary>
    private sealed class TinyConnectProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _credentials;

        public TinyConnectProxy(string credentials)
        {
            _credentials = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(credentials));
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public bool Authorized { get; private set; }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => ServeAsync(client));
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream, leaveOpen: true);
                var request = await reader.ReadLineAsync();
                var authorized = false;
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                {
                    authorized |= line == $"Proxy-Authorization: Basic {_credentials}";
                }

                if (!authorized)
                {
                    await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\n\r\n"u8.ToArray());
                    return;
                }

                Authorized = true;
                var target = request!.Split(' ')[1].Split(':');
                using var remote = new TcpClient();
                await remote.ConnectAsync(target[0], int.Parse(target[1], System.Globalization.CultureInfo.InvariantCulture));
                await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray());
                await Task.WhenAny(stream.CopyToAsync(remote.GetStream()), remote.GetStream().CopyToAsync(stream));
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            _stop.Dispose();
        }
    }
}

