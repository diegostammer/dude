using System.Runtime.CompilerServices;
using Dude.Core.Connections;
using Dude.Drivers.MySql;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// A server without a server, for comparisons: its catalog is the tables given (or the tree the test builds), its rows
/// those the test answers; it reads model SQL as MySQL does.
/// </summary>
internal sealed class CatalogDriver(string id = "catalog") : IDriver
{
    public Dictionary<string, string[]> Tables { get; } = new(StringComparer.Ordinal);

    public Func<string, IReadOnlyList<ExecutionEvent>> Rows { get; set; } = _ => [];

    public bool Refuses { get; set; }

    public DriverInfo Info { get; } = new() { Id = id, Name = "Catalog", DefaultPort = 3306, UrlSchemes = [id] };

    public SqlDialect Dialect { get; init; } = MySqlDialect.Instance;

    /// <summary>The catalog the server shows; by default its tables, with nullable int columns, in schema "shop".</summary>
    public Func<DbObject>? Catalog { get; set; }

    public IModelSql ModelSql => MySqlModelSql.Instance;

    /// <summary>What builds routine calls on this server; none unless the test gives one.</summary>
    public Sdk.Routines.IRoutineCaller? RoutineCaller { get; set; }

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = id };

    public string BuildUrl(ConnectionSettings settings) => id + "://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Refuses ? throw new ConnectionException("The server refuses new connections.") : Task.FromResult<IDbSession>(new Session(this));

    private sealed class Session(CatalogDriver driver) : IDbSession, ISchemaInspector
    {
        public ServerProfile Server { get; } = new() { Product = "MySQL", Version = new Version(8, 4) };

        public string SessionId => "1";

        public bool IsOpen => true;

        public string? CurrentDatabase => "shop";

        public string? CurrentSchema => "shop";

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
            foreach (var e in driver.Rows(sql))
            {
                yield return e;
            }

            yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), null, false);
        }

        public Task<IReadOnlyList<DbObject>> ListDatabasesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DbObject>>([]);

        public Task<DbObject> InspectAsync(InspectionScope scope, CancellationToken cancellationToken = default)
        {
            if (driver.Catalog is { } catalog)
            {
                return Task.FromResult(catalog());
            }

            var database = new DbObject(ObjectKind.Database, "shop");
            var schema = database.Add(new DbObject(ObjectKind.Schema, "shop"));
            foreach (var (name, columns) in driver.Tables)
            {
                var table = schema.Add(new DbObject(ObjectKind.Table, name));
                for (var i = 0; i < columns.Length; i++)
                {
                    table.Add(new DbObject(ObjectKind.Column, columns[i]) { Column = new ColumnDetails("int", true, i + 1) });
                }
            }

            return Task.FromResult(database);
        }

        public Task<DbObject?> InspectObjectAsync(DbObject target, CancellationToken cancellationToken = default) => Task.FromResult<DbObject?>(null);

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
