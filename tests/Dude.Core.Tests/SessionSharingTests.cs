using System.Net;
using System.Net.Sockets;
using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

/// <summary>Shared sessions, shared SSH tunnels, external SSH programs and the reachability check.</summary>
public class SessionSharingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class CountingDriver : IDriver
    {
        public List<ConnectionSettings> Opened { get; } = [];

        /// <summary>A socket path this driver cannot use from here, as SQL Server's named pipes off Windows.</summary>
        public string? Refused { get; set; }

        public string? CannotConnectHere(ConnectionSettings settings) => Refused is { } refused && settings.SocketPath == refused ? "pipes need Windows." : null;

        public DriverInfo Info { get; } = new() { Id = "count", Name = "Counting", DefaultPort = 7000 };

        public SqlDialect Dialect { get; } = new() { Name = "count" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "count" };

        public string BuildUrl(ConnectionSettings settings) => "count://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            return Task.FromResult<IDbSession>(new FakeSession());
        }
    }

    /// <summary>Starts commands as if they were tunnels that are ready at once.</summary>
    private sealed class TunnelRunner : ICommandRunner
    {
        public List<string> Started { get; } = [];

        public bool Exited { get; set; }

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        /// <summary>Listens on the local port of the forward, as ssh would.</summary>
        public IRunningCommand Start(string command, Action<string> onOutput)
        {
            Started.Add(command);
            var port = int.Parse(System.Text.RegularExpressions.Regex.Match(command, @"127\.0\.0\.1:(\d+):").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var listener = new TcpListener(IPAddress.Loopback, port);
            if (!Exited)
            {
                listener.Start();
            }

            onOutput("started");
            return new Running(this, listener);
        }

        private sealed class Running(TunnelRunner owner, TcpListener listener) : IRunningCommand
        {
            public bool HasExited => owner.Exited;

            public int? ExitCode => owner.Exited ? 255 : null;

            public void Dispose() => listener.Dispose();
        }
    }

    private static (ConnectionManager Manager, CountingDriver Driver, TunnelRunner Runner, SessionSecretStore Secrets) Manager(
        Func<PasswordRequest, CancellationToken, Task<PasswordAnswer?>>? prompt = null)
    {
        var platform = new FakePlatform();
        var driver = new CountingDriver();
        var runner = new TunnelRunner();
        var secrets = new SessionSecretStore();
        var manager = new ConnectionManager(new DriverRegistry().Register(driver), new CredentialResolver(secrets, new SessionSecretStore(), platform, runner, prompt), runner, platform, secrets)
        {
            KnownHostsFile = "/data/known_hosts",
            UseSystemCertificates = () => false,
        };
        return (manager, driver, runner, secrets);
    }

    private static DataSource Source(SessionMode mode = SessionMode.PerConsole) =>
        new() { Name = "s", DriverId = "count", Host = "db", PasswordSource = PasswordSource.None, SessionMode = mode };

    [Fact]
    [Feature("CONN-0063", "CONN-0181")]
    public async Task Session_modes_decide_which_tabs_share_a_connection()
    {
        var (manager, driver, _, _) = Manager();
        await using (manager)
        {
            // Every tab its own session.
            var own = Source();
            await using (var a = await manager.OpenAsync(own, cancellationToken: Ct))
            await using (var b = await manager.OpenAsync(own, cancellationToken: Ct))
            {
                a.ShouldNotBe(b);
                a.Role.ShouldBe(SessionRole.Console);
            }

            driver.Opened[0].Tls.UseSystemTrustStore.ShouldBeFalse("the user's setting leaves the system store out");
            driver.Opened.Count.ShouldBe(2);
            driver.Opened.Clear();

            // One shared session: the explorer gets the tabs' connection too; it closes with its last user.
            var shared = Source(SessionMode.Shared);
            var first = await manager.OpenAsync(shared, cancellationToken: Ct);
            var second = await manager.OpenAsync(shared, cancellationToken: Ct);
            var explorer = await manager.OpenAsync(shared, cancellationToken: Ct, role: SessionRole.Introspection);
            second.ShouldBe(first);
            explorer.ShouldBe(first);
            first.Users.ShouldBe(3);
            driver.Opened.Count.ShouldBe(1);
            await first.DisposeAsync();
            await second.DisposeAsync();
            manager.Open.ShouldHaveSingleItem();
            await explorer.DisposeAsync();
            manager.Open.ShouldBeEmpty();
            await explorer.DisposeAsync(); // closing twice does nothing

            // Shared by tabs, the explorer apart; another user (a session template) gets a session of its own.
            var tabs = Source(SessionMode.SharedWithIntrospection);
            var t1 = await manager.OpenAsync(tabs, cancellationToken: Ct);
            var t2 = await manager.OpenAsync(tabs, cancellationToken: Ct);
            var meta = await manager.OpenAsync(tabs, cancellationToken: Ct, role: SessionRole.Introspection);
            var other = await manager.OpenAsync(new SessionTemplate { Name = "reader", User = "reader" }.ApplyTo(tabs), cancellationToken: Ct);
            t2.ShouldBe(t1);
            meta.ShouldNotBe(t1);
            other.ShouldNotBe(t1);

            // A stale shared connection is replaced for the next tab; reconnecting keeps the role.
            t1.IsStale = true;
            var fresh = await manager.OpenAsync(tabs, cancellationToken: Ct);
            fresh.ShouldNotBe(t1);
            var again = await manager.ReconnectAsync(meta, cancellationToken: Ct);
            again.Role.ShouldBe(SessionRole.Introspection);

            // Disconnecting closes shared connections whoever uses them.
            await manager.DisconnectAsync(tabs.Id);
            manager.Open.ShouldBeEmpty();
            (await manager.TestAsync(shared, cancellationToken: Ct)).Succeeded.ShouldBeTrue();
        }
    }

    [Fact]
    [Feature("CONN-0138", "CONN-0216")]
    public async Task Connections_with_the_same_ssh_settings_share_one_tunnel()
    {
        var (manager, driver, runner, secrets) = Manager();
        await using (manager)
        {
            var ssh = new SshSettings { Enabled = true, Client = SshClientKind.OpenSsh, Hops = [new SshHop { Host = "bastion", User = "me", Auth = SshAuth.Agent }] };
            var a = Source() with { Name = "a", Ssh = ssh };
            var b = Source() with { Name = "b", Ssh = ssh };
            var c = Source() with { Name = "c", Ssh = ssh, Host = "other-db" };
            var first = await manager.OpenAsync(a, cancellationToken: Ct);
            var second = await manager.OpenAsync(b, cancellationToken: Ct);
            var third = await manager.OpenAsync(c, cancellationToken: Ct);
            runner.Started.Count.ShouldBe(2, "a and b share the tunnel to db; c needs one to other-db");
            runner.Started[0].ShouldStartWith("ssh -N");
            runner.Started[0].ShouldContain("UserKnownHostsFile=/data/known_hosts");
            first.Tunnels.Single().ShouldBe(second.Tunnels.Single());
            var uses = manager.SshTunnels;
            uses.Count.ShouldBe(2);
            var shared = uses.Single(u => u.Target == "db:7000");
            shared.Connections.Select(c => c.Source.Name).ShouldBe(["a", "b"], ignoreOrder: true);
            shared.Tunnel.Host.ShouldBe("127.0.0.1");
            shared.Tunnel.Description.ShouldContain("ssh -N");
            shared.Tunnel.IsAlive.ShouldBeTrue();
            driver.Opened[0].Port.ShouldBe(shared.Tunnel.Port);

            // A tunnel that died is not handed out again.
            runner.Exited = true;
            var fourth = await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(a, cancellationToken: Ct));
            fourth.Message.ShouldContain("exited");
            runner.Exited = false;

            // The tunnel closes when its last connection closes.
            await first.DisposeAsync();
            manager.SshTunnels.Count.ShouldBe(2);
            await second.DisposeAsync();
            await third.DisposeAsync();
            manager.SshTunnels.ShouldBeEmpty();
            secrets.Keys.ShouldBeEmpty();
        }
    }

    [Fact]
    [Feature("PLAT-0021")]
    public async Task Connections_report_their_use_and_untrusted_workspaces_run_no_commands()
    {
        var (manager, _, _, _) = Manager();
        await using (manager)
        {
            var source = Source();
            await using var connection = await manager.OpenAsync(source, cancellationToken: Ct);
            manager.IsConnected(source.Id).ShouldBeTrue();
            var moment = DateTimeOffset.UnixEpoch;
            connection.Touch(moment);
            connection.LastUsed.ShouldBe(moment);
            new ConnectionEvent(connection, ConnectionEvent.Lost, "gone").Kind.ShouldBe("lost");
            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(source with { PasswordSource = PasswordSource.Command }, trusted: false, cancellationToken: Ct)))
                .Message.ShouldContain("not trusted");
        }
    }

    [Fact]
    [Feature("CONN-0216")]
    public void External_ssh_programs_get_their_command_lines()
    {
        static string? Secret(int index) => index == 0 ? "p w" : null;
        var hop = new SshHop { Host = "bastion", Port = 2222, User = "me", Auth = SshAuth.KeyFile, KeyFile = "~/.ssh/id" };
        var openSsh = ExternalSsh.Command(new SshSettings { Client = SshClientKind.OpenSsh, UseSshConfig = false, Hops = [new SshHop { Host = "jump", User = "j", Port = 22 }, new SshHop { Host = "j2", Port = 2200 }, hop] },
            "db", 5432, Secret, "/home/u", "/data/kh");
        openSsh.Command.ShouldBe("ssh -N -T -o ExitOnForwardFailure=yes -o BatchMode=yes -o StrictHostKeyChecking=accept-new -o ConnectTimeout=15 -o ServerAliveInterval=30 -F none"
            + " -o \"UserKnownHostsFile=/data/kh /home/u/.ssh/known_hosts\" -L 127.0.0.1:${localPort}:db:5432 -p 2222 -o IdentitiesOnly=yes -i /home/u/.ssh/id -J j@jump,j2:2200 me@bastion");
        openSsh.Enabled.ShouldBeTrue();
        openSsh.StartTimeoutSeconds.ShouldBe(30);
        ExternalSsh.Command(new SshSettings { Client = SshClientKind.OpenSsh, KeepAliveSeconds = 0, TimeoutSeconds = 1, ExposeToNetwork = true, Hops = [new SshHop { Host = "h", Auth = SshAuth.Agent }] }, "db", 1, _ => null, "/h")
            .ShouldBe(new TunnelCommand { Enabled = true, Command = "ssh -N -T -o ExitOnForwardFailure=yes -o BatchMode=yes -o StrictHostKeyChecking=accept-new -o ConnectTimeout=1 -L 0.0.0.0:${localPort}:db:1 -p 22 h", StartTimeoutSeconds = 10 });

        var plink = ExternalSsh.Command(new SshSettings { Client = SshClientKind.Plink, Hops = [hop with { HostKeyFingerprint = "SHA256:abc" }] }, "db", 5432, Secret, "/home/u");
        plink.Command.ShouldBe("plink -batch -ssh -N -L 127.0.0.1:${localPort}:db:5432 -P 2222 -l me -i /home/u/.ssh/id -hostkey SHA256:abc bastion");
        ExternalSsh.Command(new SshSettings { Client = SshClientKind.Plink, Hops = [new SshHop { Host = "h", Auth = SshAuth.Password, KeyFile = string.Empty }] }, "db", 5432, Secret, "/h")
            .Command.ShouldBe("plink -batch -ssh -N -L 127.0.0.1:${localPort}:db:5432 -P 22 -pw \"p w\" h");
        ExternalSsh.Command(new SshSettings { Client = SshClientKind.Plink, Hops = [new SshHop { Host = "h", Auth = SshAuth.Password }] }, "db", 5432, _ => null, "/h")
            .Command.ShouldNotContain("-pw");
        Should.Throw<ConnectionException>(() => ExternalSsh.Command(new SshSettings { Client = SshClientKind.Plink, Hops = [hop, hop] }, "db", 5432, Secret, "/h")).Message.ShouldContain("one SSH host");
        Should.Throw<ConnectionException>(() => ExternalSsh.Command(new SshSettings { Hops = [new SshHop { Host = " " }] }, "db", 5432, Secret, "/h")).Message.ShouldContain("no host");
        Should.Throw<ArgumentNullException>(() => ExternalSsh.Command(null!, "db", 1, Secret, "/h"));
        Should.Throw<ArgumentNullException>(() => ExternalSsh.Command(new SshSettings(), "db", 1, null!, "/h"));
        ExternalSsh.Command(new SshSettings { Client = SshClientKind.Plink, Hops = [new SshHop { Host = "h", Auth = SshAuth.KeyFile }] }, "db", 1, _ => null, "/h")
            .Command.ShouldBe("plink -batch -ssh -N -L 127.0.0.1:${localPort}:db:1 -P 22 h");
        ExternalSsh.Command(new SshSettings { Client = SshClientKind.OpenSsh, Hops = [new SshHop { Host = "h", Auth = SshAuth.KeyFile }] }, "db", 1, _ => null, "/h")
            .Command.ShouldNotContain("-i ");
        ExternalSsh.Command(new SshSettings { Client = SshClientKind.OpenSsh, Hops = [new SshHop { Host = "h", KeyFile = "/keys/id" }] }, "db", 1, _ => null, "/h")
            .Command.ShouldContain("-i /keys/id");
        ExternalSsh.Quote("a\"b\\c").ShouldBe("\"a\\\"b\\\\c\"");
        ExternalSsh.Quote(string.Empty).ShouldBe("\"\"");
        Should.Throw<ArgumentNullException>(() => ExternalSsh.Quote(null!));
    }

    [Fact]
    [Feature("CONN-0326")]
    public async Task A_server_that_is_not_there_fails_before_anyone_is_asked_for_a_password()
    {
        var asked = 0;
        var (manager, driver, _, _) = Manager((_, _) =>
        {
            asked++;
            return Task.FromResult<PasswordAnswer?>(new PasswordAnswer("pw", false));
        });
        await using (manager)
        {
            var refused = Source() with { Host = "127.0.0.1", Port = Tunnels.FreePort(), PasswordSource = PasswordSource.Prompt };
            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(refused, cancellationToken: Ct))).Message.ShouldContain("Cannot reach 127.0.0.1");
            asked.ShouldBe(0);

            // A server that is there is asked for its password; a local socket is not checked.
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            await using (await manager.OpenAsync(refused with { Port = ((IPEndPoint)listener.LocalEndpoint).Port }, cancellationToken: Ct))
            {
                asked.ShouldBe(1);
            }

            await using (await manager.OpenAsync(refused with { Transport = Transport.Socket, SocketPath = "/nowhere" }, cancellationToken: Ct))
            {
                asked.ShouldBe(2);
            }

            // A transport the driver cannot use on this computer fails before the question, with the driver's reason.
            driver.Refused = @"\\.\pipe\sql\query";
            var pipe = refused with { Transport = Transport.Socket, SocketPath = driver.Refused };
            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(pipe, cancellationToken: Ct))).Message.ShouldBe($"{pipe.Name}: pipes need Windows.");
            asked.ShouldBe(2);
        }

        // Silence until the connect timeout (an address nobody answers on), and a cancelled check.
        var silent = await Should.ThrowAsync<ConnectionException>(() => ConnectionManager.ReachableAsync("10.255.255.1", 5432, 1, Ct));
        silent.Message.ShouldSatisfyAllConditions(m => (m.Contains("did not answer within 1 seconds", StringComparison.Ordinal) || m.Contains("Cannot reach", StringComparison.Ordinal)).ShouldBeTrue(m));
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => ConnectionManager.ReachableAsync("10.255.255.1", 5432, 0, cancel.Token));
    }

    [Fact]
    [Feature("CONN-0064", "CONN-0122")]
    public void Session_templates_and_display_names()
    {
        var source = new DataSource { Name = "${database}@${host}:${port} ${user} ${type} ${folder}", Host = "h", Port = 1, Database = "d", User = "u", Folder = "f", StartupScript = "SET a", DriverId = "x" };
        source.DisplayName.ShouldBe("d@h:1 u Development f");
        new DataSource { Name = "${port}${database}${user}" }.DisplayName.ShouldBeEmpty();
        new DataSource { Name = "plain" }.DisplayName.ShouldBe("plain");
        var applied = new SessionTemplate { Name = "ro", ReadOnly = true }.ApplyTo(source);
        applied.ShouldBe(source with { ReadOnly = true, SessionTemplateName = "ro" });
        applied.SecretKey.ShouldBe($"datasource:{source.Id:N}:template:ro:password");
        new SessionTemplate { Name = "t", User = "v", PasswordSource = PasswordSource.Prompt, StartupScript = "SET b", DriverId = "y" }.ApplyTo(source with { ReadOnly = true })
            .ShouldBe(source with { User = "v", PasswordSource = PasswordSource.Prompt, StartupScript = "SET b", DriverId = "y", ReadOnly = true, SessionTemplateName = "t" });
        source.AwsSecretKey.ShouldBe($"datasource:{source.Id:N}:aws-secret");
        Should.Throw<ArgumentNullException>(() => new SessionTemplate().ApplyTo(null!));
    }
}
