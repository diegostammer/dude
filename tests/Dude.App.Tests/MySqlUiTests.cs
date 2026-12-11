using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using MySqlConnector;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>A MySQL data source, made in the data source editor and browsed in the explorer.</summary>
public class MySqlUiTests
{
    private const string Password = "dude-test";

    [AvaloniaFact]
    [Feature("CONN-0020")]
    public async Task A_mysql_data_source_connects_from_the_editor_and_lists_its_tables()
    {
        var image = Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } custom ? custom : "mysql:8.4";
        await using var server = await Containers.StartAsync(() => new ContainerBuilder(image)
            .WithName($"dude-test-my-ui-{Guid.NewGuid():N}"[..24])
            .WithEnvironment("MYSQL_ROOT_PASSWORD", Password)
            .WithEnvironment("MYSQL_DATABASE", "shop")
            .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
            .WithEnvironment("MARIADB_DATABASE", "shop")
            .WithPortBinding(3306, true)
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(Containers.ReadyTimeout)))
            .Build(), TestContext.Current.CancellationToken);
        await using (var db = new MySqlConnection(LoginWorks.ConnectionString(server)))
        {
            await db.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new MySqlCommand("CREATE TABLE gadgets (id int PRIMARY KEY, name varchar(20))", db);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        using var h = new Harness();
        var u = new User(h);
        u.NewDataSource(h);
        u.Pick(T("DataSource.Driver"), "MySQL");
        u.FillField(T("DataSource.Name"), "My shop");
        u.FillField(T("DataSource.Host"), server.Hostname);
        u.FillField(T("DataSource.Port"), server.GetMappedPublicPort(3306).ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "root");
        u.FillField(T("DataSource.Password"), Password);
        u.Click(T("DataSource.Save"));
        h.Services.DataSources.All.Single().DriverId.ShouldBe("mysql");

        // MySQL's databases are its schemas: they sit right under the data source.
        var node = await u.ExpandSource(h, "My shop");
        node.Server!.Product.ShouldBe(image.Contains("mariadb", StringComparison.Ordinal) ? "MariaDB" : "MySQL");
        u.Open("shop");
        u.Open(T("Explorer.Tables"));
        u.TreeRow("gadgets").ShouldNotBeNull();
        h.Screenshot("mysql-explorer");
        await h.Services.Connections.DisconnectAllAsync();
    }

    /// <summary>Ready when root can log in over TCP (the entrypoint's temporary server listens on the socket only).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public static string ConnectionString(DotNet.Testcontainers.Containers.IContainer container) =>
            $"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;Password={Password};Database=shop;" +
            "Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true";

        public async Task<bool> UntilAsync(DotNet.Testcontainers.Containers.IContainer container)
        {
            try
            {
                await using var db = new MySqlConnection(ConnectionString(container));
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is MySqlException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException or IOException)
            {
                await Task.Delay(500);
                return false;
            }
        }
    }
}
