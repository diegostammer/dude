using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

/// <summary>Connection variants: named connection settings of one data source, with secrets of their own.</summary>
public sealed class ConnectionVariantTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static DataSource Source() => new()
    {
        Name = "shop",
        Host = "db.internal",
        Port = 3306,
        User = "app",
        Ssh = new SshSettings { Hops = [new SshHop { Host = "bastion" }] },
        Variants =
        [
            new ConnectionVariant { Name = "reader", Host = "replica", User = "reader", Tls = new TlsSettings { Mode = TlsMode.VerifyFull } },
            new ConnectionVariant { Name = "socket", Transport = Transport.Socket, SocketPath = "/run/mysqld.sock", Ssh = new SshSettings { Hops = [new SshHop { Host = "jump" }] } },
        ],
    };

    [Fact]
    [Feature("CONN-0239")]
    public void The_active_variant_replaces_the_connection_settings_and_keeps_the_rest()
    {
        var source = Source();
        source.WithActiveVariant().ShouldBeSameAs(source, "no active variant: the data source as it is");
        (source with { ActiveVariant = "gone" }).WithActiveVariant().Host.ShouldBe("db.internal");

        var reader = (source with { ActiveVariant = "reader" }).WithActiveVariant();
        (reader.Host, reader.Port, reader.User, reader.Tls.Mode, reader.VariantName).ShouldBe(("replica", null, "reader", TlsMode.VerifyFull, "reader"));
        reader.Name.ShouldBe("shop");
        reader.Ssh.Hops.ShouldBeEmpty("the variant's route, not the data source's");
        reader.WithActiveVariant().ShouldBeSameAs(reader, "a variant applied is not applied again");

        var copy = ConnectionVariant.From("copy", source);
        (copy.Name, copy.Host, copy.Port, copy.User, copy.Ssh).ShouldBe(("copy", "db.internal", 3306, "app", source.Ssh));
        copy.ApplyTo(reader with { VariantName = null }).Host.ShouldBe("db.internal");
        Should.Throw<ArgumentNullException>(() => ConnectionVariant.From("x", null!));
        Should.Throw<ArgumentNullException>(() => copy.ApplyTo(null!));
    }

    [Fact]
    [Feature("CONN-0239")]
    public void Each_variant_keeps_its_secrets_apart_and_they_follow_copies_and_removal()
    {
        var store = new DataSourceStore(_dir.Combine("data-sources.json"));
        var secrets = new SessionSecretStore();
        var source = store.Save(Source());
        var all = source.SelfAndVariants();
        all.Select(s => s.SecretKey).Distinct().Count().ShouldBe(3);
        all[1].SecretKey.ShouldBe($"datasource:{source.Id:N}:variant:reader:password");
        ConnectionManager.TlsKeySecretKey(all[1]).ShouldEndWith(":variant:reader:tls-key");
        ConnectionManager.ProxySecretKey(all[2]).ShouldEndWith(":variant:socket:proxy");
        new SessionTemplate { Name = "ro" }.ApplyTo(all[1]).SecretKey.ShouldBe($"datasource:{source.Id:N}:variant:reader:template:ro:password");
        secrets.Set(all[0].SecretKey, "own");
        secrets.Set(all[1].SecretKey, "reader-pw");
        secrets.Set(all[2].SshSecretKey(0), "jump-pw");

        var duplicate = store.Duplicate(source.Id, secrets).SelfAndVariants();
        secrets.Get(duplicate[0].SecretKey).ShouldBe("own");
        secrets.Get(duplicate[1].SecretKey).ShouldBe("reader-pw");
        secrets.Get(duplicate[2].SshSecretKey(0)).ShouldBe("jump-pw");

        var zip = _dir.Combine("export.zip");
        store.ExportZip(zip, [source.Id], secrets, "zip-pass");
        var targetSecrets = new SessionSecretStore();
        var imported = new DataSourceStore(_dir.Combine("other.json")).ImportZip(zip, targetSecrets, "zip-pass").Single();
        imported.Variants.Select(v => v.Name).ShouldBe(["reader", "socket"]);
        targetSecrets.Get(imported.SelfAndVariants()[1].SecretKey).ShouldBe("reader-pw");
        targetSecrets.Get(imported.SelfAndVariants()[2].SshSecretKey(0)).ShouldBe("jump-pw");

        DataSourceStore.ForgetSecrets(source, secrets);
        all.ShouldAllBe(s => secrets.Get(s.SecretKey) == null);
        secrets.Get(all[2].SshSecretKey(0)).ShouldBeNull();

        // Variants and the active one are saved; which variant a copy applies is not.
        store.Update([source.Id], s => s with { ActiveVariant = "socket" });
        var reopened = new DataSourceStore(_dir.Combine("data-sources.json")).Find(source.Id)!;
        reopened.ActiveVariant.ShouldBe("socket");
        reopened.Variants[1].SocketPath.ShouldBe("/run/mysqld.sock");
        reopened.VariantName.ShouldBeNull();
    }

    private sealed class RecordingDriver : IDriver
    {
        public List<ConnectionSettings> Opened { get; } = [];

        public DriverInfo Info { get; } = new() { Id = "rec", Name = "Recording", DefaultPort = 9 };

        public SqlDialect Dialect { get; } = new() { Name = "rec" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "rec" };

        public string BuildUrl(ConnectionSettings settings) => "rec://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            return Task.FromResult<IDbSession>(new FakeSession());
        }
    }

    [Fact]
    [Feature("CONN-0239")]
    public async Task New_connections_tests_and_endpoints_use_the_active_variant_with_its_password()
    {
        var ct = TestContext.Current.CancellationToken;
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        var secrets = new SessionSecretStore();
        var driver = new RecordingDriver();
        await using var manager = new ConnectionManager(new DriverRegistry().Register(driver), new CredentialResolver(secrets, new SessionSecretStore(), platform, runner), runner, platform, secrets);
        var source = new DataSource
        {
            Name = "s",
            DriverId = "rec",
            Host = "primary",
            User = "app",
            SessionMode = SessionMode.Shared,
            Variants = [new ConnectionVariant { Name = "reader", Host = "replica", User = "reader" }],
        };
        secrets.Set(source.SecretKey, "app-pw");
        secrets.Set(source.SelfAndVariants()[1].SecretKey, "reader-pw");

        await using var own = await manager.OpenAsync(source, cancellationToken: ct);
        var active = source with { ActiveVariant = "reader" };
        await using var reader = await manager.OpenAsync(active, cancellationToken: ct);
        reader.ShouldNotBe(own, "a shared session is shared within one variant only");
        driver.Opened.Select(o => (o.Host, o.User, o.Password)).ShouldBe([("primary", "app", "app-pw"), ("replica", "reader", "reader-pw")]);

        (await manager.TestAsync(active, cancellationToken: ct)).Succeeded.ShouldBeTrue();
        driver.Opened[^1].Host.ShouldBe("replica");
        await using var endpoint = await manager.OpenEndpointAsync(active, cancellationToken: ct);
        (endpoint.Settings.Host, endpoint.Settings.Password).ShouldBe(("replica", "reader-pw"));
    }
}
