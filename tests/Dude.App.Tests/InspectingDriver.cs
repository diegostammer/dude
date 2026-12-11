using System.Runtime.CompilerServices;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>A driver whose sessions list one schema and answer queries with no rows, or fail as told.</summary>
internal sealed class InspectingDriver(string id = "inspecting") : IDriver
{
    public Exception? Failure { get; set; }

    public DriverInfo Info { get; } = new() { Id = id, Name = "Inspecting", DefaultPort = 1 };

    /// <summary>What the session reads for one object (null: the server does not have it).</summary>
    public Func<DbObject, DbObject?> Inspect { get; set; } = _ => null;

    public SqlDialect Dialect { get; } = new() { Name = "plain" };

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = id };

    public string BuildUrl(ConnectionSettings settings) => "inspecting://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => Task.FromResult<IDbSession>(new Session(this));

    private sealed class Session(InspectingDriver driver) : IDbSession, ISchemaInspector
    {
        public ServerProfile Server { get; } = new() { Product = "Inspecting", Version = new Version(1, 0) };

        public string SessionId => "1";

        public bool IsOpen => true;

        public string? CurrentDatabase => "db";

        public string? CurrentSchema => "s";

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (driver.Failure is { } failure)
            {
                throw failure;
            }

            yield return new RequestCompleted(TimeSpan.Zero, null, false);
        }

        public Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DbObject>>([]);

        public Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default)
        {
            var db = new DbObject(ObjectKind.Database, "db");
            db.Add(new DbObject(ObjectKind.Schema, "s")).Add(new DbObject(ObjectKind.Table, "t"));
            return Task.FromResult(db);
        }

        public Task<DbObject?> InspectObjectAsync(DbObject target, CancellationToken cancellationToken = default) => Task.FromResult(driver.Inspect(target));

        public Task<string?> GetDefinitionAsync(DbObject target, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task CancelAsync() => Task.CompletedTask;

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
