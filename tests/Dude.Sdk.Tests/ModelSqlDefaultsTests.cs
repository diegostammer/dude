using System.Runtime.CompilerServices;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.Sdk.Tests;

/// <summary>What an engine's model SQL offers when it keeps the defaults of the contract.</summary>
public class ModelSqlDefaultsTests
{
    /// <summary>An engine that only says what it must.</summary>
    private sealed class Bare(params string[] versions) : IModelSql
    {
        public IReadOnlyList<string> TargetVersions { get; } = versions;

        public IReadOnlyList<string> DataTypes { get; } = ["INT"];

        public IReadOnlyList<string> StorageEngines { get; } = [];

        public string CreateScript(DataModel model, ForwardOptions options) => string.Empty;

        public string AlterScript(string schema, ModelTable? before, ModelTable after, AlterOptions options) => string.Empty;

        public string ViewScript(string schema, ModelView view) => string.Empty;

        public string RoutineScript(string schema, ModelRoutine routine) => string.Empty;

        public string DropScript(string schema, string kind, string name) => string.Empty;

        public string SchemaScript(ModelSchema schema) => string.Empty;

        public DataModel ImportScript(string script, string defaultSchema) =>
            script.Length == 0 ? new() : new() { Schemas = [new ModelSchema { Name = defaultSchema, Tables = [new ModelTable { Name = script }] }] };

        public string ShowCreateTable(string schema, string table) => $"{schema}.{table}";
    }

    /// <summary>A session that answers every statement with the same events.</summary>
    private sealed class Scripted(params ExecutionEvent[] events) : IDbSession
    {
        public List<(string Sql, long MaxRows)> Ran { get; } = [];

        public ServerProfile Server => null!;

        public string SessionId => "1";

        public bool IsOpen => true;

        public string? CurrentDatabase => null;

        public string? CurrentSchema => null;

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Ran.Add((sql, options!.MaxRows));
            foreach (var e in events)
            {
                await Task.Yield();
                yield return e;
            }
        }

        public Task CancelAsync() => Task.CompletedTask;

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    [Feature("MODL-0092")]
    public void New_models_target_8_0_where_offered_else_the_newest_version_and_new_objects_start_from_MySQL_shapes()
    {
        IModelSql mysql = new Bare("5.7", "8.0", "8.4");
        IModelSql other = new Bare("1", "2");
        var options = new ModelOptions();
        mysql.ApplyDefaults(options);
        options.TargetVersion.ShouldBe("8.0");
        other.ApplyDefaults(options);
        options.TargetVersion.ShouldBe("2");
        Should.Throw<ArgumentNullException>(() => other.ApplyDefaults(null!));

        (other.EngineName, other.Features, other.NewTriggerBody).ShouldBe(("MySQL / MariaDB", ModelFeatures.None, "BEGIN\n    SET NEW.id = NEW.id;\nEND"));
        other.NewProcedure("p").ShouldBe("CREATE PROCEDURE p()\nBEGIN\nEND");
        other.Importable(new DbObject(ObjectKind.Table, "t")).ShouldBeTrue();
        (other.DefaultSchema, other.MaxNameLength, other.DataTypesFor("2")).ShouldBe(("mydb", 64, other.DataTypes));
        other.ReferentialActions.ShouldBe(["RESTRICT", "CASCADE", "SET NULL", "NO ACTION", "SET DEFAULT"]);
        other.TriggerTimings.ShouldBe(["BEFORE", "AFTER"]);
        other.PartitionMethods.ShouldBe(["", "HASH", "LINEAR HASH", "KEY", "LINEAR KEY", "RANGE", "LIST", "RANGE COLUMNS", "LIST COLUMNS"]);
        other.DefaultValues.ShouldBe(["NULL", "0", "''", "CURRENT_TIMESTAMP"]);
        other.Risks(null, new ModelTable(), new AlterOptions()).ShouldBeEmpty();
        new ChangeRisk("DropColumn", "note").ShouldBe(new ChangeRisk("DropColumn", "note"));
    }

    [Fact]
    [Feature("MODL-0092")]
    public async Task A_live_table_is_read_from_the_second_column_of_its_first_row_or_is_null_when_there_is_none()
    {
        IModelSql sql = new Bare("8.0");
        var empty = new ServerMessage(MessageSeverity.Error, "no such table");
        var done = new RequestCompleted(TimeSpan.Zero, null, false);

        var found = new Scripted(new ResultSetStarted(0, []), new RowsChunk(0, [["t", "CREATE TABLE t"], ["u", "ignored"]]), new ResultSetCompleted(0, 1, false), done);
        (await sql.ReadTableAsync(found, "shop", "t", TestContext.Current.CancellationToken))!.Name.ShouldBe("CREATE TABLE t");
        found.Ran.ShouldBe([("shop.t", 1L)]);

        (await sql.ReadTableAsync(new Scripted(new RowsChunk(0, []), done), "shop", "t", TestContext.Current.CancellationToken)).ShouldBeNull("no rows: no table");
        (await sql.ReadTableAsync(new Scripted(new RowsChunk(0, [["t", null]]), done), "shop", "t", TestContext.Current.CancellationToken)).ShouldBeNull("a NULL definition: no table");
        (await sql.ReadTableAsync(new Scripted(new RowsChunk(0, [["t", ""]]), done), "shop", "t", TestContext.Current.CancellationToken)).ShouldBeNull("a definition without a table");
        (await Should.ThrowAsync<InvalidOperationException>(() => sql.ReadTableAsync(new Scripted(new RequestCompleted(TimeSpan.Zero, empty, false)), "shop", "t", TestContext.Current.CancellationToken)))
            .Message.ShouldBe("no such table");
        (await sql.ReadObjectsAsync(found, [], TestContext.Current.CancellationToken)).ShouldBeNull("engines build them from the explorer's metadata by default");
        await Should.ThrowAsync<ArgumentNullException>(() => sql.ReadTableAsync(null!, "shop", "t", TestContext.Current.CancellationToken));
    }
}
