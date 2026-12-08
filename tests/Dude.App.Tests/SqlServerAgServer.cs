using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>
/// Two SQL Server containers on a Docker network in an availability group without a cluster (CLUSTER_TYPE = NONE): this
/// server (dudeag1) the primary, dudeag2 a readable secondary, their endpoints authenticated with a certificate, one
/// database (qsag) seeded automatically. Both start with trace flag 12606, which SQL Server 2022 needs for Query Store
/// on secondary replicas (Microsoft's "Query Store for secondary replicas": a preview there, set on the primary and
/// every readable secondary; it cannot be turned on with DBCC TRACEON once the server runs).
/// </summary>
public sealed class SqlServerAgServer : SqlServerTestServer
{
    public const string Database = "qsag";
    public const string PrimaryName = "dudeag1";
    public const string SecondaryName = "dudeag2";
    private const string KeyPassword = "Dude-ag-key-2026";

    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private INetwork? _network;
    private IContainer? _secondary;
    private bool _ready;

    /// <summary>A connection string to the secondary replica, for reads (ApplicationIntent=ReadOnly).</summary>
    public string SecondaryConnectionString(string database = "master") => new SqlConnectionStringBuilder
    {
        DataSource = $"{Host},{_secondary!.GetMappedPublicPort(1433)}",
        UserID = "sa",
        Password = SaPassword,
        InitialCatalog = database,
        TrustServerCertificate = true,
        Encrypt = SqlConnectionEncryptOption.Optional,
        ApplicationIntent = database == "master" ? ApplicationIntent.ReadWrite : ApplicationIntent.ReadOnly,
        ConnectTimeout = 15,
    }.ConnectionString;

    protected override async Task<ContainerBuilder> ConfigureAsync(ContainerBuilder builder)
    {
        _network = new NetworkBuilder().WithName($"dude-test-net-{_suffix}").Build();
        await _network.CreateAsync();
        _secondary = Replica(new ContainerBuilder(Image), SecondaryName).WithName($"dude-test-ms-ag2-{_suffix}").Build();
        await _secondary.StartAsync();
        return Replica(builder, PrimaryName);
    }

    private ContainerBuilder Replica(ContainerBuilder builder, string name) => builder
        .WithNetwork(_network!)
        .WithNetworkAliases(name)
        .WithHostname(name)
        .WithEnvironment("ACCEPT_EULA", "Y")
        .WithEnvironment("MSSQL_SA_PASSWORD", SaPassword)
        .WithEnvironment("MSSQL_PID", "Developer")
        .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1536")
        .WithEnvironment("MSSQL_ENABLE_HADR", "1")
        .WithPortBinding(1433, true)
        .WithCommand("/opt/mssql/bin/sqlservr", "-T12606");

    protected override async ValueTask StoppedAsync()
    {
        if (_secondary is not null)
        {
            await _secondary.DisposeAsync();
        }

        if (_network is not null)
        {
            await _network.DeleteAsync();
            await _network.DisposeAsync();
        }
    }

    /// <summary>Runs T-SQL batches on the secondary.</summary>
    public async Task OnSecondaryAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(SecondaryConnectionString(database));
        await connection.OpenAsync();
        foreach (var batch in sql.Split("\nGO\n", StringSplitOptions.RemoveEmptyEntries))
        {
            await using var command = new SqlCommand(batch, connection) { CommandTimeout = 120 };
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The availability group, made once: the certificate shared, the endpoints, the group joined and seeded.</summary>
    public async Task EnsureGroupAsync()
    {
        if (_ready)
        {
            return;
        }

        await WaitAsync(() => OnSecondaryAsync("SELECT 1"));
        await ExecuteAsync($"""
            CREATE MASTER KEY ENCRYPTION BY PASSWORD = '{KeyPassword}';
            CREATE CERTIFICATE ag_cert WITH SUBJECT = 'DUDE availability group';
            BACKUP CERTIFICATE ag_cert TO FILE = '/var/opt/mssql/data/ag_cert.cer' WITH PRIVATE KEY (FILE = '/var/opt/mssql/data/ag_cert.pvk', ENCRYPTION BY PASSWORD = '{KeyPassword}');
            """);
        foreach (var file in new[] { "ag_cert.cer", "ag_cert.pvk" })
        {
            var bytes = await Container.ReadFileAsync($"/var/opt/mssql/data/{file}");
            await _secondary!.CopyAsync(bytes, $"/var/opt/mssql/data/{file}", fileMode: Unix.FileMode644);
        }

        const string Endpoint = "CREATE ENDPOINT hadr_endpoint STATE = STARTED AS TCP (LISTENER_PORT = 5022) FOR DATABASE_MIRRORING (ROLE = ALL, AUTHENTICATION = CERTIFICATE ag_cert, ENCRYPTION = REQUIRED ALGORITHM AES);";
        await OnSecondaryAsync($"""
            CREATE MASTER KEY ENCRYPTION BY PASSWORD = '{KeyPassword}';
            CREATE CERTIFICATE ag_cert FROM FILE = '/var/opt/mssql/data/ag_cert.cer' WITH PRIVATE KEY (FILE = '/var/opt/mssql/data/ag_cert.pvk', DECRYPTION BY PASSWORD = '{KeyPassword}');
            {Endpoint}
            """);
        string Replica(string name) => $"""
            N'{name}' WITH (ENDPOINT_URL = N'tcp://{name}:5022', AVAILABILITY_MODE = SYNCHRONOUS_COMMIT, FAILOVER_MODE = MANUAL, SEEDING_MODE = AUTOMATIC,
              SECONDARY_ROLE (ALLOW_CONNECTIONS = ALL))
            """;
        await ExecuteAsync($"""
            {Endpoint}
            CREATE DATABASE {Database};
            GO
            ALTER DATABASE {Database} SET RECOVERY FULL;
            BACKUP DATABASE {Database} TO DISK = N'/var/opt/mssql/data/{Database}.bak' WITH INIT;
            CREATE AVAILABILITY GROUP dudeag WITH (CLUSTER_TYPE = NONE) FOR DATABASE {Database} REPLICA ON {Replica(PrimaryName)}, {Replica(SecondaryName)};
            """);
        await OnSecondaryAsync("ALTER AVAILABILITY GROUP dudeag JOIN WITH (CLUSTER_TYPE = NONE);\nALTER AVAILABILITY GROUP dudeag GRANT CREATE ANY DATABASE;");
        await WaitAsync(() => OnSecondaryAsync("SELECT 1", Database));
        _ready = true;
    }

    /// <summary>Retries until the work succeeds (a replica starting, a database seeding), for two minutes.</summary>
    private static async Task WaitAsync(Func<Task> work)
    {
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            try
            {
                await work();
                return;
            }
            catch (SqlException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(2000);
            }
        }
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerAgCollection : ICollectionFixture<SqlServerAgServer>
{
    public const string Name = "SQL Server availability group";
}
