using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The explorer's Change menu on a SQL Server table: Duplicate table copies the structure (keys, checks, defaults,
/// indexes and foreign keys under new names, a foreign key to itself pointing at the copy; no triggers, no system
/// versioning) and the rows (identity values kept, computed and rowversion columns left to the server); Add column
/// writes SQL Server's ALTER TABLE … ADD.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDuplicateTableUiTests(SqlServerUi ms)
{
    private static void Change(User u, string row, string item) => u.ChooseFromSubmenu(u.TreeRow(row), T("Explorer.ChangeMenu"), T(item));

    private static async Task Done(Harness h, string what)
    {
        try
        {
            await Until(() => h.Services.Notifications.History.Any(n => n.Message.Contains(what, StringComparison.Ordinal)), what);
        }
        catch (TimeoutException)
        {
            h.Screenshot("ms-duplicate-timeout");
            throw new TimeoutException(what + " not in: " + string.Join(" | ", h.Services.Notifications.History.Select(n => n.Message)));
        }
    }

    private static bool Shown(User u, string label)
    {
        try
        {
            u.TreeRow(label);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0162")]
    public async Task Duplicate_table_copies_a_sql_server_table_with_its_keys_and_rows()
    {
        var db = await ms.NewDatabaseAsync("dup", """
            CREATE TABLE dbo.orders (
              id int IDENTITY(10, 5) CONSTRAINT PK_orders PRIMARY KEY,
              code nvarchar(20) NOT NULL CONSTRAINT UQ_orders_code UNIQUE,
              qty int NOT NULL CONSTRAINT DF_orders_qty DEFAULT 1 CONSTRAINT CK_orders_qty CHECK (qty > 0),
              price money NOT NULL,
              total AS qty * price,
              parent int NULL CONSTRAINT FK_orders_parent REFERENCES dbo.orders (id),
              customer int NULL,
              stamp rowversion,
              valid_from datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,
              valid_to datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL,
              PERIOD FOR SYSTEM_TIME (valid_from, valid_to))
            WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.orders_history));
            CREATE TABLE dbo.customers (id int PRIMARY KEY);
            ALTER TABLE dbo.orders ADD CONSTRAINT customer_ref FOREIGN KEY (customer) REFERENCES dbo.customers (id);
            CREATE INDEX IX_orders_qty ON dbo.orders (qty) INCLUDE (price);
            INSERT INTO dbo.customers VALUES (1);
            INSERT INTO dbo.orders (code, qty, price, customer) VALUES (N'a', 2, 3.5, 1), (N'b', 4, 1, NULL);
            UPDATE dbo.orders SET parent = 10 WHERE code = N'b';
            GO
            CREATE TRIGGER dbo.orders_touch ON dbo.orders AFTER INSERT AS SET NOCOUNT ON;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            await Until(() => Shown(u, db), "the database");
            u.Open(db);
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            await Until(() => Shown(u, "orders"), "the table");

            // Duplicate with the rows: the copy is a table of its own.
            Change(u, "orders", "Explorer.DuplicateTable");
            u.Answer("orders_copy");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "INSERT INTO [dbo].[orders_copy]");
            h.Services.Notifications.History.ShouldNotContain(n => n.Severity == Core.Notifications.NotificationSeverity.Error);
            await Until(() => Shown(u, "orders_copy"), "the copy in the tree");
            (await ms.ScalarAsync("SELECT STRING_AGG(CONCAT(id, ':', code, ':', total, ':', parent), ',') WITHIN GROUP (ORDER BY id) FROM dbo.orders_copy", db))
                .ShouldBe("10:a:7.00:,15:b:4.00:10");
            (await ms.ScalarAsync("SELECT STRING_AGG(name, ',') WITHIN GROUP (ORDER BY name) FROM sys.objects WHERE parent_object_id = OBJECT_ID('dbo.orders_copy') AND type <> 'D'", db))
                .ShouldBe("CK_orders_copy_qty,FK_orders_copy_parent,orders_copy_customer_ref,PK_orders_copy,UQ_orders_copy_code");
            (await ms.ScalarAsync("SELECT OBJECT_NAME(referenced_object_id) FROM sys.foreign_keys WHERE name = 'FK_orders_copy_parent'", db)).ShouldBe("orders_copy");
            (await ms.ScalarAsync("SELECT CONCAT(temporal_type, ':', IDENT_SEED('dbo.orders_copy'), ':', IDENT_INCR('dbo.orders_copy')) FROM sys.tables WHERE name = 'orders_copy'", db)).ShouldBe("0:10:5");
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.orders_copy') AND name = 'IX_orders_qty'", db)).ShouldBe(1);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.default_constraints WHERE parent_object_id = OBJECT_ID('dbo.orders_copy')", db)).ShouldBe(1);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.orders_copy')", db)).ShouldBe(0);

            // Without rows: the structure only.
            Change(u, "customers", "Explorer.DuplicateTable");
            u.Answer("customers_empty");
            u.Click(u.Find<Button>("ConfirmNo"));
            await Done(h, "[customers_empty]");
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.customers_empty", db)).ShouldBe(0);
            await Until(() => Shown(u, "customers_empty"), "the empty copy in the tree");

            // A column added the way SQL Server writes it.
            Change(u, "customers_empty", "Explorer.AddColumn");
            u.Answer("note nvarchar(40) NULL");
            await Done(h, "ADD note nvarchar(40) NULL");
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.customers_empty') AND name = 'note'", db)).ShouldBe(1);

            // The explorer reloads the database after the change (the notice comes first): the table is dropped only once
            // the reloaded tree shows it, or the reload would not find it.
            await Until(() => h.Nodes().OfType<Dude.App.ViewModels.ObjectNode>().Any(n => n.Model.Name == "customers_empty" && n.Model.Children.Any(c => c.Name == "note"))
                && Shown(u, "customers_empty"), "the reloaded table");

            // A table that went away meanwhile: the error is reported, nothing is created.
            await ms.SqlAsync("DROP TABLE dbo.customers_empty", db);
            Change(u, "customers_empty", "Explorer.DuplicateTable");
            u.Answer("ghost");
            u.Click(u.Find<Button>("ConfirmNo"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Severity == Core.Notifications.NotificationSeverity.Error), "the error");
            (await ms.ScalarAsync("SELECT OBJECT_ID('dbo.ghost')", db)).ShouldBeNull();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
