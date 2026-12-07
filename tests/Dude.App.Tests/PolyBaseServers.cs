using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;
using Microsoft.Data.SqlClient;

namespace Dude.App.Tests;

/// <summary>A SQL Server with PolyBase of <see cref="PolyBaseServers"/>: its version, the name the others reach it by, and where the tests reach it.</summary>
public sealed class PolyBaseServer(string version, IContainer container)
{
    public string Version { get; } = version;

    /// <summary>The name the other containers reach it by (port 1433).</summary>
    public string Alias => "dude-test-pb" + Version;

    public IContainer Container { get; } = container;

    public string Host => Container.Hostname;

    public int Port => Container.GetMappedPublicPort(1433);

    public string ConnectionString(string database = "master") => new SqlConnectionStringBuilder
    {
        DataSource = $"{Host},{Port}",
        UserID = "sa",
        Password = PolyBaseServers.Password,
        InitialCatalog = database,
        TrustServerCertificate = true,
        Encrypt = SqlConnectionEncryptOption.Optional,
        ConnectTimeout = 15,
    }.ConnectionString;

    public async Task ExecuteAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync();
    }

    public async Task<object?> ScalarAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
        return await command.ExecuteScalarAsync();
    }

    /// <summary>
    /// Restarts the server for a setting that takes effect at start-up. The server is shut down from SQL (every database
    /// checkpointed) before its container stops: a container stopped while the first start's set-up was not yet on disk
    /// ran the set-up scripts again at the next start, and PolyBase then came up without its generic connectors
    /// (sqlserver://, oracle://: "External data sources are not supported with type GENERIC", or "unsupported connector
    /// location prefix") for good.
    /// </summary>
    internal async Task RestartAsync()
    {
        try
        {
            await ExecuteAsync("SHUTDOWN");
        }
        catch (SqlException)
        {
            // The server ends the session as it goes down.
        }

        await Container.StopAsync();
        await Container.StartAsync();
        await ReadyAsync();
    }

    /// <summary>
    /// Waits until the server has started (after a start or a restart): sa signs in, and the start-up is over ("Recovery is
    /// complete" in its log). Sign-ins are taken seconds before that, while the first start still upgrades msdb: PolyBase
    /// enabled then is refused ("reading of PolyBase registry entries failed"), and a shutdown then makes the next start
    /// set the server up again, PolyBase coming up without its generic connectors for good.
    /// </summary>
    internal async Task ReadyAsync()
    {
        var deadline = DateTime.UtcNow.AddMinutes(4);
        while (true)
        {
            try
            {
                var started = await ScalarAsync(
                    "SET NOCOUNT ON; DECLARE @log TABLE (logged datetime, process nvarchar(64), text nvarchar(max)); " +
                    "INSERT @log EXEC sys.xp_readerrorlog 0, 1, N'Recovery is complete'; SELECT COUNT(*) FROM @log;");
                if (started is > 0)
                {
                    return;
                }
            }
            catch (SqlException) when (DateTime.UtcNow < deadline)
            {
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException($"SQL Server {Version} did not finish starting in 4 minutes.");
            }

            await Task.Delay(1000);
        }
    }
}

/// <summary>
/// Data virtualization tests' servers on one network: MinIO serving S3 over TLS (as dude-test-minio, its certificate
/// issued by a test authority) with a bucket "dude" holding people/people.csv, and SQL Server 2022 and 2025 with
/// PolyBase (dude-test-mssql-polybase images built from tests/Dude.Testing/Docker/mssql-polybase), each trusting the
/// test authority, PolyBase enabled and restarted, and a database "dvsource" with a table of cities the other reads.
/// </summary>
public sealed class PolyBaseServers : IAsyncLifetime
{
    public const string Password = "Dude-test-2026";

    public const string MinioUser = "dudeminio";

    public const string MinioSecret = "dudeminio-secret";

    public const string MinioHost = "dude-test-minio";

    private readonly string _id = Guid.NewGuid().ToString("N")[..8];

    private INetwork? _network;

    private IContainer? _minio;

    public Dictionary<string, PolyBaseServer> Servers { get; } = [];

    public async ValueTask InitializeAsync()
    {
        var (authority, certificate, key) = Certificates();
        _network = new NetworkBuilder().WithName($"dude-test-net-{_id}").Build();
        await _network.CreateAsync();
        const uint Root = 0;
        var readable = UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.GroupRead | UnixFileModes.OtherRead;
        _minio = new ContainerBuilder("pgsty/minio:latest")
            .WithName($"dude-test-minio-{_id}")
            .WithNetwork(_network).WithNetworkAliases(MinioHost)
            .WithEnvironment("MINIO_ROOT_USER", MinioUser)
            .WithEnvironment("MINIO_ROOT_PASSWORD", MinioSecret)
            .WithResourceMapping(System.Text.Encoding.ASCII.GetBytes(certificate), FilePath.Of("/certs/public.crt"), Root, Root, readable)
            .WithResourceMapping(System.Text.Encoding.ASCII.GetBytes(key), FilePath.Of("/certs/private.key"), Root, Root, readable)
            .WithCommand("server", "/data", "--certs-dir", "/certs")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("API:"))
            .Build();
        await _minio.StartAsync();
        var upload = await _minio.ExecAsync(["sh", "-c",
            $"mc --insecure alias set local https://127.0.0.1:9000 {MinioUser} {MinioSecret} && mc --insecure mb -p local/dude && " +
            "printf 'id,name\\n1,ada\\n2,linus\\n' > /tmp/people.csv && mc --insecure cp /tmp/people.csv local/dude/people/people.csv"]);
        upload.ExitCode.ShouldBe(0, upload.Stderr);

        await Task.WhenAll(new[] { "2022", "2025" }.Select(version => StartAsync(version, authority)));
    }

    private async Task StartAsync(string version, string authority)
    {
        var image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(Harness.RepoRoot, "tests", "Dude.Testing", "Docker", "mssql-polybase"))
            .WithBuildArgument("SQL_VERSION", version)
            .WithName($"dude-test-mssql-polybase:{version}")
            .WithCleanUp(false)
            .Build();
        await image.CreateAsync();
        const uint Mssql = 10001;
        var server = new PolyBaseServer(version, new ContainerBuilder(image)
            .WithName($"dude-test-pb{version}-{_id}")
            .WithNetwork(_network!).WithNetworkAliases($"dude-test-pb{version}")
            .WithEnvironment("ACCEPT_EULA", "Y")
            .WithEnvironment("MSSQL_SA_PASSWORD", Password)
            .WithEnvironment("MSSQL_PID", "Developer")
            .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1536")
            .WithResourceMapping(System.Text.Encoding.ASCII.GetBytes(authority), FilePath.Of("/var/opt/mssql/security/ca-certificates/dude-test-ca.crt"), Mssql, Mssql,
                UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.GroupRead | UnixFileModes.OtherRead)
            .WithPortBinding(1433, true)
            .Build());
        await server.Container.StartAsync();
        await server.ReadyAsync();
        await server.ExecuteAsync("EXEC sp_configure 'polybase enabled', 1; RECONFIGURE;");
        await server.RestartAsync();
        (await server.ScalarAsync("SELECT CONCAT(CAST(SERVERPROPERTY('IsPolyBaseInstalled') AS int), (SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = 'polybase enabled'))")).ShouldBe("11");
        await server.ExecuteAsync("IF DB_ID('dvsource') IS NULL CREATE DATABASE dvsource;");
        await server.ExecuteAsync("CREATE TABLE dbo.cities (id int, name nvarchar(20)); INSERT dbo.cities VALUES (1, N'Lisboa'), (2, N'Porto');", "dvsource");

        // PolyBase's own services come up after the engine, the generic connectors (sqlserver://, oracle://, odbc://)
        // last: until then they are refused ("not supported with type GENERIC"). Wait until an S3 source can be made and
        // a table over SQL Server (this one) can be made and read, as the tests do.
        await server.ExecuteAsync(
            "CREATE MASTER KEY ENCRYPTION BY PASSWORD = 'Dude-probe-2026!'; CREATE DATABASE SCOPED CREDENTIAL probe WITH IDENTITY = 'S3 Access Key', SECRET = 'a:b'; " +
            $"CREATE DATABASE SCOPED CREDENTIAL probe_sql WITH IDENTITY = 'sa', SECRET = '{Password}';", "dvsource");
        var deadline = DateTime.UtcNow.AddMinutes(5);
        while (true)
        {
            try
            {
                await server.ExecuteAsync(
                    "IF OBJECT_ID('dbo.probe_cities') IS NOT NULL DROP EXTERNAL TABLE dbo.probe_cities; " +
                    "IF EXISTS (SELECT 1 FROM sys.external_data_sources WHERE name = 'probe_sql') DROP EXTERNAL DATA SOURCE probe_sql;",
                    "dvsource"); // what a refused attempt left
                await server.ExecuteAsync($"CREATE EXTERNAL DATA SOURCE probe WITH (LOCATION = 's3://{MinioHost}:9000', CREDENTIAL = probe); DROP EXTERNAL DATA SOURCE probe;", "dvsource");
                await server.ExecuteAsync(
                    "CREATE EXTERNAL DATA SOURCE probe_sql WITH (LOCATION = 'sqlserver://localhost:1433', CREDENTIAL = probe_sql, CONNECTION_OPTIONS = 'TrustServerCertificate=Yes');",
                    "dvsource");
                await server.ExecuteAsync("CREATE EXTERNAL TABLE dbo.probe_cities (id int, name nvarchar(20)) WITH (LOCATION = 'dvsource.dbo.cities', DATA_SOURCE = probe_sql);", "dvsource");
                (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.probe_cities", "dvsource")).ShouldBe(2);
                await server.ExecuteAsync("DROP EXTERNAL TABLE dbo.probe_cities; DROP EXTERNAL DATA SOURCE probe_sql;", "dvsource");
                break;
            }
            catch (SqlException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(2000);
            }
            catch (SqlException e)
            {
                // What the server said last tells why PolyBase never came up.
                var (output, error) = await server.Container.GetLogsAsync();
                var log = (output + error).Split('\n');
                throw new TimeoutException(
                    $"PolyBase of SQL Server {version} was not ready in 5 minutes ({server.Container.State}): {e.Message}\n{string.Join('\n', log.TakeLast(60))}", e);
            }
        }

        lock (Servers)
        {
            Servers[version] = server;
        }
    }

    /// <summary>A test authority (PEM) and MinIO's certificate and key, issued by it for <see cref="MinioHost"/>.</summary>
    private static (string Authority, string Certificate, string Key) Certificates()
    {
        using var authorityKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=DUDE PolyBase test CA", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var key = RSA.Create(2048);
        var server = new CertificateRequest($"CN={MinioHost}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(MinioHost);
        server.CertificateExtensions.Add(names.Build());
        server.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        server.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var certificate = server.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(29), RandomNumberGenerator.GetBytes(8));
        return (authority.ExportCertificatePem(), certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in Servers.Values)
        {
            await server.Container.DisposeAsync();
        }

        if (_minio is not null)
        {
            await _minio.DisposeAsync();
        }

        if (_network is not null)
        {
            await _network.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PolyBaseCollection : ICollectionFixture<PolyBaseServers>
{
    public const string Name = "polybase";
}
