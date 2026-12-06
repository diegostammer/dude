using Dude.Sdk.Metadata;
using Dude.Sdk.Servers;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Introspection of a schema covering MySQL's object kinds, created with what the server version supports.</summary>
public abstract class InspectorTests(ServerFixture server) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private MySqlSession _session = null!;

    private DbObject _catalog = null!;

    private ServerProfile Profile => _session.Server;

    private bool MariaDb => Profile.Product == "MariaDB";

    private bool At(int major, int minor, int build) => Profile.Version >= new Version(major, minor, build);

    private DbObject Schema => _catalog.Find(ObjectKind.Schema, "cat")!;

    /// <summary>The statements that build the test schema on this server.</summary>
    internal static IEnumerable<string> Ddl(ServerProfile p)
    {
        var mariaDb = p.Product == "MariaDB";
        var generated = p.Supports("generated-columns");
        var checks = p.Supports("check-constraints");
        yield return "DROP DATABASE IF EXISTS cat";
        yield return "CREATE DATABASE cat CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci";
        yield return "CREATE DATABASE IF NOT EXISTS `.hidden`";
        yield return """
            CREATE TABLE cat.customers (
                id int unsigned NOT NULL AUTO_INCREMENT PRIMARY KEY,
                email varchar(100) NOT NULL COMMENT 'Login e-mail',
                name varchar(50) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin,
                mood enum('sad','ok','happy') DEFAULT 'ok',
                tags set('a','b'),
                code int(5) unsigned zerofill,
                label varchar(10) DEFAULT 'it''s',
                score int DEFAULT 7,
                updated timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
                UNIQUE KEY email_uq (email)
            ) ENGINE=InnoDB AUTO_INCREMENT=10 COMMENT='People who buy'
            """;
        yield return $"""
            CREATE TABLE cat.orders (
                id bigint NOT NULL AUTO_INCREMENT PRIMARY KEY,
                customer_id int unsigned NOT NULL,
                qty int NOT NULL{(checks && mariaDb ? " CHECK (qty > 0)" : string.Empty)},
                price decimal(10,2) NOT NULL,
                {(generated ? "total decimal(12,2) AS (qty * price) STORED" : "total decimal(12,2)")},
                placed_on date,
                KEY orders_recent (placed_on DESC, qty),
                CONSTRAINT orders_customer FOREIGN KEY (customer_id) REFERENCES cat.customers (id) ON DELETE CASCADE{(checks ? ",\n    CONSTRAINT price_ok CHECK (price >= 0)" : string.Empty)}
            ) ENGINE=InnoDB
            """;
        yield return "CREATE TABLE cat.docs (id int NOT NULL PRIMARY KEY, body text, g geometry NOT NULL, FULLTEXT KEY ft (body), SPATIAL KEY sp (g), KEY body_prefix (body(10)) COMMENT 'first words') ENGINE=MyISAM";
        yield return "CREATE TABLE cat.logs (id int NOT NULL, at date NOT NULL) ENGINE=InnoDB PARTITION BY RANGE (YEAR(at)) " +
                     "(PARTITION p2025 VALUES LESS THAN (2026) COMMENT = 'old', PARTITION pmax VALUES LESS THAN MAXVALUE)";
        yield return "CREATE TABLE cat.plain (v int, w varchar(5))";
        yield return "CREATE VIEW cat.big_orders AS SELECT id, price FROM cat.orders WHERE price > 100 WITH CHECK OPTION";
        yield return "CREATE FUNCTION cat.order_total(p_id bigint) RETURNS decimal(12,2) DETERMINISTIC READS SQL DATA COMMENT 'Total of an order' " +
                     "RETURN (SELECT qty * price FROM cat.orders WHERE id = p_id)";
        yield return "CREATE PROCEDURE cat.touch(IN p_id bigint, OUT n int) MODIFIES SQL DATA BEGIN UPDATE cat.orders SET placed_on = CURRENT_DATE WHERE id = p_id; SET n = ROW_COUNT(); END";
        yield return "CREATE TRIGGER cat.orders_bi BEFORE INSERT ON cat.orders FOR EACH ROW SET NEW.placed_on = COALESCE(NEW.placed_on, CURRENT_DATE)";
        yield return "CREATE EVENT cat.cleanup ON SCHEDULE EVERY 1 DAY STARTS '2030-01-01 00:00:00' DISABLE COMMENT 'Drop old logs' DO DELETE FROM cat.logs WHERE at < '2000-01-01'";
        yield return "CREATE EVENT cat.once ON SCHEDULE AT '2030-06-01 12:00:00' ON COMPLETION PRESERVE DISABLE DO DELETE FROM cat.plain";
        if (p.Supports("sequences"))
        {
            yield return "CREATE SEQUENCE cat.ticket_seq START WITH 100 INCREMENT BY 5";
        }

        if (p.Supports("invisible-columns"))
        {
            yield return "ALTER TABLE cat.customers ADD COLUMN secret int INVISIBLE";
        }

        if (p.Supports("visible-indexes"))
        {
            yield return "ALTER TABLE cat.orders ADD INDEX qty_ix (qty) INVISIBLE";
        }
        else if (p.Supports("ignored-indexes"))
        {
            yield return "ALTER TABLE cat.orders ADD INDEX qty_ix (qty) IGNORED";
        }

        if (p.Supports("functional-indexes"))
        {
            yield return "ALTER TABLE cat.customers ADD INDEX lower_email ((lower(email)))";
        }

        if (p.Supports("spatial-srid"))
        {
            yield return "ALTER TABLE cat.customers ADD COLUMN home point SRID 4326 NULL";
        }

        yield return "INSERT INTO cat.customers (email, name) VALUES ('a@x', 'Ann'), ('b@x', 'Bob')";
        yield return "INSERT INTO cat.orders (customer_id, qty, price) VALUES (10, 2, 60), (10, 1, 10), (11, 5, 30)";
        yield return "ANALYZE TABLE cat.customers, cat.orders";
    }

    public async ValueTask InitializeAsync()
    {
        _session = await server.OpenAsync();
        foreach (var statement in Ddl(_session.Server))
        {
            await OkAsync(_session, statement);
        }

        _catalog = await _session.InspectAsync(InspectionScope.All, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await OkAsync(_session, "DROP DATABASE IF EXISTS cat");
        await _session.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    [Fact]
    [Feature("EXPL-0153")]
    public void The_catalog_holds_the_databases_as_schemas_and_hides_system_ones()
    {
        _catalog.Kind.ShouldBe(ObjectKind.Database);
        _catalog.Name.ShouldBe(MySqlSession.Catalog);
        _catalog.Comment.ShouldBe(Profile.DisplayName);
        _catalog.Properties["character_set"].ShouldBe("utf8mb4");
        _catalog.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ShouldContain("cat");
        _catalog.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ShouldContain("shop");
        _catalog.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ShouldNotContain("mysql");
        _catalog.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ShouldNotContain(".hidden");
        Schema.Properties["character_set"].ShouldBe("utf8mb4");
        Schema.Properties["collation"].ShouldBe("utf8mb4_unicode_ci");
        MySqlDriver.Instance.Info.SchemasAreDatabases.ShouldBeTrue();
    }

    [Fact]
    [Feature("EXPL-0153")]
    public async Task Lists_the_single_catalog_and_includes_system_schemas_on_request()
    {
        (await _session.ListDatabasesAsync(Ct)).Single().Name.ShouldBe(MySqlSession.Catalog);
        var all = await _session.InspectAsync(new InspectionScope { IncludeSystem = true, Level = IntrospectionLevel.NamesOnly, Schemas = ["mysql", "cat"] }, Ct);
        all.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ShouldBe(["cat", "mysql"]);
        all.Find(ObjectKind.Schema, "mysql")!.IsSystem.ShouldBeTrue();
        (await _session.InspectAsync(new InspectionScope { IncludeSystem = true, Level = IntrospectionLevel.NamesOnly, Schemas = [".hidden"] }, Ct))
            .Find(ObjectKind.Schema, ".hidden")!.IsSystem.ShouldBeTrue("a schema named with a leading dot is kept out of sight");
        var names = all.Find(ObjectKind.Schema, "cat")!;
        names.Find(ObjectKind.Table, "orders")!.ChildrenOf(ObjectKind.Column).ShouldBeEmpty("names only");
        names.Find(ObjectKind.Function, "order_total")!.Source.ShouldBeNull();
        names.Find(ObjectKind.Job, "cleanup")!.Source.ShouldBeNull();
        var summary = await _session.InspectAsync(new InspectionScope { Schemas = ["cat"], Level = IntrospectionLevel.NoSources }, Ct);
        var orders = summary.Find(ObjectKind.Schema, "cat")!.Find(ObjectKind.Table, "orders")!;
        orders.ChildrenOf(ObjectKind.Column).ShouldNotBeEmpty();
        orders.Find(ObjectKind.Trigger, "orders_bi")!.Source.ShouldBeNull("trigger bodies are read at full level");
        (await _session.InspectAsync(InspectionScope.Of("no_such_db"), Ct)).ChildrenOf(ObjectKind.Schema).ShouldBeEmpty();
    }

    [Fact]
    public void Loads_tables_with_engine_comment_columns_keys_and_defaults()
    {
        var customers = Schema.Find(ObjectKind.Table, "customers")!;
        customers.Comment.ShouldBe("People who buy");
        customers.Properties["engine"].ShouldBe("InnoDB");
        customers.Properties["row_format"].ShouldNotBeNullOrEmpty();
        customers.Properties["collation"].ShouldBe("utf8mb4_unicode_ci");
        customers.Properties["auto_increment"].ShouldBe("12");
        customers.RowEstimate.ShouldNotBeNull();
        customers.SizeBytes.ShouldNotBeNull();
        var id = customers.Find(ObjectKind.Column, "id")!;
        id.Column!.IsIdentity.ShouldBeTrue();
        id.Column.Nullable.ShouldBeFalse();
        id.Column.DataType.ShouldBe(MariaDb || !At(8, 0, 19) ? "int(10) unsigned" : "int unsigned");
        id.Properties["unsigned"].ShouldBe("true");
        var email = customers.Find(ObjectKind.Column, "email")!;
        email.Comment.ShouldBe("Login e-mail");
        email.Column!.Collation.ShouldBeNull("the table's collation");
        email.Properties["character_set"].ShouldBe("utf8mb4");
        customers.Find(ObjectKind.Column, "name")!.Column!.Collation.ShouldBe("utf8mb4_bin");
        var mood = customers.Find(ObjectKind.Column, "mood")!;
        mood.Column!.DataType.ShouldBe("enum('sad','ok','happy')");
        mood.Column.Default.ShouldBe("'ok'");
        mood.Properties["values"].ShouldBe("'sad','ok','happy'");
        customers.Find(ObjectKind.Column, "tags")!.Properties["values"].ShouldBe("'a','b'");
        var code = customers.Find(ObjectKind.Column, "code")!;
        code.Properties["zerofill"].ShouldBe("true");
        code.Column!.DataType.ShouldBe("int(5) unsigned zerofill");
        customers.Find(ObjectKind.Column, "label")!.Column!.Default.ShouldBe("'it''s'");
        customers.Find(ObjectKind.Column, "score")!.Column!.Default.ShouldBe("7");
        var updated = customers.Find(ObjectKind.Column, "updated")!;
        updated.Column!.Default!.ShouldStartWith(MariaDb && At(10, 2, 7) ? "current_timestamp" : "CURRENT_TIMESTAMP", Case.Insensitive);
        updated.Properties["on_update"].ShouldStartWith("CURRENT_TIMESTAMP", Case.Insensitive);
        customers.Find(ObjectKind.PrimaryKey, "PRIMARY")!.Source.ShouldBe("PRIMARY KEY (id)");
        customers.Find(ObjectKind.UniqueKey, "email_uq")!.Key!.Columns.ShouldBe(["email"]);
        customers.ChildrenOf(ObjectKind.Column).Select(c => c.Column!.Position).ShouldBe(Enumerable.Range(1, customers.ChildrenOf(ObjectKind.Column).Count()));

        var orders = Schema.Find(ObjectKind.Table, "orders")!;
        var fk = orders.ChildrenOf(ObjectKind.ForeignKey).Single();
        fk.Name.ShouldBe("orders_customer");
        fk.Key!.ReferencedSchema.ShouldBe("cat");
        fk.Key.ReferencedTable.ShouldBe("customers");
        fk.Key.ReferencedColumns.ShouldBe(["id"]);
        fk.Key.OnDelete.ShouldBe("CASCADE");
        fk.Key.OnUpdate.ShouldBeNull();
        fk.Source.ShouldBe("FOREIGN KEY (customer_id) REFERENCES cat.customers (id) ON DELETE CASCADE");
        Schema.Find(ObjectKind.Table, "plain")!.ChildrenOf(ObjectKind.PrimaryKey).ShouldBeEmpty();
    }

    [Fact]
    public void Generated_invisible_and_spatial_columns_follow_the_version()
    {
        var orders = Schema.Find(ObjectKind.Table, "orders")!;
        var total = orders.Find(ObjectKind.Column, "total")!;
        if (Profile.Supports("generated-columns"))
        {
            total.Column!.GeneratedExpression!.Replace("`", string.Empty, StringComparison.Ordinal).ShouldContain("qty");
            total.Properties["generated"].ShouldBe("stored");
            total.Column.Default.ShouldBeNull();
        }
        else
        {
            total.Column!.GeneratedExpression.ShouldBeNull();
        }

        var customers = Schema.Find(ObjectKind.Table, "customers")!;
        (customers.Find(ObjectKind.Column, "secret")?.Properties["invisible"]).ShouldBe(Profile.Supports("invisible-columns") ? "true" : null);
        (customers.Find(ObjectKind.Column, "home")?.Properties["srid"]).ShouldBe(Profile.Supports("spatial-srid") ? "4326" : null);
    }

    [Fact]
    public void Check_constraints_are_read_where_the_server_enforces_them()
    {
        var orders = Schema.Find(ObjectKind.Table, "orders")!;
        var checks = orders.ChildrenOf(ObjectKind.CheckConstraint).ToList();
        if (!Profile.Supports("check-constraints"))
        {
            checks.ShouldBeEmpty("before MySQL 8.0.16 and MariaDB 10.2 CHECK was parsed and ignored");
            return;
        }

        var price = checks.Single(c => c.Name == "price_ok");
        price.Key!.Expression!.Replace("`", string.Empty, StringComparison.Ordinal).ShouldContain("price >= 0");
        price.Source!.ShouldStartWith("CHECK (");
        price.Properties["enforced"].ShouldBe("true");
        if (Profile.Supports("check-constraint-levels"))
        {
            var qty = checks.Single(c => c.Name == "qty");
            qty.Properties["level"].ShouldBe("column");
        }
    }

    [Fact]
    public void Loads_index_kinds_prefixes_order_visibility_and_comments()
    {
        var docs = Schema.Find(ObjectKind.Table, "docs")!;
        docs.Properties["engine"].ShouldBe("MyISAM");
        var fulltext = docs.Find(ObjectKind.Index, "ft")!;
        fulltext.Index!.Method.ShouldBe("fulltext");
        fulltext.Source.ShouldBe("CREATE FULLTEXT INDEX ft ON cat.docs (body)");
        docs.Find(ObjectKind.Index, "sp")!.Source.ShouldBe("CREATE SPATIAL INDEX sp ON cat.docs (g)");
        var prefix = docs.Find(ObjectKind.Index, "body_prefix")!;
        prefix.Index!.Columns.ShouldBe(["body(10)"]);
        prefix.Comment.ShouldBe("first words");
        prefix.Source.ShouldBe("CREATE INDEX body_prefix ON cat.docs (body(10)) COMMENT 'first words'");
        docs.Find(ObjectKind.Index, "PRIMARY")!.Source.ShouldBe("ALTER TABLE cat.docs ADD PRIMARY KEY (id)");

        var orders = Schema.Find(ObjectKind.Table, "orders")!;
        orders.Find(ObjectKind.Index, "orders_recent")!.Index!.Columns.ShouldBe(Profile.Supports("descending-indexes") ? ["placed_on DESC", "qty"] : ["placed_on", "qty"]);
        var customers = Schema.Find(ObjectKind.Table, "customers")!;
        customers.Find(ObjectKind.Index, "email_uq")!.Index!.Unique.ShouldBeTrue();
        customers.Find(ObjectKind.Index, "PRIMARY")!.Index!.IsPrimary.ShouldBeTrue();
        var hidden = orders.Find(ObjectKind.Index, "qty_ix");
        if (Profile.Supports("visible-indexes") || Profile.Supports("ignored-indexes"))
        {
            hidden!.Properties["visible"].ShouldBe("false");
            hidden.Source!.ShouldEndWith(" INVISIBLE");
        }
        else
        {
            hidden.ShouldBeNull();
        }

        var functional = customers.Find(ObjectKind.Index, "lower_email");
        if (Profile.Supports("functional-indexes"))
        {
            functional!.Index!.Columns.Single().ShouldContain("lower");
            functional.Index.Columns.Single().ShouldStartWith("(");
        }
        else
        {
            functional.ShouldBeNull();
        }
    }

    [Fact]
    public void Loads_partitions_with_their_bounds()
    {
        var logs = Schema.Find(ObjectKind.Table, "logs")!;
        logs.Subtype.ShouldBe("partitioned");
        logs.Properties["partition_method"].ShouldBe("RANGE");
        logs.Properties["partition_expression"].Replace("`", string.Empty, StringComparison.Ordinal).ToLowerInvariant().ShouldBe("year(at)");
        logs.Properties["partitions"].ShouldBe("p2025, pmax");
        var old = logs.Find(ObjectKind.Other, "p2025")!;
        old.Subtype.ShouldBe("partition");
        old.Properties["values"].ShouldBe("2026");
        old.Comment.ShouldBe("old");
        logs.Find(ObjectKind.Other, "pmax")!.Properties["values"].ShouldBe("MAXVALUE");
    }

    [Fact]
    public void Loads_views_routines_triggers_and_events()
    {
        var view = Schema.Find(ObjectKind.View, "big_orders")!;
        view.Source!.ShouldContain("100");
        view.Properties["check_option"].ShouldBe("CASCADED");
        view.Properties["updatable"].ShouldBe("true");
        view.Properties["definer"].ShouldStartWith("root@");
        view.Properties["security"].ShouldBe("DEFINER");
        view.RowEstimate.ShouldBeNull();

        var function = Schema.Find(ObjectKind.Function, "order_total")!;
        function.Routine!.Arguments.ShouldBe("p_id bigint(20)".Replace("(20)", MariaDb || !At(8, 0, 19) ? "(20)" : string.Empty, StringComparison.Ordinal));
        function.Routine.ReturnType.ShouldBe("decimal(12,2)");
        function.Routine.Volatility.ShouldBe("deterministic");
        function.Comment.ShouldBe("Total of an order");
        function.Source!.ShouldContain("RETURN");
        function.Properties["sql_data_access"].ShouldBe("READS SQL DATA");
        function.Owner.ShouldStartWith("root@");
        var procedure = Schema.Find(ObjectKind.Procedure, "touch")!;
        procedure.Routine!.Arguments.ShouldStartWith("IN p_id bigint");
        procedure.Routine.Arguments.ShouldEndWith("OUT n int" + (MariaDb || !At(8, 0, 19) ? "(11)" : string.Empty));
        procedure.Routine.ReturnType.ShouldBeNull();
        procedure.Routine.Volatility.ShouldBe("not deterministic");

        var trigger = Schema.Find(ObjectKind.Table, "orders")!.Find(ObjectKind.Trigger, "orders_bi")!;
        trigger.Properties["timing"].ShouldBe("BEFORE");
        trigger.Properties["event"].ShouldBe("INSERT");
        trigger.Source!.ShouldStartWith("CREATE TRIGGER orders_bi BEFORE INSERT ON cat.orders FOR EACH ROW SET NEW.placed_on");
        // MySQL 5.7 and MariaDB 10.2 order several triggers of one timing (older servers report order 0: none).
        trigger.Properties.ContainsKey("order").ShouldBe(server.AtLeast(new Version(5, 7), new Version(10, 2)));

        var cleanup = Schema.Find(ObjectKind.Job, "cleanup")!;
        cleanup.Subtype.ShouldBe("event");
        cleanup.Properties["type"].ShouldBe("RECURRING");
        cleanup.Properties["every"].ShouldBe("1 DAY");
        cleanup.Properties["starts"].ShouldBe("2030-01-01 00:00:00");
        cleanup.Properties["status"].ShouldBe("DISABLED");
        cleanup.Properties["on_completion"].ShouldBe("NOT PRESERVE");
        cleanup.Comment.ShouldBe("Drop old logs");
        cleanup.Source!.ShouldContain("DELETE FROM cat.logs");
        var once = Schema.Find(ObjectKind.Job, "once")!;
        once.Properties["type"].ShouldBe("ONE TIME");
        once.Properties["execute_at"].ShouldBe("2030-06-01 12:00:00");
        once.Properties["on_completion"].ShouldBe("PRESERVE");
        once.Properties.ShouldNotContainKey("every");
    }

    [Fact]
    public void Sequences_exist_on_mariadb_from_10_3()
    {
        var sequence = Schema.Find(ObjectKind.Sequence, "ticket_seq");
        (sequence is not null).ShouldBe(Profile.Supports("sequences"));
        Schema.ChildrenOf(ObjectKind.Table).Select(t => t.Name).ShouldNotContain("ticket_seq");
    }

    [Fact]
    [Feature("EXPL-0153")]
    public async Task A_view_read_without_show_view_has_no_source_and_an_aggregate_view_is_not_updatable()
    {
        await OkAsync(_session, "CREATE OR REPLACE VIEW cat.order_count AS SELECT COUNT(*) AS n FROM cat.orders");
        await RunAsync(_session, "DROP USER 'cat_viewer'@'%'");
        await OkAsync(_session, "CREATE USER 'cat_viewer'@'%' IDENTIFIED BY 'viewer-1'");
        await OkAsync(_session, "GRANT SELECT ON cat.* TO 'cat_viewer'@'%'");
        try
        {
            await using var viewer = await server.OpenAsync(server.Settings with { User = "cat_viewer", Password = "viewer-1", Database = "cat" });
            var seen = (await viewer.InspectAsync(InspectionScope.Of("cat"), Ct)).Find(ObjectKind.Schema, "cat")!;
            seen.Find(ObjectKind.View, "big_orders")!.Source.ShouldBeNull("SHOW VIEW was not granted");
            seen.Find(ObjectKind.View, "order_count")!.Properties["updatable"].ShouldBe("false");
        }
        finally
        {
            await OkAsync(_session, "DROP USER 'cat_viewer'@'%'");
            await OkAsync(_session, "DROP VIEW cat.order_count");
        }
    }

    [Fact]
    [Feature("ADMN-0054")]
    public async Task Lists_accounts_and_roles_with_their_memberships()
    {
        await RunAsync(_session, "DROP USER 'cat_reader'@'%'");
        await OkAsync(_session, "CREATE USER 'cat_reader'@'%' IDENTIFIED BY 'secret-1'");
        if (Profile.Supports("roles"))
        {
            await RunAsync(_session, "DROP ROLE cat_role");
            await OkAsync(_session, "CREATE ROLE cat_role");
            await OkAsync(_session, MariaDb ? "GRANT cat_role TO 'cat_reader'@'%'" : "GRANT 'cat_role'@'%' TO 'cat_reader'@'%'");
        }

        try
        {
            var catalog = await _session.InspectAsync(new InspectionScope { Schemas = ["cat"], Level = IntrospectionLevel.NamesOnly }, Ct);
            var root = catalog.Find(ObjectKind.Role, "root@%")!;
            root.Subtype.ShouldBe("user");
            root.Properties["superuser"].ShouldBe("true");
            root.Properties["login"].ShouldBe("true");
            root.IsSystem.ShouldBeFalse();
            var reader = catalog.Find(ObjectKind.Role, "cat_reader@%")!;
            reader.Properties["user"].ShouldBe("cat_reader");
            reader.Properties["host"].ShouldBe("%");
            reader.Properties["superuser"].ShouldBe("false");
            if (Profile.Supports("roles"))
            {
                var role = catalog.ChildrenOf(ObjectKind.Role).Single(r => r.Properties["user"] == "cat_role");
                role.Subtype.ShouldBe("role");
                role.Properties["login"].ShouldBe("false");
                reader.Properties["member_of"].ShouldBe(MariaDb ? "cat_role" : "cat_role@%");
            }
            else
            {
                reader.Properties["member_of"].ShouldBeEmpty();
            }

            var definition = await _session.GetDefinitionAsync(reader, Ct);
            definition!.ShouldContain("GRANT USAGE ON *.* TO");
            definition!.Contains("CREATE USER", StringComparison.Ordinal).ShouldBe(Profile.Supports("show-create-user"));

            // An account that may not read mysql.user sees no accounts, and the rest still loads.
            await using var limited = await server.OpenAsync(server.Settings with { User = "cat_reader", Password = "secret-1", Database = null });
            var seen = await limited.InspectAsync(InspectionScope.All, Ct);
            seen.ChildrenOf(ObjectKind.Role).ShouldBeEmpty();
            seen.Find(ObjectKind.Schema, "cat").ShouldBeNull("no privileges on it");
            (await limited.GetDefinitionAsync(root, Ct)).ShouldBeNull("SHOW GRANTS for another account needs a privilege");
        }
        finally
        {
            await RunAsync(_session, "DROP USER 'cat_reader'@'%'");
            if (Profile.Supports("roles"))
            {
                await RunAsync(_session, "DROP ROLE cat_role");
            }
        }
    }

    [Fact]
    public async Task Refreshes_single_objects()
    {
        var orders = Schema.Find(ObjectKind.Table, "orders")!;
        await OkAsync(_session, "ALTER TABLE cat.orders ADD COLUMN note varchar(20)");
        var fresh = (await _session.InspectObjectAsync(orders, Ct))!;
        fresh.Parent.ShouldBeNull();
        fresh.Find(ObjectKind.Column, "note").ShouldNotBeNull();
        fresh.Find(ObjectKind.Trigger, "orders_bi")!.Source.ShouldNotBeNull();
        (await _session.InspectObjectAsync(Schema.Find(ObjectKind.View, "big_orders")!, Ct))!.Source.ShouldNotBeNull();
        (await _session.InspectObjectAsync(Schema.Find(ObjectKind.Function, "order_total")!, Ct))!.Kind.ShouldBe(ObjectKind.Function);
        (await _session.InspectObjectAsync(Schema.Find(ObjectKind.Job, "cleanup")!, Ct))!.Properties["status"].ShouldBe("DISABLED");
        (await _session.InspectObjectAsync(Schema.Find(ObjectKind.Table, "logs")!, Ct))!.ChildrenOf(ObjectKind.Other).Count().ShouldBe(2);
        (await _session.InspectObjectAsync(Schema, Ct)).ShouldBeNull();
        (await _session.InspectObjectAsync(new DbObject(ObjectKind.Table, "loose"), Ct)).ShouldBeNull();
        await OkAsync(_session, "DROP TABLE cat.plain");
        (await _session.InspectObjectAsync(Schema.Find(ObjectKind.Table, "plain")!, Ct)).ShouldBeNull();
        await Should.ThrowAsync<ArgumentNullException>(() => _session.InspectObjectAsync(null!, Ct));

        // Catalog queries take null parameters, and only a missing privilege is tolerated.
        (await _session.QueryAsync("SELECT ?", Ct, false, new object?[] { null })).Single().ShouldBe([null]);
        await Should.ThrowAsync<MySqlConnector.MySqlException>(() => _session.QueryAsync("SELECT * FROM cat.no_such_table", Ct, false));
        await Should.ThrowAsync<MySqlConnector.MySqlException>(() => _session.QueryAsync("SELEC 1", Ct, true));
        await Should.ThrowAsync<ArgumentNullException>(() => _session.InspectAsync(null!, Ct));
    }

    [Fact]
    public async Task Definitions_come_from_the_server()
    {
        var orders = Schema.Find(ObjectKind.Table, "orders")!;
        var table = (await _session.GetDefinitionAsync(orders, Ct))!;
        table.ShouldStartWith("CREATE TABLE `orders`");
        table[table.IndexOf(" TRIGGER ", StringComparison.Ordinal)..].ShouldContain("orders_bi", customMessage: "the table's triggers follow it as the server writes them");

        // A trigger the server no longer has keeps the text the catalog read; one without text is left out.
        var copy = new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.Table, "orders"));
        copy.Add(new DbObject(ObjectKind.Trigger, "gone") { Source = "CREATE TRIGGER gone BEFORE UPDATE ON orders FOR EACH ROW SET @x = 1" });
        copy.Add(new DbObject(ObjectKind.Trigger, "unknown"));
        var text = (await _session.GetDefinitionAsync(copy, Ct))!;
        text.ShouldContain("CREATE TRIGGER gone BEFORE UPDATE");
        text.ShouldNotContain("unknown");
        (await _session.GetDefinitionAsync(Schema.Find(ObjectKind.View, "big_orders")!, Ct))!.ShouldContain("big_orders` AS");
        (await _session.GetDefinitionAsync(Schema.Find(ObjectKind.Function, "order_total")!, Ct))!.ShouldContain("FUNCTION `order_total`");
        (await _session.GetDefinitionAsync(Schema.Find(ObjectKind.Procedure, "touch")!, Ct))!.ShouldContain("PROCEDURE `touch`");
        (await _session.GetDefinitionAsync(orders.Find(ObjectKind.Trigger, "orders_bi")!, Ct))!.ShouldContain("BEFORE INSERT ON");
        (await _session.GetDefinitionAsync(Schema.Find(ObjectKind.Job, "cleanup")!, Ct))!.ShouldContain("EVENT `cleanup`");
        (await _session.GetDefinitionAsync(Schema, Ct))!.ShouldStartWith("CREATE DATABASE `cat`");
        (await _session.GetDefinitionAsync(orders.Find(ObjectKind.Index, "orders_recent")!, Ct))!.ShouldStartWith("CREATE INDEX orders_recent ON cat.orders");
        (await _session.GetDefinitionAsync(orders.Find(ObjectKind.PrimaryKey, "PRIMARY")!, Ct)).ShouldBe("ALTER TABLE cat.orders ADD PRIMARY KEY (id);\n");
        (await _session.GetDefinitionAsync(orders.Find(ObjectKind.ForeignKey, "orders_customer")!, Ct))!.ShouldStartWith("ALTER TABLE cat.orders ADD CONSTRAINT orders_customer FOREIGN KEY");
        (await _session.GetDefinitionAsync(orders.Find(ObjectKind.Column, "qty")!, Ct)).ShouldBeNull();
        (await _session.GetDefinitionAsync(new DbObject(ObjectKind.Other, "partition"), Ct)).ShouldBeNull();
        if (Profile.Supports("sequences"))
        {
            (await _session.GetDefinitionAsync(Schema.Find(ObjectKind.Sequence, "ticket_seq")!, Ct))!.ShouldContain("SEQUENCE `ticket_seq`");
        }

        var gone = new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.Table, "no_such_table"));
        (await _session.GetDefinitionAsync(gone, Ct)).ShouldBeNull();
        var goneView = new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.View, "no_such_view"));
        (await _session.GetDefinitionAsync(goneView, Ct)).ShouldBeNull();

        // Unique keys and checks are added as named constraints; an account named without user and host is the user at any host.
        var keyed = new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.Table, "orders"));
        (await _session.GetDefinitionAsync(keyed.Add(new DbObject(ObjectKind.UniqueKey, "uq") { Source = "UNIQUE (qty)" }), Ct)).ShouldBe("ALTER TABLE cat.orders ADD CONSTRAINT uq UNIQUE (qty);\n");
        (await _session.GetDefinitionAsync(keyed.Add(new DbObject(ObjectKind.CheckConstraint, "ck") { Source = "CHECK (qty > 0)" }), Ct)).ShouldBe("ALTER TABLE cat.orders ADD CONSTRAINT ck CHECK (qty > 0);\n");
        (await _session.GetDefinitionAsync(new DbObject(ObjectKind.Role, server.Settings.User!), Ct))!.ShouldContain("GRANT");

        // Objects read outside a schema are looked up in the session's database.
        await using var inCat = await server.OpenAsync(server.Settings with { Database = "cat" });
        var loose = new DbObject(ObjectKind.Table, "orders");
        loose.Add(new DbObject(ObjectKind.Trigger, "orders_bi"));
        (await inCat.GetDefinitionAsync(loose, Ct))!.ShouldContain("BEFORE INSERT ON");
        (await inCat.GetDefinitionAsync(new DbObject(ObjectKind.Trigger, "orders_bi"), Ct))!.ShouldContain("BEFORE INSERT ON");
        await Should.ThrowAsync<ArgumentNullException>(() => _session.GetDefinitionAsync(null!, Ct));
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlInspectorTests(MySqlFixture server) : InspectorTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbInspectorTests(MariaDbFixture server) : InspectorTests(server);
