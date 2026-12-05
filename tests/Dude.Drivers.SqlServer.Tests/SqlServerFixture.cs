using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;

// One container at a time: every live test shares the one server of the collection.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// One SQL Server container (mcr.microsoft.com/mssql/server:2022-latest, or DUDE_TEST_MSSQL_IMAGE) shared by the live
/// tests, with a "shop" database. The memory limit keeps it near 2 GB; the version matrix runs the suite once per image.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Password = "Dude-test-2026";

    public const string DefaultImage = "mcr.microsoft.com/mssql/server:2022-latest";

    /// <summary>The name the server's test certificate is issued to.</summary>
    public const string CertificateHost = "dude-mssql.test";

    private IContainer? _container;
    private TestPki? _pki;

    /// <summary>
    /// The PEM file of the server's TLS certificate (issued by a test CA to <see cref="CertificateHost"/>), for pinning:
    /// the container's own, or DUDE_TEST_MSSQL_CERT for an external server; null when an external server has none given.
    /// </summary>
    public string? ServerCertificateFile { get; private set; }

    /// <summary>The PEM file of the test CA (it signs the server certificate, not trusted by the system).</summary>
    public string? AuthorityFile => _pki?.AuthorityFile;

    public static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_IMAGE") is { Length: > 0 } image ? image : DefaultImage;

    /// <summary>The release the image tag names (2017, 2019, 2022, 2025), or 0 when the tag names none.</summary>
    public static int Release
    {
        get
        {
            var tag = Image[(Image.LastIndexOf(':') + 1)..];
            return int.TryParse(tag.Split('-')[0], out var year) ? year : 0;
        }
    }

    /// <summary>The major version of the image's release (2017 = 14, 2019 = 15, 2022 = 16, 2025 = 17).</summary>
    public static int Major => Release switch
    {
        2017 => 14,
        2019 => 15,
        2022 => 16,
        2025 => 17,
        _ => 0,
    };

    /// <summary>
    /// An already running server to test instead of a container ("host,port", with DUDE_TEST_MSSQL_PASSWORD for sa): a
    /// SQL Server on Windows, or a container kept between runs while developing.
    /// </summary>
    public static string? External => Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_SERVER") is { Length: > 0 } server ? server : null;

    public static string SaPassword => External is null ? Password : Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_PASSWORD") ?? Password;

    public IContainer Container => _container!;

    public string Host => External is { } server ? server.Split(',')[0] : _container!.Hostname;

    public int Port => External is { } server ? int.Parse(server.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture) : _container!.GetMappedPublicPort(1433);

    /// <summary>The sa login on the shop database, with the container's self-signed certificate trusted.</summary>
    public ConnectionSettings Settings => new()
    {
        DriverId = "sqlserver",
        Host = Host,
        Port = Port,
        Database = "shop",
        User = "sa",
        Password = SaPassword,
        Tls = new TlsSettings { Mode = TlsMode.Prefer },
    };

    public async ValueTask InitializeAsync()
    {
        if (External is not null)
        {
            ServerCertificateFile = Environment.GetEnvironmentVariable("DUDE_TEST_MSSQL_CERT") is { Length: > 0 } file ? file : null;
            await AdminAsync("IF DB_ID('shop') IS NULL CREATE DATABASE shop");
            return;
        }

        // The server encrypts with a certificate of a test CA: TLS tests pin it, trust it, or fail to verify it.
        _pki = new TestPki();
        var (_, certificate, key) = _pki.Issue(CertificateHost);
        ServerCertificateFile = Path.Combine(_pki.Folder, "server.pem");
        await File.WriteAllTextAsync(ServerCertificateFile, certificate);
        const string Configuration = "[network]\ntlscert = /var/opt/mssql/server.pem\ntlskey = /var/opt/mssql/server.key\ntlsprotocols = 1.2\nforceencryption = 0\n" +
            "[memory]\nmemorylimitmb = 1536\n";
        const uint Mssql = 10001;
        var readable = UnixFileModes.UserRead | UnixFileModes.UserWrite | UnixFileModes.GroupRead | UnixFileModes.OtherRead;
        _container = new ContainerBuilder(Image)
            .WithResourceMapping(System.Text.Encoding.ASCII.GetBytes(certificate), FilePath.Of("/var/opt/mssql/server.pem"), Mssql, Mssql, readable)
            .WithResourceMapping(System.Text.Encoding.ASCII.GetBytes(key), FilePath.Of("/var/opt/mssql/server.key"), Mssql, Mssql, UnixFileModes.UserRead | UnixFileModes.UserWrite)
            .WithResourceMapping(System.Text.Encoding.ASCII.GetBytes(Configuration), FilePath.Of("/var/opt/mssql/mssql.conf"), Mssql, Mssql, readable)
            .WithName($"dude-test-ms-{Guid.NewGuid():N}"[..24])
            .WithEnvironment("ACCEPT_EULA", "Y")
            .WithEnvironment("MSSQL_SA_PASSWORD", Password)
            .WithEnvironment("MSSQL_PID", "Developer")
            .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "1536")
            .WithPortBinding(1433, true)
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(4))))
            .Build();
        await _container.StartAsync();
        await AdminAsync("IF DB_ID('shop') IS NULL CREATE DATABASE shop");
    }

    /// <summary>Runs administrative T-SQL as sa (in master unless <paramref name="database"/> says otherwise), outside DUDE's driver.</summary>
    public async Task AdminAsync(string sql, string database = "master")
    {
        await using var connection = new SqlConnection(AdminConnectionString(database));
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync();
    }

    public string AdminConnectionString(string database = "master") =>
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

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        _pki?.Dispose();

        GC.SuppressFinalize(this);
    }

    /// <summary>Opens a session as sa on the shop database.</summary>
    public async Task<SqlServerSession> OpenAsync(ConnectionSettings? settings = null) =>
        (SqlServerSession)await SqlServerDriver.Instance.OpenAsync(settings ?? Settings, TestContext.Current.CancellationToken);

    /// <summary>Runs SQL and collects every event.</summary>
    public static async Task<List<ExecutionEvent>> RunAsync(IDbSession session, string sql, ExecutionOptions? options = null)
    {
        var events = new List<ExecutionEvent>();
        await foreach (var e in session.ExecuteAsync(sql, options, TestContext.Current.CancellationToken))
        {
            events.Add(e);
        }

        return events;
    }

    /// <summary>Runs SQL that must succeed and returns its events.</summary>
    public static async Task<List<ExecutionEvent>> OkAsync(IDbSession session, string sql, ExecutionOptions? options = null)
    {
        var events = await RunAsync(session, sql, options);
        var done = events.OfType<RequestCompleted>().Single();
        done.Error.ShouldBeNull($"{sql} failed: {done.Error?.Text}");
        return events;
    }

    /// <summary>All rows of all result sets of a successful request.</summary>
    public static async Task<List<object?[]>> RowsAsync(IDbSession session, string sql) =>
        [.. (await OkAsync(session, sql)).OfType<RowsChunk>().SelectMany(c => c.Rows)];
}

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "sqlserver";
}
