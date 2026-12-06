using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Core.Settings;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;
using ConnectionProxy = Dude.Core.Connections.ProxySettings;
using GlobalProxySettings = Dude.Core.Settings.ProxySettings;

namespace Dude.Core.Tests;

/// <summary>Global defaults applied to every connection: trusted certificates, the global proxy, shared profiles.</summary>
public class ConnectionDefaultsTests
{
    /// <summary>Opens fake sessions and records the settings each connect was given.</summary>
    private sealed class RecordingDriver : IDriver
    {
        public List<ConnectionSettings> Opened { get; } = [];

        public DriverInfo Info { get; } = new() { Id = "rec", Name = "Recording", DefaultPort = 7000 };

        public SqlDialect Dialect { get; } = new() { Name = "rec" };

        public Func<string, ConnectionSettings> Parse { get; set; } = _ => new() { DriverId = "rec" };

        public ConnectionSettings ParseUrl(string url) => Parse(url);

        public string BuildUrl(ConnectionSettings settings) => "rec://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            return Task.FromResult<IDbSession>(new FakeSession());
        }
    }

    private static (ConnectionManager Manager, RecordingDriver Driver, SessionSecretStore Secrets) Manager(
        Func<IReadOnlyList<string>>? trusted = null, Func<string, ProxyChoice?>? proxy = null, FakePlatform? platform = null)
    {
        platform ??= new FakePlatform();
        var driver = new RecordingDriver();
        var secrets = new SessionSecretStore();
        var runner = new ShellCommandRunner(platform);
        var registry = new DriverRegistry().Register(driver);
        var credentials = new CredentialResolver(secrets, new SessionSecretStore(), platform, runner);
        var manager = trusted is null && proxy is null
            ? new ConnectionManager(registry, credentials, runner, platform, secrets) // the built-in defaults: nothing trusted, no proxy
            : new ConnectionManager(registry, credentials, runner, platform, secrets)
            {
                TrustedCertificates = trusted ?? (() => []),
                DefaultProxy = proxy ?? (_ => null),
            };
        return (manager, driver, secrets);
    }

    private static DataSource Source(string host = "db.example.com") => new() { Name = "s", DriverId = "rec", Host = host, PasswordSource = PasswordSource.None };

    [Fact]
    [Feature("CONN-0140", "ADMN-0037")]
    public async Task Trusted_certificates_reach_every_connection_with_paths_expanded()
    {
        var (defaults, plainDriver, _) = Manager();
        await using (defaults)
        {
            await using var plain = await defaults.OpenAsync(Source(), cancellationToken: TestContext.Current.CancellationToken);
            plainDriver.Opened.Single().Tls.TrustedCertificates.ShouldBeEmpty();
        }

        var (manager, driver, secrets) = Manager(trusted: () => ["~/corp-ca.pem", "/etc/ca/root.pem"]);
        await using (manager)
        {
            var source = Source() with { Tls = new TlsSettings { Mode = TlsMode.VerifyFull, ClientKey = "~/key.pem" } };
            secrets.Set(ConnectionManager.TlsKeySecretKey(source), "key-pass");
            await using var connection = await manager.OpenAsync(source, cancellationToken: TestContext.Current.CancellationToken);
            var tls = driver.Opened.Single().Tls;
            tls.TrustedCertificates.ShouldBe(["/home/user/corp-ca.pem", "/etc/ca/root.pem"]);
            tls.ClientKey.ShouldBe("/home/user/key.pem");
            tls.ClientKeyPassword.ShouldBe("key-pass");
        }

        ConnectionManager.TlsKeySecretKey(Source() with { Id = Guid.Empty }).ShouldBe($"datasource:{Guid.Empty:N}:tls-key");
        Should.Throw<ArgumentNullException>(() => ConnectionManager.TlsKeySecretKey(null!));
    }

    [Fact]
    [Feature("CONN-0069", "CONN-0070")]
    public async Task A_key_password_of_the_data_source_wins_and_the_system_store_stays_out_when_turned_off()
    {
        var (manager, driver, secrets) = Manager();
        await using (manager)
        {
            var source = Source() with { Tls = new TlsSettings { Mode = TlsMode.VerifyFull, ClientKeyPassword = "inline", UseSystemTrustStore = false } };
            secrets.Set(ConnectionManager.TlsKeySecretKey(source), "stored");
            await using var connection = await manager.OpenAsync(source, cancellationToken: TestContext.Current.CancellationToken);
            var tls = driver.Opened.Single().Tls;
            tls.ClientKeyPassword.ShouldBe("inline");
            tls.UseSystemTrustStore.ShouldBeFalse();
        }
    }

    [Fact]
    [Feature("CONN-0142", "CONN-0081")]
    public async Task The_default_proxy_applies_only_where_the_data_source_has_no_route_of_its_own()
    {
        var asked = new List<string>();
        var global = new ProxyChoice(new ConnectionProxy { Kind = ProxyKind.Http, Host = "proxy.corp", Port = 3128, User = "me" }, "pw");
        var (manager, driver, secrets) = Manager(proxy: host =>
        {
            asked.Add(host);
            return host.EndsWith(".internal", StringComparison.Ordinal) ? null : global;
        });
        await using (manager)
        {
            // Through the default proxy: the driver is pointed at the local relay.
            await using (var viaProxy = await manager.OpenAsync(Source(), cancellationToken: TestContext.Current.CancellationToken))
            {
                viaProxy.Tunnels.ShouldHaveSingleItem().Description.ShouldContain("proxy.corp:3128");
                driver.Opened[^1].Host.ShouldBe("127.0.0.1");
            }

            // A bypassed host connects directly.
            await using (var direct = await manager.OpenAsync(Source("pg.internal"), cancellationToken: TestContext.Current.CancellationToken))
            {
                direct.Tunnels.ShouldBeEmpty();
                driver.Opened[^1].Host.ShouldBe("pg.internal");
            }

            // The data source's own proxy wins, with its own password; a local socket never uses the default proxy.
            var own = Source() with { Proxy = new ConnectionProxy { Kind = ProxyKind.Socks5, Host = "socks.local", Port = 1080 } };
            secrets.Set(ConnectionManager.ProxySecretKey(own), "own-pw");
            await using (var ownProxy = await manager.OpenAsync(own, cancellationToken: TestContext.Current.CancellationToken))
            {
                ownProxy.Tunnels.ShouldHaveSingleItem().Description.ShouldContain("socks.local:1080");
            }

            await using (var socket = await manager.OpenAsync(Source() with { Transport = Transport.Socket, SocketPath = "/run/pg" }, cancellationToken: TestContext.Current.CancellationToken))
            {
                socket.Tunnels.ShouldBeEmpty();
            }

            asked.ShouldBe(["db.example.com", "pg.internal"]);

            // The first SSH hop is what goes through the proxy; with no hop the database host is asked.
            var ssh = Source() with { Ssh = new SshSettings { Enabled = true, TimeoutSeconds = 1, Hops = [new SshHop { Host = "bastion.internal", Port = 1, User = "u", Auth = SshAuth.Password }] } };
            await Should.ThrowAsync<Exception>(() => manager.OpenAsync(ssh, cancellationToken: TestContext.Current.CancellationToken));
            asked[^1].ShouldBe("bastion.internal");
            await Should.ThrowAsync<Exception>(() => manager.OpenAsync(ssh with { Ssh = ssh.Ssh with { Hops = [] } }, cancellationToken: TestContext.Current.CancellationToken));
            asked[^1].ShouldBe("db.example.com");
        }
    }

    [Fact]
    [Feature("CONN-0142")]
    public void Global_proxy_setting_becomes_an_http_proxy_except_for_bypassed_hosts()
    {
        var settings = new GlobalProxySettings { Mode = ProxyMode.Manual, Host = " proxy.corp ", Port = 3128, User = " me ", Bypass = ["localhost", "*.internal", "10.0.?.1", " "] };
        var proxy = GlobalProxy.For(settings, "db.example.com").ShouldNotBeNull();
        proxy.ShouldBe(new ConnectionProxy { Kind = ProxyKind.Http, Host = "proxy.corp", Port = 3128, User = "me" });
        GlobalProxy.For(settings, "PG.Internal").ShouldBeNull();
        GlobalProxy.For(settings, "10.0.5.1").ShouldBeNull();
        GlobalProxy.For(settings, "localhost").ShouldBeNull();
        GlobalProxy.For(settings, "10.0.55.1").ShouldNotBeNull();
        settings.User = "  ";
        GlobalProxy.For(settings, "db").ShouldNotBeNull().User.ShouldBeNull();
        settings.Host = " ";
        GlobalProxy.For(settings, "db").ShouldBeNull();
        settings.Host = "proxy";
        settings.Mode = ProxyMode.System;
        GlobalProxy.For(settings, "db").ShouldBeNull();
        settings.Mode = ProxyMode.None;
        GlobalProxy.For(settings, "db").ShouldBeNull();
        GlobalProxy.SecretKey.ShouldBe("settings:proxy:password");
        Should.Throw<ArgumentNullException>(() => GlobalProxy.For(null!, "db"));
        Should.Throw<ArgumentNullException>(() => GlobalProxy.For(settings, null!));
        Should.Throw<ArgumentNullException>(() => GlobalProxy.Bypassed(null!, "db"));
        Should.Throw<ArgumentNullException>(() => GlobalProxy.Bypassed([], null!));
    }

    [Fact]
    [Feature("CONN-0146", "CONN-0327")]
    public void Deleting_a_shared_profile_leaves_its_settings_on_the_data_sources_that_used_it()
    {
        using var dir = new TempDir();
        var store = new DataSourceStore(dir.Combine("ds.json"));
        var network = store.SaveNetworkProfile(new NetworkProfile
        {
            Name = "eu",
            Ssh = new SshSettings { Enabled = true, Hops = [new SshHop { Host = "bastion" }] },
            Proxy = new ConnectionProxy { Kind = ProxyKind.Socks5, Host = "socks" },
            Tunnel = new TunnelCommand { Command = "x" },
        });
        var credentials = store.SaveCredentialProfile(new CredentialProfile { Name = "ro", User = "reader", PasswordSource = PasswordSource.Prompt });
        var noUser = store.SaveCredentialProfile(new CredentialProfile { Name = "pgpass", PasswordSource = PasswordSource.PgPass });
        var a = store.Save(new DataSource { Name = "a", User = "own", NetworkProfileId = network.Id, CredentialProfileId = credentials.Id });
        var b = store.Save(new DataSource { Name = "b", User = "own-b", CredentialProfileId = noUser.Id });
        var c = store.Save(new DataSource { Name = "c" });
        var changes = 0;
        store.Changed += (_, _) => changes++;

        store.RemoveNetworkProfile(network.Id).ShouldBeTrue();
        store.NetworkProfiles.ShouldBeEmpty();
        var movedA = store.Find(a.Id)!;
        movedA.NetworkProfileId.ShouldBeNull();
        movedA.Ssh.Hops.Single().Host.ShouldBe("bastion");
        movedA.Proxy.Host.ShouldBe("socks");
        movedA.Tunnel.Command.ShouldBe("x");
        store.Find(c.Id)!.Ssh.Enabled.ShouldBeFalse();
        store.RemoveNetworkProfile(network.Id).ShouldBeFalse();

        store.RemoveCredentialProfile(credentials.Id).ShouldBeTrue();
        store.RemoveCredentialProfile(noUser.Id).ShouldBeTrue();
        store.CredentialProfiles.ShouldBeEmpty();
        store.Find(a.Id)!.ShouldSatisfyAllConditions(s => s.CredentialProfileId.ShouldBeNull(), s => s.User.ShouldBe("reader"), s => s.PasswordSource.ShouldBe(PasswordSource.Prompt));
        store.Find(b.Id)!.ShouldSatisfyAllConditions(s => s.User.ShouldBe("own-b"), s => s.PasswordSource.ShouldBe(PasswordSource.PgPass));
        store.RemoveCredentialProfile(Guid.NewGuid()).ShouldBeFalse();
        changes.ShouldBe(3);

        // The deletions are saved.
        new DataSourceStore(store.File).Find(a.Id)!.Ssh.Hops.Single().Host.ShouldBe("bastion");
    }

    [Fact]
    [Feature("CONN-0028")]
    public void Ssh_config_lists_its_host_aliases()
    {
        var config = new SshConfig("""
            Host prod-db bastion
                User deploy
            Host *.example.com !legacy prod-?
                User x
            Match host anything
                User y
            Host BASTION
                Port 2222
            """);
        config.Hosts.ShouldBe(["prod-db", "bastion"]);
        new SshConfig(string.Empty).Hosts.ShouldBeEmpty();
    }

    [Fact]
    [Feature("CONN-0045", "CONN-0168", "CONN-0080")]
    public async Task A_url_only_data_source_connects_with_its_url_and_the_application_name_is_optional()
    {
        var (manager, driver, _) = Manager();
        await using (manager)
        {
            var parsed = new List<string>();
            driver.Parse = url =>
            {
                parsed.Add(url);
                return url.Contains("bad", StringComparison.Ordinal)
                    ? throw new FormatException("no host")
                    : new ConnectionSettings
                    {
                        DriverId = "rec",
                        Host = "url-host",
                        Port = 6543,
                        Database = "url-db",
                        User = "url-user",
                        Tls = new TlsSettings { Mode = TlsMode.Require },
                        ConnectTimeoutSeconds = 4,
                        Properties = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" },
                    };
            };
            var source = Source() with
            {
                Url = " rec://somewhere/${datasource.name} ",
                Properties = new(StringComparer.OrdinalIgnoreCase) { ["b"] = "own" },
                SendApplicationName = false,
            };
            await using (await manager.OpenAsync(source, cancellationToken: TestContext.Current.CancellationToken))
            {
                var settings = driver.Opened[^1];
                parsed[^1].ShouldBe("rec://somewhere/s");
                settings.Host.ShouldBe("url-host");
                settings.Port.ShouldBe(6543);
                settings.Database.ShouldBe("url-db");
                settings.User.ShouldBe("url-user");
                settings.Tls.Mode.ShouldBe(TlsMode.Require);
                settings.ConnectTimeoutSeconds.ShouldBe(4);
                settings.Properties.ShouldBe(new Dictionary<string, string> { ["a"] = "1", ["b"] = "own" }, ignoreOrder: true);
                settings.ApplicationName.ShouldBeNull();
            }

            // The data source's own user wins; the application name is sent by default.
            await using (await manager.OpenAsync(source with { User = "own-user", SendApplicationName = true }, cancellationToken: TestContext.Current.CancellationToken))
            {
                driver.Opened[^1].User.ShouldBe("own-user");
                driver.Opened[^1].ApplicationName.ShouldBe("DUDE");
            }

            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(source with { Url = "rec://bad" }, cancellationToken: TestContext.Current.CancellationToken)))
                .Message.ShouldContain("no host");
            ConnectionManager.FromUrl(Source() with { Url = " " }, driver, new FakePlatform()).Url.ShouldBe(" ");
            Should.Throw<ArgumentNullException>(() => ConnectionManager.FromUrl(null!, driver, new FakePlatform()));
            Should.Throw<ArgumentNullException>(() => ConnectionManager.FromUrl(Source(), null!, new FakePlatform()));
        }
    }

    [Fact]
    [Feature("ADMN-0007")]
    public async Task A_locked_manager_refuses_to_connect_until_unlocked()
    {
        var platform = new FakePlatform();
        var driver = new RecordingDriver();
        var secrets = new SessionSecretStore();
        var runner = new ShellCommandRunner(platform);
        var unlocked = false;
        await using var manager = new ConnectionManager(new DriverRegistry().Register(driver), new CredentialResolver(secrets, new SessionSecretStore(), platform, runner), runner, platform, secrets)
        {
            Unlock = (_, _) => Task.FromResult(unlocked),
        };
        (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(Source(), cancellationToken: TestContext.Current.CancellationToken))).Message.ShouldContain("PIN");
        driver.Opened.ShouldBeEmpty();
        unlocked = true;
        await using var connection = await manager.OpenAsync(Source(), cancellationToken: TestContext.Current.CancellationToken);
        driver.Opened.ShouldHaveSingleItem();
    }
}
