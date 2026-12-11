using Dude.Sdk.Backup;
using Dude.Sdk.Metadata;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>The built-in dump on a live server: what it writes for every option, and that what it writes runs again.</summary>
public abstract class DumpTests(ServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> DumpAsync(MySqlSession session, DumpOptions options, List<string>? log = null)
    {
        var output = new StringWriter();
        var progress = new List<double>();
        await session.DumpAsync(options, output, new SyncProgress(progress), log is null ? null : log.Add, Ct);
        progress.ShouldNotBeEmpty();
        return output.ToString();
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    [Fact]
    [Feature("BKUP-0024", "BKUP-0037", "IOEX-0066")]
    public async Task Dumps_databases_with_every_option_and_runs_again()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP DATABASE IF EXISTS dump_a");
        await OkAsync(session, "DROP DATABASE IF EXISTS dump_b");
        await OkAsync(session, "CREATE DATABASE dump_a");
        await OkAsync(session, "CREATE DATABASE dump_b");
        await OkAsync(session, "CREATE TABLE dump_a.t (id INT PRIMARY KEY, name VARCHAR(10), flags BIT(3), data VARBINARY(4), at TIMESTAMP NULL)");
        var generated = server.AtLeast(new Version(5, 7), new Version(10, 2)); // generated columns (MariaDB's older virtual columns differ)
        if (generated)
        {
            await OkAsync(session, "CREATE TABLE dump_a.empty_cols (id INT AS (1) VIRTUAL)");
        }

        await OkAsync(session, "INSERT INTO dump_a.t VALUES (1, 'a''b', b'101', x'', '2026-01-02 03:04:05'), (2, NULL, NULL, x'01', NULL)");
        await OkAsync(session, "CREATE TABLE dump_b.other (id INT)");
        await OkAsync(session, "INSERT INTO dump_b.other VALUES " + string.Join(", ", Enumerable.Range(1, MySqlSession.RowsPerInsert + 1).Select(i => $"({i})")));
        await OkAsync(session, "CREATE VIEW dump_a.v2 AS SELECT * FROM dump_a.t");
        await OkAsync(session, "CREATE VIEW dump_a.v1 AS SELECT * FROM dump_a.v2");
        await OkAsync(session, "CREATE FUNCTION dump_a.twice(x INT) RETURNS INT DETERMINISTIC RETURN x * 2");
        await OkAsync(session, "CREATE PROCEDURE dump_a.touch() BEGIN SELECT 1; SELECT 2; END");
        await OkAsync(session, "CREATE TRIGGER dump_a.t_name BEFORE INSERT ON dump_a.t FOR EACH ROW SET NEW.name = COALESCE(NEW.name, NULL)");
        await OkAsync(session, "CREATE EVENT dump_a.nightly ON SCHEDULE EVERY 1 DAY DISABLE DO DELETE FROM dump_a.t WHERE id < 0");
        var sequences = server.IsMariaDb && server.AtLeast(null, new Version(10, 3));
        if (sequences)
        {
            await OkAsync(session, "CREATE SEQUENCE dump_a.s START WITH 5");
            await OkAsync(session, "SELECT NEXTVAL(dump_a.s)");
        }

        // One database with a table and the table of another: CREATE DATABASE and USE for each, locked tables.
        var log = new List<string>();
        var script = await DumpAsync(session, new DumpOptions
        {
            File = "x.sql",
            Objects = [new DumpObject("dump_a"), new DumpObject("dump_b", "other"), new DumpObject("dump_b", "missing")],
            ExcludeTables = ["dump_a.nothing"],
            Clean = true,
            CreateDatabase = true,
            Consistency = DumpConsistency.LockTables,
            Comment = "first line\nsecond line",
        }, log);
        script.ShouldContain("-- first line\n-- second line");
        script.ShouldContain("DROP DATABASE IF EXISTS dump_a;");
        script.ShouldContain("CREATE DATABASE IF NOT EXISTS `dump_a`");
        script.ShouldContain("USE dump_b;");
        script.Split("INSERT INTO other ").Length.ShouldBe(3, "a statement holds at most RowsPerInsert rows");
        script.ShouldContain("INSERT INTO t (id, name, flags, data, at) VALUES\n(1, 'a''b', 5, X'', '2026-01-02 03:04:05'),\n(2, NULL, NULL, X'01', NULL);", customMessage: script[script.IndexOf("INSERT INTO t ", StringComparison.Ordinal)..]);
        if (generated)
        {
            script.ShouldContain("CREATE TABLE `empty_cols`");
            script.ShouldNotContain("INSERT INTO empty_cols", customMessage: "a table of generated columns only has no rows to write");
        }

        script.ShouldContain("DELIMITER ;;\nCREATE DEFINER=");
        script.ShouldContain("FUNCTION `twice`");
        script.ShouldContain("PROCEDURE `touch`");
        script.ShouldMatch(@"TRIGGER (`?dump_a`?\.)?`?t_name", "MariaDB keeps the trigger's text as it was written");
        script.ShouldContain("EVENT `nightly`");
        script.ShouldContain("DROP EVENT IF EXISTS nightly;");
        script.IndexOf("VIEW `v1`", StringComparison.Ordinal).ShouldBeGreaterThan(script.IndexOf("VIEW `v2`", StringComparison.Ordinal), "v1 reads v2");
        script.ShouldContain("DEFINER=", customMessage: "owners stay unless left out");
        log.ShouldContain(l => l.StartsWith("LOCK TABLES", StringComparison.Ordinal));
        log.ShouldContain("table data dump_a.t");
        log[^1].ShouldBe("done");
        if (sequences)
        {
            script.ShouldContain("SELECT SETVAL(s, ");
        }

        // The script runs again (into the same databases, dropped first).
        foreach (var statement in Sql.Scripts.ScriptSplitter.Split(script, MySqlDialect.Instance).Where(s => !s.IsClientCommand))
        {
            await OkAsync(session, statement.Text);
        }

        (await RowsAsync(session, "SELECT COUNT(*) FROM dump_a.v1"))[0][0].ShouldBe(2L);

        // Schema only, in one snapshot transaction, owners left out; data only; a database with no tables of its own.
        var schema = await DumpAsync(session, new DumpOptions { File = "x.sql", Objects = [new DumpObject("dump_a")], Content = DumpContent.SchemaOnly, NoOwner = true });
        schema.ShouldNotContain("INSERT INTO");
        schema.ShouldNotContain("DEFINER=");
        schema.ShouldNotContain("USE ");
        var data = await DumpAsync(session, new DumpOptions { File = "x.sql", Objects = [new DumpObject("dump_a")], Content = DumpContent.DataOnly, Consistency = DumpConsistency.None, CreateDatabase = true });
        data.ShouldNotContain("CREATE TABLE");
        data.ShouldContain("USE dump_a;");
        data.ShouldContain("INSERT INTO t");
        data.ShouldContain("LOCK TABLES t WRITE;");
        data.ShouldContain("UNLOCK TABLES;");

        // Rows as REPLACE or INSERT IGNORE, every name quoted, no table locks.
        var replace = await DumpAsync(session, new DumpOptions
        {
            File = "x.sql",
            Objects = [new DumpObject("dump_a")],
            Content = DumpContent.DataOnly,
            Consistency = DumpConsistency.None,
            InsertMode = DumpInsertMode.Replace,
            Quoting = DumpQuoting.All,
            AddLocks = false,
        });
        replace.ShouldContain("REPLACE INTO `t` (`");
        replace.ShouldNotContain("LOCK TABLES");
        var ignore = await DumpAsync(session, new DumpOptions
        {
            File = "x.sql",
            Objects = [new DumpObject("dump_a")],
            Content = DumpContent.DataOnly,
            Consistency = DumpConsistency.None,
            InsertMode = DumpInsertMode.Ignore,
            Quoting = DumpQuoting.Minimal,
        });
        ignore.ShouldContain("INSERT IGNORE INTO t (");

        // Without a progress listener; a writer that fails ends the snapshot or unlocks the tables, and the failure stays.
        await session.DumpAsync(new DumpOptions { File = "x.sql", Objects = [new DumpObject("dump_b")] }, TextWriter.Null, cancellationToken: Ct);
        foreach (var consistency in new[] { DumpConsistency.LockTables, DumpConsistency.None })
        {
            await Should.ThrowAsync<IOException>(() => session.DumpAsync(new DumpOptions { File = "x.sql", Objects = [new DumpObject("dump_b")], Consistency = consistency }, new FailingWriter(), cancellationToken: Ct));
            (await RowsAsync(session, "SELECT COUNT(*) FROM dump_a.t"))[0][0].ShouldBe(2L, "a table outside the lock reads: the tables were unlocked");
        }

        // SHOW CREATE gives nothing without the privilege to see the object: the catalog's source stands in, else nothing.
        MySqlSession.DdlOrSource("CREATE X", new DbObject(ObjectKind.Procedure, "p") { Source = "body" }).ShouldBe("CREATE X");
        MySqlSession.DdlOrSource(null, new DbObject(ObjectKind.Procedure, "p") { Source = "body" }).ShouldBe("body");
        MySqlSession.DdlOrSource(null, new DbObject(ObjectKind.Procedure, "p")).ShouldBeEmpty();
        await OkAsync(session, "DROP DATABASE dump_a");
        await OkAsync(session, "DROP DATABASE dump_b");
        await Should.ThrowAsync<ArgumentNullException>(() => session.DumpAsync(null!, TextWriter.Null, cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => session.DumpAsync(new DumpOptions { File = "x" }, null!, cancellationToken: Ct));
    }

    [Fact]
    [Feature("BKUP-0024")]
    public void Values_kinds_keywords_and_view_order()
    {
        MySqlSession.ValueKindOf("varbinary(4)").ShouldBe(MySqlSession.DumpValue.Hex);
        MySqlSession.ValueKindOf("POINT").ShouldBe(MySqlSession.DumpValue.Hex);
        MySqlSession.ValueKindOf("bit(1)").ShouldBe(MySqlSession.DumpValue.Number);
        MySqlSession.ValueKindOf("int unsigned").ShouldBe(MySqlSession.DumpValue.Plain);
        MySqlSession.ValueKindOf("varchar(3)").ShouldBe(MySqlSession.DumpValue.Text);
        MySqlSession.DumpLiteral(MySqlSession.DumpValue.Plain, "1.5").ShouldBe("1.5");
        MySqlSession.ValueKindOf(null).ShouldBe(MySqlSession.DumpValue.Text);
        MySqlSession.DumpLiteral(MySqlSession.DumpValue.Hex, "0A").ShouldBe("X'0A'");
        MySqlSession.DumpLiteral(MySqlSession.DumpValue.Number, "5").ShouldBe("5");
        MySqlSession.DumpLiteral(MySqlSession.DumpValue.Text, "a\\b").ShouldBe("'a\\\\b'");
        MySqlSession.MySqlDumpKeyword(ObjectKind.Table).ShouldBe("TABLE");
        MySqlSession.MySqlDumpKeyword(ObjectKind.View).ShouldBe("VIEW");
        MySqlSession.MySqlDumpKeyword(ObjectKind.Sequence).ShouldBe("SEQUENCE");
        MySqlSession.MySqlDumpKeyword(ObjectKind.Function).ShouldBe("FUNCTION");
        MySqlSession.MySqlDumpKeyword(ObjectKind.Procedure).ShouldBe("PROCEDURE");
        MySqlSession.MySqlDumpKeyword(ObjectKind.Trigger).ShouldBe("TRIGGER");
        MySqlSession.MySqlDumpKeyword(ObjectKind.Job).ShouldBe("EVENT");

        // Nothing chosen: every database but the server's own; a database none of whose chosen tables exist is left out.
        var catalog = new DbObject(ObjectKind.Database, "server");
        catalog.Add(new DbObject(ObjectKind.Schema, "mysql") { IsSystem = true });
        catalog.Add(new DbObject(ObjectKind.Schema, "shop")).Add(new DbObject(ObjectKind.Table, "t"));
        catalog.Add(new DbObject(ObjectKind.Schema, "other"));
        MySqlSession.DumpPlan.Create(catalog, new DumpOptions { File = "x" }).Databases.Select(d => d.Name).ShouldBe(["shop", "other"]);
        MySqlSession.DumpPlan.Create(catalog, new DumpOptions { File = "x", Objects = [new DumpObject("shop", "missing"), new DumpObject("other")] }).Databases.Select(d => d.Name).ShouldBe(["other"]);

        // Views in a cycle keep the name order.
        var a = new DbObject(ObjectKind.View, "a");
        var b = new DbObject(ObjectKind.View, "b");
        MySqlSession.DumpPlan.ViewOrder([b, a], _ => "select from `a` join `b`").ShouldBe([a, b]);
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlDumpTests(MySqlFixture server) : DumpTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbDumpTests(MariaDbFixture server) : DumpTests(server);

/// <summary>A script file that cannot be written (a full disk).</summary>
internal sealed class FailingWriter : StringWriter
{
    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => throw new IOException("The disk is full.");
}
