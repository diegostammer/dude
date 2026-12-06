using Dude.Sdk.Design;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.MySql.Tests;

/// <summary>The MySQL object designer's forms and statements, without a server.</summary>
public sealed class DesignerTests
{
    private static MySqlDesigner D => MySqlDesigner.Instance;

    private static DbObject Shop()
    {
        var catalog = new DbObject(ObjectKind.Database, "def");
        var shop = catalog.Add(new DbObject(ObjectKind.Schema, "shop"));
        shop.Properties["collation"] = "utf8mb4_bin";
        var table = shop.Add(new DbObject(ObjectKind.Table, "orders"));
        table.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        shop.Add(new DbObject(ObjectKind.Table, "items"));
        return shop;
    }

    private static string Sql(DesignForm form, params (string Id, string Value)[] changes)
    {
        var values = form.Values();
        foreach (var (id, value) in changes)
        {
            values[id] = value;
        }

        return D.BuildSql(form, values);
    }

    [Fact]
    [Feature("DSGN-0061", "DSGN-0060")]
    public void Databases_are_created_altered_and_renamed()
    {
        D.CreatableIn(null).ShouldBe([MySqlDesigner.Database, MySqlDesigner.Tablespace, MySqlDesigner.User]);
        var form = D.NewForm(MySqlDesigner.Database, null);
        Sql(form).ShouldBeEmpty();
        Sql(form, ("name", "shop2"), ("collation", "utf8mb4_bin")).ShouldBe("CREATE DATABASE `shop2` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;");
        Sql(form, ("name", "plain"), ("charset", "")).ShouldBe("CREATE DATABASE `plain`;");

        var shop = Shop();
        var edit = D.EditForm(shop)!;
        edit.Values()["charset"].ShouldBe("utf8mb4");
        Sql(edit, ("collation", "utf8mb4_general_ci")).ShouldBe("ALTER DATABASE `shop` CHARACTER SET utf8mb4 COLLATE utf8mb4_general_ci;");
        Sql(edit, ("name", "store")).ShouldBe(
            "CREATE DATABASE `store` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;\nRENAME TABLE `shop`.`orders` TO `store`.`orders`,\n    `shop`.`items` TO `store`.`items`;\nDROP DATABASE `shop`;");
        shop.Add(new DbObject(ObjectKind.View, "v"));
        Sql(D.EditForm(shop)!, ("name", "store")).ShouldContain("-- Views, routines, events and triggers stay in `shop`");
        var empty = new DbObject(ObjectKind.Schema, "e");
        D.EditForm(empty)!.Values()["charset"].ShouldBe(string.Empty);
        Sql(D.EditForm(empty)!, ("name", "f")).ShouldBe("CREATE DATABASE `f`;\nDROP DATABASE `e`;");
    }

    [Fact]
    [Feature("DSGN-0073")]
    public void Views_are_written_and_their_server_definition_is_reformatted()
    {
        var shop = Shop();
        D.CreatableIn(shop).ShouldContain(MySqlDesigner.View);
        Sql(D.NewForm(MySqlDesigner.View, shop), ("name", "v"), ("checkOption", "LOCAL"))
            .ShouldBe("CREATE OR REPLACE ALGORITHM = UNDEFINED SQL SECURITY DEFINER VIEW `shop`.`v` AS\nSELECT 1 AS id\nWITH LOCAL CHECK OPTION;");
        Sql(D.NewForm(MySqlDesigner.View, null), ("name", "v")).ShouldContain("VIEW `v` AS", Case.Sensitive, "a view made outside a database goes to the session's one");
        var view = shop.Add(new DbObject(ObjectKind.View, "big")
        {
            Source = "select `shop`.`orders`.`id` AS `id`,count(0) AS `n` from (`shop`.`orders` left join `other`.`t` on((`shop`.`orders`.`id` = `other`.`t`.`id`))) "
                + "where (`shop`.`orders`.`id` > 'x''y') group by `shop`.`orders`.`id` order by `n` desc limit 5",
        });
        view.Properties["security"] = "INVOKER";
        var form = D.EditForm(view)!;
        form.Values()["security"].ShouldBe("INVOKER");
        form.Values()["query"].ShouldBe(
            "SELECT orders.id AS id, COUNT(0) AS n\nFROM (orders\nLEFT JOIN other.t ON ((orders.id = other.t.id)))\nWHERE (orders.id > 'x''y')\nGROUP BY orders.id\nORDER BY n DESC\nLIMIT 5");
        Sql(form, ("name", "large")).ShouldStartWith("RENAME TABLE `shop`.`big` TO `shop`.`large`;\nCREATE OR REPLACE ALGORITHM = UNDEFINED SQL SECURITY INVOKER VIEW `shop`.`large` AS\nSELECT");
        MySqlDesigner.Reformat("select `a` from `t` union all select 1", null).ShouldBe("SELECT a\nFROM t\nUNION ALL SELECT 1");
        new DbObject(ObjectKind.View, "x").ShouldSatisfyAllConditions(x => D.EditForm(x)!.Values()["query"].ShouldBeEmpty());
    }

    [Fact]
    [Feature("DSGN-0090")]
    public void Routines_are_created_and_replaced()
    {
        var shop = Shop();
        var procedure = D.NewForm(MySqlDesigner.Procedure, shop);
        Sql(procedure, ("name", "p"), ("arguments", "IN a INT"), ("comment", "it's"))
            .ShouldBe("CREATE PROCEDURE `shop`.`p`(IN a INT)\nNOT DETERMINISTIC\nCONTAINS SQL\nSQL SECURITY DEFINER\nCOMMENT 'it''s'\nBEGIN\n    SELECT 1;\nEND;");
        var function = D.NewForm(MySqlDesigner.Function, shop);
        Sql(function, ("name", "f"), ("returns", "")).ShouldBeEmpty();
        Sql(function, ("name", "f")).ShouldBe("CREATE FUNCTION `shop`.`f`()\nRETURNS INT\nDETERMINISTIC\nNO SQL\nSQL SECURITY DEFINER\nBEGIN\n    RETURN 1;\nEND;");
        var existing = shop.Add(new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("a INT", "INT") { Volatility = "deterministic" }, Source = "RETURN a;", Comment = "c" });
        existing.Properties["sql_data_access"] = "READS SQL DATA";
        var edit = D.EditForm(existing)!;
        edit.Kind.ShouldBe(MySqlDesigner.Function);
        Sql(edit).ShouldBe("DROP FUNCTION IF EXISTS `shop`.`f`;\nCREATE FUNCTION `shop`.`f`(a INT)\nRETURNS INT\nDETERMINISTIC\nREADS SQL DATA\nSQL SECURITY DEFINER\nCOMMENT 'c'\nRETURN a;");
        var bare = shop.Add(new DbObject(ObjectKind.Procedure, "q") { Routine = new RoutineDetails(string.Empty, null) });
        D.EditForm(bare)!.Values()["body"].ShouldBeEmpty();
        D.EditForm(new DbObject(ObjectKind.Procedure, "no details")).ShouldBeNull();
    }

    [Fact]
    [Feature("DSGN-0068")]
    public void Triggers_are_written_per_timing_and_event_with_their_order()
    {
        var table = Shop().Children[0];
        D.CreatableIn(table).ShouldBe([MySqlDesigner.Trigger, MySqlDesigner.Index]);
        var form = D.NewForm(MySqlDesigner.Trigger, table);
        Sql(form, ("name", "t"), ("order", "FOLLOWS")).ShouldBeEmpty();
        Sql(form, ("name", "t"), ("timing", "AFTER"), ("event", "DELETE"), ("order", "PRECEDES"), ("otherTrigger", "u"))
            .ShouldBe("CREATE TRIGGER `shop`.`t` AFTER DELETE ON `shop`.`orders` FOR EACH ROW PRECEDES `u`\nBEGIN\n    SET NEW.id = NEW.id;\nEND;");
        var trigger = table.Add(new DbObject(ObjectKind.Trigger, "t") { Source = "CREATE TRIGGER t BEFORE UPDATE ON orders FOR EACH ROW SET NEW.id = 2" });
        trigger.Properties["timing"] = "BEFORE";
        trigger.Properties["event"] = "UPDATE";
        Sql(D.EditForm(trigger)!).ShouldBe("DROP TRIGGER IF EXISTS `shop`.`t`;\nCREATE TRIGGER `shop`.`t` BEFORE UPDATE ON `shop`.`orders` FOR EACH ROW\nSET NEW.id = 2;");
        var odd = table.Add(new DbObject(ObjectKind.Trigger, "o") { Source = "SET x = 1" });
        D.EditForm(odd)!.Values()["body"].ShouldBe("SET x = 1");
        D.EditForm(table.Add(new DbObject(ObjectKind.Trigger, "n")))!.Values()["timing"].ShouldBe("BEFORE");
    }

    [Fact]
    [Feature("DSGN-0065")]
    public void Events_are_created_and_altered()
    {
        var shop = Shop();
        var form = D.NewForm(MySqlDesigner.Event, shop);
        Sql(form, ("name", "e"), ("starts", "'2030-01-01'"), ("ends", "'2031-01-01'"), ("comment", "nightly"))
            .ShouldBe("CREATE EVENT `shop`.`e`\nON SCHEDULE EVERY 1 DAY STARTS '2030-01-01' ENDS '2031-01-01'\nON COMPLETION NOT PRESERVE\nENABLE\nCOMMENT 'nightly'\nDO BEGIN\n    DO 1;\nEND;");
        Sql(form, ("name", "once"), ("schedule", "AT")).ShouldContain("ON SCHEDULE AT CURRENT_TIMESTAMP + INTERVAL 1 HOUR\n");
        var job = shop.Add(new DbObject(ObjectKind.Job, "e") { Subtype = "event", Source = "DELETE FROM t", Comment = "c" });
        job.Properties["type"] = "RECURRING";
        job.Properties["every"] = "2 HOUR";
        job.Properties["starts"] = "2030-01-01 00:00:00";
        job.Properties["status"] = "DISABLED";
        job.Properties["on_completion"] = "PRESERVE";
        var edit = D.EditForm(job)!;
        edit.Kind.ShouldBe(MySqlDesigner.Event);
        Sql(edit, ("name", "e2")).ShouldBe("ALTER EVENT `shop`.`e`\nON SCHEDULE EVERY 2 HOUR STARTS '2030-01-01 00:00:00'\nON COMPLETION PRESERVE\nRENAME TO `shop`.`e2`\nDISABLE\nCOMMENT 'c'\nDO DELETE FROM t;");
        var once = shop.Add(new DbObject(ObjectKind.Job, "o") { Subtype = "event" });
        once.Properties["type"] = "ONE TIME";
        once.Properties["execute_at"] = "2030-01-01 00:00:00";
        once.Properties["status"] = "SLAVESIDE_DISABLED";
        once.Properties["every"] = "3";
        var values = D.EditForm(once)!.Values();
        (values["schedule"], values["at"], values["status"], values["unit"], values["onCompletion"]).ShouldBe(("AT", "'2030-01-01 00:00:00'", "DISABLE ON SLAVE", "DAY", "NOT PRESERVE"));
        var plain = shop.Add(new DbObject(ObjectKind.Job, "p") { Subtype = "event" });
        D.EditForm(plain)!.Values()["every"].ShouldBe("1");
        D.EditForm(new DbObject(ObjectKind.Job, "agent job")).ShouldBeNull();
    }

    [Fact]
    [Feature("DSGN-0035", "DSGN-0078", "DSGN-0079")]
    public void Indexes_have_prefix_and_descending_parts_storage_block_size_parser_and_comment()
    {
        var table = Shop().Children[0];
        var form = D.NewForm(MySqlDesigner.Index, table);
        form.Values()["indexColumns"].ShouldBe("id");
        Sql(form, ("name", "i"), ("indexColumns", "name(10) DESC, id"), ("using", "BTREE"), ("keyBlockSize", "8"), ("comment", "c"), ("visible", "false"), ("algorithm", "INPLACE"), ("lock", "NONE"))
            .ShouldBe("CREATE INDEX `i` ON `shop`.`orders` (name(10) DESC, id) USING BTREE KEY_BLOCK_SIZE = 8 COMMENT 'c' INVISIBLE ALGORITHM = INPLACE LOCK = NONE;");
        Sql(form, ("name", "f"), ("indexKind", "FULLTEXT"), ("parser", "ngram")).ShouldBe("CREATE FULLTEXT INDEX `f` ON `shop`.`orders` (id) WITH PARSER ngram;");
        Sql(form, ("name", "u"), ("indexKind", "UNIQUE"), ("parser", "ngram")).ShouldBe("CREATE UNIQUE INDEX `u` ON `shop`.`orders` (id);");
        var index = table.Add(new DbObject(ObjectKind.Index, "h") { Index = new IndexDetails(["`id`"], false) { Method = "hash" }, Comment = "c" });
        index.Properties["visible"] = "false";
        Sql(D.EditForm(index)!).ShouldBe("DROP INDEX `h` ON `shop`.`orders`;\nCREATE INDEX `h` ON `shop`.`orders` (`id`) USING HASH COMMENT 'c' INVISIBLE;");
        D.EditForm(table.Add(new DbObject(ObjectKind.Index, "ft") { Index = new IndexDetails(["a"], false) { Method = "fulltext" } }))!.Values()["indexKind"].ShouldBe("FULLTEXT");
        D.EditForm(table.Add(new DbObject(ObjectKind.Index, "sp") { Index = new IndexDetails(["a"], false) { Method = "spatial" } }))!.Values()["indexKind"].ShouldBe("SPATIAL");
        D.EditForm(table.Add(new DbObject(ObjectKind.Index, "uq") { Index = new IndexDetails(["a"], true) }))!.Values()["indexKind"].ShouldBe("UNIQUE");
        D.EditForm(table.Add(new DbObject(ObjectKind.Index, "PRIMARY") { Index = new IndexDetails(["a"], true) { IsPrimary = true } })).ShouldBeNull();
        D.NewForm(MySqlDesigner.Index, null).Values()["indexColumns"].ShouldBeEmpty();
    }

    [Fact]
    [Feature("DSGN-0090", "DSGN-0066")]
    public void Tablespaces_sequences_accounts_and_bulk_changes()
    {
        var shop = Shop();
        Sql(D.NewForm(MySqlDesigner.Tablespace, null), ("name", "ts"), ("datafile", "ts.ibd"), ("fileBlockSize", "8192"), ("comment", "c"))
            .ShouldBe("CREATE TABLESPACE `ts` ADD DATAFILE 'ts.ibd' FILE_BLOCK_SIZE = 8192 ENGINE = InnoDB COMMENT = 'c';");
        Sql(D.NewForm(MySqlDesigner.Tablespace, null), ("name", "ts")).ShouldBe("CREATE TABLESPACE `ts` ENGINE = InnoDB;");
        Sql(D.NewForm(MySqlDesigner.Sequence, shop), ("name", "s"), ("cycle", "true"))
            .ShouldBe("CREATE SEQUENCE `shop`.`s` START WITH 1 INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775806 CACHE 1000 CYCLE;");
        Sql(D.NewForm(MySqlDesigner.Sequence, shop), ("name", "s"), ("start", ""), ("increment", ""), ("minValue", ""), ("maxValue", ""), ("cache", "")).ShouldBe("CREATE SEQUENCE `shop`.`s` NOCYCLE;");
        Sql(D.NewForm(MySqlDesigner.User, null), ("name", "u"), ("password", "p"), ("locked", "true"), ("expired", "true"))
            .ShouldBe("CREATE USER 'u'@'%' IDENTIFIED BY 'p' PASSWORD EXPIRE ACCOUNT LOCK;");
        Sql(D.NewForm(MySqlDesigner.User, null), ("name", "u"), ("host", "")).ShouldBe("CREATE USER 'u'@'%';");

        var bulk = D.NewForm(MySqlDesigner.BulkTables, shop);
        bulk.Values()["tables"].ShouldBe("orders\nitems");
        Sql(bulk).ShouldBe("ALTER TABLE `shop`.`orders` ENGINE = InnoDB;\nALTER TABLE `shop`.`items` ENGINE = InnoDB;");
        Sql(bulk, ("change", "collation"), ("value", "utf8mb4_bin"), ("tables", "orders"))
            .ShouldBe("ALTER TABLE `shop`.`orders` CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;");
        Sql(bulk, ("change", "database"), ("value", "archive")).ShouldBe("RENAME TABLE `shop`.`orders` TO `archive`.`orders`,\n    `shop`.`items` TO `archive`.`items`;");
        D.NewForm(MySqlDesigner.BulkTables, null).Values()["tables"].ShouldBeEmpty();
        D.NewForm(MySqlDesigner.Table, shop).Fields.Single().Id.ShouldBe("name");
        Should.Throw<ArgumentException>(() => D.NewForm("rocket", null));
        D.CreatableIn(shop.Children[0].Children[0]).ShouldBeEmpty();
        var table = D.EditForm(shop.Children[0])!;
        table.Kind.ShouldBe(MySqlDesigner.Table);
        Sql(table).ShouldBeEmpty();
        Sql(table, ("name", "purchases")).ShouldBe("RENAME TABLE `shop`.`orders` TO `shop`.`purchases`;");
        Sql(D.NewForm(MySqlDesigner.Table, shop), ("name", "t")).ShouldBe("CREATE TABLE `shop`.`t` (\n    `id` INT NOT NULL AUTO_INCREMENT,\n    PRIMARY KEY (`id`)\n);");
    }

    [Fact]
    [Feature("DSGN-0076")]
    public void Tables_have_maintenance_actions_and_everything_drops()
    {
        var shop = Shop();
        var table = shop.Children[0];
        D.Actions(table).Select(a => a.Sql).ShouldBe(
        [
            "ANALYZE TABLE `shop`.`orders`;", "OPTIMIZE TABLE `shop`.`orders`;", "CHECK TABLE `shop`.`orders`;", "CHECKSUM TABLE `shop`.`orders`;", "REPAIR TABLE `shop`.`orders`;",
            "TRUNCATE TABLE `shop`.`orders`;", "DROP TABLE `shop`.`orders`;",
        ]);
        D.Actions(table).Where(a => a.Destructive).Select(a => a.Id).ShouldBe(["truncate", "drop"]);
        D.Actions(shop).Single().Sql.ShouldBe("DROP DATABASE `shop`;");
        var job = shop.Add(new DbObject(ObjectKind.Job, "e") { Subtype = "event" });
        D.Actions(job).Select(a => a.Id).ShouldBe(["enable", "disable", "drop"]);
        D.Actions(job)[0].Sql.ShouldBe("ALTER EVENT `shop`.`e` ENABLE;");
        foreach (var (kind, word) in new[] { (ObjectKind.View, "VIEW"), (ObjectKind.Procedure, "PROCEDURE"), (ObjectKind.Function, "FUNCTION"), (ObjectKind.Sequence, "SEQUENCE") })
        {
            D.Actions(shop.Add(new DbObject(kind, "x"))).Single().Sql.ShouldBe($"DROP {word} `shop`.`x`;");
        }

        D.Actions(table.Add(new DbObject(ObjectKind.Trigger, "t"))).Single().Sql.ShouldBe("DROP TRIGGER `shop`.`t`;");
        D.Actions(table.Add(new DbObject(ObjectKind.Index, "i"))).Single().Sql.ShouldBe("DROP INDEX `i` ON `shop`.`orders`;");
        D.Actions(new DbObject(ObjectKind.Index, "lone")).ShouldBeEmpty();
        D.Actions(new DbObject(ObjectKind.Role, "r")).ShouldBeEmpty();
    }

    [Fact]
    [Feature("DSGN-0090")]
    public void Templates_use_the_selected_names()
    {
        var shop = Shop();
        D.Templates(null).First(t => t.Id == "view").Sql.ShouldContain("database_name.table_name");
        D.Templates(shop).First(t => t.Id == "view").Sql.ShouldContain("FROM shop.table_name");
        D.Templates(shop.Children[0]).First(t => t.Id == "index").Sql.ShouldBe("CREATE INDEX index_name ON shop.orders (column_name);\n");
        D.Templates(shop.Children[0].Children[0]).Select(t => t.Id).ShouldContain("event");
    }
}
