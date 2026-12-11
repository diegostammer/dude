using System.Text;
using Dude.Sdk.Metadata;
using Dude.Sdk.Plans;
using Dude.Sdk.Sessions;
using Npgsql;

namespace Dude.Drivers.PostgreSql.Tests;

/// <summary>A schema covering PostgreSQL's object kinds, created once per test class.</summary>
public sealed class CatalogFixture(PostgresFixture pg) : IAsyncLifetime
{
    /// <summary>The test schema, using only what the server version supports.</summary>
    public static string Ddl(Version v)
    {
        var modern = v.Major >= 10;
        var identity = modern ? "id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY" : "id bigserial PRIMARY KEY";
        var total = v.Major >= 12 ? "total numeric GENERATED ALWAYS AS (qty * price) STORED" : "total numeric";
        var partitions = modern
            ? "CREATE TABLE cat.events (id int, at timestamptz NOT NULL) PARTITION BY RANGE (at);\nCREATE TABLE cat.events_2026 PARTITION OF cat.events FOR VALUES FROM ('2026-01-01') TO ('2027-01-01');"
            : "CREATE TABLE cat.events (id int, at timestamptz NOT NULL);";
        var procedure = v.Major >= 11
            ? "CREATE PROCEDURE cat.touch(p_id bigint) LANGUAGE plpgsql AS $p$ BEGIN UPDATE cat.\"Orders\" SET placed_on = current_date WHERE id = p_id; END $p$;"
            : string.Empty;
        var execute = v.Major >= 11 ? "EXECUTE FUNCTION" : "EXECUTE PROCEDURE";
        var param = v >= new Version(9, 2) ? "p_id" : "$1"; // SQL functions name their parameters from 9.2
        var totals = v.Major >= 12 ? "(customer_id, qty, price)" : "(customer_id, qty, price, total)";
        var rows = v.Major >= 12 ? "(1, 2, 60), (1, 1, 10), (2, 5, 30)" : "(1, 2, 60, 120), (1, 1, 10, 10), (2, 5, 30, 150)";
        var policy = v >= new Version(9, 5)
            ? "ALTER TABLE cat.customers ENABLE ROW LEVEL SECURITY;\nCREATE POLICY own_rows ON cat.customers FOR SELECT USING (email = current_user);"
            : string.Empty;
        var matview = v >= new Version(9, 3)
            ? "CREATE MATERIALIZED VIEW cat.order_counts AS SELECT customer_id, count(*) AS n FROM cat.\"Orders\" GROUP BY customer_id;"
            : string.Empty;
        return $"""
            DROP SCHEMA IF EXISTS cat CASCADE;
            CREATE SCHEMA cat;
            COMMENT ON SCHEMA cat IS 'catalog test schema';
            CREATE EXTENSION IF NOT EXISTS pgcrypto WITH SCHEMA cat;
            DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cat_reader') THEN CREATE ROLE cat_reader NOLOGIN; END IF; END $$;
            CREATE TYPE cat.mood AS ENUM ('sad', 'ok', 'happy');
            CREATE DOMAIN cat.positive AS integer NOT NULL CHECK (VALUE > 0);
            CREATE TYPE cat.money_pair AS (amount numeric, currency text);
            CREATE SEQUENCE cat.ticket_seq START 100 INCREMENT 5;
            CREATE TABLE cat.customers (
                {identity},
                email text NOT NULL UNIQUE,
                name text COLLATE "C",
                mood cat.mood DEFAULT 'ok',
                tags text[],
                serial_no serial
            );
            COMMENT ON TABLE cat.customers IS 'People who buy';
            COMMENT ON COLUMN cat.customers.email IS 'Login e-mail';
            CREATE TABLE cat."Orders" (
                id bigserial PRIMARY KEY,
                customer_id bigint NOT NULL REFERENCES cat.customers(id) ON DELETE CASCADE,
                qty cat.positive,
                price numeric(10,2) NOT NULL CHECK (price >= 0),
                {total},
                placed_on date NOT NULL DEFAULT current_date
            );
            CREATE INDEX orders_recent_idx ON cat."Orders" (placed_on DESC) WHERE qty > 1;
            {partitions}
            CREATE UNLOGGED TABLE cat.scratch (k text) WITH (fillfactor = 70);
            CREATE VIEW cat.big_orders AS SELECT id, total FROM cat."Orders" WHERE total > 100;
            {matview}
            CREATE FUNCTION cat.order_total(p_id bigint) RETURNS numeric LANGUAGE sql STABLE AS $f$ SELECT total FROM cat."Orders" WHERE id = {param} $f$;
            {procedure}
            CREATE AGGREGATE cat.product(numeric) (SFUNC = numeric_mul, STYPE = numeric, INITCOND = '1');
            CREATE FUNCTION cat.audit() RETURNS trigger LANGUAGE plpgsql AS $t$ BEGIN RETURN NEW; END $t$;
            CREATE TRIGGER orders_audit BEFORE INSERT ON cat."Orders" FOR EACH ROW {execute} cat.audit();
            CREATE RULE scratch_no_delete AS ON DELETE TO cat.scratch DO INSTEAD NOTHING;
            {policy}
            GRANT USAGE ON SCHEMA cat TO cat_reader;
            INSERT INTO cat.customers (email, name) VALUES ('a@x', 'Ann'), ('b@x', 'Bob');
            INSERT INTO cat."Orders" {totals} VALUES {rows};
            ANALYZE;
            """;
    }

    public PostgresSession Session { get; private set; } = null!;

    public DbObject Database { get; private set; } = null!;

    public DbObject Schema => Database.Find(ObjectKind.Schema, "cat")!;

    public async ValueTask InitializeAsync()
    {
        Session = await pg.OpenAsync();
        await PostgresFixture.OkAsync(Session, Ddl(Session.Server.Version));
        Database = await Session.InspectAsync(InspectionScope.All, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync() => await Session.DisposeAsync();
}

[Collection(PostgresCollection.Name)]
public class InspectorTests(PostgresFixture pg) : IAsyncLifetime
{
    private CatalogFixture _catalog = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DbObject Schema => _catalog.Schema;

    private PostgresSession Session => _catalog.Session;

    private int Major => Session.Server.Version.Major;

    private int Minor => Session.Server.Version.Minor;

    public async ValueTask InitializeAsync()
    {
        _catalog = new CatalogFixture(pg);
        await _catalog.InitializeAsync();
    }

    public async ValueTask DisposeAsync() => await _catalog.DisposeAsync();

    [Fact]
    [Feature("EXPL-0021", "DSGN-0092", "DSGN-0045")]
    public void Loads_tables_with_columns_keys_indexes_and_comments()
    {
        var customers = Schema.Find(ObjectKind.Table, "customers")!;
        customers.Comment.ShouldBe("People who buy");
        customers.RowEstimate.ShouldBe(2);
        customers.Owner.ShouldBe("dude");
        var id = customers.Find(ObjectKind.Column, "id")!;
        id.Column!.IsIdentity.ShouldBe(Major >= 10);
        if (Major >= 10)
        {
            id.Properties["identity"].ShouldBe("always");
        }

        id.Column.Nullable.ShouldBeFalse();
        customers.Find(ObjectKind.Column, "email")!.Comment.ShouldBe("Login e-mail");
        customers.Find(ObjectKind.Column, "name")!.Column!.Collation.ShouldBe("C");
        customers.Find(ObjectKind.Column, "mood")!.Column!.DataType.ShouldBe("cat.mood");
        customers.Find(ObjectKind.Column, "mood")!.Column!.Default.ShouldBe("'ok'::cat.mood");
        customers.ChildrenOf(ObjectKind.Column).Select(c => c.Column!.Position).ShouldBe([(short)1, (short)2, (short)3, (short)4, (short)5, (short)6]);
        customers.Find(ObjectKind.PrimaryKey, "customers_pkey")!.Key!.Columns.ShouldBe(["id"]);
        customers.Find(ObjectKind.UniqueKey, "customers_email_key")!.Key!.Columns.ShouldBe(["email"]);
        customers.Find(ObjectKind.Index, "customers_pkey")!.Index!.IsPrimary.ShouldBeTrue();
        customers.Find(ObjectKind.Policy, "own_rows")?.Properties["command"].ShouldBe("SELECT");
        (customers.Find(ObjectKind.Policy, "own_rows") is not null).ShouldBe(Session.Server.AtLeast(9, 5));

        var orders = Schema.Find(ObjectKind.Table, "Orders")!;
        var fk = orders.ChildrenOf(ObjectKind.ForeignKey).Single();
        fk.Key!.ReferencedTable.ShouldBe("customers");
        fk.Key.ReferencedSchema.ShouldBe("cat");
        fk.Key.ReferencedColumns.ShouldBe(["id"]);
        fk.Key.OnDelete.ShouldBe("CASCADE");
        fk.Key.OnUpdate.ShouldBeNull();
        orders.ChildrenOf(ObjectKind.CheckConstraint).Single().Key!.Expression.ShouldBe("CHECK (price >= 0::numeric)");
        orders.Find(ObjectKind.Column, "total")!.Column!.GeneratedExpression.ShouldBe(Major >= 12 ? "((qty)::numeric * price)" : null);
        orders.Find(ObjectKind.Column, "total")!.Column!.Default.ShouldBeNull();
        var partial = orders.Find(ObjectKind.Index, "orders_recent_idx")!;
        partial.Index!.Predicate.ShouldBe("((qty)::integer > 1)");
        partial.Index.Columns.ShouldBe(["placed_on DESC"]);
        partial.Index.Method.ShouldBe("btree");
        orders.Find(ObjectKind.Trigger, "orders_audit")!.Source!.ShouldContain("BEFORE INSERT");
        Schema.Find(ObjectKind.Table, "scratch")!.Find(ObjectKind.Rule, "scratch_no_delete")!.Source!.ShouldContain("DO INSTEAD NOTHING");
        Schema.Comment.ShouldBe("catalog test schema");
    }

    [Fact]
    [Feature("DSGN-0083", "DSGN-0130", "DSGN-0031")]
    public void Knows_partitioned_unlogged_and_typed_tables()
    {
        var events = Schema.Find(ObjectKind.Table, "events")!;
        if (Major < 10)
        {
            events.Subtype.ShouldBeNull("declarative partitioning starts in PostgreSQL 10");
            events.Properties.ShouldNotContainKey("partition_key");
        }
        else
        {
            CheckPartitions(events);
        }

        TypedTables();
    }

    private void CheckPartitions(DbObject events)
    {
        events.Subtype.ShouldBe("partitioned");
        events.Properties["partition_key"].ShouldBe("RANGE (at)");
        var partition = Schema.Find(ObjectKind.Table, "events_2026")!;
        partition.Subtype.ShouldBe("partition");
        partition.Properties["partition_of"].ShouldBe("cat.events");
        partition.Properties["partition_bound"].ShouldContain("FOR VALUES FROM");
    }

    private void TypedTables()
    {
        var scratch = Schema.Find(ObjectKind.Table, "scratch")!;
        scratch.Subtype.ShouldBe("unlogged");
        scratch.Properties["options"].ShouldBe("fillfactor=70");

        var customers = Schema.Find(ObjectKind.Table, "customers")!;
        customers.Find(ObjectKind.Column, "tags")!.Column!.DataType.ShouldBe("text[]");
        customers.Find(ObjectKind.Column, "serial_no")!.Column!.Default.ShouldBe("nextval('cat.customers_serial_no_seq'::regclass)");
        Schema.Find(ObjectKind.Sequence, "customers_serial_no_seq").ShouldNotBeNull();
        Schema.Find(ObjectKind.Sequence, "ticket_seq").ShouldNotBeNull();
        var mood = Schema.Find(ObjectKind.Type, "mood")!;
        mood.Subtype.ShouldBe("enum");
        mood.Properties["labels"].ShouldBe("sad, ok, happy");
        Schema.Find(ObjectKind.Type, "money_pair")!.Subtype.ShouldBe("composite");
        var positive = Schema.Find(ObjectKind.Domain, "positive")!;
        positive.Properties["base_type"].ShouldBe("integer");
        positive.Properties["not_null"].ShouldBe("true");
        positive.Properties["checks"].ShouldBe("CHECK (VALUE > 0)");
        Schema.ChildrenOf(ObjectKind.Type).ShouldNotContain(t => t.Name.StartsWith('_'));
    }

    [Fact]
    public void Loads_views_routines_and_database_objects()
    {
        Schema.Find(ObjectKind.View, "big_orders")!.Source!.ShouldContain("total > 100");
        Schema.Find(ObjectKind.MaterializedView, "order_counts")?.Source!.ShouldContain("count(*)");
        (Schema.Find(ObjectKind.MaterializedView, "order_counts") is not null).ShouldBe(Session.Server.AtLeast(9, 3));
        var function = Schema.Find(ObjectKind.Function, "order_total")!;
        function.Routine!.Arguments.ShouldBe("p_id bigint");
        function.Routine.ReturnType.ShouldBe("numeric");
        function.Routine.Language.ShouldBe("sql");
        function.Routine.Volatility.ShouldBe("stable");
        function.Source!.ShouldContain("CREATE OR REPLACE FUNCTION cat.order_total");
        Schema.Find(ObjectKind.Procedure, "touch")?.Routine!.Language.ShouldBe("plpgsql");
        (Schema.Find(ObjectKind.Procedure, "touch") is not null).ShouldBe(Major >= 11);
        var aggregate = Schema.Find(ObjectKind.Aggregate, "product")!;
        aggregate.Source.ShouldBeNull();
        Schema.ChildrenOf(ObjectKind.Function).Where(f => f.Name == "gen_random_uuid" || f.Name == "digest")
            .ShouldAllBe(f => f.Properties["extension_member"] == "true");

        var database = _catalog.Database;
        database.Name.ShouldBe("shop");
        database.Find(ObjectKind.Extension, "pgcrypto")!.Properties["schema"].ShouldBe("cat");
        database.Find(ObjectKind.Role, "cat_reader")!.Properties["login"].ShouldBe("false");
        database.Find(ObjectKind.Role, "dude")!.Subtype.ShouldBe("user");
        database.ChildrenOf(ObjectKind.Role).Any(r => r.IsSystem && r.Name.StartsWith("pg_")).ShouldBe(Session.Server.AtLeast(9, 6), "built-in pg_* roles start in 9.6");
        database.Find(ObjectKind.Tablespace, "pg_default")!.IsSystem.ShouldBeTrue();
        database.Find(ObjectKind.Language, "plpgsql").ShouldNotBeNull();
        database.Find(ObjectKind.Schema, "pg_catalog").ShouldBeNull("system schemas are hidden unless asked for");
    }

    [Fact]
    [Feature("EXPL-0025", "EXPL-0081")]
    public async Task Honours_scope_and_level_and_lists_databases()
    {
        var names = await Session.InspectAsync(new InspectionScope { Schemas = ["cat"], Level = IntrospectionLevel.NamesOnly }, Ct);
        names.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ShouldBe(["cat"]);
        var orders = names.Find(ObjectKind.Schema, "cat")!.Find(ObjectKind.Table, "Orders")!;
        orders.Children.ShouldBeEmpty();
        orders.Level.ShouldBe(IntrospectionLevel.NamesOnly);

        var noSources = await Session.InspectAsync(new InspectionScope { Schemas = ["cat"], Level = IntrospectionLevel.NoSources }, Ct);
        var cat = noSources.Find(ObjectKind.Schema, "cat")!;
        cat.Find(ObjectKind.Table, "Orders")!.ChildrenOf(ObjectKind.Column).ShouldNotBeEmpty();
        cat.Find(ObjectKind.View, "big_orders")!.Source.ShouldBeNull();
        cat.Find(ObjectKind.Function, "order_total")!.Source.ShouldBeNull();

        var withSystem = await Session.InspectAsync(new InspectionScope { Schemas = ["pg_catalog"], IncludeSystem = true, Level = IntrospectionLevel.NamesOnly }, Ct);
        withSystem.Find(ObjectKind.Schema, "pg_catalog")!.IsSystem.ShouldBeTrue();

        var databases = await Session.ListDatabasesAsync(Ct);
        databases.Single(d => d.Name == "shop").IsSystem.ShouldBeFalse();
        databases.Single(d => d.Name == "template1").IsSystem.ShouldBeTrue();
        databases.Single(d => d.Name == "shop").Properties["encoding"].ShouldBe("UTF8");
    }

    [Fact]
    [Feature("EXPL-0021", "EXPL-0025")]
    public async Task Reads_foreign_servers_event_triggers_replication_and_rarer_table_parts()
    {
        // Each part where the server has it: event triggers from 9.3, row security from 9.5, identity columns,
        // publications and subscriptions from 10, EXECUTE FUNCTION from 11 (EXECUTE PROCEDURE before), virtual columns from 18.
        var (events, policies, ten) = (Major > 9 || Minor >= 3, Major > 9 || Minor >= 5, Major >= 10);
        var execute = Major >= 11 ? "FUNCTION" : "PROCEDURE";
        var identity = ten ? "a int GENERATED ALWAYS AS IDENTITY, b int GENERATED BY DEFAULT AS IDENTITY" : "a int, b int";
        var virtualColumn = Major >= 18 ? ", twice int GENERATED ALWAYS AS (a * 2) VIRTUAL" : string.Empty;
        var setup = new StringBuilder($"""
            DROP SCHEMA IF EXISTS rare CASCADE;
            CREATE SCHEMA rare;
            CREATE TABLE rare.t (
                {identity},
                c int,
                CONSTRAINT always_true CHECK (true),
                CONSTRAINT one_c EXCLUDE USING btree (c WITH =){virtualColumn}
            );
            CREATE FUNCTION rare.touch() RETURNS trigger LANGUAGE plpgsql AS $t$ BEGIN RETURN NEW; END $t$;
            CREATE TRIGGER t_touch BEFORE INSERT ON rare.t FOR EACH ROW EXECUTE {execute} rare.touch();
            ALTER TABLE rare.t DISABLE TRIGGER t_touch;
            CREATE FOREIGN DATA WRAPPER rare_fdw;
            CREATE SERVER rare_srv FOREIGN DATA WRAPPER rare_fdw OPTIONS (host 'nowhere');
            CREATE USER MAPPING FOR dude SERVER rare_srv;
            CREATE FOREIGN TABLE rare.remote (x int) SERVER rare_srv;
            CREATE TABLE rare.reset_opts (a int) WITH (fillfactor = 70);
            ALTER TABLE rare.reset_opts RESET (fillfactor);

            """);
        if (policies)
        {
            setup.Append("""
                ALTER TABLE rare.t ENABLE ROW LEVEL SECURITY;
                CREATE POLICY p_insert ON rare.t FOR INSERT WITH CHECK (true);
                CREATE POLICY p_update ON rare.t FOR UPDATE USING (true);
                CREATE POLICY p_delete ON rare.t FOR DELETE USING (true);
                CREATE POLICY p_all ON rare.t USING (true);

                """);
        }

        if (events)
        {
            setup.Append($"""
                CREATE FUNCTION rare.on_ddl() RETURNS event_trigger LANGUAGE plpgsql AS $e$ BEGIN END $e$;
                CREATE EVENT TRIGGER rare_ddl ON ddl_command_start EXECUTE {execute} rare.on_ddl();
                ALTER EVENT TRIGGER rare_ddl DISABLE;
                CREATE EVENT TRIGGER rare_ddl_on ON ddl_command_end EXECUTE {execute} rare.on_ddl();

                """);
        }

        if (ten)
        {
            setup.Append("""
                CREATE PUBLICATION rare_pub FOR TABLE rare.t;
                CREATE SUBSCRIPTION rare_sub CONNECTION 'host=nowhere dbname=none' PUBLICATION rare_pub WITH (connect = false);
                """);
        }

        await PostgresFixture.OkAsync(Session, setup.ToString());
        try
        {
            var database = await Session.InspectAsync(InspectionScope.All, Ct);
            var rare = database.Find(ObjectKind.Schema, "rare")!;
            var table = rare.Find(ObjectKind.Table, "t")!;
            if (ten)
            {
                table.Find(ObjectKind.Column, "a")!.Properties["identity"].ShouldBe("always");
                table.Find(ObjectKind.Column, "b")!.Properties["identity"].ShouldBe("by default");
            }
            else
            {
                table.Find(ObjectKind.Column, "a")!.Properties.ShouldNotContainKey("identity");
            }

            if (Major >= 18)
            {
                table.Find(ObjectKind.Column, "twice")!.Properties["generated"].ShouldBe("virtual");
            }

            table.Find(ObjectKind.CheckConstraint, "always_true")!.Key!.Columns.ShouldBeEmpty();
            table.Find(ObjectKind.ExclusionConstraint, "one_c")!.Key!.Columns.ShouldBe(["c"]);
            table.Find(ObjectKind.Trigger, "t_touch")!.Properties["enabled"].ShouldBe("false");
            table.ChildrenOf(ObjectKind.Policy).Select(p => p.Properties["command"]).Order().ShouldBe(policies ? ["ALL", "DELETE", "INSERT", "UPDATE"] : []);
            rare.Find(ObjectKind.ForeignTable, "remote").ShouldNotBeNull();
            database.Find(ObjectKind.ForeignDataWrapper, "rare_fdw")!.Owner.ShouldBe("dude");
            var server = database.Find(ObjectKind.ForeignServer, "rare_srv")!;
            (server.Properties["wrapper"], server.Properties["options"]).ShouldBe(("rare_fdw", "host=nowhere"));
            server.Find(ObjectKind.UserMapping, "dude").ShouldNotBeNull();
            if (events)
            {
                var ddl = database.Find(ObjectKind.EventTrigger, "rare_ddl")!;
                (ddl.Properties["event"], ddl.Properties["function"], ddl.Properties["enabled"]).ShouldBe(("ddl_command_start", "rare.on_ddl", "false"));
                database.Find(ObjectKind.EventTrigger, "rare_ddl_on")!.Properties["enabled"].ShouldBe("true");
            }

            rare.Find(ObjectKind.Table, "reset_opts")!.Properties.ShouldNotContainKey("options");

            // A schema list that matches nothing reads no objects.
            (await Session.InspectAsync(InspectionScope.Of("no_such_schema"), Ct)).ChildrenOf(ObjectKind.Schema).ShouldBeEmpty();

            if (ten)
            {
                // A login without the rights to read subscriptions (a server that revoked them) still reads the rest.
                await PostgresFixture.OkAsync(Session, "DROP ROLE IF EXISTS rare_low; CREATE ROLE rare_low LOGIN PASSWORD 'low-pass'; REVOKE SELECT ON pg_stat_subscription FROM PUBLIC");
                try
                {
                    await using var low = await pg.OpenAsync(pg.Settings with { User = "rare_low", Password = "low-pass" });
                    var seen = await low.InspectAsync(InspectionScope.All, Ct);
                    seen.Find(ObjectKind.Subscription, "rare_sub").ShouldBeNull();
                    seen.Find(ObjectKind.Publication, "rare_pub").ShouldNotBeNull();
                }
                finally
                {
                    await PostgresFixture.OkAsync(Session, "GRANT SELECT ON pg_stat_subscription TO PUBLIC; DROP ROLE rare_low");
                }

                database.Find(ObjectKind.Publication, "rare_pub")!.Properties["all_tables"].ShouldBe("false");
                database.Find(ObjectKind.Subscription, "rare_sub")!.Properties["enabled"].ShouldBe("false");
            }
        }
        finally
        {
            var cleanup = new StringBuilder();
            if (ten)
            {
                cleanup.Append("ALTER SUBSCRIPTION rare_sub SET (slot_name = NONE); DROP SUBSCRIPTION rare_sub; DROP PUBLICATION rare_pub; ");
            }

            if (events)
            {
                cleanup.Append("DROP EVENT TRIGGER rare_ddl_on; DROP EVENT TRIGGER rare_ddl; ");
            }

            cleanup.Append("DROP SCHEMA rare CASCADE; DROP SERVER rare_srv CASCADE; DROP FOREIGN DATA WRAPPER rare_fdw;");
            await PostgresFixture.OkAsync(Session, cleanup.ToString());
        }
    }

    [Fact]
    [Feature("EXPL-0030")]
    public async Task Older_servers_temporary_tables_and_tablespaces_with_a_location()
    {
        await using var session = await pg.OpenAsync();

        // Tables as servers before 10 (no partitions or identity), 9.3 (no materialized views) and 12 (no generated columns) read them.
        var real = session.Server;
        foreach (var version in new[] { new Version(9, 6), new Version(9, 2) })
        {
            session.Server = real with { Version = version };
            var customers = (await session.InspectObjectAsync(new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.Table, "customers")), Ct))!;
            customers.ChildrenOf(ObjectKind.Column).ShouldNotBeEmpty();
            customers.ChildrenOf(ObjectKind.Index).ShouldNotBeEmpty();
        }

        // Row-level security policies arrived in 9.5: before, a table has its rules only.
        session.Server = real with { Version = new Version(9, 4) };
        var oid = Convert.ToUInt32((await PostgresFixture.RowsAsync(session, "SELECT 'cat.customers'::regclass::oid"))[0][0], System.Globalization.CultureInfo.InvariantCulture);
        var table = new DbObject(ObjectKind.Table, "customers");
        await session.LoadPoliciesAndRulesAsync(new Dictionary<uint, DbObject> { [oid] = table }, Ct);
        table.ChildrenOf(ObjectKind.Policy).ShouldBeEmpty();
        session.Server = real;

        // A temporary table is read in the session's own temporary schema.
        await PostgresFixture.OkAsync(session, "CREATE TEMP TABLE covlib_scratch (id int)");
        var temp = (string)(await PostgresFixture.RowsAsync(session, "SELECT nspname::text FROM pg_namespace WHERE oid = pg_my_temp_schema()"))[0][0]!;
        var own = await session.InspectAsync(new InspectionScope { Schemas = [temp], IncludeSystem = true }, Ct);
        own.Find(ObjectKind.Schema, temp)!.Find(ObjectKind.Table, "covlib_scratch")!.Subtype.ShouldBe("temporary");

        // A tablespace of its own has its location (its folder is made through COPY TO PROGRAM, from 9.3); a database
        // known by its name only is created with the server's defaults.
        if (real.Version >= new Version(9, 3))
        {
            await PostgresFixture.OkAsync(session, "COPY (SELECT 1) TO PROGRAM 'mkdir -p /tmp/covlib_ts'");
            await PostgresFixture.OkAsync(session, "CREATE TABLESPACE covlib_ts LOCATION '/tmp/covlib_ts'");
            try
            {
                var database = await session.InspectAsync(new InspectionScope { Schemas = ["cat"] }, Ct);
                database.Children.Single(c => c.Kind == ObjectKind.Tablespace && c.Name == "covlib_ts").Properties["location"].ShouldBe("/tmp/covlib_ts");
                database.Children.Single(c => c.Kind == ObjectKind.Tablespace && c.Name == "pg_default").Properties.ShouldNotContainKey("location");
            }
            finally
            {
                await PostgresFixture.OkAsync(session, "DROP TABLESPACE covlib_ts");
            }
        }

        (await session.GetDefinitionAsync(new DbObject(ObjectKind.Database, "plain"), Ct)).ShouldBe("CREATE DATABASE plain;\n");
        var shop = (await session.ListDatabasesAsync(Ct)).Single(d => d.Name == "shop");
        (await session.GetDefinitionAsync(shop, Ct)).ShouldStartWith($"CREATE DATABASE shop OWNER {shop.Owner} ENCODING 'UTF8' LC_COLLATE '");

        // A session the server ended fails its next catalog query.
        await using var victim = await pg.OpenAsync();
        await PostgresFixture.OkAsync(session, $"SELECT pg_terminate_backend({victim.SessionId})");
        (await Should.ThrowAsync<Exception>(() => victim.InspectAsync(new InspectionScope(), Ct))).ShouldBeAssignableTo<Npgsql.NpgsqlException>();
    }

    [Fact]
    [Feature("EXPL-0030")]
    public async Task Refreshes_a_single_object()
    {
        await PostgresFixture.OkAsync(Session, "ALTER TABLE cat.customers ADD COLUMN vip boolean DEFAULT false");
        try
        {
            var stale = Schema.Find(ObjectKind.Table, "customers")!;
            var fresh = (await Session.InspectObjectAsync(stale, Ct))!;
            fresh.Find(ObjectKind.Column, "vip")!.Column!.Default.ShouldBe("false");
            fresh.Parent.ShouldBeNull();
            fresh.RefreshedAt.ShouldNotBeNull();
            Schema.Replace(fresh);
            Schema.Find(ObjectKind.Table, "customers")!.Find(ObjectKind.Column, "vip").ShouldNotBeNull();

            (await Session.InspectObjectAsync(Schema.Find(ObjectKind.Function, "order_total")!, Ct))!.Routine!.ReturnType.ShouldBe("numeric");
            (await Session.InspectObjectAsync(Schema.Find(ObjectKind.Type, "mood")!, Ct))!.Properties["labels"].ShouldBe("sad, ok, happy");
            (await Session.InspectObjectAsync(Schema, Ct)).ShouldBeNull();
            (await Session.InspectObjectAsync(new DbObject(ObjectKind.Table, "orphan"), Ct)).ShouldBeNull();
            var gone = new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.Table, "does_not_exist"));
            (await Session.InspectObjectAsync(gone, Ct)).ShouldBeNull();
        }
        finally
        {
            await PostgresFixture.OkAsync(Session, "ALTER TABLE cat.customers DROP COLUMN vip");
        }
    }

    [Fact]
    [Feature("EXPL-0063")]
    public async Task Produces_definitions_that_recreate_the_objects()
    {
        var orders = Schema.Find(ObjectKind.Table, "Orders")!;
        var table = (await Session.GetDefinitionAsync(orders, Ct))!;
        table.ShouldContain("CREATE TABLE cat.\"Orders\" (");
        table.ShouldContain("id bigint DEFAULT nextval('cat.\"Orders_id_seq\"'::regclass) NOT NULL");
        table.ShouldContain(Major >= 12 ? "total numeric GENERATED ALWAYS AS (((qty)::numeric * price)) STORED" : "total numeric,");
        table.ShouldContain("CONSTRAINT \"Orders_customer_id_fkey\" FOREIGN KEY (customer_id) REFERENCES cat.customers(id) ON DELETE CASCADE");
        table.ShouldContain("CREATE INDEX orders_recent_idx");
        table.ShouldNotContain("CREATE UNIQUE INDEX \"Orders_pkey\"");
        table.ShouldContain("CREATE TRIGGER orders_audit");
        table.ShouldContain("ALTER TABLE cat.\"Orders\" OWNER TO dude;");

        var customers = (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Table, "customers")!, Ct))!;
        customers.ShouldContain(Major >= 10 ? "id bigint GENERATED ALWAYS AS IDENTITY NOT NULL" : "id bigint DEFAULT nextval(");
        customers.ShouldContain("name text COLLATE \"C\"");
        customers.ShouldContain("COMMENT ON TABLE cat.customers IS 'People who buy';");
        customers.ShouldContain("COMMENT ON COLUMN cat.customers.email IS 'Login e-mail';");

        if (Major >= 10)
        {
            (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Table, "events")!, Ct))!.ShouldContain("PARTITION BY RANGE (at)");
            (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Table, "events_2026")!, Ct))!.ShouldContain("CREATE TABLE cat.events_2026 PARTITION OF cat.events");
        }

        var scratch = (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Table, "scratch")!, Ct))!;
        scratch.ShouldContain("CREATE UNLOGGED TABLE");
        scratch.ShouldContain("WITH (fillfactor=70)");
        (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.View, "big_orders")!, Ct))!.ShouldStartWith("CREATE OR REPLACE VIEW cat.big_orders AS");
        if (Schema.Find(ObjectKind.MaterializedView, "order_counts") is { } matview)
        {
            (await Session.GetDefinitionAsync(matview, Ct))!.ShouldStartWith("CREATE MATERIALIZED VIEW");
        }

        (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Function, "order_total")!, Ct))!.ShouldContain("STABLE");
        var sequence = (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Sequence, "ticket_seq")!, Ct))!;
        sequence.ShouldContain("INCREMENT BY 5");
        sequence.ShouldContain("START WITH 100");
        sequence.Contains(" AS bigint ", StringComparison.Ordinal).ShouldBe(Major >= 10, "CREATE SEQUENCE takes a type from PostgreSQL 10");

        (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Type, "mood")!, Ct))!.ShouldBe("CREATE TYPE cat.mood AS ENUM ('sad', 'ok', 'happy');\n");
        (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Domain, "positive")!, Ct))!.ShouldBe("CREATE DOMAIN cat.positive AS integer NOT NULL CHECK (VALUE > 0);\n");
        (await Session.GetDefinitionAsync(Schema.Find(ObjectKind.Type, "money_pair")!, Ct))!.ShouldStartWith("--");
        (await Session.GetDefinitionAsync(Schema, Ct))!.ShouldContain("CREATE SCHEMA cat AUTHORIZATION dude;");
        (await Session.GetDefinitionAsync(orders.ChildrenOf(ObjectKind.ForeignKey).Single(), Ct))!.ShouldStartWith("ALTER TABLE cat.\"Orders\" ADD CONSTRAINT");
        (await Session.GetDefinitionAsync(orders.Find(ObjectKind.Index, "orders_recent_idx")!, Ct))!.ShouldStartWith("CREATE INDEX orders_recent_idx");
        (await Session.GetDefinitionAsync(_catalog.Database.Find(ObjectKind.Role, "cat_reader")!, Ct))!.ShouldStartWith("CREATE ROLE cat_reader WITH NOLOGIN");
        (await Session.GetDefinitionAsync(_catalog.Database.Find(ObjectKind.Extension, "pgcrypto")!, Ct))!.ShouldStartWith("CREATE EXTENSION IF NOT EXISTS pgcrypto SCHEMA cat VERSION");
        (await Session.GetDefinitionAsync(_catalog.Database, Ct))!.ShouldStartWith("CREATE DATABASE shop");
        (await Session.GetDefinitionAsync(_catalog.Database.Find(ObjectKind.Language, "plpgsql")!, Ct)).ShouldBeNull();

        // Nodes the server did not describe: no id, no source, no parent, no options, or gone.
        (await Session.GetDefinitionAsync(new DbObject(ObjectKind.Function, "loose"), Ct)).ShouldBeNull("a function without an oid");
        (await Session.GetDefinitionAsync(new DbObject(ObjectKind.Trigger, "loose"), Ct)).ShouldBeNull("a trigger without a source");
        (await Session.GetDefinitionAsync(new DbObject(ObjectKind.CheckConstraint, "loose") { Source = "CHECK (true)" }, Ct)).ShouldBeNull("a constraint without a table");
        (await Session.GetDefinitionAsync(new DbObject(ObjectKind.Table, "t").Add(new DbObject(ObjectKind.CheckConstraint, "c")), Ct)).ShouldBeNull("a constraint without a source");
        var gone = new DbObject(ObjectKind.Schema, "cat").Add(new DbObject(ObjectKind.Sequence, "no_such_seq"));
        (await Session.GetDefinitionAsync(gone, Ct)).ShouldBeNull("a dropped sequence");
        var real = Session.Server;
        try
        {
            // Before 10 the sequence itself is read: a dropped one is no relation, and has no definition either.
            Session.Server = real with { Version = new Version(9, 6) };
            (await Session.GetDefinitionAsync(gone, Ct)).ShouldBeNull("a dropped sequence, read as before 10");
        }
        finally
        {
            Session.Server = real;
        }
        (await Session.GetDefinitionAsync(new DbObject(ObjectKind.Extension, "plpgsql"), Ct)).ShouldBe("CREATE EXTENSION IF NOT EXISTS plpgsql;\n");
        (await Session.GetDefinitionAsync(new DbObject(ObjectKind.Database, "other"), Ct)).ShouldBe("CREATE DATABASE other;\n");

        // The generated table DDL really recreates the table.
        await PostgresFixture.OkAsync(Session, "CREATE SCHEMA copy_check; " + table.Replace("cat.\"Orders\"", "copy_check.\"Orders\"", StringComparison.Ordinal).Replace("orders_recent_idx", "copy_recent_idx", StringComparison.Ordinal).Replace("orders_audit", "copy_audit", StringComparison.Ordinal) + "; DROP SCHEMA copy_check CASCADE");

        // A names-only node is loaded fully before scripting.
        var light = await Session.InspectAsync(new InspectionScope { Schemas = ["cat"], Level = IntrospectionLevel.NamesOnly }, Ct);
        (await Session.GetDefinitionAsync(light.Find(ObjectKind.Schema, "cat")!.Find(ObjectKind.Table, "customers")!, Ct))!.ShouldContain("email text NOT NULL");
        (await Session.GetDefinitionAsync(light.Find(ObjectKind.Schema, "cat")!.Find(ObjectKind.View, "big_orders")!, Ct))!.ShouldContain("total > 100");
    }

    [Fact]
    [Feature("EXEC-0059", "EXEC-0060", "MONI-0054")]
    public async Task Explains_and_analyzes_without_keeping_changes()
    {
        var plan = await Session.ExplainAsync("SELECT * FROM cat.\"Orders\" o JOIN cat.customers c ON c.id = o.customer_id", new ExplainOptions(), Ct);
        plan.Analyzed.ShouldBeFalse();
        plan.RawFormat.ShouldBe("json");
        plan.Root.Descendants().ShouldContain(n => n.Relation == "Orders");
        plan.Root.TotalCost.ShouldNotBeNull();
        plan.Root.ActualTotalMs.ShouldBeNull();

        var analyzed = await Session.ExplainAsync("DELETE FROM cat.\"Orders\" WHERE qty > 0;", new ExplainOptions { Analyze = true, Buffers = true, Verbose = true, Settings = true }, Ct);
        analyzed.Analyzed.ShouldBeTrue();
        analyzed.ExecutionMs.ShouldNotBeNull();
        (analyzed.PlanningMs is not null).ShouldBe(Session.Server.AtLeast(9, 4), "planning time is reported from 9.4");
        analyzed.Root.Operation.ShouldBe("ModifyTable");
        analyzed.Root.ActualTotalMs.ShouldNotBeNull();
        analyzed.Root.Loops.ShouldBe(1);
        analyzed.Root.Details.ShouldContainKey("Operation");
        (await PostgresFixture.RowsAsync(Session, "SELECT count(*) FROM cat.\"Orders\""))[0][0].ShouldBe(3L, "EXPLAIN ANALYZE was rolled back");

        // Inside an open transaction the analysis uses a savepoint and leaves the transaction usable.
        await PostgresFixture.OkAsync(Session, "BEGIN");
        await Session.ExplainAsync("UPDATE cat.\"Orders\" SET qty = 9", new ExplainOptions { Analyze = true }, Ct);
        Session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        (await PostgresFixture.RowsAsync(Session, "SELECT max(qty) FROM cat.\"Orders\""))[0][0].ShouldBe(5);
        await Session.RollbackAsync(Ct);

        // A statement that fails while analyzed is rolled back too, and the session stays usable.
        await Should.ThrowAsync<PostgresException>(() => Session.ExplainAsync("UPDATE cat.\"Orders\" SET qty = 1 / (qty - qty)", new ExplainOptions { Analyze = true }, Ct));
        Session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await PostgresFixture.RowsAsync(Session, "SELECT max(qty) FROM cat.\"Orders\""))[0][0].ShouldBe(5);
    }

    [Fact]
    public void Parses_plan_details_arrays_and_missing_fields()
    {
        var plan = PostgresSession.ParsePlan("""[{"Plan": {"Node Type": "Sort", "Sort Key": ["a", "b"], "Parallel Aware": false, "Plans": [{"Startup Cost": 1}]}}]""", false);
        plan.Root.Details["Sort Key"].ShouldBe("a, b");
        plan.Root.Details["Parallel Aware"].ShouldBe("false");
        plan.Root.Children.Single().Operation.ShouldBe("?");
        plan.PlanningMs.ShouldBeNull();
        PostgresSession.ParsePlan("""[{"Plan": {"Node Type": "Result"}, "Total Runtime": 1.5}]""", true).ExecutionMs.ShouldBe(1.5);
        plan.Root.Loops.ShouldBeNull();
    }

    [Fact]
    [Feature("MONI-0060")]
    public async Task Monitors_sessions_locks_and_counters()
    {
        await using var other = await pg.OpenAsync();
        await PostgresFixture.OkAsync(other, "BEGIN; LOCK TABLE cat.scratch IN ACCESS EXCLUSIVE MODE");
        var sessions = await Session.ListSessionsAsync(Ct);
        sessions.ShouldContain(s => s.IsCurrent && s.Id == Session.SessionId && s.Application == "DUDE");
        var holder = sessions.Single(s => s.Id == other.SessionId);
        holder.State.ShouldBe("idle in transaction");
        holder.TransactionStart.ShouldNotBeNull();
        holder.Database.ShouldBe("shop");

        var locks = await Session.ListLocksAsync(Ct);
        locks.ShouldContain(l => l.SessionId == other.SessionId && l.Relation == "cat.scratch" && l.Mode == "AccessExclusiveLock" && l.Granted);

        var metrics = await Session.ReadMetricsAsync(Ct);
        metrics.Single(m => m.Name == "Idle in transaction").Value.ShouldBeGreaterThanOrEqualTo(1);
        metrics.Single(m => m.Name == "Cache hit ratio").Unit.ShouldBe("%");
        metrics.Single(m => m.Name == "Database size").Value.ShouldBeGreaterThan(0);
        metrics.Select(m => m.Group).Distinct().Count().ShouldBeGreaterThan(4);

        (await Session.TerminateAsync(other.SessionId, Ct)).ShouldBeTrue();
        (await other.PingAsync(Ct)).ShouldBeFalse();
        (await Session.CancelQueryAsync("999999", Ct)).ShouldBeFalse();
    }
}
