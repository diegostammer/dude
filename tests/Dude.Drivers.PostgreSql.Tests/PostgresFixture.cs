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

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithName($"dude-test-pg-{Guid.NewGuid():N}"[..24])
        .WithDatabase("shop")
        .WithUsername("dude")
        .WithPassword(Password)
        .WithCommand("-c", "max_connections=50", "-c", "fsync=off")
        .Build();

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
