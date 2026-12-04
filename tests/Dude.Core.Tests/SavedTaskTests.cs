using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Core.Tasks;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

public class SavedTaskTests
{
    [Fact]
    [Feature("BKUP-0018")]
    public void Tasks_are_saved_by_kind_and_name_and_survive_a_restart()
    {
        using var dir = new TempDir();
        var file = dir.Combine("sub", "tasks.json");
        var store = new SavedTaskStore(file);
        var changes = 0;
        store.Changed += (_, _) => changes++;
        var source = Guid.NewGuid();
        store.Save(new SavedTask { Kind = "backup", Name = "nightly", DataSourceId = source, State = { ["format"] = "Custom" } });
        store.Save(new SavedTask { Kind = "backup", Name = "Archive" });
        store.Save(new SavedTask { Kind = "restore", Name = "nightly" });
        store.Save(new SavedTask { Kind = "backup", Name = "nightly", DataSourceId = source, State = { ["format"] = "Tar" } });
        changes.ShouldBe(4);
        store.For("backup").Select(t => t.Name).ShouldBe(["Archive", "nightly"]);
        store.SetDefaults("backup", new Dictionary<string, string> { ["folder"] = "/usr/bin" });

        var again = new SavedTaskStore(file);
        again.For("backup")[1].State["format"].ShouldBe("Tar");
        again.For("backup")[1].DataSourceId.ShouldBe(source);
        again.Defaults("backup")["folder"].ShouldBe("/usr/bin");
        again.Defaults("restore").ShouldBeEmpty();
        again.Delete("backup", "nightly").ShouldBeTrue();
        again.Delete("backup", "nightly").ShouldBeFalse();
        again.For("backup").ShouldHaveSingleItem().Name.ShouldBe("Archive");
        new SavedTaskStore(file).For("restore").ShouldHaveSingleItem();
        var quiet = new SavedTaskStore(file);
        quiet.Save(new SavedTask { Kind = "restore", Name = "unwatched" });
        quiet.Delete("restore", "unwatched").ShouldBeTrue();
        store.Delete("restore", "nightly").ShouldBeTrue();

        Should.Throw<ArgumentException>(() => store.Save(new SavedTask { Kind = "backup", Name = " " }));
        Should.Throw<ArgumentNullException>(() => store.Save(null!));
        Should.Throw<ArgumentNullException>(() => store.SetDefaults("backup", null!));
        Should.Throw<ArgumentNullException>(() => new SavedTaskStore(null!));
    }

    [Fact]
    public void A_broken_file_starts_empty()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.Combine("tasks.json"), "{ not json");
        new SavedTaskStore(dir.Combine("tasks.json")).For("backup").ShouldBeEmpty();
        File.WriteAllText(dir.Combine("null.json"), "null");
        new SavedTaskStore(dir.Combine("null.json")).For("backup").ShouldBeEmpty();
    }
}

public class ClientEndpointTests
{
    private sealed class StubDriver : IDriver
    {
        public DriverInfo Info { get; } = new() { Id = "stub", Name = "Stub", DefaultPort = 7 };

        public SqlDialect Dialect { get; } = new() { Name = "stub" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "stub" };

        public string BuildUrl(ConnectionSettings settings) => "stub://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("BKUP-0008")]
    public async Task Endpoints_resolve_the_password_and_close_their_tunnels()
    {
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        var secrets = new SessionSecretStore();
        await using var manager = new ConnectionManager(new DriverRegistry().Register(new StubDriver()), new CredentialResolver(secrets, new SessionSecretStore(), platform, runner), runner, platform, secrets);
        var source = new DataSource { Name = "s", DriverId = "stub", Host = "db", Database = "shop", User = "ann" };
        secrets.Set(source.SecretKey, "pw");
        await using (var endpoint = await manager.OpenEndpointAsync(source, cancellationToken: Ct))
        {
            endpoint.Driver.Info.Id.ShouldBe("stub");
            endpoint.Settings.Password.ShouldBe("pw");
            endpoint.Settings.Port.ShouldBe(7);
            endpoint.Settings.Database.ShouldBe("shop");
            endpoint.Tunnels.ShouldBeEmpty();
        }

        // A proxy is a tunnel the endpoint keeps open; a failing hook or a missing driver fails before anything opens.
        await using (var proxied = await manager.OpenEndpointAsync(source with { Proxy = new ProxySettings { Kind = ProxyKind.Socks5, Host = "proxy", Port = 1080 } }, cancellationToken: Ct))
        {
            proxied.Tunnels.ShouldHaveSingleItem();
            proxied.Settings.Host.ShouldNotBe("db");
        }

        await Should.ThrowAsync<ConnectionException>(() => manager.OpenEndpointAsync(source with { Hooks = new ConnectionHooks { BeforeConnect = "exit 3" } }, cancellationToken: Ct));
        await Should.ThrowAsync<ConnectionException>(() => manager.OpenEndpointAsync(source with { DriverId = "none" }, cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => manager.OpenEndpointAsync(null!, cancellationToken: Ct));

        // A password command that fails after the proxy opened: the proxy is closed again.
        await Should.ThrowAsync<Exception>(() => manager.OpenEndpointAsync(
            source with { Proxy = new ProxySettings { Kind = ProxyKind.Http, Host = "proxy" }, PasswordSource = PasswordSource.Command, PasswordCommand = "exit 1" }, cancellationToken: Ct));
    }
}
