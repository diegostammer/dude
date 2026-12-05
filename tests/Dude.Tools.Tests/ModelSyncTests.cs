using Dude.Drivers.MySql;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.Tools.Tests;

/// <summary>Synchronising a model with a database read into a model: the differences, and applying them either way.</summary>
public sealed class ModelSyncTests
{
    private static IModelSql Sql => MySqlModelSql.Instance;

    private static ModelTable Table(string name, params string[] columns) => new()
    {
        Name = name,
        Columns = [.. columns.Select(c => new ModelColumn { Name = c, Type = "INT" })],
        Indexes = [new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = columns[0] }] }],
    };

    /// <summary>The model: customers (with an extra column), orders (only here, referring to customers), a view and a procedure.</summary>
    private static DataModel Model()
    {
        var shop = new ModelSchema { Name = "shop" };
        var orders = Table("orders", "id", "customer_id");
        orders.ForeignKeys.Add(new() { Name = "fk_customer", Columns = ["customer_id"], ReferencedTable = "customers", ReferencedColumns = ["id"] });
        var lines = Table("lines", "id", "order_id");
        lines.ForeignKeys.Add(new() { Name = "fk_order", Columns = ["order_id"], ReferencedSchema = "shop", ReferencedTable = "orders", ReferencedColumns = ["id"] });
        lines.ForeignKeys.Add(new() { Name = "fk_self", Columns = ["id"], ReferencedTable = "lines", ReferencedColumns = ["id"] });
        lines.ForeignKeys.Add(new() { Name = "fk_elsewhere", Columns = ["id"], ReferencedTable = "same", ReferencedColumns = ["id"] });
        var customers = Table("customers", "id", "name", "email");
        customers.Indexes.Add(new() { Name = "named", Kind = IndexKind.Index, Columns = [new() { Column = "name" }] });
        var same = Table("same", "id");
        same.ForeignKeys.Add(new() { Name = "fk_same", Columns = ["id"], ReferencedTable = "customers", ReferencedColumns = ["id"] });
        shop.Tables.AddRange([lines, orders, customers, same]);
        shop.Views.AddRange([new ModelView { Name = "big", Definition = "SELECT id FROM orders" }, new ModelView { Name = "calm", Definition = "SELECT 1" }]);
        shop.Routines.AddRange([new ModelRoutine { Name = "touch", Definition = "CREATE PROCEDURE touch() SELECT 1" }, new ModelRoutine { Name = "kind", Kind = "function", Definition = "CREATE FUNCTION kind() RETURNS INT RETURN 1" }]);
        var model = new DataModel { Name = "Shop", Schemas = [shop, new ModelSchema { Name = "plans", Charset = "utf8mb4" }] };
        model.Schemas[1].Tables.Add(Table("plan", "id"));
        return model;
    }

    /// <summary>The database: customers without the email, same, a view that differs, an old table, and a schema of its own.</summary>
    private static DataModel Database()
    {
        var shop = new ModelSchema { Name = "SHOP" };
        var customers = Table("customers", "id", "name");
        customers.AutoIncrement = "42";
        customers.Indexes.AddRange([
            new() { Name = "named", Kind = IndexKind.Index, Columns = [new() { Column = "name" }] },
            new() { Name = "u_name", Kind = IndexKind.Unique, Columns = [new() { Column = "name" }] },
            new() { Name = "by_name", Kind = IndexKind.Index, Columns = [new() { Column = "name" }] },
        ]);
        var same = Table("same", "id");
        same.Columns[0].Type = "int(11)"; // a server before MySQL 8.0.19 shows INT with its display width
        same.AutoIncrement = "7";
        same.ForeignKeys.Add(new() { Name = "fk_same", Columns = ["id"], ReferencedTable = "customers", ReferencedColumns = ["id"] });
        same.Indexes.Add(new() { Name = "fk_same", Kind = IndexKind.Index, Columns = [new() { Column = "id" }] }); // made by the server for the key
        shop.Tables.AddRange([customers, same, Table("legacy", "id")]);
        shop.Views.AddRange([new ModelView { Name = "big", Definition = "SELECT id, customer_id FROM orders" }, new ModelView { Name = "calm", Definition = "select   1" }, new ModelView { Name = "old_view", Definition = "SELECT 2" }]);
        shop.Routines.AddRange([new ModelRoutine { Name = "touch", Definition = "CREATE PROCEDURE touch()  SELECT 1;" }, new ModelRoutine { Name = "kind", Kind = "procedure", Definition = "CREATE FUNCTION kind() RETURNS INT RETURN 1" }, new ModelRoutine { Name = "gone", Definition = "CREATE PROCEDURE gone() SELECT 3" }]);
        var audit = new ModelSchema { Name = "audit", Charset = "latin1", Collation = "latin1_bin", Comment = "logs" };
        audit.Tables.Add(Table("log", "id"));
        return new DataModel { Name = "db", Schemas = [shop, audit] };
    }

    [Fact]
    [Feature("CMPR-0061")]
    public void The_comparison_lists_what_differs_with_both_sides_ddl()
    {
        var differences = ModelSync.Compare(Model(), Database(), Sql, ["shop", "SHOP", "audit", "plans", "nowhere"]);
        differences.Select(d => (d.Key, d.Kind, d.Change)).ShouldBe(
        [
            ("shop.customers", "table", SyncChange.Different),
            ("shop.lines", "table", SyncChange.OnlyInModel),
            ("shop.orders", "table", SyncChange.OnlyInModel),
            ("shop.legacy", "table", SyncChange.OnlyInDatabase),
            ("shop.big", "view", SyncChange.Different),
            ("shop.old_view", "view", SyncChange.OnlyInDatabase),
            ("shop.kind", "function", SyncChange.Different),
            ("shop.gone", "procedure", SyncChange.OnlyInDatabase),
            ("audit.log", "table", SyncChange.OnlyInDatabase),
            ("plans.plan", "table", SyncChange.OnlyInModel),
        ]);
        var customers = differences[0];
        customers.ModelDdl.ShouldContain("`email`");
        customers.DatabaseDdl.ShouldNotContain("`email`");
        customers.Direction.ShouldBe(SyncDirection.UpdateModel);
        differences[1].DatabaseDdl.ShouldBeEmpty();
        differences[1].Direction.ShouldBe(SyncDirection.UpdateSource, "what only the model has goes to the database");
        differences[3].ModelDdl.ShouldBeEmpty();
        differences[3].Direction.ShouldBe(SyncDirection.UpdateModel, "what only the database has comes into the model");
        differences[4].ModelDdl.ShouldContain("SELECT id FROM orders");
        differences[6].DatabaseDdl.ShouldBe("CREATE FUNCTION kind() RETURNS INT RETURN 1");

        ModelSync.Compare(Model(), Model(), Sql, ["shop", "plans"]).ShouldBeEmpty("a model matches itself");
        ModelSync.Compare(Model(), Database(), Sql, []).ShouldBeEmpty("no schema chosen");

        // A display width the model states is compared.
        DataModel Widths(string type)
        {
            var table = Table("t", "id");
            table.Columns[0].Type = type;
            return new DataModel { Schemas = [new ModelSchema { Name = "w", Tables = [table] }] };
        }

        ModelSync.Compare(Widths("INT(5)"), Widths("INT(11)"), Sql, ["w"]).ShouldHaveSingleItem().Change.ShouldBe(SyncChange.Different);
        ModelSync.Compare(Widths("BIGINT"), Widths("BIGINT(20)"), Sql, ["w"]).ShouldBeEmpty();
    }

    [Fact]
    [Feature("CMPR-0061", "CMPR-0062")]
    public void Applying_to_the_model_takes_the_database_side_of_the_objects_set_to_update_it()
    {
        var model = Model();
        var database = Database();
        var customersId = model.Schemas[0].Table("customers")!.Id;
        var differences = ModelSync.Compare(model, database, Sql, ["shop", "audit", "plans"]);
        differences.Single(d => d.Name == "lines").Direction = SyncDirection.UpdateModel; // delete it from the model
        differences.Single(d => d.Name == "legacy").Direction = SyncDirection.Ignore;
        differences.Add(new SyncDifference { Schema = "shop", Kind = "view", Name = "missing", Change = SyncChange.OnlyInModel, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "shop", Kind = "procedure", Name = "touch", Change = SyncChange.OnlyInModel, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "shop", Kind = "view", Name = "calm", Change = SyncChange.OnlyInModel, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "shop", Kind = "table", Name = "ghost", Change = SyncChange.OnlyInModel, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "shop", Kind = "function", Name = "ghost", Change = SyncChange.OnlyInModel, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "nowhere", Kind = "table", Name = "t", Change = SyncChange.OnlyInModel, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "nowhere", Kind = "table", Name = "t", Change = SyncChange.OnlyInDatabase, Direction = SyncDirection.UpdateModel });
        differences.Add(new SyncDifference { Schema = "shop", Kind = "table", Name = "vanished", Change = SyncChange.OnlyInDatabase, Direction = SyncDirection.UpdateModel });

        ModelSync.ApplyToModel(model, database, differences).ShouldBe(9);
        var shop = model.Schemas[0];
        shop.Table("customers")!.Columns.Select(c => c.Name).ShouldBe(["id", "name"]);
        shop.Table("customers")!.Id.ShouldBe(customersId, "a replaced object keeps its id, so diagrams still show it");
        shop.Table("lines").ShouldBeNull();
        shop.Table("legacy").ShouldBeNull("ignored");
        shop.Table("orders").ShouldNotBeNull("set to update the database");
        shop.Views.Single(v => v.Name == "big").Definition.ShouldBe("SELECT id, customer_id FROM orders");
        shop.Views.ShouldContain(v => v.Name == "old_view");
        shop.Routines.Single(r => r.Name == "kind").Kind.ShouldBe("procedure");
        shop.Routines.ShouldContain(r => r.Name == "gone");
        shop.Routines.ShouldNotContain(r => r.Name == "touch");
        var audit = model.Schemas.Single(s => s.Name == "audit");
        (audit.Charset, audit.Collation, audit.Comment).ShouldBe(("latin1", "latin1_bin", "logs"));
        audit.Tables.Single().Name.ShouldBe("log");

        ModelSync.Compare(model, database, Sql, ["shop", "audit"]).Select(d => d.Name).ShouldBe(["orders", "legacy", "calm", "touch"]);
    }

    [Fact]
    [Feature("CMPR-0061", "CMPR-0062")]
    public void The_database_script_creates_alters_and_drops_in_a_safe_order()
    {
        var model = Model();
        var database = Database();
        var differences = ModelSync.Compare(model, database, Sql, ["shop", "audit", "plans"]);
        foreach (var difference in differences)
        {
            difference.Direction = SyncDirection.UpdateSource;
        }

        var script = ModelSync.SourceScript(model, database, Sql, differences);
        var statements = script.Split("\n\n");
        statements[0].ShouldBe("CREATE SCHEMA IF NOT EXISTS `plans` DEFAULT CHARACTER SET utf8mb4;");
        statements[1].ShouldBe("DROP VIEW IF EXISTS `shop`.`old_view`;");
        statements[2].ShouldBe("DROP PROCEDURE IF EXISTS `shop`.`gone`;");
        statements[3].ShouldBe("DROP TABLE IF EXISTS `shop`.`legacy`;");
        statements[4].ShouldBe("DROP TABLE IF EXISTS `audit`.`log`;");
        statements[5].ShouldStartWith("ALTER TABLE `shop`.`customers`");
        statements[5].ShouldContain("ADD COLUMN `email`");
        statements[5].ShouldContain("DROP INDEX `by_name`");
        statements[5].ShouldNotContain("`fk_same`");
        statements[5].ShouldNotContain("AUTO_INCREMENT", Case.Insensitive, "the counter stays as the database has it");
        script.IndexOf("CREATE TABLE IF NOT EXISTS `shop`.`orders`", StringComparison.Ordinal).ShouldBeLessThan(script.IndexOf("CREATE TABLE IF NOT EXISTS `shop`.`lines`", StringComparison.Ordinal), "a referenced table is created first");
        script.ShouldContain("CREATE TABLE IF NOT EXISTS `plans`.`plan`");
        script.ShouldContain("VIEW `shop`.`big`");
        script.ShouldContain("DROP FUNCTION IF EXISTS `shop`.`kind`;\nUSE `shop`;\nCREATE FUNCTION kind() RETURNS INT RETURN 1;");

        foreach (var difference in differences)
        {
            difference.Direction = SyncDirection.Ignore;
        }

        ModelSync.SourceScript(model, database, Sql, differences).ShouldBeEmpty();
    }

    [Fact]
    [Feature("CMPR-0061")]
    public void Arguments_are_required()
    {
        var model = Model();
        Should.Throw<ArgumentNullException>(() => ModelSync.Compare(null!, model, Sql, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.Compare(model, null!, Sql, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.Compare(model, model, null!, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.Compare(model, model, Sql, null!));
        Should.Throw<ArgumentNullException>(() => ModelSync.ApplyToModel(null!, model, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.ApplyToModel(model, null!, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.ApplyToModel(model, model, null!));
        Should.Throw<ArgumentNullException>(() => ModelSync.SourceScript(null!, model, Sql, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.SourceScript(model, null!, Sql, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.SourceScript(model, model, null!, []));
        Should.Throw<ArgumentNullException>(() => ModelSync.SourceScript(model, model, Sql, null!));
    }
}
