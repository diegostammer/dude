using System.Text.RegularExpressions;
using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;
using Microsoft.Data.SqlClient;
using S = Dude.Drivers.SqlServer.SqlServerSession;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// The built-in dump: the test schema (memory-optimized, temporal, graph, ledger and partitioned tables, typed and
/// schema-bound modules) written and run into an empty database rebuilds the same definitions; rows of every type and
/// the dump's options on a database of their own.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed partial class DumpTests(SqlServerFixture server)
{
    private const string Copy = "inventory_dump";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex Go();

    private async Task RunAsync(string script, string database)
    {
        foreach (var batch in Go().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await server.AdminAsync(batch, database);
        }
    }

    private async Task<string> DumpAsync(string database, DumpOptions options, List<string>? log = null, List<double>? progress = null)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = database });
        var output = new StringWriter();
        await session.DumpAsync(options, output, progress is null ? null : new SyncProgress(progress.Add), log is null ? null : log.Add, Ct);
        return output.ToString();
    }

    private async Task NewDatabaseAsync(string name, string? sql = null)
    {
        await DropDatabaseAsync(name);
        await server.AdminAsync($"CREATE DATABASE {name}");
        if (sql is not null)
        {
            await RunAsync(sql, name);
        }
    }

    private Task DropDatabaseAsync(string name) =>
        server.AdminAsync($"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {name}; END");

    private async Task<Dictionary<string, string?>> DefinitionsAsync(string database)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = database });
        var root = await session.InspectAsync(new InspectionScope { Schemas = ["inv"] }, Ct);
        var definitions = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var node in root.ChildrenOf(ObjectKind.Schema).SelectMany(s => s.Children))
        {
            definitions[$"{node.Kind} {node.Name}"] = await session.GetDefinitionAsync(node, Ct);
        }

        return definitions;
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public async Task The_dump_of_the_test_schema_rebuilds_it_in_an_empty_database()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        var log = new List<string>();
        var progress = new List<double>();
        var script = await DumpAsync(InspectorTests.Database, new DumpOptions { File = "x", Objects = [new DumpObject("inv")], Comment = "a note\nover two lines", Clean = true }, log, progress);
        script.ShouldContain("-- a note\n-- over two lines\n");
        script.ShouldNotContain("CREATE VIEW inv.audit_ledger", Case.Insensitive);
        log.ShouldContain("table data inv.knows left out: graph edges name node ids that a restore numbers anew");
        log.ShouldContain("trigger inv.rich_insert");
        log[^1].ShouldBe("done");
        progress[^1].ShouldBe(1);

        // The storage the tables are on is the database's: the copy gets it first, as the definition test does.
        await NewDatabaseAsync(Copy);
        await using (var session = await server.OpenAsync(server.Settings with { Database = InspectorTests.Database }))
        {
            var root = await session.InspectAsync(new InspectionScope { Schemas = ["inv"] }, Ct);
            foreach (var storage in root.Children.Where(c => c.Kind == ObjectKind.Tablespace && c.Name != "PRIMARY"))
            {
                await RunAsync((await session.GetDefinitionAsync(storage, Ct))!, Copy);
            }

            await server.AdminAsync($"ALTER DATABASE {Copy} ADD FILE (NAME = 'dump_fg', FILENAME = '/var/opt/mssql/data/{Copy}_fg.ndf') TO FILEGROUP inv_fg; " +
                $"ALTER DATABASE {Copy} ADD FILE (NAME = 'dump_mem', FILENAME = '/var/opt/mssql/data/{Copy}_mem') TO FILEGROUP inv_mem");
            foreach (var partitioning in root.Children.Where(c => c.Subtype is "partition-function").Concat(root.Children.Where(c => c.Subtype is "partition-scheme")))
            {
                await RunAsync((await session.GetDefinitionAsync(partitioning, Ct))!, Copy);
            }
        }

        await RunAsync(script, Copy);
        var original = await DefinitionsAsync(InspectorTests.Database);
        var copy = await DefinitionsAsync(Copy);
        foreach (var (key, definition) in original.Where(d => d.Key.Split(' ')[0] is "Table" or "View" or "Function" or "Procedure" or "Synonym" or "Sequence" or "Type"))
        {
            copy[key].ShouldBe(definition, key);
        }

        await DropDatabaseAsync(Copy);
    }

    [Fact]
    public async Task Rows_of_every_type_and_the_dump_options()
    {
        const string From = "dump_rows";
        const string To = "dump_rows_to";
        await NewDatabaseAsync(From, """
            CREATE TABLE dbo.everything (id int IDENTITY PRIMARY KEY, n nvarchar(20), v varchar(20), b varbinary(max), small smalldatetime, dt datetime, dt2 datetime2(7),
              dto datetimeoffset(7), d date, t time(3), num numeric(20, 4), m money, r real, f float, bit bit, g geometry, h hierarchyid, x xml, u uniqueidentifier,
              s sql_variant, big bigint, tiny tinyint);
            INSERT dbo.everything (n, v, b, small, dt, dt2, dto, d, t, num, m, r, f, bit, g, h, x, u, s, big, tiny) VALUES
              (N'ação ''q''', 'plain', 0x, '2026-01-02 03:04', '2026-01-02 03:04:05.003', '2026-01-02 03:04:05.1234567', '2026-01-02 03:04:05.1234567 -03:00',
               '2026-01-02', '03:04:05.123', -1234567890123456.1234, 922337203685477.5807, 1.5, 1e-300, 1, geometry::Point(1, 2, 0), hierarchyid::GetRoot(),
               N'<r a="1"/>', NEWID(), CAST(42 AS int), -9223372036854775808, 255);
            CREATE TABLE dbo.many (id int PRIMARY KEY, other int CONSTRAINT fk_many_many REFERENCES dbo.many (id));
            INSERT dbo.many (id) SELECT TOP (250) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) FROM sys.all_objects;
            CREATE TABLE dbo.empty (id int);
            CREATE TABLE dbo.versions (ver rowversion);
            INSERT dbo.versions DEFAULT VALUES;
            CREATE TABLE dbo.left_out (id int);
            GO
            CREATE TRIGGER dbo.many_insert ON dbo.many AFTER INSERT AS SET NOCOUNT ON;
            GO
            CREATE PROCEDURE dbo.nothing AS SET NOCOUNT ON;
            GO
            CREATE PROCEDURE dbo.hidden WITH ENCRYPTION AS SET NOCOUNT ON;
            GO
            CREATE VIEW dbo.loop_a AS SELECT id FROM dbo.many;
            """);
        try
        {
            // Many rows: one INSERT per row, or per hundred rows; no transaction around the dump.
            var options = new DumpOptions { File = "x", ExcludeTables = ["dbo.left_out"], Consistency = DumpConsistency.None };
            var single = await DumpAsync(From, options with { ExtendedInserts = false });
            Regex.Count(single, "INSERT INTO dbo.many").ShouldBe(250);
            var extended = await DumpAsync(From, options);
            Regex.Count(extended, "INSERT INTO dbo.many").ShouldBe(3);
            extended.ShouldContain("ALTER TABLE dbo.many ADD CONSTRAINT fk_many_many FOREIGN KEY");
            extended.ShouldNotContain("left_out");
            extended.ShouldNotContain("INSERT INTO dbo.empty");
            extended.ShouldContain("INSERT INTO dbo.versions DEFAULT VALUES;\nGO");
            extended.ShouldNotContain("SET IDENTITY_INSERT dbo.many");
            extended.ShouldNotContain("hidden", Case.Sensitive, "an encrypted module has no definition to write");

            // Every value comes back as it was.
            await NewDatabaseAsync(To);
            await RunAsync(extended, To);
            const string Values = """
                SELECT CONCAT_WS('|', id, n, v, CONVERT(varchar(10), b, 1), CONVERT(varchar(30), small, 126), CONVERT(varchar(30), dt, 126), dt2, dto, d, t, num, m, r, f, bit,
                  g.STAsText(), h.ToString(), CAST(x AS nvarchar(max)), u, CAST(s AS nvarchar(20)), big, tiny, (SELECT COUNT(*) FROM dbo.many), (SELECT COUNT(*) FROM dbo.versions))
                FROM dbo.everything
                """;
            await using (var from = await server.OpenAsync(server.Settings with { Database = From }))
            {
                await using var to = await server.OpenAsync(server.Settings with { Database = To });
                (await Scalar(to, Values)).ShouldBe(await Scalar(from, Values));
            }

            // Schema only, data only, without routines or triggers, with the database itself.
            var schemaOnly = await DumpAsync(From, options with { Content = DumpContent.SchemaOnly, Routines = false, Triggers = false, CreateDatabase = true });
            schemaOnly.ShouldContain($"CREATE DATABASE [{From}];\nGO\nUSE [{From}];");
            schemaOnly.ShouldContain("CREATE TABLE dbo.many");
            schemaOnly.ShouldContain("CREATE VIEW dbo.loop_a");
            schemaOnly.ShouldNotContain("INSERT INTO");
            schemaOnly.ShouldNotContain("nothing");
            schemaOnly.ShouldNotContain("many_insert");
            var dataOnly = await DumpAsync(From, options with { Content = DumpContent.DataOnly, Clean = true });
            dataOnly.ShouldContain("INSERT INTO dbo.many");
            dataOnly.ShouldNotContain("CREATE ");
            dataOnly.ShouldNotContain("DROP ");

            // A writer that fails ends the dump's transaction, and the failure stays.
            await using (var session = await server.OpenAsync(server.Settings with { Database = From }))
            {
                foreach (var consistency in new[] { DumpConsistency.SingleTransaction, DumpConsistency.None })
                {
                    await Should.ThrowAsync<IOException>(() => session.DumpAsync(options with { Consistency = consistency }, new FailingWriter(), cancellationToken: Ct));
                    (await Scalar(session, "SELECT @@TRANCOUNT")).ShouldBe("0");
                }
            }

            // A session killed while it dumps in a transaction: the failure reported is the dump's own, not the rollback's after it.
            await using (var killer = await server.OpenAsync())
            {
                await using var victim = await server.OpenAsync(server.Settings with { Database = From });
                var writer = new KillingWriter(() => killer.TerminateAsync(victim.SessionId, Ct));
                var broken = await Should.ThrowAsync<Exception>(() => victim.DumpAsync(options with { Consistency = DumpConsistency.SingleTransaction }, writer, cancellationToken: Ct));
                broken.StackTrace!.ShouldNotContain("EndAsync", Case.Sensitive, broken.ToString());
            }

            // One table of a schema: that table only.
            var one = await DumpAsync(From, options with { Objects = [new DumpObject("dbo", "empty"), new DumpObject("nope", "t")] });
            one.ShouldContain("CREATE TABLE dbo.empty");
            one.ShouldNotContain("dbo.many");
            one.ShouldNotContain("CREATE VIEW");
        }
        finally
        {
            await DropDatabaseAsync(From);
            await DropDatabaseAsync(To);
        }
    }

    private static async Task<string?> Scalar(S session, string sql) => (await session.QueryAsync(sql, Ct))[0][0]?.ToString();

    [Fact]
    public void What_a_dump_reads_and_writes()
    {
        static DbObject Column(string type) => new(ObjectKind.Column, "c") { Column = new ColumnDetails(type, true, 1) };
        S.DumpExpression(Column("geography")).ShouldBe("CAST(c AS varbinary(max))");
        S.DumpExpression(Column("geometry")).ShouldBe("CAST(c AS varbinary(max))");
        S.DumpExpression(Column("hierarchyid")).ShouldBe("CAST(c AS varbinary(max))");
        S.DumpExpression(Column("decimal(38, 2)")).ShouldBe("CONVERT(varchar(50), c)");
        S.DumpExpression(Column("numeric(9, 2)")).ShouldBe("CONVERT(varchar(50), c)");
        S.DumpExpression(Column("datetime")).ShouldBe("CONVERT(varchar(23), c, 126)");
        S.DumpExpression(Column("smalldatetime")).ShouldBe("CONVERT(varchar(23), c, 126)");
        S.DumpExpression(Column("datetime2(3)")).ShouldBe("c");
        S.DumpExpression(Column("datetimeoffset(7)")).ShouldBe("c");
        S.DumpExpression(Column("sql_variant")).ShouldBe("CONVERT(nvarchar(4000), c)");
        S.DumpExpression(Column("int")).ShouldBe("c");
        S.DumpLiteral("12.50", exact: true).ShouldBe("12.50");
        S.DumpLiteral("12.50", exact: false).ShouldBe("N'12.50'");
        S.DumpLiteral(null, exact: true).ShouldBe("NULL");

        var table = new DbObject(ObjectKind.Table, "t");
        table.Add(Column("int"));
        table.Add(new DbObject(ObjectKind.Column, "calc") { Column = new ColumnDetails("int", true, 2) { GeneratedExpression = "(1)" } });
        table.Add(new DbObject(ObjectKind.Column, "ver") { Column = new ColumnDetails("rowversion", false, 3) });
        table.Add(new DbObject(ObjectKind.Column, "ts") { Column = new ColumnDetails("timestamp", false, 4) });
        var start = new DbObject(ObjectKind.Column, "start") { Column = new ColumnDetails("datetime2(7)", false, 5) };
        start.Properties["generated_always"] = "AS_ROW_START";
        table.Add(start);
        table.Add(new DbObject(ObjectKind.Column, "$node_id_0123456789ABCDEF0123456789ABCDEF") { Column = new ColumnDetails("nvarchar(1000)", false, 6) });
        table.Add(new DbObject(ObjectKind.Column, "unknown")); // no column details: nothing to read it by
        S.DumpColumns(table).Select(c => c.Name).ShouldBe(["c"]);

        S.SchemaDdl(new DbObject(ObjectKind.Schema, "it's") { Owner = "o" }, noOwner: false).ShouldBe("IF SCHEMA_ID(N'it''s') IS NULL EXEC(N'CREATE SCHEMA [it''s] AUTHORIZATION [o]');");
        S.SchemaDdl(new DbObject(ObjectKind.Schema, "s") { Owner = "o" }, noOwner: true).ShouldBe("IF SCHEMA_ID(N's') IS NULL EXEC(N'CREATE SCHEMA [s]');");
        S.SchemaDdl(new DbObject(ObjectKind.Schema, "s"), noOwner: false).ShouldBe("IF SCHEMA_ID(N's') IS NULL EXEC(N'CREATE SCHEMA [s]');");
    }

    [Fact]
    public void The_order_a_dump_creates_and_drops_objects_in()
    {
        var schema = new DbObject(ObjectKind.Schema, "s");
        var a = schema.Add(new DbObject(ObjectKind.View, "a"));
        var b = schema.Add(new DbObject(ObjectKind.View, "b"));
        var c = schema.Add(new DbObject(ObjectKind.Function, "c"));
        var definitions = new Dictionary<DbObject, string> { [a] = "SELECT * FROM s.[B]", [b] = "SELECT * FROM s.a", [c] = "RETURN @a + b2" };

        // a and b read each other: the name order stays; c reads nothing.
        S.DumpPlan.ModuleOrder([b, a, c], m => definitions[m]).ShouldBe([c, a, b]);
        definitions[b] = "SELECT 1 AS c";
        S.DumpPlan.ModuleOrder([a, b, c], m => definitions[m]).ShouldBe([c, b, a]);

        var plan = new S.DumpPlan();
        plan.Modules.AddRange([a, c, schema.Add(new DbObject(ObjectKind.Procedure, "p"))]);
        plan.Synonyms.Add(schema.Add(new DbObject(ObjectKind.Synonym, "syn")));
        plan.Sequences.Add(schema.Add(new DbObject(ObjectKind.Sequence, "seq")));
        plan.Types.Add(schema.Add(new DbObject(ObjectKind.Type, "ty")));
        plan.Tables.Add(schema.Add(new DbObject(ObjectKind.Table, "t")));
        plan.CleanScript().ShouldBe("""
            DROP SYNONYM IF EXISTS s.syn;
            DROP PROCEDURE IF EXISTS s.p;
            DROP FUNCTION IF EXISTS s.c;
            DROP VIEW IF EXISTS s.a;
            DROP TABLE IF EXISTS s.t;
            DROP SEQUENCE IF EXISTS s.seq;
            DROP TYPE IF EXISTS s.ty;

            """.ReplaceLineEndings("\n"));

        // History and ledger history tables come with their tables; ledger views with their ledgers; edges keep their structure.
        var database = new DbObject(ObjectKind.Database, "d");
        var dbo = database.Add(new DbObject(ObjectKind.Schema, "dbo"));
        dbo.Add(new DbObject(ObjectKind.Table, "h") { Subtype = "history" });
        dbo.Add(new DbObject(ObjectKind.Table, "lh") { Subtype = "ledger-history" });
        dbo.Add(new DbObject(ObjectKind.Table, "e") { Subtype = "graph-edge" });
        dbo.Add(new DbObject(ObjectKind.View, "lv") { Subtype = "ledger-view" });
        dbo.Add(new DbObject(ObjectKind.View, "v"));
        database.Add(new DbObject(ObjectKind.Schema, "sys") { IsSystem = true }).Add(new DbObject(ObjectKind.Table, "x"));
        var sales = database.Add(new DbObject(ObjectKind.Schema, "sales"));
        sales.Add(new DbObject(ObjectKind.Table, "orders"));
        var whole = S.DumpPlan.Create(database, new DumpOptions { File = "x" });
        whole.Tables.Select(t => t.Name).ShouldBe(["e", "orders"]);
        whole.Modules.Select(t => t.Name).ShouldBe(["v"]);
        whole.Schemas.ShouldBe([sales]);

        // A schema none of whose tables is chosen is left out.
        var part = S.DumpPlan.Create(database, new DumpOptions { File = "x", Objects = [new DumpObject("dbo", "e")] });
        part.Tables.Select(t => t.Name).ShouldBe(["e"]);
        part.Schemas.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_dump_needs_options_and_somewhere_to_write()
    {
        await using var session = await server.OpenAsync();
        await Should.ThrowAsync<ArgumentNullException>(() => session.DumpAsync(null!, TextWriter.Null, cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => session.DumpAsync(new DumpOptions { File = "x" }, null!, cancellationToken: Ct));
    }
}

/// <summary>A script file that cannot be written (a full disk).</summary>
internal sealed class FailingWriter : StringWriter
{
    public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => throw new IOException("The disk is full.");

    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => throw new IOException("The disk is full.");
}

/// <summary>A script file whose first write has the dumping session killed (another session ends it meanwhile).</summary>
internal sealed class KillingWriter(Func<Task> kill) : StringWriter
{
    private bool _killed;

    public override async Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
    {
        if (!_killed)
        {
            _killed = true;
            await kill();
        }

        await base.WriteAsync(buffer, cancellationToken);
    }
}
