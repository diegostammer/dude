using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Rows copied between SQL Server and PostgreSQL or MySQL in both directions, into tables DUDE creates with the types
/// translated (and, on SQL Server, created only when the name is not a table yet), with duplicates updated or skipped by
/// MERGE; the @copy script command from a SQL Server console. The other engine's server runs beside SQL Server for the test.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerTransferUiTests(SqlServerUi ms)
{
    private const string People = """
        CREATE TABLE dbo.people (id int PRIMARY KEY, name nvarchar(20) NOT NULL, born datetime2(0), score decimal(6, 2), small tinyint, ok bit,
          uid uniqueidentifier, photo varbinary(max), place geography, seen datetimeoffset(0), pay money, doc xml);
        INSERT dbo.people VALUES (1, N'adá', '1815-12-10 08:00:00', 9.5, 200, 1, '6F9619FF-8B86-D011-B42D-00C04FC964FF', 0x0102,
            geography::Point(47.6, -122.3, 4326), '2026-01-02 03:04:05 +02:00', 12.5, N'<a>1</a>'),
          (2, N'grace', NULL, NULL, NULL, 0, NULL, NULL, NULL, NULL, NULL, NULL);
        CREATE TABLE dbo.back_home (id int PRIMARY KEY, label nvarchar(30), amount decimal(8, 2));
        INSERT dbo.back_home VALUES (1, N'stays', 1.00);
        """;

    private static async Task Copy(User u, Harness h, TransferDocumentViewModel transfer, string what)
    {
        u.Click(u.Find<Button>(T("Transfer.Run")));
        await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), what);
        transfer.StatusIsError.ShouldBeFalse(transfer.Status);

        // A finished copy reloads the target's tree when it is open; its rows come back while the user goes on, moving the
        // rows below them: the next right-click waits until the tree has settled, or it lands on a row of the target.
        await Until(() => !h.Nodes().Any(n => n.IsLoading), "the target's tree reloaded after " + what);
    }

    private static TransferDocumentViewModel CopyRows(User u, Harness h, string table, string target, string into, bool create)
    {
        u.ChooseFromMenu(u.TreeRow(table), T("Explorer.CopyRows"));
        var transfer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TransferDocumentViewModel>();
        u.Pick(T("Transfer.Target"), target);
        u.Fill(T("Transfer.Table"), into);
        u.Check(T("Transfer.CreateTable"), create);
        return transfer;
    }

    [AvaloniaFact]
    [Feature("XFER-0053", "XFER-0029", "XFER-0035")]
    public async Task Rows_copy_between_sql_server_and_postgresql_into_tables_created_on_the_way()
    {
        await using var pg = new PostgresUi();
        await pg.InitializeAsync();
        var db = await ms.NewDatabaseAsync("xpg", People);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var shop = ms.Add(h, database: db);
            pg.Add(h, "Warehouse");

            // SQL Server to PostgreSQL: the table is created with PostgreSQL's types and the rows copied.
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            var transfer = CopyRows(u, h, "people", "Warehouse", "public.people_copy", create: true);
            h.Screenshot("mssql-transfer-to-postgresql");
            await Copy(u, h, transfer, "the copy into PostgreSQL");
            (await Scalar(pg, """
                SELECT string_agg(concat_ws('|', id, name, born, score, small, ok, uid, encode(photo, 'hex'), place, seen AT TIME ZONE 'UTC', pay, doc), ';' ORDER BY id) FROM people_copy
                """)).ShouldBe("1|adá|1815-12-10 08:00:00|9.50|200|t|6f9619ff-8b86-d011-b42d-00c04fc964ff|0102|POINT (-122.3 47.6)|2026-01-02 01:04:05|12.5000|<a>1</a>;2|grace|f");
            (await Scalar(pg, "SELECT string_agg(column_name || ' ' || data_type, ', ' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_name = 'people_copy'"))
                .ShouldBe("id integer, name character varying, born timestamp without time zone, score numeric, small smallint, ok boolean, uid uuid, photo bytea, " +
                    "place text, seen timestamp with time zone, pay numeric, doc xml");

            // PostgreSQL to SQL Server: created with SQL Server's types (enums and text as Unicode text).
            await u.ExpandSource(h, "Warehouse");
            u.Open("sales");
            u.OpenGroup(h, "sales", T("Explorer.Tables"));
            transfer = CopyRows(u, h, "items", "Shop", "dbo.items_copy", create: true);
            u.Fill(T("Transfer.Filter"), "id <= 3");
            await Copy(u, h, transfer, "the copy into SQL Server");
            (await ms.ScalarAsync("SELECT CONCAT(COUNT(*), ' ', SUM(price), ' ', MAX(state)) FROM dbo.items_copy", db)).ShouldBe("3 9.00 paid");
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT(c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length), ', ') WITHIN GROUP (ORDER BY c.column_id) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.items_copy')", db))
                .ShouldBe("id int 4, name nvarchar -1, price decimal 5, state nvarchar -1, note nvarchar -1");

            // Into an existing SQL Server table: rows that exist are updated (MERGE), then skipped; the created table is not made twice.
            transfer = CopyRows(u, h, "customers", "Shop", "dbo.back_home", create: false);
            u.Fill(T("Transfer.IntoOf").Replace("{0}", "name", StringComparison.Ordinal), "label");
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Upsert"));
            u.Fill(T("Transfer.Keys"), "id");
            await Copy(u, h, transfer, "the upsert into SQL Server");
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT(id, ':', label, ':', COALESCE(CAST(amount AS varchar(10)), '-')), ',') WITHIN GROUP (ORDER BY id) FROM dbo.back_home", db))
                .ShouldBe("1:Ada:1.00,2:Grace:-,3:Linus:-");
            await ms.SqlAsync("UPDATE dbo.back_home SET label = N'kept' WHERE id = 1", db);
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Skip"));
            await Copy(u, h, transfer, "the copy that skips duplicates");
            (await ms.ScalarAsync("SELECT label FROM dbo.back_home WHERE id = 1", db)).ShouldBe("kept");
            transfer = CopyRows(u, h, "items", "Shop", "dbo.items_copy", create: true);
            u.Fill(T("Transfer.Filter"), "id BETWEEN 4 AND 5");
            await Copy(u, h, transfer, "the second copy into the created table");
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.items_copy", db)).ShouldBe(5);

            // The @copy script command, from a SQL Server console into PostgreSQL.
            var console = h.ViewModel.OpenConsole(shop, "@copy table SourceSchema=dbo SourceTable=back_home TargetConnection=Warehouse TargetSchema=public TargetTable=back_home_copy");
            await console.RunScriptAsync();
            console.Output.ShouldContain(o => o.StartsWith(string.Format(T("Script.Copied"), 3, "dbo.back_home", "Warehouse: public.back_home_copy"), StringComparison.Ordinal), string.Join("\n", console.Output));
            (await Scalar(pg, "SELECT count(*) FROM back_home_copy")).ShouldBe(3L);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("XFER-0053", "XFER-0029")]
    public async Task Rows_copy_between_sql_server_and_mysql_into_tables_created_on_the_way()
    {
        await using var my = new MySqlServerUi();
        await my.StartAsync(MySqlServerUi.MySqlImage);
        var db = await ms.NewDatabaseAsync("xmy", People);
        var mine = await my.NewDatabaseAsync("xms", """
            CREATE TABLE gadgets (id INT UNSIGNED PRIMARY KEY, name VARCHAR(20) NOT NULL, tiny TINYINT, utiny TINYINT UNSIGNED, big BIGINT UNSIGNED, ok TINYINT(1),
              ratio DOUBLE, doc JSON, data BLOB, made DATETIME, kind ENUM('a', 'b'));
            INSERT INTO gadgets VALUES (1, 'gizmo', -5, 250, 18446744073709551615, 1, 0.5, '{"a": 1}', x'0102', '2026-01-02 03:04:05', 'b'),
              (2, 'widget', NULL, NULL, NULL, 0, NULL, NULL, NULL, NULL, NULL);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            my.Add(h, "Store", mine);

            // SQL Server to MySQL.
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            var transfer = CopyRows(u, h, "people", "Store", $"{mine}.people_copy", create: true);
            await Copy(u, h, transfer, "the copy into MySQL");
            (await my.ScalarAsync("SELECT GROUP_CONCAT(CONCAT_WS('|', id, name, born, score, small, ok, uid, HEX(photo), place, pay, doc) ORDER BY id SEPARATOR ';') FROM people_copy", mine))
                .ShouldBe("1|adá|1815-12-10 08:00:00.000000|9.50|200|1|6f9619ff-8b86-d011-b42d-00c04fc964ff|0102|POINT (-122.3 47.6)|12.5000|<a>1</a>;2|grace|0");
            (await my.ScalarAsync($"SELECT GROUP_CONCAT(CONCAT(COLUMN_NAME, ' ', COLUMN_TYPE) ORDER BY ORDINAL_POSITION SEPARATOR ', ') FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{mine}' AND TABLE_NAME = 'people_copy'"))
                .ShouldBe("id int, name varchar(20), born datetime(6), score decimal(6,2), small tinyint unsigned, ok tinyint(1), uid char(36), photo longblob, " +
                    "place longtext, seen datetime(6), pay decimal(19,4), doc longtext");

            // MySQL to SQL Server: signed TINYINT and unsigned integers one size up, TINYINT(1) a number as MySQL reads it, JSON as text.
            await u.ExpandSource(h, "Store");
            u.Open(mine);
            u.OpenGroup(h, mine, T("Explorer.Tables"));
            transfer = CopyRows(u, h, "gadgets", "Shop", "dbo.gadgets", create: true);
            await Copy(u, h, transfer, "the copy into SQL Server");
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT_WS('|', id, name, tiny, utiny, big, ok, ratio, JSON_VALUE(doc, '$.a'), CONVERT(varchar(10), data, 2), CONVERT(varchar(19), made, 120), kind), ';') WITHIN GROUP (ORDER BY id) FROM dbo.gadgets", db))
                .ShouldBe("1|gizmo|-5|250|18446744073709551615|1|0.5|1|0102|2026-01-02 03:04:05|b;2|widget|0");
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT(c.name, ' ', TYPE_NAME(c.user_type_id)), ', ') WITHIN GROUP (ORDER BY c.column_id) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.gadgets')", db))
                .ShouldBe("id bigint, name nvarchar, tiny smallint, utiny tinyint, big decimal, ok smallint, ratio float, doc nvarchar, data varbinary, made datetime2, kind nvarchar");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
