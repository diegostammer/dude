using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>
/// One SQL Server for the generic-feature tests (mcr.microsoft.com/mssql/server:2022-latest, or DUDE_TEST_MSSQL_IMAGE for
/// 2017, 2019 or 2025), started when the first test of the collection runs, with a "shop" database. The memory limit
/// keeps it near 2 GB. DUDE_TEST_MSSQL_SERVER ("host,port", sa's password in DUDE_TEST_MSSQL_PASSWORD) tests an already
/// running server instead. Each test makes its own databases or schemas and drops them, so the tests see the same server.
/// </summary>
public sealed class SqlServerUi : IAsyncLifetime
{
    public const string Password = "Dude-test-2026";

    public const string DefaultImage = "mcr.microsoft.com/mssql/server:2022-latest";

    private IContainer? _container;

    public static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : DefaultImage;

    /// <summary>An already running server to test instead of a container ("host,port").</summary>
    public static string? External => Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_SERVER") is { Length: > 0 } server ? server : null;

    public static string SaPassword => External is null ? Password : Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_PASSWORD") ?? Password;

    public string Host => External is { } server ? server.Split(',')[0] : _container!.Hostname;

    public int Port => External is { } server ? int.Parse(server.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture) : _container!.GetMappedPublicPort(1433);

    /// <summary>The server's address on the container network (for a bastion container to reach it); DUDE_TEST_MSSQL_IP for an external server.</summary>
    public string IpAddress => External is null ? _container!.IpAddress
        : Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_IP") ?? throw new InvalidOperationException("Set DUDE_TEST_MSSQL_IP to the external server's container address.");

    /// <summary>The server's major version (14 = 2017, 15 = 2019, 16 = 2022, 17 = 2025), read when it started.</summary>
    public int Major { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (External is null)
        {
            _container = new ContainerBuilder(Image)
                .WithName($"dude-test-ms-gen-{Guid.NewGuid():N}"[..28])
                .WithEnvironment("ACCEPT_EULA", "Y")
                .WithEnvironment("MSSQL_SA_PASSWORD", Password)
                .WithEnvironment("MSSQL_PID", "Developer")
                .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1536")
                .WithPortBinding(1433, true)
                .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(8))))
                .Build();
            await _container.StartAsync();
        }

        await SqlAsync("IF DB_ID('shop') IS NULL CREATE DATABASE shop", "master");
        Major = Convert.ToInt32(await ScalarAsync("SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)", "master"), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            _container = null;
        }
    }

    /// <summary>A data source for the server (sa, password saved, the server's own certificate trusted), on <paramref name="database"/>.</summary>
    public DataSource Add(Harness h, string name = "Shop", string database = "shop", string folder = "")
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            Folder = folder,
            DriverId = "sqlserver",
            Host = Host,
            Port = Port,
            Database = database,
            User = "sa",
            PasswordSource = PasswordSource.Saved,
            Tls = new TlsSettings { Mode = TlsMode.Prefer },
        });
        h.Services.Secrets.Set(source.SecretKey, SaPassword);
        return source;
    }

    /// <summary>Runs T-SQL on the server outside DUDE (setting up what the user then looks at); GO lines split batches.</summary>
    public async Task SqlAsync(string sql, string database = "shop")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(sql, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (batch.Trim().Length > 0)
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 120 };
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    /// <summary>The first value of a query run outside DUDE.</summary>
    public async Task<object?> ScalarAsync(string sql, string database = "shop")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    /// <summary>The first value of a query run outside DUDE, synchronously (for polling from the UI thread, where waiting on a task would deadlock).</summary>
    public object? Scalar(string sql, string database = "shop")
    {
        using var connection = new SqlConnection(ConnectionString(database));
        connection.Open();
        using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    /// <summary>A new database with a unique name starting with <paramref name="prefix"/>, with <paramref name="sql"/> run in it.</summary>
    public async Task<string> NewDatabaseAsync(string prefix, string? sql = null)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];
        await SqlAsync($"CREATE DATABASE [{name}]", "master");
        if (sql is not null)
        {
            await SqlAsync(sql, name);
        }

        return name;
    }

    /// <summary>Drops a database, ending its sessions first.</summary>
    public Task DropDatabaseAsync(string name) =>
        SqlAsync($"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END", "master");

    public string ConnectionString(string database) =>
        $"Server={Host},{Port};User ID=sa;Password={SaPassword};Database={database};Pooling=false;Encrypt=Optional;TrustServerCertificate=true;Connect Timeout=10";

    /// <summary>Ready when sa can log in (the server restarts once during its first start).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            var connection = $"Server={container.Hostname},{container.GetMappedPublicPort(1433)};User ID=sa;Password={Password};Pooling=false;" +
                "Encrypt=Optional;TrustServerCertificate=true;Connect Timeout=3";
            try
            {
                await using var db = new SqlConnection(connection);
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is SqlException or InvalidOperationException or IOException or System.Net.Sockets.SocketException)
            {
                await Task.Delay(1000);
                return false;
            }
        }
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerUiCollection : ICollectionFixture<SqlServerUi>
{
    public const string Name = "sqlserver-ui";
}
