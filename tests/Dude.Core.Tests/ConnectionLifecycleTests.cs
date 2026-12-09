using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

/// <summary>
/// A connection's life in the connection manager, against a scripted driver: what runs when it opens, what happens when
/// opening fails part way, testing a connection, housekeeping (idle disconnects, idle transactions, keep-alive pings),
/// hooks and tunnel commands.
/// </summary>
public partial class ConnectionLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A session that records what it is asked and fails where it is told to.</summary>
    private sealed class Session : IDbSession
    {
        public List<string> Calls { get; } = [];

        public Func<string, IEnumerable<ExecutionEvent>> Respond { get; set; } = _ => [new RequestCompleted(TimeSpan.Zero, null, false)];

        public bool FailTransactionMode { get; set; }

        public bool Alive { get; set; } = true;

        public bool Disposed { get; private set; }

        public ServerProfile Server { get; init; } = new() { Product = "Fake", Version = new Version(2, 1) };

        public string SessionId => "7";

        public bool IsOpen => !Disposed;

        public string? CurrentDatabase => null;

        public string? CurrentSchema { get; private set; }

        public TransactionMode TransactionMode { get; private set; }

        public TransactionStatus TransactionStatus { get; set; }

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Add(sql);
            foreach (var e in Respond(sql))
            {
                await Task.Yield();
                yield return e;
            }
        }

        public Task CancelAsync() => Task.CompletedTask;

        public Task<bool> PingAsync(CancellationToken cancellationToken = default)
        {
            Calls.Add("ping");
            return Task.FromResult(Alive);
        }

        public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default)
        {
            if (FailTransactionMode)
            {
                throw new InvalidOperationException("no transactions here");
            }

            TransactionMode = mode;
            return Task.CompletedTask;
        }

        public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default)
        {
            Calls.Add($"isolation {level}");
            return Task.CompletedTask;
        }

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            Calls.Add("rollback");
            TransactionStatus = TransactionStatus.Idle;
            return Task.CompletedTask;
        }

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default)
        {
            CurrentSchema = schema;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Driver : IDriver
    {
        public List<Session> Sessions { get; } = [];

        public List<ConnectionSettings> Opened { get; } = [];

        public Func<Session> NewSession { get; set; } = () => new Session();

        public Exception? Failure { get; set; }

        public DriverInfo Info { get; } = new() { Id = "life", Name = "Life", DefaultPort = 4000 };

        public SqlDialect Dialect { get; } = new() { Name = "life" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "life" };

        public string BuildUrl(ConnectionSettings settings) => "life://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            if (Failure is { } failure)
            {
                return Task.FromException<IDbSession>(failure);
            }

            var session = NewSession();
            Sessions.Add(session);
            return Task.FromResult<IDbSession>(session);
        }
    }

    /// <summary>Runs hooks (failing those that say "fail") and starts tunnel commands that listen at once; each started command can die on its own.</summary>
    private sealed partial class Runner : ICommandRunner
    {
        public List<string> Ran { get; } = [];

        public List<Running> Started { get; } = [];

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Ran.Add(command);
            return Task.FromResult(command.Contains("fail", StringComparison.Ordinal) ? new CommandResult(3, string.Empty, "broken") : new CommandResult(0, "ok", string.Empty));
        }

        public IRunningCommand Start(string command, Action<string> onOutput)
        {
            var port = int.Parse(Port().Match(command).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start();
            }
            catch (System.Net.Sockets.SocketException)
            {
                // Another test took the free port in the moment after it was chosen: like a real tunnel program, this
                // one exits, and DUDE starts it again on another port (that lost start is none of this test's tunnels).
                listener.Dispose();
                return new Running(command, listener) { HasExited = true };
            }

            var running = new Running(command, listener);
            Started.Add(running);
            return running;
        }

        [GeneratedRegex(@"127\.0\.0\.1:(\d+)")]
        private static partial Regex Port();

        public sealed class Running(string command, TcpListener listener) : IRunningCommand
        {
            public string Command => command;

            public bool HasExited { get; set; }

            public int? ExitCode => HasExited ? 1 : null;

            public void Dispose() => listener.Dispose();
        }
    }

    private static (ConnectionManager Manager, Driver Driver, Runner Runner, SessionSecretStore Secrets) Manager(Func<DataSource, bool>? confirm = null, Func<string, ProxyChoice?>? defaultProxy = null)
    {
        var platform = new FakePlatform();
        var driver = new Driver();
        var runner = new Runner();
        var secrets = new SessionSecretStore();
        var manager = new ConnectionManager(new DriverRegistry().Register(driver), new CredentialResolver(secrets, new SessionSecretStore(), platform, runner), runner, platform, secrets)
        {
            ConfirmScriptConnection = confirm ?? (_ => false),
            DefaultProxy = defaultProxy ?? (_ => null),
            UseSystemCertificates = () => false,
        };
        return (manager, driver, runner, secrets);
    }

    private static DataSource Source(string name = "s") => new() { Name = name, DriverId = "life", Host = "db", PasswordSource = PasswordSource.None };

    [Fact]
    [Feature("CONN-0125", "CONN-0133", "CONN-0065", "CONN-0185")]
    public async Task Opening_sets_isolation_schema_and_startup_script_and_runs_the_hooks()
    {
        var (manager, driver, runner, _) = Manager();
        await using (manager)
        {
            driver.NewSession = () => new Session
            {
                Respond = sql =>
                [
                    new MessageEvent(new ServerMessage(MessageSeverity.Info, "hello")),
                    new RowsAffected(0, "SET"),
                    new RequestCompleted(TimeSpan.Zero, sql.Contains("1/0", StringComparison.Ordinal) ? new ServerMessage(MessageSeverity.Error, "division by zero") : null, false),
                ],
            };
            var source = Source("orders") with
            {
                IsolationLevel = IsolationLevel.Serializable,
                DefaultSchema = "app",
                StartupScript = "SET name = '${datasource.name}'; SELECT 1/0",
                Hooks = new ConnectionHooks { BeforeConnect = "echo before", AfterConnect = "echo after", BeforeDisconnect = "fail leaving", AfterDisconnect = "fail gone" },
            };
            var changes = 0;
            manager.OpenChanged += (_, _) => changes++;
            var connection = await manager.OpenAsync(source, cancellationToken: Ct);
            changes.ShouldBe(1);
            var session = driver.Sessions.Single();
            session.Calls.ShouldBe(["isolation Serializable", "SET name = 'orders'; SELECT 1/0"]);
            session.CurrentSchema.ShouldBe("app");
            connection.StartupMessages.Select(m => m.Text).ShouldBe(["hello", "division by zero"], "the startup script's messages and error are kept, not fatal");
            runner.Ran.ShouldBe(["echo before", "echo after"]);

            // Disconnect hooks that fail do not stop the disconnect; without listeners nobody is told.
            await connection.DisposeAsync();
            runner.Ran.ShouldBe(["echo before", "echo after", "fail leaving", "fail gone"]);
            session.Disposed.ShouldBeTrue();
            changes.ShouldBe(2);

            // A connect hook that fails stops the connect.
            var failing = Source("hooked") with { Hooks = new ConnectionHooks { BeforeConnect = "fail now" } };
            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(failing, cancellationToken: Ct)))
                .Message.ShouldBe("The before-connect command failed (exit code 3): broken");

            // Plain data sources set neither isolation nor schema; a startup script that succeeds leaves no messages.
            driver.NewSession = () => new Session();
            await using var plain = await manager.OpenAsync(Source("plain") with { StartupScript = "SET x = 1" }, cancellationToken: Ct);
            driver.Sessions[^1].Calls.ShouldBe(["SET x = 1"]);
            driver.Sessions[^1].CurrentSchema.ShouldBeNull();
            plain.StartupMessages.ShouldBeEmpty();
        }
    }

    [Fact]
    [Feature("CONN-0121")]
    public async Task A_connect_that_fails_after_the_session_opened_closes_the_session_and_its_tunnel()
    {
        var (manager, driver, runner, _) = Manager();
        await using (manager)
        {
            var events = 0;
            manager.OpenChanged += (_, _) => events++;
            driver.NewSession = () => new Session { FailTransactionMode = true };
            var tunneled = Source() with { Tunnel = new TunnelCommand { Enabled = true, Command = "relay -L 127.0.0.1:${localPort}:db:4000" } };
            var failure = await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(tunneled, cancellationToken: Ct));
            failure.Message.ShouldBe("no transactions here");
            failure.InnerException.ShouldBeOfType<InvalidOperationException>();
            driver.Sessions.Single().Disposed.ShouldBeTrue();
            runner.Started.Single().Command.ShouldStartWith("relay -L 127.0.0.1:");
            driver.Opened.Single().Host.ShouldBe("127.0.0.1", "the driver connected through the tunnel command");
            events.ShouldBe(0);
            manager.Open.ShouldBeEmpty();
        }
    }

    [Fact]
    [Feature("CONN-0044", "CONN-0200")]
    public async Task Testing_a_connection_reports_its_tunnels_and_server_settings_or_every_cause_of_a_failure()
    {
        var (manager, driver, _, _) = Manager();
        await using (manager)
        {
            driver.NewSession = () => new Session { Server = new ServerProfile { Product = "Fake", Version = new Version(2, 1), Settings = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" } } };
            var tunneled = Source() with { Tunnel = new TunnelCommand { Enabled = true, Command = "relay 127.0.0.1:${localPort}" } };
            var ok = await manager.TestAsync(tunneled, cancellationToken: Ct);
            ok.Succeeded.ShouldBeTrue();
            ok.Summary.ShouldStartWith("Connected to Fake in ");
            ok.Diagnostics.ShouldContain("Tunnel: ");
            ok.Diagnostics.ShouldContain("  a = 1\n  b = 2".Replace("\n", Environment.NewLine, StringComparison.Ordinal));
            manager.Open.ShouldBeEmpty("a test closes its connection");

            driver.Failure = new IOException("outer", new SocketException((int)SocketError.ConnectionRefused));
            var failed = await manager.TestAsync(Source(), cancellationToken: Ct);
            failed.Succeeded.ShouldBeFalse();
            failed.Summary.ShouldBe("outer");
            failed.Diagnostics.ShouldContain("Failed after ");
            failed.Diagnostics.ShouldContain("caused by IOException: outer");
            failed.Diagnostics.ShouldContain("caused by SocketException: ");

            driver.Failure = new OperationCanceledException();
            await Should.ThrowAsync<OperationCanceledException>(() => manager.TestAsync(Source(), cancellationToken: Ct));
        }
    }

    [Fact]
    [Feature("CONN-0192")]
    public async Task Scripted_connects_to_guarded_data_sources_need_a_confirmation_that_is_refused_by_default()
    {
        var guarded = Source() with { ConfirmScriptConnections = true };
        var (refusing, _, _, _) = Manager();
        var platform = new FakePlatform();
        var runner = new Runner();
        await using var defaults = new ConnectionManager(new DriverRegistry().Register(new Driver()), new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform, new SessionSecretStore());
        defaults.TrustNewHostKey("bastion", "SHA256:x").ShouldBeFalse("unknown host keys are refused unless someone is asked");
        await using (refusing)
        {
            foreach (var manager in new[] { refusing, defaults })
            {
                (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(guarded, scripted: true, cancellationToken: Ct))).Message.ShouldContain("not confirmed");
                await (await manager.OpenAsync(guarded, cancellationToken: Ct)).DisposeAsync();
                await (await manager.OpenAsync(Source(), scripted: true, cancellationToken: Ct)).DisposeAsync();
            }
        }

        var (allowing, _, _, _) = Manager(confirm: _ => true);
        await using (allowing)
        {
            await (await allowing.OpenAsync(guarded, scripted: true, cancellationToken: Ct)).DisposeAsync();
        }
    }

    [Fact]
    [Feature("CONN-0060", "ADMN-0008", "CONN-0130", "EXEC-0012", "CONN-0182", "CONN-0127")]
    public async Task Housekeeping_disconnects_idle_sessions_rolls_back_forgotten_transactions_and_notices_lost_connections()
    {
        foreach (var listening in new[] { true, false })
        {
            var (manager, driver, _, _) = Manager();
            await using (manager)
            {
                var events = new List<ConnectionEvent>();
                if (listening)
                {
                    manager.Background += (_, e) => events.Add(e);
                }

                var t0 = DateTimeOffset.UtcNow;
                var idle = await manager.OpenAsync(Source("idle") with { IdleDisconnectMinutes = 10, KeepAliveSeconds = 0 }, cancellationToken: Ct);
                idle.Touch(t0);
                await manager.TickAsync(t0.AddMinutes(9), Ct);
                manager.IsConnected(idle.Source.Id).ShouldBeTrue();
                await manager.TickAsync(t0.AddMinutes(10), Ct);
                manager.IsConnected(idle.Source.Id).ShouldBeFalse();

                var tx = await manager.OpenAsync(Source("tx") with { IdleTransactionMinutes = 4, KeepAliveSeconds = 0 }, cancellationToken: Ct);
                var session = driver.Sessions[^1];
                tx.Touch(t0);
                await manager.TickAsync(t0.AddMinutes(5), Ct);
                session.Calls.ShouldBeEmpty("no transaction is open");
                session.TransactionStatus = TransactionStatus.Active;
                await manager.TickAsync(t0.AddMinutes(1), Ct);
                await manager.TickAsync(t0.AddMinutes(2), Ct);
                session.TransactionStatus.ShouldBe(TransactionStatus.Active);
                await manager.TickAsync(t0.AddMinutes(4), Ct);
                session.Calls.ShouldBe(["rollback"]);
                session.TransactionStatus.ShouldBe(TransactionStatus.Idle);

                var watched = await manager.OpenAsync(Source("watched") with { KeepAliveSeconds = 60 }, cancellationToken: Ct);
                var pinged = driver.Sessions[^1];
                await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(30), Ct);
                pinged.Calls.ShouldBeEmpty("not due yet");
                await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(61), Ct);
                watched.IsStale.ShouldBeFalse();
                pinged.Alive = false;
                await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(200), Ct);
                watched.IsStale.ShouldBeTrue();
                await manager.TickAsync(DateTimeOffset.UtcNow.AddSeconds(400), Ct);
                pinged.Calls.Count(c => c == "ping").ShouldBe(3);

                if (listening)
                {
                    events.Select(e => e.Kind).ShouldBe([ConnectionEvent.IdleDisconnect, ConnectionEvent.IdleTransactionWarning, ConnectionEvent.IdleTransactionRolledBack, ConnectionEvent.Lost],
                        "a lost connection is reported once");
                    events[0].Message.ShouldBe("idle was idle for 10 minutes and was disconnected.");
                }

                await manager.DisconnectAsync(Guid.NewGuid());
                manager.Open.Count.ShouldBe(2, "disconnecting another data source closes none of these");
                await manager.DisconnectAllAsync();
                manager.Open.ShouldBeEmpty();
            }
        }
    }

    [Fact]
    [Feature("CONN-0216", "CONN-0138")]
    public async Task External_ssh_tunnels_get_their_password_and_a_replaced_tunnel_stays_when_an_old_user_lets_go()
    {
        var (manager, driver, runner, secrets) = Manager();
        await using (manager)
        {
            var ssh = new SshSettings { Enabled = true, Client = SshClientKind.Plink, Hops = [new SshHop { Host = "bastion", User = "me", Auth = SshAuth.Password }] };
            var source = Source() with { Ssh = ssh };
            secrets.Set(source.SshSecretKey(0), "secret");
            var first = await manager.OpenAsync(source, cancellationToken: Ct);
            runner.Started.Single().Command.ShouldContain("-pw ");
            runner.Started[0].Command.ShouldContain("secret");

            // The tunnel dies: the next connection gets a new one under the same settings.
            runner.Started[0].HasExited = true;
            var second = await manager.OpenAsync(source, cancellationToken: Ct);
            runner.Started.Count.ShouldBe(2);
            second.Tunnels.Single().ShouldNotBe(first.Tunnels.Single());

            // That one dies too; a third connection gets a third tunnel.
            runner.Started[1].HasExited = true;
            var third = await manager.OpenAsync(source, cancellationToken: Ct);

            // The first connection letting go of its dead tunnel leaves the newest one in place; once the newest closes,
            // the second one's dead tunnel is no longer listed at all.
            await first.DisposeAsync();
            manager.SshTunnels.Single().Tunnel.ShouldBe(third.Tunnels.Single());
            await third.DisposeAsync();
            manager.SshTunnels.ShouldBeEmpty();
            await second.DisposeAsync();
            runner.Started.Count.ShouldBe(3);
            driver.Opened.Count.ShouldBe(3);
        }
    }

    [Fact]
    [Feature("CONN-0141")]
    public async Task A_proxy_comes_from_the_data_source_or_the_default_and_never_for_a_local_socket()
    {
        var fallback = new ProxyChoice(new ProxySettings { Kind = ProxyKind.Socks5, Host = "proxy.example", Port = 1080 }, null);
        var choices = new Dictionary<string, ProxyChoice?> { ["through"] = fallback, ["none"] = new ProxyChoice(new ProxySettings(), null) };
        var (manager, driver, _, _) = Manager(defaultProxy: host => choices.GetValueOrDefault(host));
        await using (manager)
        {
            async Task<string> Reached(DataSource source)
            {
                await (await manager.OpenAsync(source, cancellationToken: Ct)).DisposeAsync();
                return driver.Opened[^1].Host;
            }

            (await Reached(Source() with { Host = "direct" })).ShouldBe("direct", "no default proxy for this host");
            (await Reached(Source() with { Host = "none" })).ShouldBe("none", "a default that is no proxy");
            (await Reached(Source() with { Host = "through" })).ShouldBe("127.0.0.1", "the default proxy's local relay");
            (await Reached(Source() with { Host = "direct", Proxy = new ProxySettings { Kind = ProxyKind.Http, Host = "own.example", Port = 3128 } })).ShouldBe("127.0.0.1", "the data source's own proxy");
            (await Reached(Source() with { Host = "through", Transport = Transport.Socket, SocketPath = "/run/db.sock" })).ShouldBe("through", "a local socket goes through no proxy");
        }
    }

    [Fact]
    [Feature("CONN-0138")]
    public async Task The_built_in_ssh_client_reports_seen_host_keys_only_to_whoever_asks()
    {
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var ssh = new SshSettings { Enabled = true, Client = SshClientKind.BuiltIn, UseSshConfig = false, TimeoutSeconds = 5, Hops = [new SshHop { Host = "127.0.0.1", Port = port, User = "me", Auth = SshAuth.Password }] };
        var platform = new FakePlatform();
        var runner = new Runner();
        var seen = new List<string>();
        foreach (var listening in new[] { false, true })
        {
            await using var manager = new ConnectionManager(new DriverRegistry().Register(new Driver()), new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform, new SessionSecretStore())
            {
                HostKeySeen = listening ? (_, _, fingerprint) => seen.Add(fingerprint) : null,
            };
            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(Source() with { Ssh = ssh }, cancellationToken: Ct))).Message.ShouldContain("Cannot reach the SSH server");
        }

        seen.ShouldBeEmpty("no server answered with a key");
    }
}
