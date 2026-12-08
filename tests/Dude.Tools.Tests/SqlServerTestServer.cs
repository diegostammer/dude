using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Data.SqlClient;

namespace Dude.Testing;

/// <summary>
/// One SQL Server for the database project, DACPAC and schema compare tests: a container of
/// mcr.microsoft.com/mssql/server:2022-latest (or DUDE_TEST_MSSQL_IMAGE) held to 1.5 GB, or an already running server
/// named by DUDE_TEST_MSSQL_SERVER ("host,port", sa's password in DUDE_TEST_MSSQL_PASSWORD). Each test makes its own
/// databases and drops them. SQL Server Agent runs in it, and Always On is enabled (a one-node availability group). Shared by the tools tests and the app tests (linked into both).
/// </summary>
public class SqlServerTestServer : IAsyncLifetime
{
    public const string Password = "Dude-test-2026";

    private IContainer? _container;

    public static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : "mcr.microsoft.com/mssql/server:2022-latest";

    public static string? External => Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_SERVER") is { Length: > 0 } server ? server : null;

    public static string SaPassword => External is null ? Password : Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_PASSWORD") ?? Password;

    public virtual string Host => External is { } server ? server.Split(',')[0] : _container!.Hostname;

    public virtual int Port => External is { } server ? int.Parse(server.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture) : _container!.GetMappedPublicPort(1433);

    /// <summary>The SQL login the tests use (sa, or the login of an external server's connection string).</summary>
    public virtual string Login => "sa";

    /// <summary>The login's password.</summary>
    public virtual string LoginPassword => SaPassword;

    /// <summary>Whether the server is a container this fixture starts (false: one already running).</summary>
    protected virtual bool Starts => External is null;

    /// <summary>Whether a server is there to test (an external one may be absent: its tests skip).</summary>
    public virtual bool Available => true;

    /// <summary>The server's address on Docker's default bridge (for a bastion container to reach it); DUDE_TEST_MSSQL_IP for an external server.</summary>
    public string IpAddress => External is null ? _container!.IpAddress
        : Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_IP") ?? throw new InvalidOperationException("Set DUDE_TEST_MSSQL_IP to the external server's container address.");

    /// <summary>The server's container, for a server that sets up more in it (files copied out).</summary>
    protected DotNet.Testcontainers.Containers.IContainer Container => _container ?? throw new InvalidOperationException("No container.");

    /// <summary>The name of the server's container (null for an external server).</summary>
    public string? ContainerName => _container?.Name.TrimStart('/');

    /// <summary>The server's major version (14 = 2017 … 17 = 2025).</summary>
    public int Major { get; private set; }

    /// <summary>sa's connection string to a database (master by default), trusting the server's certificate.</summary>
    public string ConnectionString(string database = "master") => new SqlConnectionStringBuilder
    {
        DataSource = $"{Host},{Port}",
        UserID = Login,
        Password = LoginPassword,
        InitialCatalog = database,
        TrustServerCertificate = true,
        Encrypt = SqlConnectionEncryptOption.Optional,
        ConnectTimeout = 15,
    }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        if (!Available)
        {
            return;
        }

        if (Starts)
        {
            _container = (await ConfigureAsync(new ContainerBuilder(Image)))
                .WithName($"dude-test-ms-{Guid.NewGuid():N}"[..24])
                .WithEnvironment("ACCEPT_EULA", "Y")
                .WithEnvironment("MSSQL_SA_PASSWORD", Password)
                .WithEnvironment("MSSQL_PID", "Developer")
                .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1536")
                .WithEnvironment("MSSQL_AGENT_ENABLED", "true")
                .WithEnvironment("MSSQL_ENABLE_HADR", "1")
                .WithPortBinding(1433, true)
                .Build();
            await _container.StartAsync();
        }

        var deadline = DateTime.UtcNow.AddMinutes(4);
        while (true)
        {
            try
            {
                Major = Convert.ToInt32(await ScalarAsync("SELECT SERVERPROPERTY('ProductMajorVersion')"), System.Globalization.CultureInfo.InvariantCulture);
                return;
            }
            catch (SqlException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(2000);
            }
        }
    }

    /// <summary>Lets a server for other tests add to its container (a network, files) and start what it needs first.</summary>
    protected virtual Task<ContainerBuilder> ConfigureAsync(ContainerBuilder builder) => Task.FromResult(builder);

    /// <summary>Stops what <see cref="ConfigureAsync"/> started, after the server.</summary>
    protected virtual ValueTask StoppedAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            _container = null;
        }

        await StoppedAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs T-SQL (batches split on GO lines) as sa.</summary>
    public async Task ExecuteAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(sql, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline))
        {
            if (batch.Trim().Length > 0)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = batch;
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    public async Task<object?> ScalarAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    /// <summary>The rows of the first result set of a query (NULL as null).</summary>
    public async Task<List<object?[]>> RowsAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<object?[]>();
        while (await reader.ReadAsync())
        {
            var row = new object?[reader.FieldCount];
            reader.GetValues(row!);
            rows.Add([.. row.Select(v => v is DBNull ? null : v)]);
        }

        return rows;
    }

    /// <summary>Creates a database with a unique name (prefix plus a number) and runs <paramref name="script"/> in it.</summary>
    public async Task<string> NewDatabaseAsync(string prefix, string? script = null)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];
        await ExecuteAsync($"CREATE DATABASE [{name}]");
        if (script is not null)
        {
            await ExecuteAsync(script, name);
        }

        return name;
    }

    /// <summary>Drops a database (closing its connections) when it exists.</summary>
    public Task DropDatabaseAsync(string name) =>
        ExecuteAsync($"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END");
}
