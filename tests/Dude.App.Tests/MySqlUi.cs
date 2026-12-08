using System.Diagnostics;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using MySqlConnector;

namespace Dude.App.Tests;

/// <summary>
/// A MySQL (or MariaDB) server with a small "shop" database for the MySQL tool tests: mysql:8.4 by default,
/// DUDE_TEST_MYSQL_IMAGE runs another image (mysql:5.7, mariadb:11, …) for the version matrix.
/// </summary>
public sealed class MySqlUi : IAsyncLifetime
{
    public const string Password = "dude-test";

    public string Image { get; } = Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } image ? image : "mysql:8.4";

    public string Name { get; } = $"dude-test-my-ui-{Guid.NewGuid():N}"[..24];

    private IContainer? _container;

    public bool IsMariaDb => Image.Contains("mariadb", StringComparison.OrdinalIgnoreCase);

    /// <summary>The server's numeric version (MariaDB's own numbering for MariaDB).</summary>
    public Version Version { get; private set; } = new(0, 0);

    /// <summary>True on MySQL at least <paramref name="mysql"/> or MariaDB at least <paramref name="mariaDb"/> (null: never).</summary>
    public bool AtLeast(Version? mysql, Version? mariaDb) => (IsMariaDb ? mariaDb : mysql) is { } first && Version >= first;

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(3306);

    /// <summary>The server's address on Docker's default bridge, as other containers (an SSH bastion) reach it.</summary>
    public string IpAddress => _container!.IpAddress;

    public async ValueTask InitializeAsync()
    {
        _container = new ContainerBuilder(Image)
            .WithName(Name)
            .WithEnvironment("MYSQL_ROOT_PASSWORD", Password)
            .WithEnvironment("MYSQL_DATABASE", "shop")
            .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
            .WithEnvironment("MARIADB_DATABASE", "shop")
            .WithPortBinding(3306, true)
            .WithCommand("--character-set-server=utf8mb4", "--collation-server=utf8mb4_unicode_ci", "--max-connections=80",
                "--innodb-flush-log-at-trx-commit=0", "--skip-name-resolve", "--slow-query-log=1", "--long-query-time=0",
                "--log-output=TABLE", "--local-infile=1")
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(8))))
            .Build();
        await _container.StartAsync();
        var version = (string)(await ScalarAsync("SELECT VERSION()"))!;
        Version = Sdk.Servers.ServerProfile.ParseVersion(version.StartsWith("5.5.5-", StringComparison.Ordinal) ? version[6..] : version);
        await ExecuteAsync("""
            CREATE TABLE customers (id int PRIMARY KEY AUTO_INCREMENT, name varchar(40) NOT NULL UNIQUE, photo varbinary(16));
            CREATE TABLE orders (id int PRIMARY KEY AUTO_INCREMENT, customer_id int, total decimal(10,2) NOT NULL,
              FOREIGN KEY (customer_id) REFERENCES customers (id));
            CREATE TABLE audit (id int PRIMARY KEY AUTO_INCREMENT, note varchar(100));
            INSERT INTO customers (name, photo) VALUES ('Ada', 0x00FF), ('Grace', NULL), ('Linus', 0x0A);
            INSERT INTO orders (customer_id, total) VALUES (1, 50), (2, 150), (3, 250);
            CREATE VIEW big_orders AS SELECT * FROM orders WHERE total > 100;
            CREATE DATABASE crm;
            CREATE TABLE crm.contacts (id int PRIMARY KEY, email varchar(80));
            INSERT INTO crm.contacts VALUES (1, 'ada@example.com');
            """);

        // Bodies one statement at a time: in a multi-statement batch the server keeps the ";" in the stored body.
        await ExecuteAsync("CREATE PROCEDURE order_count(OUT n int) SELECT COUNT(*) INTO n FROM orders");
        await ExecuteAsync("CREATE TRIGGER orders_audit AFTER INSERT ON orders FOR EACH ROW INSERT INTO audit (note) VALUES (CONCAT('order ', NEW.id))");
        await ExecuteAsync("CREATE EVENT nightly ON SCHEDULE EVERY 1 DAY DISABLE DO DELETE FROM audit");
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>The root login on <paramref name="database"/>, for checks beside the UI.</summary>
    public string ConnectionString(string database = "shop") =>
        $"Server={Host};Port={Port};User ID=root;Password={Password};Database={database};Pooling=false;SSL Mode=None;Allow Public Key Retrieval=true;Allow User Variables=true";

    /// <summary>Adds a data source for this server (password saved) and returns it.</summary>
    public DataSource Add(Harness h, string name = "My shop", string? user = null, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(h);
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            DriverId = "mysql",
            Host = Host,
            Port = Port,
            Database = "shop",
            User = user ?? "root",
            PasswordSource = PasswordSource.Saved,
            Tls = new TlsSettings { Mode = TlsMode.Disable },
            Properties = new(StringComparer.OrdinalIgnoreCase) { ["allow_public_key_retrieval"] = "true" },
        });
        h.Services.Secrets.Set(source.SecretKey, password ?? Password);
        return source;
    }

    /// <summary>Runs statements as root (a script, statements separated by semicolons and line ends).</summary>
    public async Task ExecuteAsync(string sql, string database = "shop")
    {
        await using var connection = new MySqlConnection(ConnectionString(database) + ";Allow Load Local Infile=false");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>One value, read as root.</summary>
    public async Task<object?> ScalarAsync(string sql, string database = "shop")
    {
        await using var connection = new MySqlConnection(ConnectionString(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is DBNull ? null : value;
    }

    /// <summary>Runs a command in the container and returns its output.</summary>
    public async Task<string> DockerExecAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "exec", Name }.Concat(arguments))
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return output;
    }

    /// <summary>Ready when root can log in over TCP (the entrypoint's temporary server listens on the socket only).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            try
            {
                await using var db = new MySqlConnection($"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;Password={Password};Database=shop;" +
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
public sealed class MySqlUiCollection : ICollectionFixture<MySqlUi>
{
    public const string Name = "mysql-ui";
}
