using Dude.Sdk.Modeling;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Forward engineering (CREATE scripts), ALTER scripts and scripts read into models, without a server.</summary>
public sealed class ModelSqlTests
{
    private static MySqlModelSql Sql => MySqlModelSql.Instance;

    private static DataModel Shop()
    {
        var model = new DataModel { Name = "Shop" };
        var schema = new ModelSchema { Name = "shop", Charset = "utf8mb4", Collation = "utf8mb4_bin" };
        model.Schemas.Add(schema);
        var orders = new ModelTable
        {
            Name = "orders",
            Engine = "InnoDB",
            Comment = "Orders",
            Columns =
            [
                new() { Name = "id", Type = "INT", NotNull = true, AutoIncrement = true, Unsigned = true },
                new() { Name = "customer_id", Type = "INT", NotNull = true, Unsigned = true },
                new() { Name = "note", Type = "VARCHAR(45)", Charset = "latin1", Collation = "latin1_bin", Comment = "free text", Binary = true },
                new() { Name = "total", Type = "DECIMAL(10,2)", ZeroFill = true, Default = "0" },
                new() { Name = "doubled", Type = "DECIMAL(10,2)", Generated = "total * 2", Stored = true, Default = "1" },
                new() { Name = "changed", Type = "TIMESTAMP", Default = "CURRENT_TIMESTAMP", OnUpdate = "CURRENT_TIMESTAMP" },
                new() { Name = "data", Type = "address" },
            ],
            Indexes =
            [
                new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] },
                new() { Name = "note_idx", Kind = IndexKind.Index, Columns = [new() { Column = "note", Length = 10, Descending = true }], Comment = "prefix", Visible = false, KeyBlockSize = "8", Using = "BTREE" },
                new() { Name = "note_ft", Kind = IndexKind.FullText, Columns = [new() { Column = "note" }], Parser = "ngram" },
                new() { Name = "expr_idx", Kind = IndexKind.Unique, Columns = [new() { Column = "(total + 1)" }] },
            ],
            ForeignKeys = [new() { Name = "fk_orders_customers", Columns = ["customer_id"], ReferencedTable = "customers", ReferencedColumns = ["id"], OnDelete = "CASCADE", OnUpdate = "NO ACTION" }],
            Checks = [new() { Name = "positive", Expression = "(total >= 0)" }, new() { Name = "loose", Expression = "total < 99", Enforced = false }],
            Triggers = [new() { Name = "orders_bi", Body = "SET NEW.total = 0;", Order = "FOLLOWS `other`" }],
            Partitioning = new() { Method = "HASH", Expression = "id", Count = 4 },
            Inserts = [["1", "1", "'x'", null]],
        };
        var customers = new ModelTable
        {
            Name = "customers",
            RowFormat = "DYNAMIC",
            AutoIncrement = "10",
            KeyBlockSize = "8",
            StatsPersistent = "1",
            Charset = "utf8mb4",
            Collation = "utf8mb4_bin",
            Columns = [new() { Name = "id", Type = "INT", NotNull = true, Unsigned = true }, new() { Name = "spatial", Type = "POINT", NotNull = true }],
            Indexes = [new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] }, new() { Name = "where", Kind = IndexKind.Spatial, Columns = [new() { Column = "spatial" }] }],
        };
        schema.Tables.AddRange([orders, customers]);
        schema.Views.Add(new ModelView { Name = "big", Definition = "SELECT * FROM orders WHERE total > 100;", Algorithm = "MERGE", Security = "INVOKER", CheckOption = "LOCAL" });
        schema.Routines.Add(new ModelRoutine { Name = "count_orders", Kind = "function", Definition = "CREATE FUNCTION count_orders() RETURNS INT READS SQL DATA RETURN (SELECT COUNT(*) FROM orders);" });
        schema.Routines.Add(new ModelRoutine { Name = "touch", Definition = "CREATE PROCEDURE touch()\nBEGIN\n  SELECT 1;\nEND$$" });
        model.Schemas.Add(new ModelSchema { Name = "empty" });
        model.DataTypes.Add(new ModelDataType { Name = "address", Kind = DataTypeKind.Structured, Fields = [new() { Name = "street", Type = "VARCHAR(80)" }] });
        model.DataTypes.Add(new ModelDataType { Name = "flag", Kind = DataTypeKind.Logical, BaseType = "TINYINT(1)" });
        model.Users.Add(new ModelUser { Name = "reader", Roles = ["readers"], Privileges = [new() { Schema = "shop", Privileges = ["SELECT"] }, new() { Schema = "shop", Object = "orders", Privileges = ["INSERT", "UPDATE"], GrantOption = true }, new() { Privileges = [] }] });
        model.Users.Add(new ModelUser { Name = "readers", IsRole = true, Privileges = [new() { Privileges = ["SELECT"] }] });
        model.Users.Add(new ModelUser { Name = "app", Host = "10.0.0.%", IsRole = true });
        return model;
    }

    [Fact]
    [Feature("MODL-0063")]
    public void The_driver_offers_its_designer_and_model_engineering()
    {
        var driver = new MySqlDriver();
        driver.Designer.ShouldBeSameAs(MySqlDesigner.Instance);
        driver.ModelSql.ShouldBeSameAs(Sql);
    }

    [Fact]
    [Feature("MODL-0061", "MODL-0054", "MODL-0062")]
    public void Writes_a_create_script_with_every_object_for_the_target_version()
    {
        var model = Shop();
        var script = Sql.CreateScript(model, new ForwardOptions { DropObjects = true, DropSchemas = true, IncludeUsers = true, IncludeInserts = true });
        script.ShouldContain("-- Shop: MySQL 8.0 script written by DUDE");
        script.ShouldContain("DROP SCHEMA IF EXISTS `shop`;\nCREATE SCHEMA IF NOT EXISTS `shop` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;\nUSE `shop`;");
        script.ShouldContain("CREATE SCHEMA IF NOT EXISTS `empty`;");
        // Dependency order: customers before the orders that reference it.
        script.IndexOf("CREATE TABLE IF NOT EXISTS `shop`.`customers`", StringComparison.Ordinal).ShouldBeLessThan(script.IndexOf("CREATE TABLE IF NOT EXISTS `shop`.`orders`", StringComparison.Ordinal));
        script.ShouldContain("DROP TABLE IF EXISTS `shop`.`orders`;");
        script.ShouldContain("`id` INT UNSIGNED NOT NULL AUTO_INCREMENT,");
        script.ShouldContain("`note` VARCHAR(45) BINARY CHARACTER SET latin1 COLLATE latin1_bin NULL COMMENT 'free text',");
        script.ShouldContain("`total` DECIMAL(10,2) ZEROFILL NULL DEFAULT 0,");
        script.ShouldContain("`doubled` DECIMAL(10,2) GENERATED ALWAYS AS (total * 2) STORED NULL,");
        script.ShouldContain("`changed` TIMESTAMP NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,");
        script.ShouldContain("`data` JSON NULL,"); // a structured user type
        script.ShouldContain("PRIMARY KEY (`id`),");
        script.ShouldContain("INDEX `note_idx` (`note`(10) DESC) USING BTREE KEY_BLOCK_SIZE = 8 COMMENT 'prefix' INVISIBLE,");
        script.ShouldContain("FULLTEXT INDEX `note_ft` (`note`) WITH PARSER ngram,");
        script.ShouldContain("UNIQUE INDEX `expr_idx` ((total + 1)),");
        script.ShouldContain("SPATIAL INDEX `where` (`spatial`)");
        script.ShouldContain("CONSTRAINT `fk_orders_customers` FOREIGN KEY (`customer_id`) REFERENCES `shop`.`customers` (`id`) ON DELETE CASCADE ON UPDATE NO ACTION,");
        script.ShouldContain("CONSTRAINT `positive` CHECK (total >= 0),\n  CONSTRAINT `loose` CHECK (total < 99) NOT ENFORCED)");
        script.ShouldContain(")\nENGINE = InnoDB\nCOMMENT = 'Orders'\nPARTITION BY HASH (id) PARTITIONS 4;");
        script.ShouldContain("ROW_FORMAT = DYNAMIC\nAUTO_INCREMENT = 10\nKEY_BLOCK_SIZE = 8\nSTATS_PERSISTENT = 1;");
        script.ShouldContain("DROP VIEW IF EXISTS `shop`.`big`;\nCREATE OR REPLACE ALGORITHM = MERGE SQL SECURITY INVOKER VIEW `shop`.`big` AS\nSELECT * FROM orders WHERE total > 100\nWITH LOCAL CHECK OPTION;");
        script.ShouldContain("DELIMITER $$\nDROP FUNCTION IF EXISTS `shop`.`count_orders`$$\nCREATE FUNCTION count_orders() RETURNS INT READS SQL DATA RETURN (SELECT COUNT(*) FROM orders)$$");
        script.ShouldContain("DROP PROCEDURE IF EXISTS `shop`.`touch`$$\nCREATE PROCEDURE touch()\nBEGIN\n  SELECT 1;\nEND$$");
        script.ShouldContain("DROP TRIGGER IF EXISTS `shop`.`orders_bi`$$\nCREATE TRIGGER `shop`.`orders_bi` BEFORE INSERT ON `shop`.`orders` FOR EACH ROW FOLLOWS `other`\nSET NEW.total = 0$$\nDELIMITER ;");
        script.ShouldContain("INSERT INTO `shop`.`orders` (`id`, `customer_id`, `note`, `total`) VALUES (1, 1, 'x', NULL);");
        script.ShouldContain("DROP USER IF EXISTS 'reader'@'%';\nCREATE USER IF NOT EXISTS 'reader'@'%';");
        script.ShouldContain("DROP ROLE IF EXISTS 'readers';\nCREATE ROLE IF NOT EXISTS 'readers';");
        script.ShouldContain("CREATE ROLE IF NOT EXISTS 'app'@'10.0.0.%';");
        script.ShouldContain("GRANT SELECT ON `shop`.* TO 'reader'@'%';\nGRANT INSERT, UPDATE ON `shop`.`orders` TO 'reader'@'%' WITH GRANT OPTION;\nGRANT 'readers' TO 'reader'@'%';");
        script.ShouldContain("GRANT SELECT ON *.* TO 'readers';");
        script.ShouldEndWith("SET FOREIGN_KEY_CHECKS = @DUDE_FOREIGN_KEY_CHECKS;\nSET UNIQUE_CHECKS = @DUDE_UNIQUE_CHECKS;\n");
    }

    [Fact]
    [Feature("MODL-0054", "MODL-0062")]
    public void Older_targets_leave_out_what_they_lack()
    {
        var model = Shop();
        model.Options.TargetVersion = "5.6";
        model.Schemas[0].Tables[0].Columns.Add(new ModelColumn { Name = "flag", Type = "flag" });
        model.Schemas[0].Tables[0].Columns.Add(new ModelColumn { Name = "raw", Type = "JSON" });
        var script = Sql.CreateScript(model, new ForwardOptions { IncludeUsers = true });
        script.ShouldContain("MySQL 5.6 script");
        script.ShouldContain("`note_idx` (`note`(10)) USING BTREE KEY_BLOCK_SIZE = 8 COMMENT 'prefix',"); // no DESC, no INVISIBLE
        script.ShouldNotContain("CONSTRAINT `positive`");
        script.ShouldContain("`data` LONGTEXT NULL"); // no JSON type before 5.7
        script.ShouldContain("`raw` LONGTEXT NULL");
        script.ShouldContain("`flag` TINYINT(1) NULL"); // a logical user type
        script.ShouldNotContain("ROLE");
        script.ShouldNotContain("GRANT 'readers'");
        Sql.CreateScript(model, new ForwardOptions { TargetVersion = "9" }).ShouldContain("MySQL 9.0 script");
        Sql.CreateScript(model, new ForwardOptions { TargetVersion = "nonsense" }).ShouldContain("MySQL 8.0 script");
    }

    [Fact]
    [Feature("MODL-0064", "MODL-0065", "MODL-0061")]
    public void Options_filter_sort_and_split_the_script()
    {
        var model = Shop();
        var options = new ForwardOptions
        {
            SortAlphabetically = true,
            SkipForeignKeys = true,
            GenerateUse = false,
            SeparateIndexes = true,
            UseDelimiters = false,
            IncludeViews = false,
            IncludeUsers = true,
        };
        options.Excluded.Add("shop.touch");
        options.Excluded.Add("reader@%");
        var script = Sql.CreateScript(model, options);
        script.IndexOf("`shop`.`customers`", StringComparison.Ordinal).ShouldBeLessThan(script.IndexOf("`shop`.`orders` (", StringComparison.Ordinal));
        script.ShouldNotContain("USE ");
        script.ShouldNotContain("FOREIGN KEY");
        script.ShouldNotContain("VIEW");
        script.ShouldNotContain("touch");
        script.ShouldNotContain("DELIMITER");
        script.ShouldNotContain("'reader'@");
        script.ShouldContain("CREATE ROLE IF NOT EXISTS 'readers';");
        script.ShouldContain("CREATE FUNCTION count_orders() RETURNS INT READS SQL DATA RETURN (SELECT COUNT(*) FROM orders);");
        script.ShouldContain("CREATE INDEX `note_idx` ON `shop`.`orders` (`note`(10) DESC) USING BTREE KEY_BLOCK_SIZE = 8 COMMENT 'prefix' INVISIBLE;");
        script.ShouldContain("CREATE FULLTEXT INDEX `note_ft` ON `shop`.`orders` (`note`) WITH PARSER ngram;");
        script.ShouldContain("CREATE UNIQUE INDEX `expr_idx` ON `shop`.`orders` ((total + 1));");
        script.ShouldContain("CREATE SPATIAL INDEX `where` ON `shop`.`customers` (`spatial`);");

        var nothing = Sql.CreateScript(model, new ForwardOptions { IncludeTables = false, IncludeRoutines = false, IncludeInserts = true, IncludeTriggers = false, IncludeUsers = true });
        nothing.ShouldNotContain("CREATE TABLE");
        nothing.ShouldNotContain("TRIGGER");
        nothing.ShouldNotContain("INSERT INTO");
        nothing.ShouldNotContain("FUNCTION");
        options.Excluded.Add("readers");
        options.Excluded.Add("app@10.0.0.%");
        Sql.CreateScript(model, options).ShouldNotContain("ROLE");
        Sql.CreateScript(model, new ForwardOptions { IncludeTriggers = false }).ShouldNotContain("TRIGGER");
    }

    [Fact]
    [Feature("MODL-0065")]
    public void Dependency_order_survives_cycles_and_self_references()
    {
        var a = new ModelTable { Name = "a", ForeignKeys = [new() { ReferencedTable = "b" }, new() { ReferencedTable = "a" }] };
        var b = new ModelTable { Name = "b", ForeignKeys = [new() { ReferencedTable = "a" }, new() { ReferencedTable = "elsewhere" }] };
        var c = new ModelTable { Name = "c", ForeignKeys = [new() { ReferencedTable = "B" }] };
        MySqlModelSql.Order([c, a, b], false).Select(t => t.Name).ShouldBe(["a", "b", "c"]);
        MySqlModelSql.Order([c, b, a], true).Select(t => t.Name).ShouldBe(["a", "b", "c"]);
    }

    private static ModelTable Edited(ModelTable table)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<ModelTable>(System.Text.Json.JsonSerializer.Serialize(table))!;
        foreach (var column in copy.Columns)
        {
            column.OldName = column.Name;
        }

        return copy;
    }

    [Fact]
    [Feature("DSGN-0071", "DSGN-0072", "DSGN-0011", "DSGN-0067")]
    public void Alter_scripts_change_columns_indexes_keys_checks_options_partitions_and_triggers()
    {
        var before = Shop().Schemas[0].Tables[0];
        before.Inserts.Clear();
        Sql.AlterScript("shop", before, Edited(before), new AlterOptions("INPLACE", "NONE")).ShouldBeEmpty();

        var after = Edited(before);
        after.Name = "purchases";
        after.Columns.RemoveAt(2); // note
        after.Columns[2].Default = "1"; // total
        after.Columns[2].Name = "amount";
        after.Columns.Insert(1, new ModelColumn { Name = "code", Type = "CHAR(3)", NotNull = true });
        (after.Columns[^1], after.Columns[^2]) = (after.Columns[^2], after.Columns[^1]); // data before changed
        after.Indexes.RemoveAll(i => i.Name is "note_idx" or "note_ft");
        after.Indexes[0].Columns.Add(new ModelIndexColumn { Column = "code" });
        after.Indexes.Add(new ModelIndex { Name = "code_idx", Columns = [new() { Column = "code" }] });
        after.ForeignKeys[0].OnDelete = "RESTRICT";
        after.Checks.RemoveAt(1);
        after.Checks.Add(new ModelCheck { Name = "small", Expression = "amount < 1000" });
        after.Engine = "MyISAM";
        after.Comment = "Purchases";
        after.Partitioning = null;
        after.Triggers[0].Body = "SET NEW.amount = 1;";
        after.Triggers.Add(new ModelTrigger { Name = "purchases_bu", Event = "UPDATE", Timing = "AFTER", Body = "BEGIN END" });
        var script = Sql.AlterScript("shop", before, after, new AlterOptions("INPLACE", "NONE"));
        script.ShouldBe("""
            ALTER TABLE `shop`.`orders`
              DROP FOREIGN KEY `fk_orders_customers`;
            ALTER TABLE `shop`.`orders`
              RENAME TO `shop`.`purchases`,
              DROP PRIMARY KEY,
              DROP INDEX `note_idx`,
              DROP INDEX `note_ft`,
              DROP CONSTRAINT `loose`,
              DROP COLUMN `note`,
              ADD COLUMN `code` CHAR(3) NOT NULL AFTER `id`,
              CHANGE COLUMN `total` `amount` DECIMAL(10,2) ZEROFILL NULL DEFAULT 1,
              CHANGE COLUMN `data` `data` address NULL AFTER `doubled`,
              ADD PRIMARY KEY (`id`, `code`),
              ADD INDEX `code_idx` (`code`),
              ADD CONSTRAINT `small` CHECK (amount < 1000),
              ENGINE = MyISAM,
              COMMENT = 'Purchases',
              ALGORITHM = INPLACE,
              LOCK = NONE;
            ALTER TABLE `shop`.`purchases`
              REMOVE PARTITIONING;
            ALTER TABLE `shop`.`purchases`
              ADD CONSTRAINT `fk_orders_customers` FOREIGN KEY (`customer_id`) REFERENCES `shop`.`customers` (`id`) ON DELETE RESTRICT ON UPDATE NO ACTION;
            DROP TRIGGER IF EXISTS `shop`.`orders_bi`;
            CREATE TRIGGER `shop`.`orders_bi` BEFORE INSERT ON `shop`.`purchases` FOR EACH ROW FOLLOWS `other`
            SET NEW.amount = 1;
            CREATE TRIGGER `shop`.`purchases_bu` AFTER UPDATE ON `shop`.`purchases` FOR EACH ROW
            BEGIN END;
            """.ReplaceLineEndings("\n"));

        // A first column moved; partitioning added; no online DDL clauses.
        var moved = Edited(before);
        moved.Partitioning = new ModelPartitioning
        {
            Method = "RANGE",
            Expression = "id",
            SubMethod = "HASH",
            SubExpression = "id",
            SubCount = 2,
            Partitions = [new() { Name = "p0", Values = "LESS THAN (100)", Comment = "small" }, new() { Name = "p1", Values = "LESS THAN MAXVALUE" }],
        };
        (moved.Columns[0], moved.Columns[1]) = (moved.Columns[1], moved.Columns[0]);
        var second = Sql.AlterScript("shop", before, moved, new AlterOptions());
        second.ShouldContain("CHANGE COLUMN `customer_id` `customer_id` INT UNSIGNED NOT NULL FIRST");
        second.ShouldNotContain("ALGORITHM");
        second.ShouldContain("PARTITION BY RANGE (id) SUBPARTITION BY HASH (id) SUBPARTITIONS 2 (\n  PARTITION `p0` VALUES LESS THAN (100) COMMENT = 'small',\n  PARTITION `p1` VALUES LESS THAN MAXVALUE);");
        var subWithout = new ModelPartitioning { Method = "KEY", Expression = "id", SubMethod = "HASH", SubExpression = "id" };
        MySqlModelSql.PartitionSql(subWithout).ShouldBe("PARTITION BY KEY (id) SUBPARTITION BY HASH (id)");
        MySqlModelSql.PartitionSql(new ModelPartitioning { Method = "HASH", Expression = "id", Partitions = [new() { Name = "h0" }] })
            .ShouldBe("PARTITION BY HASH (id) (\n  PARTITION `h0`)", "a HASH partition has no values");
    }

    [Fact]
    [Feature("DSGN-0071")]
    public void A_new_table_is_created_with_its_triggers()
    {
        var table = Shop().Schemas[0].Tables[0];
        var script = Sql.AlterScript("shop", null, table, new AlterOptions());
        script.ShouldStartWith("CREATE TABLE IF NOT EXISTS `shop`.`orders` (");
        script.ShouldEndWith("FOR EACH ROW FOLLOWS `other`\nSET NEW.total = 0;");
        Sql.ShowCreateTable("shop", "orders").ShouldBe("SHOW CREATE TABLE `shop`.`orders`");
        Sql.TargetVersions.ShouldContain("8.0");
        Sql.DataTypes.ShouldContain("VARCHAR(45)");
        Sql.StorageEngines.ShouldContain("InnoDB");
    }

    private const string Dump = """
        -- MySQL dump
        /*!40101 SET NAMES utf8mb4 */;
        # a comment
        CREATE DATABASE /*!32312 IF NOT EXISTS*/ `shop` /*!40100 DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci */ COMMENT = 'the shop';
        USE `shop`;
        CREATE TABLE `customers` (
          `id` int unsigned NOT NULL AUTO_INCREMENT,
          `name` varchar(80) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL DEFAULT 'it''s',
          `flags` set('a','b') DEFAULT NULL,
          `score` double precision zerofill signed DEFAULT -1,
          `bits` bit(2) DEFAULT b'01',
          `blob` blob BINARY,
          `born` datetime(3) DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3),
          `up` varchar(10) GENERATED ALWAYS AS (upper(`name`)) VIRTUAL COMMENT 'upper "name"',
          `kept` int AS (`id` + 1) PERSISTENT,
          `code` char(2) UNIQUE KEY,
          `ref` int REFERENCES other (id) ON DELETE CASCADE,
          `pt` point NOT NULL /*!80003 SRID 4326 */,
          `e` int CHECK (e > 0),
          `d` int DEFAULT (`id` * 2),
          `x` int COLUMN_FORMAT FIXED,
          PRIMARY KEY (`id`),
          UNIQUE KEY `name_UNIQUE` (`name`(10) DESC, `born` ASC) COMMENT 'names' INVISIBLE,
          KEY `born_idx` USING HASH (`born`) KEY_BLOCK_SIZE=4,
          KEY ((lower(`name`))),
          FULLTEXT KEY `name_ft` (`name`) /*!50100 WITH PARSER `ngram` */ ,
          SPATIAL INDEX (`pt`) IGNORED,
          INDEX `vis` (`x`) NOT IGNORED VISIBLE,
          CONSTRAINT `chk_score` CHECK ((`score` >= 0)) /*!80016 NOT ENFORCED */,
          CHECK (`d` > 0) ENFORCED
        ) ENGINE=InnoDB AUTO_INCREMENT=5 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin ROW_FORMAT=dynamic KEY_BLOCK_SIZE=8 STATS_PERSISTENT=0 COMMENT='People' PACK_KEYS=1;
        CREATE TABLE IF NOT EXISTS orders (
          id int NOT NULL,
          customer_id int unsigned,
          placed date NOT NULL,
          PRIMARY KEY (id, placed),
          CONSTRAINT FOREIGN KEY (customer_id) REFERENCES `shop`.`customers` (`id`) MATCH FULL ON UPDATE SET NULL ON DELETE NO ACTION,
          FOREIGN KEY `fk_named` (id) REFERENCES elsewhere.t (id) ON DELETE RESTRICT ON UPDATE SET DEFAULT
        ) /*!50100 PARTITION BY RANGE (year(placed))
        SUBPARTITION BY HASH (to_days(placed)) SUBPARTITIONS 2
        (PARTITION p0 VALUES LESS THAN (2020) COMMENT = 'old' ENGINE = InnoDB (SUBPARTITION s0, SUBPARTITION s1),
         PARTITION p1 VALUES LESS THAN MAXVALUE ENGINE = InnoDB) */;
        CREATE TABLE lists (id int, k int) PARTITION BY LIST COLUMNS (k) (PARTITION a VALUES IN (1, 2), PARTITION b VALUES IN (3));
        CREATE TABLE hashed (id int) PARTITION BY LINEAR KEY ALGORITHM=2 (id) PARTITIONS 3;
        CREATE TABLE copy LIKE customers;
        CREATE TABLE copy3 (LIKE missing);
        CREATE TABLE copy2 (LIKE orders);
        ALTER TABLE orders ADD CONSTRAINT fk_more FOREIGN KEY (customer_id) REFERENCES customers (id), ADD COLUMN extra int NOT NULL, ENGINE = InnoDB;
        ALTER TABLE nowhere ADD COLUMN x int;
        CREATE UNIQUE INDEX placed_idx USING BTREE ON orders (placed DESC) COMMENT 'by date';
        CREATE INDEX lost ON nowhere (x);
        CREATE ALGORITHM=UNDEFINED DEFINER=`root`@`localhost` SQL SECURITY DEFINER VIEW `big` (a) AS select `id` AS `id` from `orders` WITH CASCADED CHECK OPTION;
        CREATE OR REPLACE VIEW plain AS SELECT 1 WITH CHECK OPTION;
        CREATE VIEW again AS SELECT 2;
        CREATE VIEW again AS SELECT 3;
        DELIMITER ;;
        CREATE DEFINER=root@localhost PROCEDURE `touch`(IN p int)
        BEGIN
          SELECT p; -- inside
        END ;;
        CREATE FUNCTION shop.f() RETURNS int DETERMINISTIC RETURN 1;;
        CREATE FUNCTION f() RETURNS int RETURN 2;;
        CREATE DEFINER=`root`@`%` TRIGGER `ins` BEFORE INSERT ON `orders` FOR EACH ROW PRECEDES `other` SET NEW.id = 1;;
        CREATE TRIGGER ins BEFORE INSERT ON orders FOR EACH ROW SET NEW.id = 2;;
        CREATE TRIGGER lost AFTER DELETE ON nowhere FOR EACH ROW DO 1;;
        DELIMITER ;
        CREATE EVENT ev ON SCHEDULE EVERY 1 DAY DO SELECT 1;
        CREATE USER IF NOT EXISTS 'app'@'%' IDENTIFIED BY 'secret', 'two'@'localhost';
        CREATE USER bare@somewhere;
        CREATE ROLE 'readers', writers;
        GRANT SELECT, INSERT (id, placed) ON `shop`.* TO 'app'@'%' WITH GRANT OPTION;
        GRANT EXECUTE ON PROCEDURE shop.touch TO 'app'@'%';
        GRANT USAGE ON *.* TO two@localhost;
        GRANT ALL ON TABLE shop.orders TO 'app'@'%';
        GRANT EXECUTE ON FUNCTION shop.f TO 'app'@'%';
        GRANT 'readers', `writers` TO 'app'@'%';
        INSERT INTO `customers` (`id`, `name`) VALUES (1, 'Ada'), (2, NULL), (3, CONCAT('a', 'b'));
        INSERT IGNORE INTO orders VALUE (1, 1, '2020-01-01');
        INSERT INTO nowhere VALUES (1);
        INSERT INTO orders SELECT * FROM orders;
        DROP TABLE IF EXISTS gone;
        SET @x = 'unterminated
        """;

    [Fact]
    [Feature("MODL-0059", "MODL-0047")]
    public void Reads_a_dump_into_a_model()
    {
        var model = Sql.ImportScript(Dump, "fallback");
        var shop = model.Schemas.ShouldHaveSingleItem();
        shop.Name.ShouldBe("shop");
        shop.Charset.ShouldBe("utf8mb4");
        shop.Collation.ShouldBe("utf8mb4_0900_ai_ci");
        shop.Comment.ShouldBe("the shop");
        shop.Tables.Select(t => t.Name).ShouldBe(["customers", "orders", "lists", "hashed", "copy", "copy3", "copy2"]);
        shop.Tables[5].Columns.ShouldBeEmpty();

        var customers = shop.Tables[0];
        customers.Engine.ShouldBe("InnoDB");
        customers.AutoIncrement.ShouldBe("5");
        customers.Charset.ShouldBe("utf8mb4");
        customers.Collation.ShouldBe("utf8mb4_bin");
        customers.RowFormat.ShouldBe("DYNAMIC");
        customers.KeyBlockSize.ShouldBe("8");
        customers.StatsPersistent.ShouldBe("0");
        customers.Comment.ShouldBe("People");
        var c = customers.Columns.ToDictionary(x => x.Name);
        c["id"].ShouldSatisfyAllConditions(x => x.Type.ShouldBe("INT"), x => x.Unsigned.ShouldBeTrue(), x => x.NotNull.ShouldBeTrue(), x => x.AutoIncrement.ShouldBeTrue());
        c["name"].ShouldSatisfyAllConditions(x => x.Type.ShouldBe("VARCHAR(80)"), x => x.Charset.ShouldBe("utf8mb4"), x => x.Collation.ShouldBe("utf8mb4_bin"), x => x.Default.ShouldBe("'it''s'"));
        c["flags"].ShouldSatisfyAllConditions(x => x.Type.ShouldBe("SET('a','b')"), x => x.Default.ShouldBe("NULL"), x => x.NotNull.ShouldBeFalse());
        c["score"].ShouldSatisfyAllConditions(x => x.Type.ShouldBe("DOUBLE PRECISION"), x => x.ZeroFill.ShouldBeTrue(), x => x.Unsigned.ShouldBeFalse(), x => x.Default.ShouldBe("-1"));
        c["bits"].Default.ShouldBe("b'01'");
        c["blob"].Binary.ShouldBeTrue();
        c["born"].ShouldSatisfyAllConditions(x => x.Default.ShouldBe("CURRENT_TIMESTAMP(3)"), x => x.OnUpdate.ShouldBe("CURRENT_TIMESTAMP(3)"));
        c["up"].ShouldSatisfyAllConditions(x => x.Generated.ShouldBe("upper(`name`)"), x => x.Stored.ShouldBeFalse(), x => x.Comment.ShouldBe("upper \"name\""));
        c["kept"].ShouldSatisfyAllConditions(x => x.Generated.ShouldBe("`id` + 1"), x => x.Stored.ShouldBeTrue());
        c["d"].Default.ShouldBe("(`id` * 2)");
        customers.Indexes.First().ShouldSatisfyAllConditions(i => i.Kind.ShouldBe(IndexKind.Primary), i => i.Columns.Single().Column.ShouldBe("id"));
        var indexes = customers.Indexes.ToDictionary(i => i.Name);
        indexes["code_UNIQUE"].Kind.ShouldBe(IndexKind.Unique);
        indexes["name_UNIQUE"].ShouldSatisfyAllConditions(i => i.Columns[0].Length.ShouldBe(10), i => i.Columns[0].Descending.ShouldBeTrue(), i => i.Columns[1].Descending.ShouldBeFalse(),
            i => i.Comment.ShouldBe("names"), i => i.Visible.ShouldBeFalse());
        indexes["born_idx"].ShouldSatisfyAllConditions(i => i.Using.ShouldBe("HASH"), i => i.KeyBlockSize.ShouldBe("4"));
        indexes["(lower(`name`))"].Columns.Single().Column.ShouldBe("(lower(`name`))");
        indexes["name_ft"].ShouldSatisfyAllConditions(i => i.Kind.ShouldBe(IndexKind.FullText), i => i.Parser.ShouldBe("ngram"));
        indexes["pt"].ShouldSatisfyAllConditions(i => i.Kind.ShouldBe(IndexKind.Spatial), i => i.Visible.ShouldBeFalse());
        indexes["vis"].Visible.ShouldBeTrue();
        customers.Checks.Select(x => (x.Name, x.Expression, x.Enforced)).ShouldBe([("customers_chk_1", "e > 0", true), ("chk_score", "(`score` >= 0)", false), ("customers_chk_3", "`d` > 0", true)]);
        customers.Inserts.ShouldBe([["1", "'Ada'"], ["2", null], ["3", "CONCAT('a', 'b')"]]);

        var orders = shop.Tables[1];
        orders.PrimaryKey!.Columns.Select(x => x.Column).ShouldBe(["id", "placed"]);
        orders.Columns.Last().Name.ShouldBe("extra");
        orders.ForeignKeys.Select(k => (k.Name, k.ReferencedSchema, k.ReferencedTable, k.OnDelete, k.OnUpdate, k.Mandatory)).ShouldBe(
        [
            ("fk_orders_1", null, "customers", "NO ACTION", "SET NULL", false),
            ("fk_named", "elsewhere", "t", "RESTRICT", "SET DEFAULT", true),
            ("fk_more", null, "customers", null, null, false),
        ]);
        var partitioning = orders.Partitioning.ShouldNotBeNull();
        partitioning.ShouldSatisfyAllConditions(p => p.Method.ShouldBe("RANGE"), p => p.Expression.ShouldBe("year(placed)"), p => p.SubMethod.ShouldBe("HASH"),
            p => p.SubExpression.ShouldBe("to_days(placed)"), p => p.SubCount.ShouldBe(2));
        partitioning.Partitions.Select(p => (p.Name, p.Values, p.Comment)).ShouldBe([("p0", "LESS THAN (2020)", "old"), ("p1", "LESS THAN MAXVALUE", null)]);
        orders.Indexes.Single(i => i.Name == "placed_idx").ShouldSatisfyAllConditions(i => i.Kind.ShouldBe(IndexKind.Unique), i => i.Using.ShouldBe("BTREE"),
            i => i.Columns.Single().Descending.ShouldBeTrue(), i => i.Comment.ShouldBe("by date"));
        orders.Triggers.ShouldHaveSingleItem().ShouldSatisfyAllConditions(t => t.Body.ShouldBe("SET NEW.id = 2"), t => t.Order.ShouldBeNull());
        orders.Inserts.ShouldBe([["1", "1", "'2020-01-01'"]]);
        shop.Tables[2].Partitioning!.ShouldSatisfyAllConditions(p => p.Method.ShouldBe("LIST COLUMNS"), p => p.Partitions[0].Values.ShouldBe("IN (1, 2)"));
        shop.Tables[3].Partitioning!.ShouldSatisfyAllConditions(p => p.Method.ShouldBe("LINEAR KEY ALGORITHM=2"), p => p.Expression.ShouldBe("id"), p => p.Count.ShouldBe(3));
        shop.Tables[4].Columns.Count.ShouldBe(customers.Columns.Count);
        shop.Tables[4].Id.ShouldNotBe(customers.Id);
        shop.Tables[6].Triggers.ShouldBeEmpty();

        shop.Views.Select(v => (v.Name, v.Algorithm, v.Security, v.CheckOption, v.Definition)).ShouldBe(
        [
            ("big", "UNDEFINED", "DEFINER", "CASCADED", "select `id` AS `id` from `orders`"),
            ("plain", null, null, "CASCADED", "SELECT 1"),
            ("again", null, null, null, "SELECT 3"),
        ]);
        shop.Routines.Select(r => (r.Name, r.Kind)).ShouldBe([("touch", "procedure"), ("f", "function")]);
        shop.Routines[0].Definition.ShouldBe("CREATE PROCEDURE `touch`(IN p int)\nBEGIN\n  SELECT p; \nEND");
        shop.Routines[1].Definition.ShouldBe("CREATE FUNCTION f() RETURNS int RETURN 2");

        model.Users.Select(u => (u.Name, u.Host, u.IsRole)).ShouldBe([("app", "%", false), ("two", "localhost", false), ("bare", "somewhere", false), ("readers", "%", true), ("writers", "%", true)]);
        var app = model.Users[0];
        app.Roles.ShouldBe(["readers", "writers"]);
        app.Privileges.Select(p => (p.Schema, p.Object, string.Join(",", p.Privileges), p.GrantOption)).ShouldBe(
        [
            ("shop", "*", "SELECT,INSERT (ID, PLACED)", true), ("shop", "touch", "EXECUTE", false), ("shop", "orders", "ALL", false), ("shop", "f", "EXECUTE", false),
        ]);
        model.Users[1].Privileges.Single().ShouldSatisfyAllConditions(p => p.Schema.ShouldBe("*"), p => p.Object.ShouldBe("*"));
    }

    [Fact]
    [Feature("MODL-0059")]
    public void A_script_without_a_database_uses_the_default_one_and_round_trips()
    {
        var model = Sql.ImportScript("CREATE TABLE t (id INT PRIMARY KEY, a TEXT KEY)", "mine");
        var table = model.Schemas.Single(s => s.Name == "mine").Tables.Single();
        table.PrimaryKey!.Columns.Select(c => c.Column).ShouldBe(["a"]); // the later KEY attribute wins the first place
        Sql.ImportScript("", "x").Schemas.ShouldBeEmpty();
        Sql.ImportScript("CREATE TABLE f (id INT NOT NULL, FOREIGN KEY (ghost) REFERENCES p (id))", "x").Schemas.Single().Tables.Single().ForeignKeys.Single()
            .Mandatory.ShouldBeTrue("a column the table does not define is not known to be nullable");
        Sql.Features.HasFlag(ModelFeatures.TriggerOrder | ModelFeatures.ViewAlgorithms | ModelFeatures.Partitioning).ShouldBeTrue();
        Sql.Features.HasFlag(ModelFeatures.Sequences).ShouldBeFalse();
        Sql.ImportScript("FLUSH TABLES; CREATE SCHEMA s CHARSET = latin1 FOO", "x").Schemas.Single().Charset.ShouldBe("latin1");
        MySqlModelSql.Statements("DELIMITER //\nSELECT 1; SELECT 2//\n  DELIMITER ;\nSELECT 3; /* open").ShouldBe(["SELECT 1; SELECT 2", "SELECT 3;"[..^1]]);
        MySqlModelSql.Statements("SELECT /*!50000 1 */;/*! unterminated").ShouldBe(["SELECT  1", "unterminated"]);
        MySqlModelSql.Tokenize("'a\\nb\\tc\\0d\\qe' \"x\" `q``q` 1.5 x.y").Select(t => (t.Text, t.Kind)).ShouldBe(
            [("a\nb\tc\0dqe", 's'), ("x", 's'), ("q`q", 'q'), ("1.5", 'n'), ("x", 'w'), (".", 'p'), ("y", 'w')]);

        var original = Shop();
        var back = Sql.ImportScript(Sql.CreateScript(original, new ForwardOptions { IncludeUsers = true, IncludeInserts = true }), "x");
        var orders = back.Schemas[0].Table("orders")!;
        orders.Columns.Select(c => c.Name).ShouldBe(original.Schemas[0].Tables[0].Columns.Select(c => c.Name));
        orders.Indexes.Count.ShouldBe(4);
        orders.ForeignKeys.Single().ReferencedTable.ShouldBe("customers");
        orders.Triggers.Single().Order.ShouldBe("FOLLOWS `other`");
        back.Schemas[0].Routines.Count.ShouldBe(2);
        back.Users.Count.ShouldBe(3);
    }

    [Fact]
    [Feature("CMPR-0061", "CMPR-0062")]
    public void Synchronising_scripts_create_views_routines_and_schemas_and_drop_objects()
    {
        IModelSql sql = Sql;
        var model = Shop();
        var schema = model.Schemas[0];
        sql.ViewScript("shop", schema.Views[0]).ShouldStartWith("CREATE ");
        sql.ViewScript("shop", schema.Views[0]).ShouldEndWith(";");
        sql.ViewScript("shop", schema.Views[0]).ShouldContain("`shop`.`big`");
        sql.RoutineScript("shop", schema.Routines[1]).ShouldBe("DROP PROCEDURE IF EXISTS `shop`.`touch`;\nUSE `shop`;\nCREATE PROCEDURE touch()\nBEGIN\n  SELECT 1;\nEND;");
        sql.DropScript("shop", "view", "big").ShouldBe("DROP VIEW IF EXISTS `shop`.`big`;");
        sql.SchemaScript(schema).ShouldBe("CREATE SCHEMA IF NOT EXISTS `shop` DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;");
        sql.SchemaScript(model.Schemas[1]).ShouldBe("CREATE SCHEMA IF NOT EXISTS `empty`;");
        Should.Throw<ArgumentNullException>(() => sql.ViewScript("shop", null!));
        Should.Throw<ArgumentNullException>(() => sql.RoutineScript("shop", null!));
        Should.Throw<ArgumentNullException>(() => sql.DropScript("shop", null!, "x"));
        Should.Throw<ArgumentNullException>(() => sql.SchemaScript(null!));
    }
}
