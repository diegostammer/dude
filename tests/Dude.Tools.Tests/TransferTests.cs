using System.Runtime.CompilerServices;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Editing;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Dude.Tools.Transfer;

namespace Dude.Tools.Tests;

public class TransferTests
{
    private sealed class RowsSession(string? error = null) : IDbSession
    {
        public List<string> Executed { get; } = [];

        public ServerProfile Server { get; } = new() { Product = "Fake", Version = new Version(1, 0) };

        public string SessionId => "1";

        public bool IsOpen => true;

        public string? CurrentDatabase => null;

        public string? CurrentSchema => null;

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived { add { } remove { } }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Executed.Add(sql);
            await Task.Yield();
            yield return new ResultSetStarted(0, []);
            yield return new RowsChunk(0, [[1, "Ada"], [2, DBNull.Value]]);
            yield return new RequestCompleted(TimeSpan.Zero, error is null ? null : new ServerMessage(MessageSeverity.Error, error), false);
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

    private static readonly TableRef People = new("crm", "people");

    [Fact]
    [Feature("XFER-0053")]
    public async Task Reads_the_chosen_columns_and_conversions_of_the_filtered_rows()
    {
        RowTransfer.Query(PostgresDialect.Instance, People, ["id", "upper(name)"], " id > 1 ").ShouldBe("SELECT id, upper(name) FROM crm.people WHERE id > 1");
        RowTransfer.Query(PostgresDialect.Instance, People, ["id"]).ShouldBe("SELECT id FROM crm.people");
        var session = new RowsSession();
        var data = await RowTransfer.ReadAsync(session, PostgresDialect.Instance, People, ["id", "upper(name)"], cancellationToken: TestContext.Current.CancellationToken);
        data.Columns.ShouldBe(["id", "upper(name)"]);
        data.Rows.Select(r => (r[0], r[1])).ShouldBe([(1, "Ada"), (2, (object?)null)]);
        (await Should.ThrowAsync<InvalidOperationException>(() => RowTransfer.ReadAsync(new RowsSession("no such column"), PostgresDialect.Instance, People, ["x"],
            cancellationToken: TestContext.Current.CancellationToken))).Message.ShouldBe("no such column");
        Should.Throw<ArgumentException>(() => RowTransfer.Query(PostgresDialect.Instance, People, []));
        Should.Throw<ArgumentNullException>(() => RowTransfer.Query(null!, People, ["a"]));
        Should.Throw<ArgumentNullException>(() => RowTransfer.Query(PostgresDialect.Instance, null!, ["a"]));
        Should.Throw<ArgumentNullException>(() => RowTransfer.Query(PostgresDialect.Instance, People, null!));
        await Should.ThrowAsync<ArgumentNullException>(() => RowTransfer.ReadAsync(null!, PostgresDialect.Instance, People, ["a"], cancellationToken: TestContext.Current.CancellationToken));
    }
}
