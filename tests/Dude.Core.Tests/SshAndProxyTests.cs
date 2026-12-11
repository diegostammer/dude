using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

public class SshConfigTests : IDisposable
{
    private readonly TempDir _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    [Feature("CONN-0028")]
    public void Resolves_aliases_with_first_value_wins_wildcards_and_negation()
    {
        var config = new SshConfig("""
            # global comment

            Host prod-* !prod-legacy
                HostName %h.example.com
                User deploy
                IdentityFile ~/.ssh/prod
                ServerAliveInterval 20
            Host prod-db
                User ignored-because-first-wins
                Port 2222
                IdentityFile ~/.ssh/extra
                ProxyJump ops@bastion:2200,second
            Match host prod-db
                User from-match-ignored
            Host *
                User fallback
                Port=22
                ProxyJump none
            junkline
            """);
        var db = config.Resolve("prod-db");
        db.HostName.ShouldBe("prod-db.example.com");
        db.User.ShouldBe("deploy");
        db.Port.ShouldBe(2222);
        db.IdentityFiles.ShouldBe(["~/.ssh/prod", "~/.ssh/extra"]);
        db.ProxyJump.ShouldBe(["ops@bastion:2200", "second"]);
        db.ServerAliveInterval.ShouldBe(20);

        var legacy = config.Resolve("prod-legacy");
        legacy.HostName.ShouldBeNull("negated patterns exclude the host");
        legacy.User.ShouldBe("fallback");
        legacy.ProxyJump.ShouldBeEmpty("ProxyJump none means no jump");
        legacy.ServerAliveInterval.ShouldBeNull();
        config.Resolve("other").IdentityFiles.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => config.Resolve(null!));
        Should.Throw<ArgumentNullException>(() => new SshConfig(null!));
    }

    [Fact]
    public void Follows_includes_relative_home_and_absolute()
    {
        var ssh = Directory.CreateDirectory(_home.Combine(".ssh")).FullName;
        var absolute = _home.Combine("absolute.conf");
        File.WriteAllText(Path.Combine(ssh, "config"), $"Include work.conf\nInclude ~/.ssh/home.conf\nInclude {absolute}\nInclude missing.conf\nHost late\n    User late-user\n");
        File.WriteAllText(Path.Combine(ssh, "work.conf"), "Host work\n    User worker\n");
        File.WriteAllText(Path.Combine(ssh, "home.conf"), "Host home\n    User homer\n");
        File.WriteAllText(absolute, "Host abs\n    User abs-user\n");
        var config = SshConfig.Load(_home.Path);
        config.Resolve("work").User.ShouldBe("worker");
        config.Resolve("home").User.ShouldBe("homer");
        config.Resolve("abs").User.ShouldBe("abs-user");
        config.Resolve("late").User.ShouldBe("late-user");
        SshConfig.Load(_home.Combine("nobody")).Resolve("x").User.ShouldBeNull();

        new SshConfig("Include elsewhere\nHost y\n  User kept").Resolve("y").User.ShouldBe("kept", "without a file reader, Include is skipped");
        var looping = new SshConfig("Include self", _ => "Include self\nHost x\n  User looped");
        looping.Resolve("x").User.ShouldBe("looped", "includes stop at a fixed depth");
    }

    [Fact]
    public void Parses_proxy_jump_entries_and_resolves_hops()
    {
        SshConfig.ParseJump("ops@bastion:2200").ShouldBe(new SshHop { Host = "bastion", Port = 2200, User = "ops" });
        SshConfig.ParseJump("bastion").ShouldBe(new SshHop { Host = "bastion" });
        Should.Throw<ArgumentNullException>(() => SshConfig.ParseJump(null!));

        var config = new SshConfig("""
            Host target
                HostName 10.0.0.5
                User app
                IdentityFile ~/.ssh/target
                ProxyJump jump
            Host jump
                HostName jump.example.com
                Port 2022
                User ops
                IdentityFile ~/.ssh/jump
            """);
        var hops = Tunnels.ResolveHops([new SshHop { Host = "target" }], config);
        hops.Select(h => (h.Host, h.Port, h.User, h.KeyFile)).ShouldBe([("jump.example.com", 2022, "ops", "~/.ssh/jump"), ("10.0.0.5", 22, "app", "~/.ssh/target")]);
        var explicitHop = Tunnels.ResolveHops([new SshHop { Host = "target", Port = 2200, User = "me", Auth = SshAuth.Password }], config);
        explicitHop[^1].ShouldBe(new SshHop { Host = "10.0.0.5", Port = 2200, User = "me", Auth = SshAuth.Password, KeyFile = null });
        Tunnels.ResolveHops([new SshHop { Host = "x" }], null).Single().Host.ShouldBe("x");
        var unknownJump = new SshConfig("Host app\n    ProxyJump gate:2201,ops@gate2");
        Tunnels.ResolveHops([new SshHop { Host = "app", KeyFile = "~/own", User = "u" }], unknownJump).Select(h => (h.Host, h.Port, h.User, h.KeyFile))
            .ShouldBe([("gate", 2201, null, null), ("gate2", 22, "ops", null), ("app", 22, "u", "~/own")]);
        Should.Throw<ArgumentNullException>(() => Tunnels.ResolveHops(null!, config));
    }
}

public class SshAgentTests
{
    /// <summary>An agent that answers each request with the next scripted reply.</summary>
    private sealed class ScriptedAgent(params byte[][] replies)
    {
        private readonly Queue<byte[]> _replies = new(replies);

        public List<byte[]> Requests { get; } = [];

        public Stream Connect()
        {
            var reply = _replies.Dequeue();
            return new Duplex(this, reply);
        }

        private sealed class Duplex(ScriptedAgent agent, byte[] reply) : MemoryStream
        {
            private readonly MemoryStream _out = new(Frame(reply));

            public override void Write(ReadOnlySpan<byte> buffer) => agent.Requests.Add(buffer[4..].ToArray());

            public override int Read(Span<byte> buffer) => _out.Read(buffer);

            public override int Read(byte[] buffer, int offset, int count) => _out.Read(buffer, offset, count);
        }
    }

    private static byte[] Frame(byte[] message)
    {
        var frame = new byte[4 + message.Length];
        BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
        message.CopyTo(frame, 4);
        return frame;
    }

    private static byte[] String(byte[] value)
    {
        var stream = new MemoryStream();
        SshAgent.WriteBytes(stream, value);
        return stream.ToArray();
    }

    private static byte[] KeyBlob(string algorithm) => [.. String(Encoding.ASCII.GetBytes(algorithm)), .. String([1, 2, 3])];

    private static byte[] Identities(params (string Algorithm, string Comment)[] keys)
    {
        var stream = new MemoryStream();
        stream.WriteByte(12);
        SshAgent.WriteUInt32(stream, (uint)keys.Length);
        foreach (var (algorithm, comment) in keys)
        {
            SshAgent.WriteBytes(stream, KeyBlob(algorithm));
            SshAgent.WriteBytes(stream, Encoding.UTF8.GetBytes(comment));
        }

        return stream.ToArray();
    }

    [Fact]
    [Feature("CONN-0068")]
    public void Lists_keys_and_signs_with_sha2_for_rsa()
    {
        var signature = String(Encoding.ASCII.GetBytes("rsa-sha2-256"));
        var script = new ScriptedAgent(Identities(("ssh-rsa", "laptop"), ("ssh-ed25519", "yubikey")), Identities(("ssh-rsa", "laptop"), ("ssh-ed25519", "yubikey")), [14, .. String(signature)]);
        var agent = new SshAgent(script.Connect);
        var keys = agent.ListIdentities();
        keys.Select(k => (k.Algorithm, k.Comment)).ShouldBe([("ssh-rsa", "laptop"), ("ssh-ed25519", "yubikey")]);

        var sources = agent.KeySources();
        var rsa = sources[0].HostKeyAlgorithms.Single();
        rsa.Name.ShouldBe("rsa-sha2-256");
        rsa.Data.ShouldBe(keys[0].PublicKeyBlob);
        sources[1].HostKeyAlgorithms.Single().Name.ShouldBe("ssh-ed25519");
        rsa.Sign([9, 9]).ShouldBe(signature);
        var request = script.Requests[^1];
        request[0].ShouldBe((byte)13);
        BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(request.Length - 4)).ShouldBe(SshAgent.RsaSha256Flag);
        Should.Throw<NotSupportedException>(() => rsa.VerifySignature([1], [2]));
        Should.Throw<ArgumentNullException>(() => agent.Sign(null!, []));
        Should.Throw<ArgumentNullException>(() => agent.Sign(keys[0], null!));
    }

    [Fact]
    public void Reports_refusals_and_garbage()
    {
        Should.Throw<ConnectionException>(() => new SshAgent(new ScriptedAgent([5]).Connect).ListIdentities()).Message.ShouldContain("refused");
        Should.Throw<ConnectionException>(() => new SshAgent(new ScriptedAgent([99]).Connect).ListIdentities()).Message.ShouldContain("Unexpected");
        Should.Throw<ConnectionException>(() => new SshAgent(new ScriptedAgent(Array.Empty<byte>()).Connect).ListIdentities());
        SshAgent.FromEnvironment(_ => null, windows: false).ShouldBeNull();
        SshAgent.FromEnvironment(_ => null, windows: true).ShouldNotBeNull();
        SshAgent.FromEnvironment(name => name == "SSH_AUTH_SOCK" ? "/tmp/agent.sock" : null, windows: false).ShouldNotBeNull();
        Should.Throw<ArgumentNullException>(() => SshAgent.FromEnvironment(null!, false));
    }

    [Fact]
    [Feature("CONN-0068")]
    public async Task The_agent_named_by_ssh_auth_sock_is_reached_through_its_socket()
    {
        using var dir = new TempDir();
        var path = dir.Combine("agent.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        var serving = Task.Run(async () =>
        {
            using var client = await listener.AcceptAsync(TestContext.Current.CancellationToken);
            var length = new byte[4];
            await client.ReceiveAsync(length, SocketFlags.None, TestContext.Current.CancellationToken);
            var request = new byte[BinaryPrimitives.ReadUInt32BigEndian(length)];
            await client.ReceiveAsync(request, SocketFlags.None, TestContext.Current.CancellationToken);
            await client.SendAsync(Frame(Identities()), SocketFlags.None, TestContext.Current.CancellationToken);
            return request[0];
        }, TestContext.Current.CancellationToken);

        var agent = SshAgent.FromEnvironment(name => name == "SSH_AUTH_SOCK" ? path : null, windows: false)!;
        agent.ListIdentities().ShouldBeEmpty();
        (await serving).ShouldBe((byte)11, "the identities were asked for");
    }
}

public class TunnelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ReadyRunner(string output, bool exits = false) : ICommandRunner
    {
        public string? Started { get; private set; }

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IRunningCommand Start(string command, Action<string> onOutput)
        {
            Started = command;
            onOutput(output);
            return new Running(exits);
        }

        private sealed class Running(bool exited) : IRunningCommand
        {
            public bool HasExited => exited;

            public int? ExitCode => exited ? 1 : null;

            public void Dispose()
            {
            }
        }
    }

    /// <summary>A tunnel program that, on its first <paramref name="lost"/> starts, finds its port taken (by another program when <paramref name="taken"/>) and exits.</summary>
    private sealed class PortLosingRunner(int lost, bool taken = true) : ICommandRunner, IDisposable
    {
        private readonly List<TcpListener> _others = [];

        public List<string> Started { get; } = [];

        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IRunningCommand Start(string command, Action<string> onOutput)
        {
            Started.Add(command);
            if (Started.Count > lost)
            {
                onOutput("ready");
                return new Running(false);
            }

            if (taken)
            {
                var other = new TcpListener(IPAddress.Loopback, int.Parse(command.Split(' ')[^1], System.Globalization.CultureInfo.InvariantCulture));
                other.Start();
                _others.Add(other);
            }

            onOutput("bind: address already in use");
            return new Running(true);
        }

        public void Dispose() => _others.ForEach(o => o.Dispose());

        private sealed class Running(bool exited) : IRunningCommand
        {
            public bool HasExited => exited;

            public int? ExitCode => exited ? 1 : null;

            public void Dispose()
            {
            }
        }
    }

    [Fact]
    [Feature("CONN-0216")]
    public async Task A_tunnel_command_whose_free_port_is_taken_before_it_listens_starts_again_on_another()
    {
        var variables = new ConnectionVariables(new FakePlatform(), new DataSource { Name = "x" });
        var command = new TunnelCommand { Enabled = true, Command = "forward ${localPort}", ReadyText = "ready" };

        // Another program takes the port DUDE chose before the command listens on it: the command starts on another port.
        using (var once = new PortLosingRunner(1))
        {
            await using var tunnel = await Tunnels.StartCommandAsync(command, once, variables, Ct);
            once.Started.Count.ShouldBe(2);
            once.Started[1].ShouldBe($"forward {tunnel.Port}");
            once.Started[0].ShouldNotBe(once.Started[1]);
        }

        // Every port it is given is taken: it gives up after a few, with the command's own words.
        using (var always = new PortLosingRunner(int.MaxValue))
        {
            (await Should.ThrowAsync<ConnectionException>(() => Tunnels.StartCommandAsync(command, always, variables, Ct)))
                .Message.ShouldBe("The tunnel command exited (code 1) before it was ready:\nbind: address already in use");
            always.Started.Count.ShouldBe(Tunnels.PortAttempts);
        }

        // The data source's own port is never swapped for another.
        using (var fixedPort = new PortLosingRunner(1))
        {
            await Should.ThrowAsync<ConnectionException>(() => Tunnels.StartCommandAsync(command, fixedPort, variables, Ct, Tunnels.FreePort()));
            fixedPort.Started.Count.ShouldBe(1);
        }

        // A command that exits for any other reason, its port still free, is not started again.
        using (var failing = new PortLosingRunner(1, taken: false))
        {
            await Should.ThrowAsync<ConnectionException>(() => Tunnels.StartCommandAsync(command, failing, variables, Ct));
            failing.Started.Count.ShouldBe(1);
        }
    }

    [Fact]
    public async Task Ssh_tunnels_check_their_settings_before_connecting()
    {
        var empty = new SshTunnelRequest { Settings = new SshSettings { Enabled = true } };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(empty, "db", 5432, Ct))).Message.ShouldContain("no host");
        var noUser = empty with { Settings = new SshSettings { Hops = [new SshHop { Host = "h" }] } };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(noUser, "db", 5432, Ct))).Message.ShouldContain("No SSH user");
        using var home = new TempDir();
        var noKeys = empty with { Settings = new SshSettings { Hops = [new SshHop { Host = "h", User = "u" }] }, HomeDirectory = home.Path };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(noKeys, "db", 5432, Ct))).Message.ShouldContain("none was found in ~/.ssh");
        var badKey = noKeys with { Settings = new SshSettings { Hops = [new SshHop { Host = "h", User = "u", KeyFile = "~/missing" }] } };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(badKey, "db", 5432, Ct))).Message.ShouldContain("Cannot read the SSH key");
        var absoluteKey = noKeys with { Settings = new SshSettings { Hops = [new SshHop { Host = "h", User = "u", KeyFile = home.Combine("missing") }] } };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(absoluteKey, "db", 5432, Ct))).Message.ShouldContain(home.Combine("missing"));
        empty.TrustNewHostKey("h", "SHA256:x").ShouldBeTrue("a tunnel opened on its own trusts a key it sees first");
        var noAgent = empty with { Settings = new SshSettings { Hops = [new SshHop { Host = "h", User = "u", Auth = SshAuth.Agent }] } };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(noAgent, "db", 5432, Ct))).Message.ShouldContain("No SSH agent is running");
        await Should.ThrowAsync<ArgumentNullException>(() => Tunnels.OpenSshAsync(null!, "db", 5432, Ct));
    }

    [Fact]
    public async Task Proxy_relays_and_command_tunnels_describe_themselves()
    {
        Should.Throw<ArgumentException>(() => Tunnels.OpenProxy(new ProxySettings(), null, "db", 5432));
        Should.Throw<ArgumentNullException>(() => Tunnels.OpenProxy(null!, null, "db", 5432));
        var relay = Tunnels.OpenProxy(new ProxySettings { Kind = ProxyKind.Http, Host = "proxy", Port = 3128 }, null, "db", 5432);
        relay.IsAlive.ShouldBeTrue();
        relay.Host.ShouldBe("127.0.0.1");
        relay.Port.ShouldBeGreaterThan(0);
        relay.Description.ShouldBe("Http proxy proxy:3128 → db:5432");
        await relay.DisposeAsync();
        relay.IsAlive.ShouldBeFalse();

        var runner = new ReadyRunner("listening: READY");
        var variables = new ConnectionVariables(new FakePlatform(), new DataSource { Name = "x" });
        await using var tunnel = await Tunnels.StartCommandAsync(new TunnelCommand { Enabled = true, Command = "forward ${localPort}", ReadyText = "ready" }, runner, variables, Ct);
        runner.Started.ShouldBe($"forward {tunnel.Port}");
        tunnel.Description.ShouldBe($"Command tunnel on port {tunnel.Port}: forward {tunnel.Port}");
        tunnel.IsAlive.ShouldBeTrue();
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => Tunnels.StartCommandAsync(new TunnelCommand { Command = "x", ReadyText = "never" }, new ReadyRunner("nothing"), variables, cancel.Token));
        var fixedPort = Tunnels.FreePort();
        await using (var onPort = await Tunnels.StartCommandAsync(new TunnelCommand { Enabled = true, Command = "forward ${localPort}", ReadyText = "ready" }, runner, variables, Ct, fixedPort))
        {
            onPort.Port.ShouldBe(fixedPort, "the data source's own local port");
        }

        // A command that never gets ready: by its text, or by its port when it names no text.
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.StartCommandAsync(new TunnelCommand { Command = "x", ReadyText = "never", StartTimeoutSeconds = 1 }, new ReadyRunner("starting"), variables, Ct)))
            .Message.ShouldBe("The tunnel command was not ready within 1 seconds:\nstarting");
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.StartCommandAsync(new TunnelCommand { Command = "x", StartTimeoutSeconds = 0 }, new ReadyRunner("starting"), variables, Ct)))
            .Message.ShouldStartWith("The tunnel command was not ready within 0 seconds");

        await Should.ThrowAsync<ArgumentNullException>(() => Tunnels.StartCommandAsync(null!, runner, variables, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => Tunnels.StartCommandAsync(new TunnelCommand(), null!, variables, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => Tunnels.StartCommandAsync(new TunnelCommand(), runner, null!, Ct));
    }

    [Fact]
    public async Task A_server_that_does_not_speak_ssh_fails_the_tunnel()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var server = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                await client.GetStream().WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray(), Ct);
            }, Ct);
            var request = new SshTunnelRequest
            {
                Settings = new SshSettings { KeepAliveSeconds = 0, TimeoutSeconds = 5, UseSshConfig = false, Hops = [new SshHop { Host = "127.0.0.1", Port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port, User = "me", Auth = SshAuth.Password }] },
            };
            await Should.ThrowAsync<Renci.SshNet.Common.SshConnectionException>(() => Tunnels.OpenSshAsync(request, "db", 5432, Ct));
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    [Feature("CONN-0141")]
    public async Task Ssh_through_a_proxy_that_fails_reports_the_proxy()
    {
        var request = new SshTunnelRequest
        {
            Settings = new SshSettings { KeepAliveSeconds = 0, TimeoutSeconds = 5, UseSshConfig = false, Hops = [new SshHop { Host = "bastion", User = "me", Auth = SshAuth.Password }] },
            Proxy = new ProxySettings { Kind = ProxyKind.Socks5, Host = "127.0.0.1", Port = Tunnels.FreePort() },
        };
        (await Should.ThrowAsync<ConnectionException>(() => Tunnels.OpenSshAsync(request, "db", 5432, Ct))).Message.ShouldStartWith("The proxy in front of bastion failed: ");
    }

    /// <summary>A proxy that accepts one connection, answers its handshake and then echoes what it gets.</summary>
    private static async Task<byte[]> EchoProxyAsync(TcpListener listener, ProxyKind kind)
    {
        using var client = await listener.AcceptTcpClientAsync(Ct);
        var stream = client.GetStream();
        var received = new MemoryStream();
        if (kind == ProxyKind.Socks5)
        {
            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting, Ct);
            await stream.WriteAsync(new byte[] { 5, 0 }, Ct);
            var head = new byte[5];
            await stream.ReadExactlyAsync(head, Ct);
            var rest = new byte[head[4] + 2];
            await stream.ReadExactlyAsync(rest, Ct);
            received.Write(rest.AsSpan(0, head[4]));
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, Ct);
        }
        else if (kind == ProxyKind.Http)
        {
            var one = new byte[1];
            while (!Encoding.ASCII.GetString(received.ToArray()).EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await stream.ReadExactlyAsync(one, Ct);
                received.Write(one);
            }

            await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), Ct);
        }

        var buffer = new byte[4];
        await stream.ReadExactlyAsync(buffer, Ct);
        await stream.WriteAsync(buffer, Ct);
        return received.ToArray();
    }

    [Theory]
    [InlineData(ProxyKind.Socks5, "db")]
    [InlineData(ProxyKind.Http, "CONNECT db:5432 HTTP/1.1")]
    [Feature("CONN-0141")]
    public async Task A_proxy_relay_carries_a_connection_through_the_proxy(ProxyKind kind, string handshake)
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var proxy = EchoProxyAsync(listener, kind);
            await using var relay = Tunnels.OpenProxy(new ProxySettings { Kind = kind, Host = "127.0.0.1", Port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port }, null, "db", 5432);
            using var client = new TcpClient();
            await client.ConnectAsync(relay.Host, relay.Port, Ct);
            var stream = client.GetStream();
            await stream.WriteAsync("ping"u8.ToArray(), Ct);
            var echo = new byte[4];
            await stream.ReadExactlyAsync(echo, Ct);
            Encoding.ASCII.GetString(echo).ShouldBe("ping");
            Encoding.ASCII.GetString(await proxy).ShouldStartWith(handshake);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    [Feature("CONN-0026")]
    public async Task A_tunnel_shared_with_the_network_relays_from_every_interface_to_its_local_port()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var target = EchoProxyAsync(listener, ProxyKind.None);
            var targetPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var port = Tunnels.FreePort();
            await using var relay = Tunnels.OpenNetworkRelay(port, targetPort);
            (relay.Port, relay.Description).ShouldBe((port, $"Relay on port {port} → 127.0.0.1:{targetPort}"));
            using var client = new TcpClient();
            await client.ConnectAsync(relay.Host, relay.Port, Ct);
            await client.GetStream().WriteAsync("ping"u8.ToArray(), Ct);
            var echo = new byte[4];
            await client.GetStream().ReadExactlyAsync(echo, Ct);
            Encoding.ASCII.GetString(echo).ShouldBe("ping");
            (await target).ShouldBeEmpty("no handshake without a proxy");
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>A stream that replays a proxy's scripted answers and records what the client sent.</summary>
    private sealed class ProxyStream(byte[] answers) : Stream
    {
        private readonly MemoryStream _in = new(answers);

        public MemoryStream Sent { get; } = new();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Sent.Write(buffer, offset, count);
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(4, 16)]
    [InlineData(3, 9)]
    public async Task Socks5_handshake_reads_every_bound_address_type(byte addressType, int addressLength)
    {
        byte[] bound = addressType == 3 ? [8, .. new byte[8]] : new byte[addressLength];
        var stream = new ProxyStream([5, 0, 5, 0, 0, addressType, .. bound, 0, 80, 42]);
        await ProxyHandshake.Socks5Async(stream, "db", 5432, null, null, Ct);
        stream.ReadByte().ShouldBe(42, "the handshake consumed exactly the reply");
        stream.Sent.ToArray()[..3].ShouldBe([5, 1, 0]);
    }

    [Fact]
    [Feature("CONN-0141")]
    public async Task Socks5_handshake_logs_in_and_reports_failures()
    {
        var withLogin = new ProxyStream([5, 2, 1, 0, 5, 0, 0, 1, 0, 0, 0, 0, 0, 0]);
        await ProxyHandshake.Socks5Async(withLogin, "db", 5432, "ann", "pw", Ct);
        withLogin.Sent.ToArray()[..4].ShouldBe([5, 2, 0, 2]);
        var unasked = new ProxyStream([5, 2, 1, 0, 5, 0, 0, 1, 0, 0, 0, 0, 0, 0]);
        await ProxyHandshake.Socks5Async(unasked, "db", 5432, null, null, Ct);
        unasked.Sent.ToArray()[3..6].ShouldBe([1, 0, 0], "a proxy that wants a login it was not offered gets an empty one");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.Socks5Async(new ProxyStream([5, 0xFF]), "db", 1, null, null, Ct))).Message.ShouldContain("none of DUDE's login methods");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.Socks5Async(new ProxyStream([4, 0]), "db", 1, null, null, Ct))).Message.ShouldContain("login methods");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.Socks5Async(new ProxyStream([5, 2, 1, 1]), "db", 1, "ann", null, Ct))).Message.ShouldContain("rejected the user name");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.Socks5Async(new ProxyStream([5, 0, 5, 4, 0, 1]), "db", 1, null, null, Ct))).Message.ShouldContain("reply 4");
        await Should.ThrowAsync<ArgumentNullException>(() => ProxyHandshake.Socks5Async(null!, "db", 1, null, null, Ct));
    }

    [Fact]
    public async Task Http_connect_handshake_sends_credentials_and_reports_refusals()
    {
        var ok = new ProxyStream("HTTP/1.1 200 Connection established\r\nVia: test\r\n\r\n"u8.ToArray());
        await ProxyHandshake.HttpConnectAsync(ok, "db", 5432, "ann", "pw", Ct);
        Encoding.ASCII.GetString(ok.Sent.ToArray()).ShouldContain("Proxy-Authorization: Basic " + Convert.ToBase64String("ann:pw"u8.ToArray()));
        var anonymous = new ProxyStream("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
        await ProxyHandshake.HttpConnectAsync(anonymous, "db", 5432, null, null, Ct);
        Encoding.ASCII.GetString(anonymous.Sent.ToArray()).ShouldNotContain("Authorization");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.HttpConnectAsync(new ProxyStream("HTTP/1.1 407 Auth\r\n\r\n"u8.ToArray()), "db", 1, null, null, Ct))).Message.ShouldContain("407");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.HttpConnectAsync(new ProxyStream("HTTP/1.1"u8.ToArray()), "db", 1, null, null, Ct))).Message.ShouldContain("closed");
        (await Should.ThrowAsync<ConnectionException>(() => ProxyHandshake.HttpConnectAsync(new ProxyStream("garbage\r\n\r\n"u8.ToArray()), "db", 1, null, null, Ct))).Message.ShouldContain("refused");
        await Should.ThrowAsync<ArgumentNullException>(() => ProxyHandshake.HttpConnectAsync(null!, "db", 1, null, null, Ct));
    }
}

public class ConnectionManagerUnitTests
{
    private sealed class StubDriver : IDriver
    {
        public DriverInfo Info { get; } = new() { Id = "stub", Name = "Stub", UrlSchemes = ["stub"] };

        public SqlDialect Dialect { get; } = new() { Name = "stub" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "stub" };

        public string BuildUrl(ConnectionSettings settings) => "stub://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    [Feature("CONN-0169")]
    public void Registry_finds_drivers_by_id_and_url()
    {
        var registry = new DriverRegistry().Register(new StubDriver());
        registry.All.Single().Info.Id.ShouldBe("stub");
        registry.Get("STUB").Info.Name.ShouldBe("Stub");
        registry.ForUrl("stub://host/db")!.Info.Id.ShouldBe("stub");
        registry.ForUrl("mysql://host").ShouldBeNull();
        Should.Throw<ConnectionException>(() => registry.Get("oracle")).Message.ShouldContain("No driver");
        Should.Throw<ArgumentNullException>(() => registry.Register(null!));
    }

    [Fact]
    [Feature("CONN-0146", "CONN-0327")]
    public void Shared_profiles_replace_network_and_credentials()
    {
        using var dir = new TempDir();
        var store = new DataSourceStore(dir.Combine("ds.json"));
        var network = store.SaveNetworkProfile(new NetworkProfile { Name = "eu", Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "bastion" }] }, Proxy = new ProxySettings { Kind = ProxyKind.Socks5 } });
        var credentials = store.SaveCredentialProfile(new CredentialProfile { Name = "ro", User = "reader", PasswordSource = PasswordSource.Prompt });
        var source = new DataSource { Name = "s", User = "own", NetworkProfileId = network.Id, CredentialProfileId = credentials.Id };
        var effective = ConnectionManager.Effective(source, store);
        effective.Ssh.Hops.Single().Host.ShouldBe("bastion");
        effective.Proxy.Kind.ShouldBe(ProxyKind.Socks5);
        effective.User.ShouldBe("reader");
        effective.PasswordSource.ShouldBe(PasswordSource.Prompt);
        var noUser = store.SaveCredentialProfile(new CredentialProfile { Name = "pw only", PasswordSource = PasswordSource.PgPass });
        ConnectionManager.Effective(source with { CredentialProfileId = noUser.Id }, store).User.ShouldBe("own");
        ConnectionManager.Effective(source, null).ShouldBe(source);
        ConnectionManager.ProxySecretKey(source).ShouldBe($"datasource:{source.Id:N}:proxy");
        Should.Throw<ArgumentNullException>(() => ConnectionManager.Effective(null!, store));
        Should.Throw<ArgumentNullException>(() => ConnectionManager.ProxySecretKey(null!));
    }

    [Fact]
    public async Task Manager_checks_its_arguments()
    {
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        await using var manager = new ConnectionManager(new DriverRegistry(), new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform, new SessionSecretStore());
        await Should.ThrowAsync<ArgumentNullException>(() => manager.OpenAsync(null!, cancellationToken: TestContext.Current.CancellationToken));
        await Should.ThrowAsync<ArgumentNullException>(() => manager.TestAsync(null!, cancellationToken: TestContext.Current.CancellationToken));
        await Should.ThrowAsync<ArgumentNullException>(() => manager.ReconnectAsync(null!, cancellationToken: TestContext.Current.CancellationToken));
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(new DataSource { Name = "x", DriverId = "none" }, cancellationToken: TestContext.Current.CancellationToken))).Message.ShouldContain("No driver");
    }
}
