using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using MySqlConnector;

// One container at a time: the collections (MySQL, then MariaDB) run one after the other.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dude.Drivers.MySql.Tests;

/// <summary>
/// One MySQL or MariaDB container shared by the tests of a collection. Two slots run by default (mysql:8.4, then
/// mariadb:11); DUDE_TEST_MYSQL_IMAGE replaces them with one image (the version matrix runs the suite once per image)
/// and the second slot's tests are skipped.
/// </summary>
public abstract class ServerFixture : IAsyncLifetime
{
    public const string Password = "dude-test";

    public static string? Override => Environment.GetEnvironmentVariable("DUDE_TEST_MYSQL_IMAGE") is { Length: > 0 } image ? image : null;

    private IContainer? _container;

    /// <summary>The image this slot runs, or null when the slot is skipped.</summary>
    public abstract string? Image { get; }

    public bool IsMariaDb => Image?.Contains("mariadb", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The product the image runs.</summary>
    public string Product => IsMariaDb ? "MariaDB" : "MySQL";

    /// <summary>True when the server is MySQL at least <paramref name="mysql"/>, or MariaDB at least <paramref name="mariaDb"/> (null: never).</summary>
    public bool AtLeast(Version? mysql, Version? mariaDb)
    {
        var first = IsMariaDb ? mariaDb : mysql;
        return first is not null && ImageVersion >= new Version(first.Major, first.Minor);
    }

    /// <summary>Server version the image tag promises, e.g. 5.7 for "mysql:5.7".</summary>
    public Version ImageVersion
    {
        get
        {
            var image = Image!;
            var tag = image[(image.IndexOf(':', StringComparison.Ordinal) + 1)..].Split('-')[0];
            return Version.Parse(tag.Contains('.', StringComparison.Ordinal) ? tag : tag + ".0");
        }
    }

    public IContainer Container => _container!;

    public string Host => _container!.Hostname;

    public int Port => _container!.GetMappedPublicPort(3306);

    /// <summary>The root login on the shop database (skips the test when this slot does not run).</summary>
    public ConnectionSettings Settings
    {
        get
        {
            Require();
            return new()
            {
                DriverId = "mysql",
                Host = Host,
                Port = Port,
                Database = "shop",
                User = "root",
                Password = Password,
                Tls = new TlsSettings { Mode = TlsMode.Prefer },
            };
        }
    }

    /// <summary>
    /// The server runs TLS with a certificate from <see cref="Pki"/> (for "localhost") where its build has a usable TLS
    /// library: MySQL 5.7 and later, MariaDB 10.2 and later (older images ship yaSSL with TLS 1.0 only).
    /// </summary>
    public bool HasTls => AtLeast(new Version(5, 7), new Version(10, 2));

    /// <summary>The certificate authority that issued the server certificate (when <see cref="HasTls"/>).</summary>
    public TestPki Pki { get; } = new();

    public async ValueTask InitializeAsync()
    {
        if (Image is null)
        {
            return;
        }

        var builder = Configure(new ContainerBuilder(Image), Image);
        if (HasTls)
        {
            var (certificate, certificatePem, keyPem) = Pki.Issue("localhost");
            certificate.Dispose();
            builder = builder
                .WithResourceMapping(Encoding.UTF8.GetBytes(File.ReadAllText(Pki.AuthorityFile)), FilePath.Of("/tls/ca.pem"))
                .WithResourceMapping(Encoding.UTF8.GetBytes(certificatePem), FilePath.Of("/tls/server.crt"))
                .WithResourceMapping(Encoding.UTF8.GetBytes(keyPem), FilePath.Of("/tls/server.key"))
                .WithCommand("--ssl-ca=/tls/ca.pem", "--ssl-cert=/tls/server.crt", "--ssl-key=/tls/server.key");
        }

        _container = builder.Build();
        await _container.StartAsync();
    }

    /// <summary>The container settings every test server shares: root password, the shop database, utf8mb4, and a wait for a working login.</summary>
    public static ContainerBuilder Configure(ContainerBuilder builder, string image, string name = "dude-test-my")
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .WithName($"{name}-{Guid.NewGuid():N}"[..24])
            .WithEnvironment("MYSQL_ROOT_PASSWORD", Password)
            .WithEnvironment("MYSQL_DATABASE", "shop")
            .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
            .WithEnvironment("MARIADB_DATABASE", "shop")
            .WithPortBinding(3306, true)
            .WithCommand("--character-set-server=utf8mb4", "--collation-server=utf8mb4_unicode_ci", "--max-connections=60",
                "--innodb-flush-log-at-trx-commit=0", "--skip-name-resolve", "--event-scheduler=OFF")
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(TimeSpan.FromMinutes(4))));
    }

    /// <summary>Ready when root can log in over TCP (the entrypoint's temporary server listens on the socket only).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            var connection = $"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;Password={Password};Database=shop;" +
                "Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true";
            try
            {
                await using var db = new MySqlConnection(connection);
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

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        Pki.Dispose();

        GC.SuppressFinalize(this);
    }

    /// <summary>Opens a session as root on the shop database (skips the test when this slot does not run).</summary>
    public async Task<MySqlSession> OpenAsync(ConnectionSettings? settings = null)
    {
        Require();
        return (MySqlSession)await MySqlDriver.Instance.OpenAsync(settings ?? Settings, TestContext.Current.CancellationToken);
    }

    /// <summary>Skips the test when this slot runs no server.</summary>
    public void Require()
    {
        if (Image is null)
        {
            Assert.Skip("DUDE_TEST_MYSQL_IMAGE runs one image, in the first slot.");
        }
    }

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

/// <summary>The first slot: DUDE_TEST_MYSQL_IMAGE, or mysql:8.4.</summary>
public sealed class MySqlFixture : ServerFixture
{
    public override string? Image => Override ?? "mysql:8.4";
}

/// <summary>The second slot: mariadb:11, unless DUDE_TEST_MYSQL_IMAGE runs one image only.</summary>
public sealed class MariaDbFixture : ServerFixture
{
    public override string? Image => Override is null ? "mariadb:11" : null;
}

[CollectionDefinition(Name)]
public sealed class MySqlCollection : ICollectionFixture<MySqlFixture>
{
    public const string Name = "mysql";
}

[CollectionDefinition(Name)]
public sealed class MariaDbCollection : ICollectionFixture<MariaDbFixture>
{
    public const string Name = "mariadb";
}
