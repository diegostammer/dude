using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Dude.App.ViewModels;
using Testcontainers.PostgreSql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Servers that speak PostgreSQL's protocol: TimescaleDB, and PostgreSQL behind PgBouncer in transaction mode.</summary>
public sealed class CompatibleServers : IAsyncLifetime
{
    public const string Password = "compat-pass";

    private readonly string _id = Guid.NewGuid().ToString("N")[..8];
    private INetwork _network = null!;
    private PostgreSqlContainer _timescale = null!;
    private PostgreSqlContainer _db = null!;
    private IContainer _bouncer = null!;

    public string TimescaleHost => _timescale.Hostname;

    public int TimescalePort => _timescale.GetMappedPublicPort(5432);

    public string BouncerHost => _bouncer.Hostname;

    public int BouncerPort => _bouncer.GetMappedPublicPort(5432);

    public async ValueTask InitializeAsync()
    {
        _network = new NetworkBuilder().WithName($"dude-test-compat-{_id}").Build();
        await _network.CreateAsync();
        _timescale = new PostgreSqlBuilder("timescale/timescaledb:2.17.2-pg17")
            .WithName($"dude-test-tsdb-{_id}")
            .WithDatabase("metrics").WithUsername("postgres").WithPassword(Password)
            .Build();
        _db = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-pooled-{_id}")
            .WithNetwork(_network).WithNetworkAliases("db")
            .WithDatabase("shop").WithUsername("dude").WithPassword(Password)
            .Build();
        _bouncer = new ContainerBuilder("edoburu/pgbouncer:v1.23.1-p3")
            .WithName($"dude-test-bouncer-{_id}")
            .WithNetwork(_network)
            .WithEnvironment("DATABASE_URL", $"postgres://dude:{Password}@db:5432/shop")
            .WithEnvironment("POOL_MODE", "transaction")
            .WithEnvironment("AUTH_TYPE", "scram-sha-256")
            .WithEnvironment("MAX_PREPARED_STATEMENTS", "0")
            .WithPortBinding(5432, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("process up"))
            .Build();
        await Task.WhenAll(_timescale.StartAsync(), _db.StartAsync());
        await _bouncer.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(_timescale.DisposeAsync().AsTask(), _bouncer.DisposeAsync().AsTask(), _db.DisposeAsync().AsTask());
        await _network.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class CompatibleServersCollection : ICollectionFixture<CompatibleServers>
{
    public const string Name = "compatible-servers";
}

/// <summary>New connections from the catalog to servers that speak PostgreSQL's protocol.</summary>
[Collection(CompatibleServersCollection.Name)]
public class CompatibleServersUiTests(CompatibleServers servers)
{
    private static DataSourceEditorViewModel FromCatalog(Harness h, User u, string product)
    {
        u.Click(u.Find<Button>(T("Cmd.ConnectionCatalog")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionCatalogViewModel>();
        u.Click(u.Find<Button>(product));
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
    }

    private static async Task Test(User u, DataSourceEditorViewModel editor)
    {
        u.Click(T("DataSource.Test"));
        await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test", 120);
    }

    [AvaloniaFact]
    [Feature("CONN-0024", "CONN-0119", "CONN-0167")]
    public async Task A_timescale_server_is_reached_from_the_catalog_and_recognised()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = FromCatalog(h, u, "TimescaleDB");
        editor.Name.ShouldBe("TimescaleDB");
        editor.Port.ShouldBe("5432");
        u.FillField(T("DataSource.Host"), servers.TimescaleHost);
        u.FillField(T("DataSource.Port"), servers.TimescalePort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.Database"), "metrics");
        u.FillField(T("DataSource.Password"), CompatibleServers.Password);
        await Test(u, editor);
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.Status.ShouldNotBeNull().ShouldContain("(TimescaleDB)");
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().Name.ShouldBe("TimescaleDB");
    }

    [AvaloniaFact]
    [Feature("CONN-0332", "CONN-0119")]
    public async Task A_connection_through_pgbouncer_in_transaction_mode_runs_queries()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = FromCatalog(h, u, "PgBouncer");
        editor.Port.ShouldBe("6432");
        u.FillField(T("DataSource.Host"), servers.BouncerHost);
        u.FillField(T("DataSource.Port"), servers.BouncerPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        u.FillField(T("DataSource.Password"), CompatibleServers.Password);
        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(Sdk.Connections.TlsMode.Disable));
        u.Tab("DataSource.TabAdvanced");
        u.Find<CheckBox>("pgbouncer").IsChecked.ShouldBe(true, "the PgBouncer product declares the pooler");
        u.Click(T("DataSource.Save"));

        // Statements of one console go to whichever server session the pooler picks; they still work, repeatedly.
        u.Click(u.TreeRow(editor.Name));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        for (var i = 0; i < 6; i++)
        {
            (await u.RunInConsole(h, $"SELECT {i} + 1;")).Results.Single().Rows.Single()[0].ShouldBe(i + 1);
        }

        await h.Services.Connections.DisconnectAllAsync();
    }
}
