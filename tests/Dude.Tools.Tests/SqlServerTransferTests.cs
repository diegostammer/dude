using System.Data.SqlTypes;
using Dude.Drivers.MySql;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;
using Dude.Tools.Transfer;

namespace Dude.Tools.Tests;

/// <summary>Copies and imports into and out of SQL Server: its types in the other engines' names and back, MERGE, transactions and batches.</summary>
public class SqlServerTransferTests
{
    private static readonly SqlDialect Ms = TSqlDialect.Instance;
    private static readonly SqlDialect My = MySqlDialect.Instance;
    private static readonly SqlDialect Pg = PostgresDialect.Instance;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ColumnInfo Column(string type, Type? clr = null, int? length = null, int? precision = null, int? scale = null) =>
        new() { Ordinal = 0, Name = "c", TypeName = type, ClrType = clr ?? typeof(object), Length = length, Precision = precision, Scale = scale };

    [Fact]
    [Feature("XFER-0029", "XFER-0053")]
    public void Sql_server_keeps_its_own_types_with_their_sizes()
    {
        string Same(ColumnInfo c) => TypeMapping.Translate(c, Ms, Ms);
        Same(Column("varchar", length: 20)).ShouldBe("varchar(20)");
        Same(Column("varchar")).ShouldBe("varchar(max)");
        Same(Column("varbinary", length: 9000)).ShouldBe("varbinary(max)");
        Same(Column("nvarchar", length: 4000)).ShouldBe("nvarchar(4000)");
        Same(Column("nvarchar", length: 5000)).ShouldBe("nvarchar(max)");
        Same(Column("char", length: 10)).ShouldBe("char(10)");
        Same(Column("char", length: 9000)).ShouldBe("varchar(max)");
        Same(Column("binary")).ShouldBe("varbinary(max)");
        Same(Column("nchar", length: 5)).ShouldBe("nchar(5)");
        Same(Column("nchar")).ShouldBe("nvarchar(max)");
        Same(Column("decimal", precision: 6, scale: 2)).ShouldBe("decimal(6,2)");
        Same(Column("numeric")).ShouldBe("decimal(38,10)");
        Same(Column("datetime2", scale: 3)).ShouldBe("datetime2(3)");
        Same(Column("time")).ShouldBe("time");
        Same(Column("datetimeoffset", scale: 9)).ShouldBe("datetimeoffset");
        Same(Column("timestamp")).ShouldBe("binary(8)");
        Same(Column("rowversion")).ShouldBe("binary(8)");
        Same(Column("Geography")).ShouldBe("Geography");
    }

    [Fact]
    [Feature("XFER-0029", "XFER-0053")]
    public void Mysql_and_postgresql_types_get_sql_server_names()
    {
        string FromMy(ColumnInfo c) => TypeMapping.Translate(c, My, Ms);
        string FromPg(ColumnInfo c) => TypeMapping.Translate(c, Pg, Ms);

        // MySQL: signed TINYINT and unsigned integers one size up, its REAL a double, TIME as time.
        FromMy(Column("tinyint", typeof(bool))).ShouldBe("bit");
        FromMy(Column("tinyint")).ShouldBe("smallint");
        FromMy(Column("tinyint unsigned")).ShouldBe("tinyint");
        FromMy(Column("smallint")).ShouldBe("smallint");
        FromMy(Column("smallint unsigned")).ShouldBe("int");
        FromMy(Column("mediumint unsigned")).ShouldBe("int");
        FromMy(Column("int")).ShouldBe("int");
        FromMy(Column("integer")).ShouldBe("int");
        FromMy(Column("mediumint")).ShouldBe("int");
        FromMy(Column("int unsigned")).ShouldBe("bigint");
        FromMy(Column("integer unsigned")).ShouldBe("bigint");
        FromMy(Column("bigint")).ShouldBe("bigint");
        FromMy(Column("bigint unsigned")).ShouldBe("decimal(20,0)");
        FromMy(Column("float")).ShouldBe("real");
        FromMy(Column("real")).ShouldBe("float");
        FromMy(Column("double")).ShouldBe("float");
        FromMy(Column("time")).ShouldBe("time");
        FromMy(Column("varbinary", length: 8)).ShouldBe("varbinary(8)");
        FromMy(Column("binary")).ShouldBe("varbinary(max)");
        FromMy(Column("blob")).ShouldBe("varbinary(max)");
        FromMy(Column("decimal", precision: 65, scale: 2)).ShouldBe("decimal(38,10)");
        FromMy(Column("decimal", precision: 9, scale: 2)).ShouldBe("decimal(9,2)");
        FromMy(Column("varchar", length: 20)).ShouldBe("nvarchar(20)");
        FromMy(Column("char", length: 3)).ShouldBe("nchar(3)");
        FromMy(Column("datetime")).ShouldBe("datetime2");
        FromMy(Column("json")).ShouldBe("nvarchar(max)");
        FromMy(Column("enum")).ShouldBe("nvarchar(max)");

        // PostgreSQL.
        FromPg(Column("boolean", typeof(bool))).ShouldBe("bit");
        FromPg(Column("smallint")).ShouldBe("smallint");
        FromPg(Column("integer")).ShouldBe("int");
        FromPg(Column("real")).ShouldBe("real");
        FromPg(Column("double precision")).ShouldBe("float");
        FromPg(Column("timestamp(3) without time zone")).ShouldBe("datetime2");
        FromPg(Column("timestamp with time zone")).ShouldBe("datetimeoffset");
        FromPg(Column("uuid")).ShouldBe("uniqueidentifier");
        FromPg(Column("integer[]")).ShouldBe("nvarchar(max)");
        FromPg(Column("numeric", precision: 8, scale: 2)).ShouldBe("decimal(8,2)");
        FromPg(Column("character(3)", length: 3)).ShouldBe("nchar(3)");
        FromPg(Column("bpchar", length: 5000)).ShouldBe("nvarchar(max)");
        FromPg(Column("character varying(20)", length: 20)).ShouldBe("nvarchar(20)");
        FromPg(Column("character varying")).ShouldBe("nvarchar(max)");
        FromPg(Column("text")).ShouldBe("nvarchar(max)");
        FromPg(Column("bytea")).ShouldBe("varbinary(max)");
    }

    [Fact]
    [Feature("XFER-0029", "XFER-0053")]
    public void Sql_server_types_get_mysql_and_postgresql_names()
    {
        string ToPg(ColumnInfo c) => TypeMapping.Translate(c, Ms, Pg);
        string ToMy(ColumnInfo c) => TypeMapping.Translate(c, Ms, My);
        ToPg(Column("bit")).ShouldBe("boolean");
        ToPg(Column("money")).ShouldBe("numeric(19,4)");
        ToPg(Column("datetimeoffset")).ShouldBe("timestamp with time zone");
        ToPg(Column("rowversion")).ShouldBe("bytea");
        ToPg(Column("decimal", precision: 6, scale: 2)).ShouldBe("numeric(6,2)");
        ToPg(Column("numeric")).ShouldBe("numeric");
        ToPg(Column("char", length: 10)).ShouldBe("char(10)");
        ToPg(Column("nchar")).ShouldBe("text");
        ToPg(Column("nchar", length: 5000)).ShouldBe("text");
        ToPg(Column("nvarchar", length: 20)).ShouldBe("varchar(20)");
        ToPg(Column("varchar")).ShouldBe("text");
        ToPg(Column("geography")).ShouldBe("text");

        ToMy(Column("bit")).ShouldBe("boolean");
        ToMy(Column("tinyint")).ShouldBe("tinyint unsigned");
        ToMy(Column("uniqueidentifier")).ShouldBe("char(36)");
        ToMy(Column("decimal", precision: 6, scale: 2)).ShouldBe("decimal(6,2)");
        ToMy(Column("char", length: 10)).ShouldBe("char(10)");
        ToMy(Column("nchar", length: 300)).ShouldBe("longtext");
        ToMy(Column("nvarchar", length: 20)).ShouldBe("varchar(20)");
        ToMy(Column("varchar")).ShouldBe("longtext");
        ToMy(Column("binary", length: 8)).ShouldBe("varbinary(8)");
        ToMy(Column("varbinary")).ShouldBe("longblob");
        ToMy(Column("xml")).ShouldBe("longtext");
    }

    [Fact]
    [Feature("XFER-0029", "XFER-0053")]
    public void Created_sql_server_tables_are_made_only_when_the_name_is_not_a_table()
    {
        RowTransfer.CreateTable(new TableRef("dbo", "copy"), ["a", "b"], [Column("integer")], Pg, Ms)
            .ShouldBe("IF OBJECT_ID('dbo.copy', N'U') IS NULL CREATE TABLE dbo.copy (\n    a int,\n    b nvarchar(max)\n)");
        Should.Throw<ArgumentNullException>(() => RowTransfer.CreateTable(null!, [], [], Pg, Ms));
        Should.Throw<ArgumentNullException>(() => RowTransfer.CreateTable(new TableRef("dbo", "copy"), [], [], Pg, null!));

        // Inferred types in SQL Server's names.
        InferredType[] inferred = [InferredType.Boolean, InferredType.Integer, InferredType.BigInt, InferredType.Decimal, InferredType.Date, InferredType.Timestamp, InferredType.Uuid, InferredType.Json, InferredType.Text];
        inferred.Select(t => TypeInference.TypeName(t, Ms)).ShouldBe(["bit", "int", "bigint", "decimal(38,10)", "date", "datetime2", "uniqueidentifier", "nvarchar(max)", "nvarchar(max)"]);
    }

    private static ImportPlan Plan(ImportMode mode, params string[] columns) => new()
    {
        Target = new TableRef("dbo", "items"),
        Columns = [.. columns.Select(c => new ColumnMapping(c, c))],
        Mode = mode,
        KeyColumns = mode is ImportMode.Upsert or ImportMode.SkipDuplicates ? ["id"] : [],
        BatchSize = 2,
    };

    [Fact]
    [Feature("IOEX-0071", "XFER-0053")]
    public async Task Sql_server_imports_merge_duplicates_in_one_transaction()
    {
        var session = new RecordingSession();
        var data = new TabularData(["id", "name", "photo"], [[1, "Ann", new byte[] { 1 }], [2, null, null]]);
        await ImportRunner.RunAsync(session, Ms, data, Plan(ImportMode.Upsert, "id", "name", "photo"), cancellationToken: Ct);
        session.Executed.Select(e => e.Sql).ShouldBe(
        [
            "BEGIN TRANSACTION",
            "MERGE INTO dbo.items WITH (HOLDLOCK) AS t USING (VALUES (@p1, @p2, @p3), (@p4, @p5, @p6)) AS s (id, name, photo) ON t.id = s.id " +
                "WHEN MATCHED THEN UPDATE SET t.name = s.name, t.photo = s.photo WHEN NOT MATCHED THEN INSERT (id, name, photo) VALUES (s.id, s.name, s.photo);",
            "COMMIT",
        ]);

        // NULL in a column of bytes goes as a binary NULL; other NULLs untyped.
        var values = session.Executed[1].Parameters.Select(p => p.Value).ToList();
        values[4].ShouldBeNull();
        values[5].ShouldBe(SqlBinary.Null);

        session.Executed.Clear();
        await ImportRunner.RunAsync(session, Ms, data, Plan(ImportMode.SkipDuplicates, "id", "name") with { SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Single().Sql.ShouldBe("MERGE INTO dbo.items WITH (HOLDLOCK) AS t USING (VALUES (@p1, @p2), (@p3, @p4)) AS s (id, name) ON t.id = s.id " +
            "WHEN NOT MATCHED THEN INSERT (id, name) VALUES (s.id, s.name);");
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, Ms, data, Plan(ImportMode.Upsert, "id") with { SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Single().Sql.ShouldNotContain("WHEN MATCHED");

        // Times keep their offset into SQL Server; PostgreSQL gets them in UTC. Arrays go to SQL Server as JSON.
        var moment = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
        var timed = new TabularData(["id", "name"], [[moment, new[] { 1, 2 }]]);
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, Ms, timed, Plan(ImportMode.Append, "id", "name") with { SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Single().Parameters.Select(p => p.Value).ShouldBe([moment, "[1,2]"]);
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, Pg, timed, Plan(ImportMode.Append, "id") with { SingleTransaction = false }, cancellationToken: Ct);
        ((DateTimeOffset)session.Executed.Single().Parameters[0].Value!).Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    [Feature("IOEX-0071", "IOEX-0074")]
    public async Task Sql_server_batches_stay_within_its_parameter_and_row_limits()
    {
        var session = new RecordingSession();
        var rows = Enumerable.Range(1, 1500).Select(i => new object?[] { i, "x", "y" }).ToList();
        await ImportRunner.RunAsync(session, Ms, new TabularData(["id", "a", "b"], rows), Plan(ImportMode.Append, "id", "a", "b") with { BatchSize = 5000, SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Select(e => e.Parameters.Count).ShouldBe([1998, 1998, 504], "2000 parameters at most: 666 rows of three");
        session.Executed.Clear();
        await ImportRunner.RunAsync(session, Ms, new TabularData(["id"], [.. rows.Select(r => new[] { r[0] })]), Plan(ImportMode.Append, "id") with { BatchSize = 5000, SingleTransaction = false }, cancellationToken: Ct);
        session.Executed.Select(e => e.Parameters.Count).ShouldBe([1000, 500], "1000 rows of VALUES at most");

        // Triggers are switched off in SQL Server's words.
        var plan = Plan(ImportMode.Append, "id").WithoutTriggers(Ms);
        (plan.Before.Single(), plan.After.Single()).ShouldBe(("DISABLE TRIGGER ALL ON dbo.items", "ENABLE TRIGGER ALL ON dbo.items"));
        ImportPlan.CanDisableTriggers(Ms).ShouldBeTrue();
    }
}
