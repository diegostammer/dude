using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;
using Testcontainers.PostgreSql;

namespace Dude.Drivers.PostgreSql.Tests;

/// <summary>
/// One PostgreSQL container shared by the tests of a collection. The image defaults to the newest supported
/// version; DUDE_TEST_PG_IMAGE overrides it (the version matrix runs the suite once per image).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Password = "dude-test";

    public static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_PG_IMAGE") is { Length: > 0 } image ? image : "postgres:18-alpine";

    /// <summary>Server version the image tag promises, e.g. 9.6 for "postgres:9.6-alpine".</summary>
    public static Version ImageVersion
    {
        get
        {
            var tag = Image[(Image.IndexOf(':', StringComparison.Ordinal) + 1)..].Split('-')[0];
            return Version.Parse(tag.Contains('.', StringComparison.Ordinal) ? tag : tag + ".0");
        }
    }

    private readonly PostgreSqlContainer _container = Configure(new PostgreSqlBuilder(Image)
        .WithName($"dude-test-pg-{Guid.NewGuid():N}"[..24])
        .WithDatabase("shop")
        .WithUsername("dude")
        .WithPassword(Password)
        .WithCommand("-c", "max_connections=50", "-c", "fsync=off"))
        .Build();

    /// <summary>
    /// A server is ready when a login from the host works: pg_isready (Testcontainers' own check, from 9.3) runs inside the
    /// container and once passed while the published port still refused connections.
    /// </summary>
    internal static PostgreSqlBuilder Configure(PostgreSqlBuilder builder, string password = Password) =>
        builder.WithWaitStrategy(DotNet.Testcontainers.Builders.Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(password)));

    private sealed class LoginWorks(string password) : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(DotNet.Testcontainers.Containers.IContainer container)
        {
            var connection = $"Host={container.Hostname};Port={container.GetMappedPublicPort(5432)};Database=shop;Username=dude;Password={password};Timeout=3;Pooling=false";
            try
            {
                await using var db = new Npgsql.NpgsqlConnection(connection);
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is Npgsql.NpgsqlException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException)
            {
                await Task.Delay(500);
                return false;
            }
        }
    }

    public ConnectionSettings Settings => new()
    {
        DriverId = "postgresql",
        Host = _container.Hostname,
        Port = _container.GetMappedPublicPort(5432),
        Database = "shop",
        User = "dude",
        Password = Password,
        Tls = new TlsSettings { Mode = TlsMode.Disable },
    };

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    public async Task<PostgresSession> OpenAsync(ConnectionSettings? settings = null) =>
        (PostgresSession)await PostgresDriver.Instance.OpenAsync(settings ?? Settings, TestContext.Current.CancellationToken);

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
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
