using Avalonia.Controls;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using MySqlConnector;

namespace Dude.App.Tests;

/// <summary>
/// One MySQL or MariaDB server for the generic-feature tests (MySqlUi is the tool tests' server), started when a test class asks for its image (the other
/// one stops first: one container at a time). DUDE_TEST_MYSQL_IMAGE and DUDE_TEST_MARIADB_IMAGE choose other versions.
/// Each test makes its own databases (MySQL's schemas) and drops them, so the tests see the same server.
/// </summary>
public sealed class MySqlServerUi : IAsyncLifetime
{
    public const string Password = "dude-test";

    private IContainer? _container;

    public static string MySqlImage => Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } image ? image : "mysql:8.4";

    public static string MariaDbImage => Environment.GetEnvironmentVariable("DUDE_TEST_MARIADB_IMAGE") is { Length: > 0 } image ? image : "mariadb:11";

    public string? Image { get; private set; }

    public bool IsMariaDb => Image!.Contains("mariadb", StringComparison.Ordinal);

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(3306);

    /// <summary>The container's name (for tools run inside it with docker exec).</summary>
    public string Name => _container!.Name.TrimStart('/');

    /// <summary>The server's address on Docker's default bridge, as an SSH bastion there reaches it.</summary>
    public string IpAddress => _container!.IpAddress;

    /// <summary>The server's version (from VERSION()), read when it started.</summary>
    public Version Version { get; private set; } = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            _container = null;
            Image = null;
        }
    }

    /// <summary>Runs <paramref name="image"/> unless it already runs (with the event scheduler on, and a "shop" database).</summary>
    public async Task StartAsync(string image)
    {
        if (Image == image)
        {
            return;
        }

        await DisposeAsync();
        _container = new ContainerBuilder(image)
            .WithName($"dude-test-my-gen-{Guid.NewGuid():N}"[..28])
            .WithEnvironment("MYSQL_ROOT_PASSWORD", Password)
            .WithEnvironment("MYSQL_DATABASE", "shop")
            .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
            .WithEnvironment("MARIADB_DATABASE", "shop")
            .WithCommand("--event-scheduler=ON", "--local-infile=1")
            .WithPortBinding(3306, true)
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(8))))
            .Build();
        await _container.StartAsync();
        Image = image;
        var version = (string)(await ScalarAsync("SELECT VERSION()"))!;
        Version = Version.Parse(version.Split('-')[0]);
    }

    /// <summary>A data source for the running server (password saved), on <paramref name="database"/>.</summary>
    public DataSource Add(Harness h, string name = "Shop", string database = "shop", string folder = "")
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            Folder = folder,
            DriverId = "mysql",
            Host = Host,
            Port = Port,
            Database = database,
            User = "root",
            PasswordSource = PasswordSource.Saved,
            Tls = new TlsSettings { Mode = TlsMode.Prefer },
        });
        h.Services.Secrets.Set(source.SecretKey, Password);
        return source;
    }

    /// <summary>Runs SQL on the server outside DUDE (setting up what the user then looks at).</summary>
    public async Task SqlAsync(string sql, string? database = "shop")
    {
        await using var connection = new MySqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The first value of a query run outside DUDE.</summary>
    public async Task<object?> ScalarAsync(string sql, string? database = "shop")
    {
        await using var connection = new MySqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    /// <summary>A new database (MySQL's schema) with a unique name starting with <paramref name="prefix"/>.</summary>
    public async Task<string> NewDatabaseAsync(string prefix, string? sql = null)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];
        await SqlAsync($"CREATE DATABASE `{name}`", null);
        if (sql is not null)
        {
            await SqlAsync(sql, name);
        }

        return name;
    }

    public Task DropDatabaseAsync(string name) => SqlAsync($"DROP DATABASE IF EXISTS `{name}`", null);

    /// <summary>Whether the server accepts TLS connections (MariaDB before 11.4 has no certificate of its own in the image).</summary>
    public async Task<bool> HasTlsAsync()
    {
        try
        {
            await using var connection = new MySqlConnector.MySqlConnection(ConnectionString(null).Replace("SSL Mode=None", "SSL Mode=Required", StringComparison.Ordinal));
            await connection.OpenAsync();
            return true;
        }
        catch (MySqlConnector.MySqlException)
        {
            return false;
        }
    }

    public string ConnectionString(string? database) =>
        $"Server={Host};Port={Port};User ID=root;Password={Password};{(database is null ? string.Empty : $"Database={database};")}" +
        "Pooling=false;Connection Timeout=5;SSL Mode=None;Allow Public Key Retrieval=true;Allow User Variables=true;Allow Zero DateTime=true";

    /// <summary>Ready when root can log in over TCP (the entrypoint's temporary server listens on the socket only).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            try
            {
                await using var db = new MySqlConnection(
                    $"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;Password={Password};Database=shop;" +
                    "Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true");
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

[CollectionDefinition(Name)]
public sealed class MySqlServerUiCollection : ICollectionFixture<MySqlServerUi>
{
    public const string Name = "mysql-server-ui";
}

/// <summary>
/// A test class whose tests run on one server image: each area has a MySQL and a MariaDB class deriving from one base,
/// so the tests of a class share the running container.
/// </summary>
public abstract class MySqlServerTests(MySqlServerUi my, bool mariaDb) : IAsyncLifetime
{
    protected MySqlServerUi My { get; } = my;

    /// <summary>The tests run on MariaDB (else on MySQL).</summary>
    protected bool MariaDb { get; } = mariaDb;

    public async ValueTask InitializeAsync() => await My.StartAsync(MariaDb ? MySqlServerUi.MariaDbImage : MySqlServerUi.MySqlImage);

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>Explorer steps the MySQL tests share.</summary>
internal static class MySqlUserExtensions
{
    /// <summary>Clicks the arrow of the folder <paramref name="group"/> under the node <paramref name="parent"/> (unless it is open).</summary>
    public static void OpenGroup(this User u, Harness h, string parent, string group)
    {
        Harness.Pump();
        var node = h.Nodes().OfType<Dude.App.ViewModels.GroupNode>().First(g => g.Label == group && g.Parent?.Label == parent);
        if (node.IsExpanded)
        {
            return;
        }

        var item = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(h.Window).OfType<Avalonia.Controls.TreeViewItem>().First(i => i.DataContext == node);
        item.BringIntoView();
        Harness.Pump();
        u.Click(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(item).OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .First(t => Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Avalonia.Controls.TreeViewItem>(t) == item));
    }
}
