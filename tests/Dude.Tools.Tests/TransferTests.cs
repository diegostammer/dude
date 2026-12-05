using System.Runtime.CompilerServices;
using Dude.Drivers.MySql;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Editing;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;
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

        // The result's columns are reported as they are read.
        IReadOnlyList<ColumnInfo>? read = null;
        await RowTransfer.ReadAsync(session, PostgresDialect.Instance, People, ["id"], cancellationToken: TestContext.Current.CancellationToken, columns: c => read = c);
        read.ShouldNotBeNull().ShouldBeEmpty();
    }

    private static ColumnInfo Column(string type, Type? clr = null, int? length = null, int? precision = null, int? scale = null) =>
        new() { Ordinal = 0, Name = "c", TypeName = type, ClrType = clr ?? typeof(object), Length = length, Precision = precision, Scale = scale };

    [Fact]
    [Feature("XFER-0029", "XFER-0053")]
    public void Created_tables_get_the_types_of_the_other_engine()
    {
        var my = MySqlDialect.Instance;
        var pg = PostgresDialect.Instance;
        string ToMy(ColumnInfo c) => TypeMapping.Translate(c, pg, my);
        string ToPg(ColumnInfo c) => TypeMapping.Translate(c, my, pg);

        // PostgreSQL to MySQL.
        ToMy(Column("integer[]")).ShouldBe("json");
        ToMy(Column("boolean")).ShouldBe("boolean");
        ToMy(Column("bool")).ShouldBe("boolean");
        ToMy(Column("int2")).ShouldBe("smallint");
        ToMy(Column("smallint")).ShouldBe("smallint");
        foreach (var name in new[] { "int4", "integer", "int", "serial" })
        {
            ToMy(Column(name)).ShouldBe("int");
        }

        foreach (var name in new[] { "int8", "bigint", "bigserial" })
        {
            ToMy(Column(name)).ShouldBe("bigint");
        }

        ToMy(Column("numeric(8,2)", precision: 8, scale: 2)).ShouldBe("decimal(8,2)");
        ToMy(Column("decimal")).ShouldBe("decimal(38,10)");
        ToMy(Column("numeric", precision: 90, scale: 2)).ShouldBe("decimal(38,10)");
        ToMy(Column("numeric", precision: 8, scale: 9)).ShouldBe("decimal(38,10)");
        ToMy(Column("numeric", precision: 8)).ShouldBe("decimal(38,10)");
        ToMy(Column("float4")).ShouldBe("float");
        ToMy(Column("real")).ShouldBe("float");
        ToMy(Column("float8")).ShouldBe("double");
        ToMy(Column("double precision")).ShouldBe("double");
        ToMy(Column("character varying(20)", length: 20)).ShouldBe("varchar(20)");
        ToMy(Column("varchar")).ShouldBe("longtext");
        ToMy(Column("varchar", length: 20000)).ShouldBe("longtext");
        ToMy(Column("character(3)", length: 3)).ShouldBe("char(3)");
        ToMy(Column("bpchar", length: 300)).ShouldBe("longtext");
        ToMy(Column("char")).ShouldBe("longtext");
        ToMy(Column("bytea")).ShouldBe("longblob");
        ToMy(Column("date")).ShouldBe("date");
        ToMy(Column("timestamp with time zone")).ShouldBe("datetime(6)");
        ToMy(Column("time without time zone")).ShouldBe("time(6)");
        ToMy(Column("uuid")).ShouldBe("char(36)");
        ToMy(Column("json")).ShouldBe("json");
        ToMy(Column("jsonb")).ShouldBe("json");
        ToMy(Column("interval")).ShouldBe("longtext");

        // MySQL to PostgreSQL.
        ToPg(Column("tinyint", typeof(bool))).ShouldBe("boolean");
        ToPg(Column("tinyint unsigned")).ShouldBe("smallint");
        ToPg(Column("smallint")).ShouldBe("smallint");
        ToPg(Column("smallint unsigned")).ShouldBe("integer");
        ToPg(Column("mediumint")).ShouldBe("integer");
        ToPg(Column("int")).ShouldBe("integer");
        ToPg(Column("integer unsigned")).ShouldBe("bigint");
        ToPg(Column("bigint")).ShouldBe("bigint");
        ToPg(Column("bigint unsigned")).ShouldBe("numeric(20)");
        ToPg(Column("decimal", precision: 6, scale: 2)).ShouldBe("numeric(6,2)");
        ToPg(Column("numeric")).ShouldBe("numeric");
        ToPg(Column("float")).ShouldBe("real");
        ToPg(Column("double")).ShouldBe("double precision");
        ToPg(Column("real")).ShouldBe("double precision");
        ToPg(Column("char", length: 2)).ShouldBe("char(2)");
        ToPg(Column("varchar", length: 20)).ShouldBe("varchar(20)");
        ToPg(Column("varchar")).ShouldBe("text");
        foreach (var name in new[] { "binary", "varbinary", "tinyblob", "blob", "mediumblob", "longblob", "geometry", "point", "linestring", "polygon", "multipoint", "multilinestring", "multipolygon", "geometrycollection", "geomcollection" })
        {
            ToPg(Column(name)).ShouldBe("bytea");
        }

        ToPg(Column("date")).ShouldBe("date");
        ToPg(Column("datetime")).ShouldBe("timestamp");
        ToPg(Column("timestamp")).ShouldBe("timestamp");
        ToPg(Column("time")).ShouldBe("interval");
        ToPg(Column("year")).ShouldBe("smallint");
        ToPg(Column("bit")).ShouldBe("bigint");
        ToPg(Column("json")).ShouldBe("jsonb");
        ToPg(Column("enum")).ShouldBe("text");

        // The same engine: PostgreSQL's types as they are; MySQL's with the sizes results leave out.
        TypeMapping.Translate(Column("numeric(8,2)"), pg, pg).ShouldBe("numeric(8,2)");
        string MyToMy(ColumnInfo c) => TypeMapping.Translate(c, my, my);
        MyToMy(Column("varchar", length: 20)).ShouldBe("varchar(20)");
        MyToMy(Column("varchar")).ShouldBe("longtext");
        MyToMy(Column("varbinary", length: 8)).ShouldBe("varbinary(8)");
        MyToMy(Column("varbinary")).ShouldBe("longblob");
        MyToMy(Column("char", length: 3)).ShouldBe("char(3)");
        MyToMy(Column("binary", length: 300)).ShouldBe("longblob");
        MyToMy(Column("char", length: 300)).ShouldBe("longtext");
        MyToMy(Column("decimal", precision: 6, scale: 2)).ShouldBe("decimal(6,2)");
        MyToMy(Column("numeric")).ShouldBe("decimal(38,10)");
        MyToMy(Column("int unsigned")).ShouldBe("int unsigned");

        Should.Throw<ArgumentNullException>(() => TypeMapping.Translate(null!, pg, my));
        Should.Throw<ArgumentNullException>(() => TypeMapping.Translate(Column("int"), null!, my));
        Should.Throw<ArgumentNullException>(() => TypeMapping.Translate(Column("int"), pg, null!));

        // CREATE TABLE IF NOT EXISTS, columns without a known type as text.
        RowTransfer.CreateTable(new TableRef("shop", "copy"), ["a", "b"], [Column("int")], my, pg)
            .ShouldBe("CREATE TABLE IF NOT EXISTS shop.copy (\n    a integer,\n    b text\n)");
        Should.Throw<ArgumentNullException>(() => RowTransfer.CreateTable(new TableRef("shop", "copy"), null!, [], my, pg));
        Should.Throw<ArgumentNullException>(() => RowTransfer.CreateTable(new TableRef("shop", "copy"), [], null!, my, pg));
    }
}
