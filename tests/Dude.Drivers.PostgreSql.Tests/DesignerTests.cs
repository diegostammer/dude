using Dude.Sdk.Design;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.PostgreSql.Tests;

public class DesignerFormTests
{
    private static PostgresDesigner Designer => PostgresDesigner.Instance;

    private static string Sql(DesignForm form, params (string Id, string Value)[] changes)
    {
        var values = form.Values();
        foreach (var (id, value) in changes)
        {
            values[id] = value;
        }

        return Designer.BuildSql(form, values);
    }

    private static DbObject Tree()
    {
        var database = new DbObject(ObjectKind.Database, "shop");
        var schema = database.Add(new DbObject(ObjectKind.Schema, "Sales"));
        var events = schema.Add(new DbObject(ObjectKind.Table, "events") { Subtype = "partitioned" });
        events.Properties["partition_key"] = "RANGE (at)";
        var part = schema.Add(new DbObject(ObjectKind.Table, "events_2026") { Subtype = "partition" });
        part.Properties["partition_of"] = "Sales.events";
        part.Properties["partition_bound"] = "FOR VALUES FROM ('2026-01-01') TO ('2027-01-01')";
        schema.Add(new DbObject(ObjectKind.Function, "audit") { Routine = new RoutineDetails(string.Empty, "trigger") });
        return database;
    }

    [Fact]
    [Feature("DSGN-0020")]
    public void Databases_and_schemas_take_template_owner_tablespace_and_connection_options()
    {
        Designer.CreatableIn(null).ShouldBe([PostgresDesigner.Database, PostgresDesigner.Schema]);
        Designer.CreatableIn(Tree()).ShouldBe([PostgresDesigner.Database, PostgresDesigner.Schema]);
        var database = Designer.NewForm(PostgresDesigner.Database, null);
        Sql(database).ShouldBeEmpty("a name is required");
        Sql(database, ("name", "Shop2")).ShouldBe("CREATE DATABASE \"Shop2\" TEMPLATE template1 ENCODING 'UTF8';");
        Sql(database, ("name", "shop2"), ("owner", "dude"), ("tablespace", "fast"), ("allowConnections", "false"), ("connectionLimit", "5"), ("isTemplate", "true"), ("template", ""), ("encoding", ""))
            .ShouldBe("CREATE DATABASE shop2 OWNER dude TABLESPACE fast ALLOW_CONNECTIONS false CONNECTION LIMIT 5 IS_TEMPLATE true;");
        var schema = Designer.NewForm(PostgresDesigner.Schema, Tree());
        Sql(schema, ("name", "crm")).ShouldBe("CREATE SCHEMA crm;");
        Sql(schema, ("name", "crm"), ("owner", "dude"), ("comment", "it's ours")).ShouldBe("CREATE SCHEMA crm AUTHORIZATION dude;\nCOMMENT ON SCHEMA crm IS 'it''s ours';");
        Should.Throw<ArgumentException>(() => Designer.NewForm("galaxy", null));
        Should.Throw<ArgumentNullException>(() => Designer.BuildSql(null!, new Dictionary<string, string>()));
        Should.Throw<ArgumentNullException>(() => Designer.BuildSql(schema, null!));
        Should.Throw<ArgumentNullException>(() => Designer.EditForm(null!));
        Should.Throw<ArgumentNullException>(() => Designer.Actions(null!));
    }

    [Fact]
    [Feature("DSGN-0087")]
    public void Materialized_views_are_created_with_or_without_data_and_refreshed()
    {
        var schema = Tree().Find(ObjectKind.Schema, "Sales")!;
        Designer.CreatableIn(schema).ShouldBe([PostgresDesigner.PartitionedTable, PostgresDesigner.MaterializedView, PostgresDesigner.Function]);
        var form = Designer.NewForm(PostgresDesigner.MaterializedView, schema);
        Sql(form, ("name", "totals"), ("query", "SELECT 2;")).ShouldBe("CREATE MATERIALIZED VIEW \"Sales\".totals AS\nSELECT 2\nWITH DATA;");
        Sql(form, ("name", "totals"), ("tablespace", "fast"), ("withData", "false")).ShouldBe("CREATE MATERIALIZED VIEW \"Sales\".totals TABLESPACE fast AS\nSELECT 1 AS id\nWITH NO DATA;");
        var view = schema.Add(new DbObject(ObjectKind.MaterializedView, "totals"));
        Designer.Actions(view).Select(a => (a.Id, a.Sql, a.Destructive)).ShouldBe(
        [
            ("refresh", "REFRESH MATERIALIZED VIEW \"Sales\".totals;", false),
            ("refresh-concurrently", "REFRESH MATERIALIZED VIEW CONCURRENTLY \"Sales\".totals;", false),
            ("drop", "DROP MATERIALIZED VIEW \"Sales\".totals;", true),
            ("drop-cascade", "DROP MATERIALIZED VIEW \"Sales\".totals CASCADE;", true),
        ]);
        Designer.EditForm(view).ShouldBeNull();
    }

    [Fact]
    [Feature("DSGN-0038")]
    public void Functions_and_triggers_are_created_edited_and_dropped()
    {
        var database = Tree();
        var schema = database.Find(ObjectKind.Schema, "Sales")!;
        var function = Designer.NewForm(PostgresDesigner.Function, schema);
        Sql(function, ("name", "stamp")).ShouldBe("CREATE OR REPLACE FUNCTION \"Sales\".stamp()\nRETURNS trigger\nLANGUAGE plpgsql\nVOLATILE\nAS $function$\nBEGIN\n    RETURN NEW;\nEND;\n$function$;");
        var existing = schema.Add(new DbObject(ObjectKind.Function, "twice")
        {
            Routine = new RoutineDetails("n integer", "integer") { Language = "sql", Volatility = "immutable" },
            Source = "CREATE OR REPLACE FUNCTION \"Sales\".twice(n integer)\n RETURNS integer\n LANGUAGE sql\n IMMUTABLE\nAS $function$SELECT n * 2$function$\n",
        });
        var edit = Designer.EditForm(existing).ShouldNotBeNull();
        edit.IsEdit.ShouldBeTrue();
        edit.Values()["body"].ShouldBe("SELECT n * 2");
        edit.Fields.Single(f => f.Id == "language").Choices.ShouldBe(["plpgsql", "sql"]);
        Sql(edit, ("body", "SELECT n * 3")).ShouldBe("CREATE OR REPLACE FUNCTION \"Sales\".twice(n integer)\nRETURNS integer\nLANGUAGE sql\nIMMUTABLE\nAS $function$\nSELECT n * 3\n$function$;");
        var quoted = Designer.EditForm(new DbObject(ObjectKind.Function, "odd") { Routine = new RoutineDetails(string.Empty, null), Source = "AS 'SELECT 1'" })!;
        (quoted.Values()["body"], quoted.Values()["returns"], quoted.Values()["language"], quoted.Values()["volatility"]).ShouldBe(("AS 'SELECT 1'", "void", "sql", "volatile"));
        Designer.EditForm(new DbObject(ObjectKind.Function, "bare") { Routine = new RoutineDetails(string.Empty, "int") }).ShouldNotBeNull().Values()["body"].ShouldBeEmpty();
        Designer.EditForm(new DbObject(ObjectKind.Function, "nodetails")).ShouldBeNull();
        Designer.Actions(existing).Select(a => a.Sql).ShouldBe(["DROP FUNCTION \"Sales\".twice(n integer);", "DROP FUNCTION \"Sales\".twice(n integer) CASCADE;"]);

        var table = schema.Find(ObjectKind.Table, "events")!;
        var trigger = Designer.NewForm(PostgresDesigner.Trigger, table);
        trigger.Fields.Single(f => f.Id == "function").Choices.ShouldBe(["\"Sales\".audit"]);
        Sql(trigger, ("name", "stamp_it"), ("onUpdate", "true"), ("condition", "NEW.at IS NOT NULL"))
            .ShouldBe("CREATE TRIGGER stamp_it BEFORE INSERT OR UPDATE ON \"Sales\".events FOR EACH ROW WHEN (NEW.at IS NOT NULL) EXECUTE FUNCTION \"Sales\".audit();");
        Sql(trigger, ("name", "t"), ("onInsert", "false"), ("level", "STATEMENT"), ("timing", "AFTER"))
            .ShouldBe("CREATE TRIGGER t AFTER INSERT ON \"Sales\".events FOR EACH STATEMENT EXECUTE FUNCTION \"Sales\".audit();");
        Designer.NewForm(PostgresDesigner.Trigger, new DbObject(ObjectKind.View, "v")).Fields.Single(f => f.Id == "function").Type.ShouldBe(DesignFieldType.Text);

        var existingTrigger = table.Add(new DbObject(ObjectKind.Trigger, "old_trigger")
        {
            Source = "CREATE TRIGGER old_trigger AFTER INSERT OR DELETE ON \"Sales\".events FOR EACH STATEMENT WHEN (true) EXECUTE FUNCTION other.fn()",
        });
        var editTrigger = Designer.EditForm(existingTrigger).ShouldNotBeNull();
        var values = editTrigger.Values();
        (values["timing"], values["onInsert"], values["onUpdate"], values["onDelete"], values["level"], values["condition"], values["function"])
            .ShouldBe(("AFTER", "true", "false", "true", "STATEMENT", "true", "other.fn"));
        editTrigger.Fields.Single(f => f.Id == "function").Choices.ShouldBe(["other.fn", "\"Sales\".audit"]);
        Sql(editTrigger, ("name", "new_trigger"), ("onTruncate", "true"))
            .ShouldBe("DROP TRIGGER old_trigger ON \"Sales\".events;\nCREATE TRIGGER new_trigger AFTER INSERT OR DELETE OR TRUNCATE ON \"Sales\".events FOR EACH STATEMENT WHEN (true) EXECUTE FUNCTION other.fn();");
        Designer.EditForm(new DbObject(ObjectKind.Trigger, "x") { Source = "nonsense" }).ShouldBeNull();
        Designer.Actions(existingTrigger).Select(a => a.Sql).ShouldBe(["DROP TRIGGER old_trigger ON \"Sales\".events;"]);
        Designer.CreatableIn(new DbObject(ObjectKind.View, "v")).ShouldBe([PostgresDesigner.Trigger]);
        Designer.CreatableIn(new DbObject(ObjectKind.Column, "c")).ShouldBeEmpty();
        Designer.CreatableIn(new DbObject(ObjectKind.Table, "plain")).ShouldBe([PostgresDesigner.Trigger]);
        schema.Add(new DbObject(ObjectKind.Function, "no_details"));
        Designer.NewForm(PostgresDesigner.Trigger, table).Fields.Single(f => f.Id == "function").Choices.ShouldBe(["\"Sales\".audit"]);
        Designer.NewForm(PostgresDesigner.Trigger, null).Fields.Single(f => f.Id == "function").Type.ShouldBe(DesignFieldType.Text);
    }

    [Fact]
    [Feature("DSGN-0009", "DSGN-0039")]
    public void Partitioned_tables_and_their_partitions_are_created_edited_detached_and_dropped()
    {
        var database = Tree();
        var schema = database.Find(ObjectKind.Schema, "Sales")!;
        var table = Designer.NewForm(PostgresDesigner.PartitionedTable, schema);
        Sql(table, ("name", "logs"), ("strategy", "LIST"), ("partitionKey", "kind"))
            .ShouldBe("CREATE TABLE \"Sales\".logs (\n    id bigint NOT NULL,\n    created_at timestamptz NOT NULL\n) PARTITION BY LIST (kind);");

        var events = schema.Find(ObjectKind.Table, "events")!;
        Designer.CreatableIn(events).ShouldBe([PostgresDesigner.Trigger, PostgresDesigner.Partition]);
        var partition = Designer.NewForm(PostgresDesigner.Partition, events);
        Sql(partition, ("name", "events_2027")).ShouldBeEmpty("a range needs its bounds");
        Sql(partition, ("name", "events_2027"), ("from", "'2027-01-01'"), ("to", "'2028-01-01'"))
            .ShouldBe("CREATE TABLE \"Sales\".events_2027 PARTITION OF \"Sales\".events FOR VALUES FROM ('2027-01-01') TO ('2028-01-01');");
        Sql(partition, ("name", "events_other"), ("default", "true")).ShouldBe("CREATE TABLE \"Sales\".events_other PARTITION OF \"Sales\".events DEFAULT;");

        var existing = schema.Find(ObjectKind.Table, "events_2026")!;
        var edit = Designer.EditForm(existing).ShouldNotBeNull();
        (edit.Values()["from"], edit.Values()["to"]).ShouldBe(("'2026-01-01'", "'2027-01-01'"));
        edit.Context.ShouldBe(events);
        Sql(edit, ("to", "'2026-07-01'")).ShouldBe(
            "ALTER TABLE \"Sales\".events DETACH PARTITION \"Sales\".events_2026;\nALTER TABLE \"Sales\".events ATTACH PARTITION \"Sales\".events_2026 FOR VALUES FROM ('2026-01-01') TO ('2026-07-01');");
        Sql(edit, ("name", "events_h1")).ShouldContain("ALTER TABLE \"Sales\".events_2026 RENAME TO events_h1;\nALTER TABLE \"Sales\".events ATTACH PARTITION \"Sales\".events_h1");
        Designer.Actions(existing).Select(a => a.Id).ShouldBe(["detach", "drop", "drop-cascade"]);
        Designer.Actions(existing)[0].Sql.ShouldBe("ALTER TABLE \"Sales\".events DETACH PARTITION \"Sales\".events_2026;");

        // List and hash partitions; a partition whose parent is not loaded still edits.
        events.Properties["partition_key"] = "LIST (kind)";
        var list = Designer.NewForm(PostgresDesigner.Partition, events);
        Sql(list, ("name", "a"), ("values", "'a', 'b'")).ShouldEndWith("PARTITION OF \"Sales\".events FOR VALUES IN ('a', 'b');");
        existing.Properties["partition_bound"] = "FOR VALUES IN ('x')";
        Designer.EditForm(existing)!.Values()["values"].ShouldBe("'x'");
        existing.Properties["partition_bound"] = "DEFAULT";
        Designer.EditForm(existing)!.Values()["default"].ShouldBe("true");
        events.Properties["partition_key"] = "HASH (id)";
        Sql(Designer.NewForm(PostgresDesigner.Partition, events), ("name", "h0")).ShouldEndWith("FOR VALUES WITH (MODULUS 4, REMAINDER 0);");
        existing.Properties["partition_bound"] = "FOR VALUES WITH (modulus 8, remainder 3)";
        (Designer.EditForm(existing)!.Values()["modulus"], Designer.EditForm(existing)!.Values()["remainder"]).ShouldBe(("8", "3"));
        var orphan = new DbObject(ObjectKind.Table, "p") { Subtype = "partition", Properties = { ["partition_of"] = "x.parent" } };
        Designer.EditForm(orphan)!.Context!.Name.ShouldBe("x.parent");
        var lonely = new DbObject(ObjectKind.Schema, "s").Add(new DbObject(ObjectKind.Table, "p") { Subtype = "partition", Properties = { ["partition_of"] = "s.parent" } });
        Designer.EditForm(lonely)!.Context!.Name.ShouldBe("s.parent");
        var unschemed = new DbObject(ObjectKind.Table, "loose") { Subtype = "partition", Properties = { ["partition_of"] = "parent", ["partition_bound"] = "DEFAULT" } };
        Sql(Designer.EditForm(unschemed)!).ShouldEndWith("ATTACH PARTITION loose DEFAULT;");
        var bare = new DbObject(ObjectKind.Table, "bare") { Subtype = "partitioned", Properties = { ["partition_key"] = "LIST (kind)" } };
        Sql(Designer.NewForm(PostgresDesigner.Partition, bare), ("name", "b1"), ("default", "true")).ShouldBe("CREATE TABLE b1 PARTITION OF bare DEFAULT;");
        Designer.EditForm(new DbObject(ObjectKind.Table, "plain")).ShouldBeNull();
    }

    [Fact]
    [Feature("DSGN-0039")]
    public void Other_objects_drop_with_or_without_cascade()
    {
        var database = Tree();
        Designer.Actions(database).Select(a => a.Sql).ShouldBe(["DROP DATABASE shop;"]);
        Designer.Actions(database.Find(ObjectKind.Schema, "Sales")!).Select(a => a.Sql).ShouldBe(["DROP SCHEMA \"Sales\";", "DROP SCHEMA \"Sales\" CASCADE;"]);
        var schema = database.Find(ObjectKind.Schema, "Sales")!;
        foreach (var (kind, word) in new[] { (ObjectKind.View, "VIEW"), (ObjectKind.Sequence, "SEQUENCE"), (ObjectKind.Table, "TABLE") })
        {
            Designer.Actions(schema.Add(new DbObject(kind, "o_" + kind.ToString().ToLowerInvariant()))).ShouldContain(a => a.Sql == $"DROP {word} \"Sales\".o_{kind.ToString().ToLowerInvariant()};");
        }

        Designer.Actions(schema.Add(new DbObject(ObjectKind.Procedure, "tidy"))).First().Sql.ShouldBe("DROP PROCEDURE \"Sales\".tidy();");
        Designer.Actions(new DbObject(ObjectKind.Column, "c")).ShouldBeEmpty();
    }
}

public class TemplateTests
{
    [Fact]
    [Feature("CODE-0036")]
    public void Templates_cover_the_object_kinds_and_use_the_selected_names()
    {
        var designer = PostgresDesigner.Instance;
        designer.Templates(null).Select(t => t.Id).ShouldBe(["table", "view", "materialized-view", "index", "primary-key", "foreign-key", "unique", "function", "procedure", "trigger", "sequence", "type", "domain", "policy", "schema", "role", "extension"]);
        designer.Templates(null).Single(t => t.Id == "index").Sql.ShouldContain("ON public.table_name");
        var table = new DbObject(ObjectKind.Schema, "Sales").Add(new DbObject(ObjectKind.Table, "orders"));
        designer.Templates(table).Single(t => t.Id == "trigger").Sql.ShouldContain("BEFORE INSERT OR UPDATE ON \"Sales\".orders");
        designer.Templates(table.Parent).Single(t => t.Id == "view").Sql.ShouldContain("FROM \"Sales\".table_name");
        designer.Templates(new DbObject(ObjectKind.Table, "loose")).Single(t => t.Id == "view").Sql.ShouldContain("public.view_name AS\nSELECT *\nFROM loose;");
    }
}

public class DdlPieceTests
{
    [Fact]
    [Feature("BKUP-0012")]
    public void Constraints_without_a_server_definition_and_virtual_columns_are_scripted()
    {
        PostgresDdl.Constraint(new DbObject(ObjectKind.PrimaryKey, "pk") { Key = new KeyDetails(["id"]) }).ShouldBe("PRIMARY KEY (id)");
        PostgresDdl.Constraint(new DbObject(ObjectKind.CheckConstraint, "ck") { Source = "CHECK (n > 0)" }).ShouldBe("CHECK (n > 0)");
        var column = new DbObject(ObjectKind.Column, "total") { Column = new ColumnDetails("integer", true, 1) { GeneratedExpression = "n * 2" } };
        PostgresDdl.ColumnDefinition(column).ShouldContain("GENERATED ALWAYS AS (n * 2) STORED");
        column.Properties["generated"] = "virtual";
        PostgresDdl.ColumnDefinition(column).ShouldContain("GENERATED ALWAYS AS (n * 2) VIRTUAL");
        var identity = new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("bigint", false, 1) { IsIdentity = true } };
        PostgresDdl.ColumnDefinition(identity).ShouldContain("GENERATED BY DEFAULT AS IDENTITY");
        identity.Properties["identity"] = "always";
        PostgresDdl.ColumnDefinition(identity).ShouldContain("GENERATED ALWAYS AS IDENTITY");
        Should.Throw<ArgumentException>(() => PostgresDdl.ColumnDefinition(new DbObject(ObjectKind.Column, "bare")));
    }
}

[Collection(PostgresCollection.Name)]
public class DesignerServerTests(PostgresFixture pg)
{
    [Fact]
    [Feature("DSGN-0009", "DSGN-0038", "DSGN-0087", "DSGN-0020")]
    public async Task The_statements_run_on_the_server()
    {
        await using var session = await pg.OpenAsync();
        if (session.Server.Version.Major < 13)
        {
            return; // BEFORE ... FOR EACH ROW triggers on a partitioned table need PostgreSQL 13
        }

        var designer = PostgresDesigner.Instance;
        var name = $"dsg_{Guid.NewGuid():N}"[..12];
        async Task Run(DesignForm form, params (string, string)[] changes)
        {
            var values = form.Values();
            foreach (var (id, value) in changes)
            {
                values[id] = value;
            }

            await PostgresFixture.OkAsync(session, designer.BuildSql(form, values));
        }

        async Task<DbObject> Schema() => (await session.InspectAsync(InspectionScope.Of(name), TestContext.Current.CancellationToken)).Find(ObjectKind.Schema, name)!;

        await Run(designer.NewForm(PostgresDesigner.Schema, null), ("name", name), ("comment", "designed"));
        var schema = await Schema();
        await Run(designer.NewForm(PostgresDesigner.PartitionedTable, schema), ("name", "events"));
        await Run(designer.NewForm(PostgresDesigner.MaterializedView, schema), ("name", "counts"), ("query", $"SELECT count(*) AS n FROM {name}.events"), ("withData", "false"));
        await Run(designer.NewForm(PostgresDesigner.Function, schema), ("name", "stamp"));
        schema = await Schema();
        var events = schema.Find(ObjectKind.Table, "events")!;
        await Run(designer.NewForm(PostgresDesigner.Partition, events), ("name", "events_2026"), ("from", "'2026-01-01'"), ("to", "'2027-01-01'"));
        await Run(designer.NewForm(PostgresDesigner.Partition, events), ("name", "events_rest"), ("default", "true"));
        await Run(designer.NewForm(PostgresDesigner.Trigger, events), ("name", "stamp_rows"));
        await PostgresFixture.OkAsync(session, $"INSERT INTO {name}.events VALUES (1, '2026-05-01'), (2, '2030-01-01')");

        schema = await Schema();
        var partition = schema.Find(ObjectKind.Table, "events_2026")!;
        await Run(designer.EditForm(partition)!, ("to", "'2026-12-31'"));
        var view = schema.Find(ObjectKind.MaterializedView, "counts")!;
        await PostgresFixture.OkAsync(session, designer.Actions(view).Single(a => a.Id == "refresh").Sql);
        (await PostgresFixture.RowsAsync(session, $"SELECT n FROM {name}.counts"))[0][0].ShouldBe(2L);
        var trigger = schema.Find(ObjectKind.Table, "events")!.Find(ObjectKind.Trigger, "stamp_rows")!;
        await Run(designer.EditForm(trigger)!, ("timing", "AFTER"), ("onDelete", "true"));
        var function = schema.Find(ObjectKind.Function, "stamp")!;
        await Run(designer.EditForm(function)!, ("body", "BEGIN\n    RETURN NULL;\nEND;"));

        schema = await Schema();
        (await PostgresFixture.RowsAsync(session, $"SELECT pg_get_expr(relpartbound, oid) FROM pg_class WHERE oid = '{name}.events_2026'::regclass"))[0][0]
            .ShouldBe("FOR VALUES FROM ('2026-01-01 00:00:00+00') TO ('2026-12-31 00:00:00+00')");
        schema.Find(ObjectKind.Table, "events")!.Find(ObjectKind.Trigger, "stamp_rows")!.Source.ShouldNotBeNull().ShouldContain("AFTER INSERT OR DELETE");
        await PostgresFixture.OkAsync(session, designer.Actions(schema.Find(ObjectKind.Table, "events_rest")!).Single(a => a.Id == "detach").Sql);
        await PostgresFixture.OkAsync(session, designer.Actions(schema).Single(a => a.Id == "drop-cascade").Sql);

        // Every template is valid SQL as it is: the table template creates the table the others use; right after it the
        // key templates get their placeholder column and referenced table, and the table gives up its own primary key.
        await PostgresFixture.OkAsync(session, "BEGIN");
        foreach (var template in designer.Templates(null).Where(t => t.Id is not ("index" or "extension")))
        {
            await PostgresFixture.OkAsync(session, template.Sql);
            if (template.Id == "table")
            {
                await PostgresFixture.OkAsync(session, "ALTER TABLE public.table_name ADD COLUMN column_name integer");
                await PostgresFixture.OkAsync(session, "ALTER TABLE public.table_name DROP CONSTRAINT table_name_pkey");
                await PostgresFixture.OkAsync(session, "CREATE TABLE public.referenced_table (id integer PRIMARY KEY)");
            }
        }

        await PostgresFixture.OkAsync(session, "ROLLBACK");
    }
}
