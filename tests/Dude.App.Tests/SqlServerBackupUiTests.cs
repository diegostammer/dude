using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The built-in dump of a SQL Server database as a user makes one: chosen schemas and tables written as a T-SQL script in
/// GO batches (types, sequences, tables, rows with their identity values and every type's value, then foreign keys,
/// views in order, functions, procedures, synonyms and triggers), restored with the built-in restore into another
/// database, and again over it (the dump drops what it creates first) in one transaction.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerBackupUiTests(SqlServerUi ms)
{
    private const string Shop = """
        CREATE SCHEMA sales;
        GO
        CREATE TYPE dbo.code FROM nvarchar(10) NOT NULL;
        GO
        CREATE SEQUENCE dbo.tickets START WITH 100;
        CREATE TABLE dbo.parts (id int IDENTITY(5, 5) PRIMARY KEY, name dbo.code, note nvarchar(max), data varbinary(20), born datetime,
          exact decimal(38, 10), seen datetimeoffset(3), place geography, node hierarchyid, uid uniqueidentifier, total AS LEN(name),
          ver rowversion, doc xml, f float, at time(7));
        INSERT dbo.parts (name, note, data, born, exact, seen, place, node, uid, doc, f, at) VALUES
          (N'bolt', N'it''s ünïcode', 0x00FF, '2026-01-02T03:04:05.997', 1234567890123456789012345678.0123456789, '2026-01-02 03:04:05.123 +02:00',
           geography::Point(47.6, -122.3, 4326), hierarchyid::Parse('/1/2/'), '6F9619FF-8B86-D011-B42D-00C04FC964FF', N'<a>1</a>', 0.1, '01:02:03.1234567'),
          (N'nut', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
        CREATE TABLE sales.orders (id int PRIMARY KEY, part_id int CONSTRAINT fk_orders_parts REFERENCES dbo.parts (id), qty int);
        INSERT sales.orders VALUES (1, 5, 10), (2, 10, 20);
        CREATE TABLE sales.scratch (id int);
        INSERT sales.scratch VALUES (1);
        CREATE SYNONYM dbo.all_parts FOR dbo.parts;
        GO
        CREATE VIEW sales.zbig AS SELECT id, qty FROM sales.orders WHERE qty > 10;
        GO
        CREATE VIEW sales.abigger AS SELECT id FROM sales.zbig WHERE qty > 15;
        GO
        CREATE FUNCTION dbo.twice(@n int) RETURNS int AS BEGIN RETURN @n * 2; END;
        GO
        CREATE PROCEDURE dbo.count_parts AS SELECT COUNT(*) FROM dbo.parts;
        GO
        CREATE TRIGGER dbo.parts_upper ON dbo.parts AFTER INSERT AS UPDATE p SET note = UPPER(p.note) FROM dbo.parts p JOIN inserted i ON i.id = p.id;
        """;

    private static async Task Run(User u, BackupToolDocument document, string what)
    {
        u.Click(u.Find<Button>(document.RunLabel));
        await Until(() => !document.IsRunning && document.Status.Length > 0 && document.Status != T("Backup.Running"), what, 120);
        document.StatusIsError.ShouldBeFalse(document.Status + "\n" + document.Log);
    }

    [AvaloniaFact]
    [Feature("BKUP-0037")]
    public async Task The_built_in_dump_writes_a_sql_server_database_that_restores_elsewhere()
    {
        var db = await ms.NewDatabaseAsync("bk", Shop);
        var target = await ms.NewDatabaseAsync("bkto");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));

            // The whole dbo schema, and of sales only its orders: the scratch table stays out (the views of sales too).
            u.Check("dbo");
            u.Check("sales.orders");
            u.Fill(T("Backup.Comment"), "before the upgrade");
            u.Check(T("Backup.Clean"));
            u.Check(T("Backup.NoOwner"));
            var file = Path.Combine(DumpFolder(), "mssql.sql");
            u.Fill(T("Backup.File"), file);
            h.Screenshot("mssql-backup-builtin");
            await Run(u, backup, "the dump");
            var script = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            script.ShouldContain("-- before the upgrade");
            script.ShouldContain("DROP TABLE IF EXISTS sales.orders;");
            script.ShouldContain("IF SCHEMA_ID(N'sales') IS NULL EXEC(N'CREATE SCHEMA [sales]');");
            script.ShouldContain("SET IDENTITY_INSERT dbo.parts ON;");
            script.ShouldContain("0x00FF");
            script.ShouldContain("1234567890123456789012345678.0123456789");
            script.ShouldNotContain("scratch");
            script.ShouldNotContain("zbig");
            script.IndexOf("ADD CONSTRAINT fk_orders_parts", StringComparison.Ordinal).ShouldBeGreaterThan(script.IndexOf("INSERT INTO sales.orders", StringComparison.Ordinal));
            backup.Log.ShouldContain("table data dbo.parts");

            // The whole database, restored into another one, twice: the second run drops what the first made, in one transaction.
            u.Check("dbo", false);
            u.Check("sales.orders", false);
            await Run(u, backup, "the dump of the whole database");
            script = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            script.IndexOf("VIEW sales.abigger", StringComparison.OrdinalIgnoreCase).ShouldBeGreaterThan(script.IndexOf("VIEW sales.zbig", StringComparison.OrdinalIgnoreCase));
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Fill(T("Restore.File"), file);
            u.Fill(T("DataSource.Database"), target);
            await Run(u, restore, "the restore");
            u.Check(T("Restore.SingleTransaction"));
            await Run(u, restore, "the restore over the first");
            (await ms.ScalarAsync("""
                SELECT CONCAT_WS('|', COUNT(*), MAX(id), MAX(note), CONVERT(varchar(10), MAX(data), 1), CONVERT(varchar(23), MAX(born), 126), MAX(exact),
                  CONVERT(varchar(40), MAX(seen), 127), MAX(place.Lat), MAX(node.ToString()), MAX(uid), MAX(total), MAX(CAST(doc AS nvarchar(max))), MAX(f), MAX(at))
                FROM dbo.parts
                """, target))
                .ShouldBe("2|10|it's ünïcode|0x00FF|2026-01-02T03:04:05.997|1234567890123456789012345678.0123456789|2026-01-02T01:04:05.123Z|47.6|/1/2/|6F9619FF-8B86-D011-B42D-00C04FC964FF|4|<a>1</a>|0.1|01:02:03.1234567");
            (await ms.ScalarAsync("""
                SELECT CONCAT_WS(' ', dbo.twice(2), (SELECT COUNT(*) FROM sales.abigger), (SELECT COUNT(*) FROM sales.scratch), (SELECT COUNT(*) FROM dbo.all_parts),
                  (SELECT COUNT(*) FROM sys.triggers WHERE name = 'parts_upper'), (SELECT COUNT(*) FROM sys.foreign_keys WHERE name = 'fk_orders_parts'),
                  (SELECT COUNT(*) FROM sys.procedures WHERE name = 'count_parts'), NEXT VALUE FOR dbo.tickets)
                """, target))
                .ShouldBe("4 1 1 2 1 1 1 100");
            restore.Log.ShouldContain("0 errors");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
            await ms.DropDatabaseAsync(target);
        }
    }
}
