using Dude.Sdk.Metadata;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Introspection of every object kind the driver reads, on a schema built for it in its own database (ledger tables cannot be dropped).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class InspectorTests(SqlServerFixture server)
{
    private static readonly SemaphoreSlim Once = new(1, 1);
    private static bool _created;

    /// <summary>The database the test schema lives in.</summary>
    internal const string Database = "inventory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The test schema "inv": every kind of object, version-gated where the kind is newer than SQL Server 2017.</summary>
    internal static string[] Script(int major) =>
    [
        "IF NOT EXISTS (SELECT 1 FROM sys.filegroups WHERE type = 'FX') ALTER DATABASE inventory ADD FILEGROUP inv_mem CONTAINS MEMORY_OPTIMIZED_DATA",
        "IF NOT EXISTS (SELECT 1 FROM sys.database_files WHERE name = 'inv_mem') ALTER DATABASE inventory ADD FILE (NAME = 'inv_mem', FILENAME = '/var/opt/mssql/data/inventory_inv_mem') TO FILEGROUP inv_mem",
        "IF NOT EXISTS (SELECT 1 FROM sys.filegroups WHERE name = 'inv_fg') ALTER DATABASE inventory ADD FILEGROUP inv_fg",
        "IF NOT EXISTS (SELECT 1 FROM sys.database_files WHERE name = 'inv_fg') ALTER DATABASE inventory ADD FILE (NAME = 'inv_fg', FILENAME = '/var/opt/mssql/data/inventory_inv_fg.ndf') TO FILEGROUP inv_fg",
        "CREATE SCHEMA inv",
        "CREATE TYPE inv.code FROM nvarchar(10) NOT NULL",
        "CREATE TYPE inv.lines AS TABLE (id int NOT NULL PRIMARY KEY, qty decimal(9, 2) NULL DEFAULT 1)",
        "CREATE SEQUENCE inv.numbers AS bigint START WITH 100 INCREMENT BY 5 MINVALUE 1 MAXVALUE 100000 CYCLE CACHE 20",
        "CREATE SEQUENCE inv.plain AS int NO CACHE",
        "CREATE PARTITION FUNCTION inv_pf (int) AS RANGE RIGHT FOR VALUES (100, 200)",
        "CREATE PARTITION SCHEME inv_ps AS PARTITION inv_pf TO ([PRIMARY], inv_fg, [PRIMARY])",
        "CREATE PARTITION FUNCTION inv_pfd (date) AS RANGE LEFT FOR VALUES ('2024-01-01')",
        """
        CREATE TABLE inv.customers (
            id int IDENTITY(10, 2) NOT NULL CONSTRAINT pk_customers PRIMARY KEY,
            code inv.code,
            name nvarchar(100) COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT df_customers_name DEFAULT (N'anonymous'),
            email varchar(max) NULL,
            balance decimal(12, 2) NOT NULL DEFAULT 0,
            ratio float(24) NULL,
            joined datetime2(3) NULL,
            doubled AS (balance * 2) PERSISTED,
            label AS (UPPER(name)),
            guid uniqueidentifier ROWGUIDCOL NOT NULL DEFAULT NEWID(),
            notes nvarchar(200) SPARSE NULL,
            secret varchar(20) MASKED WITH (FUNCTION = 'default()') NULL,
            CONSTRAINT uq_customers_code UNIQUE NONCLUSTERED (code DESC),
            CONSTRAINT ck_customers_balance CHECK (balance >= 0)
        )
        """,
        "EXEC sys.sp_addextendedproperty N'MS_Description', N'People who buy', N'SCHEMA', N'inv', N'TABLE', N'customers'",
        "EXEC sys.sp_addextendedproperty N'MS_Description', N'Shown name', N'SCHEMA', N'inv', N'TABLE', N'customers', N'COLUMN', N'name'",
        "CREATE NONCLUSTERED INDEX ix_customers_joined ON inv.customers (joined DESC, name) INCLUDE (email) WHERE joined IS NOT NULL WITH (FILLFACTOR = 80)",
        """
        CREATE TABLE inv.orders (
            id int NOT NULL PRIMARY KEY CLUSTERED,
            customer int NULL CONSTRAINT fk_orders_customer REFERENCES inv.customers (id) ON DELETE SET NULL ON UPDATE CASCADE,
            total money NULL CHECK (total > 0),
            placed date NOT NULL
        )
        """,
        "ALTER TABLE inv.orders NOCHECK CONSTRAINT fk_orders_customer",
        "CREATE NONCLUSTERED COLUMNSTORE INDEX ncci_orders ON inv.orders (placed, total)",
        "CREATE TABLE inv.facts (k int NOT NULL, v int NULL, INDEX cci_facts CLUSTERED COLUMNSTORE)",
        "CREATE TABLE inv.heap (a int NULL, b varbinary(16) NULL) ON inv_fg",
        "CREATE TABLE inv.parts (id int NOT NULL, part int NOT NULL, CONSTRAINT pk_parts PRIMARY KEY (id, part)) ON inv_ps (part)",
        """
        CREATE TABLE inv.prices (
            id int NOT NULL PRIMARY KEY,
            price money NOT NULL,
            valid_from datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,
            valid_to datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL,
            PERIOD FOR SYSTEM_TIME (valid_from, valid_to)
        ) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = inv.prices_history))
        """,
        "CREATE TABLE inv.people (id int PRIMARY KEY, name nvarchar(50)) AS NODE",
        "CREATE TABLE inv.knows (since date NULL) AS EDGE",
        """
        CREATE TABLE inv.sessions (
            id int NOT NULL PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 1024),
            who nvarchar(50) NOT NULL,
            INDEX ix_sessions_who NONCLUSTERED (who)
        ) WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY)
        """,
        .. major >= 16
            ? (string[])["CREATE TABLE inv.audit (id int NOT NULL, what nvarchar(50) NULL) WITH (LEDGER = ON (APPEND_ONLY = ON))"]
            : [],
        "CREATE VIEW inv.rich WITH SCHEMABINDING AS SELECT c.id, c.name, c.balance FROM inv.customers c WHERE c.balance > 100 WITH CHECK OPTION",
        """
        CREATE PROCEDURE inv.add_order @customer int, @total money = 10, @id int OUTPUT, @lines inv.lines READONLY
        AS
        BEGIN
            SET NOCOUNT ON;
            SELECT @id = NEXT VALUE FOR inv.numbers;
        END
        """,
        "CREATE FUNCTION inv.twice (@v int) RETURNS int WITH SCHEMABINDING AS BEGIN RETURN @v * 2 END",
        "CREATE FUNCTION inv.now_ish () RETURNS datetime2 AS BEGIN RETURN SYSDATETIME() END",
        "CREATE FUNCTION inv.orders_of (@customer int) RETURNS TABLE AS RETURN SELECT id, total FROM inv.orders WHERE customer = @customer",
        "CREATE FUNCTION inv.numbers_to (@n int) RETURNS @t TABLE (n int) AS BEGIN INSERT @t VALUES (@n); RETURN END",
        "CREATE TRIGGER inv.orders_check ON inv.orders AFTER INSERT, UPDATE AS SET NOCOUNT ON",
        "CREATE TRIGGER inv.rich_insert ON inv.customers INSTEAD OF DELETE AS SET NOCOUNT ON",
        "DISABLE TRIGGER inv.rich_insert ON inv.customers",
        "CREATE TRIGGER inv_ddl ON DATABASE FOR CREATE_TABLE, DROP_TABLE AS SET NOCOUNT ON",
        "CREATE SYNONYM inv.buyers FOR inv.customers",
        "CREATE ROLE inv_readers",
        "CREATE USER inv_user WITHOUT LOGIN WITH DEFAULT_SCHEMA = inv",
        "ALTER ROLE inv_readers ADD MEMBER inv_user",
        "IF SUSER_ID('inv_login') IS NULL CREATE LOGIN inv_login WITH PASSWORD = 'Dude-login-2026', CHECK_POLICY = OFF",
        "CREATE USER inv_login_user FOR LOGIN inv_login",
        "CREATE FULLTEXT CATALOG inv_ftc WITH ACCENT_SENSITIVITY = ON AS DEFAULT",
        "CREATE MASTER KEY ENCRYPTION BY PASSWORD = 'Dude-key-2026!'",
        "CREATE CERTIFICATE inv_cert WITH SUBJECT = 'inventory signing', EXPIRY_DATE = '2040-01-01'",
        "CREATE SYMMETRIC KEY inv_sym WITH ALGORITHM = AES_256 ENCRYPTION BY CERTIFICATE inv_cert",
        "CREATE ASYMMETRIC KEY inv_asym WITH ALGORITHM = RSA_2048",
    ];

    private Task EnsureSchemaAsync() => EnsureSchemaAsync(server);

    /// <summary>Builds the test schema once per test run (the definition tests copy it).</summary>
    internal static async Task EnsureSchemaAsync(SqlServerFixture server)
    {
        await Once.WaitAsync(Ct);
        try
        {
            if (_created)
            {
                return;
            }

            await server.AdminAsync(
                $"IF DB_ID('{Database}') IS NOT NULL BEGIN ALTER DATABASE {Database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Database}; END; CREATE DATABASE {Database}");
            foreach (var statement in Script(Major == 0 ? 16 : Major))
            {
                await server.AdminAsync(statement, Database);
            }

            _created = true;
        }
        finally
        {
            Once.Release();
        }
    }

    [Fact]
    public async Task Disabled_checks_old_module_options_cached_sequences_read_only_storage_and_a_login_that_sees_little()
    {
        const string Extra = "inv_extra";
        await server.AdminAsync($"IF DB_ID('{Extra}') IS NOT NULL BEGIN ALTER DATABASE {Extra} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Extra}; END; CREATE DATABASE {Extra}");
        try
        {
            await server.AdminAsync($"ALTER DATABASE {Extra} ADD FILEGROUP ro_fg");
            await server.AdminAsync($"ALTER DATABASE {Extra} ADD FILE (NAME = 'inv_extra_ro', FILENAME = '/var/opt/mssql/data/inv_extra_ro.ndf') TO FILEGROUP ro_fg");
            await server.AdminAsync($"ALTER DATABASE {Extra} MODIFY FILEGROUP ro_fg READ_ONLY");
            foreach (var statement in new[]
            {
                "CREATE SCHEMA x",
                "CREATE TABLE x.t (id int PRIMARY KEY, v int CONSTRAINT ck_v CHECK (v > 0))",
                "ALTER TABLE x.t NOCHECK CONSTRAINT ck_v",
                "CREATE VIEW x.iv WITH SCHEMABINDING AS SELECT id, v FROM x.t",
                "CREATE UNIQUE CLUSTERED INDEX ix_iv ON x.iv (id)",
                "SET ANSI_NULLS OFF; SET QUOTED_IDENTIFIER OFF; EXEC (N'CREATE PROCEDURE x.old_style AS SELECT 1')",
                "CREATE FUNCTION x.nn (@v int) RETURNS int WITH RETURNS NULL ON NULL INPUT AS BEGIN RETURN @v END",
                "CREATE SEQUENCE x.cached AS int CACHE",
                "CREATE FULLTEXT CATALOG plain_ftc WITH ACCENT_SENSITIVITY = OFF",
                "IF SUSER_ID('covlib_low') IS NULL CREATE LOGIN covlib_low WITH PASSWORD = 'Dude-low-2026', CHECK_POLICY = OFF",
                "CREATE USER covlib_low FOR LOGIN covlib_low",
                "DENY SELECT ON sys.filegroups TO covlib_low",
            })
            {
                await server.AdminAsync(statement, Extra);
            }

            await server.AdminAsync("CREATE USER covlib_low FOR LOGIN covlib_low; DENY SELECT ON sys.dm_os_host_info TO covlib_low");
            DbObject database;
            await using (var session = await server.OpenAsync(server.Settings with { Database = Extra }))
            {
                database = await session.InspectAsync(new InspectionScope { Schemas = ["x"], Level = IntrospectionLevel.Full }, Ct);

                // An object asked for as another kind than it is is not found.
                (await session.InspectObjectAsync(new DbObject(ObjectKind.Schema, "x").Add(new DbObject(ObjectKind.View, "t")), Ct)).ShouldBeNull();
            }

            var x = database.ChildrenOf(ObjectKind.Schema).Single();
            var check = x.Find(ObjectKind.Table, "t")!.ChildrenOf(ObjectKind.CheckConstraint).Single();
            (check.Properties["disabled"], check.Properties["not_trusted"]).ShouldBe(("true", "true"));
            x.Find(ObjectKind.View, "iv")!.Properties.ShouldNotContainKey("rows");
            var old = x.Find(ObjectKind.Procedure, "old_style")!;
            (old.Properties["ansi_nulls"], old.Properties["quoted_identifier"]).ShouldBe(("false", "false"));
            x.Find(ObjectKind.Function, "nn")!.Properties["returns_null_on_null_input"].ShouldBe("true");
            x.Find(ObjectKind.Sequence, "cached")!.Properties["cache"].ShouldBe("default");
            database.Children.Single(c => c.Kind == ObjectKind.Tablespace && c.Name == "ro_fg").Properties["read_only"].ShouldBe("true");
            var catalog = database.Children.Single(c => c.Subtype == "fulltext-catalog");
            catalog.Name.ShouldBe("plain_ftc");
            catalog.Properties.ShouldNotContainKey("default");
            catalog.Properties.ShouldNotContainKey("accent_sensitive");

            // A login that may only connect: what it may not read is left out, and the rest is listed.
            await using (var low = await server.OpenAsync(server.Settings with { Database = Extra, User = "covlib_low", Password = "Dude-low-2026" }))
            {
                var seen = await low.InspectAsync(new InspectionScope { Schemas = ["x"], Level = IntrospectionLevel.Full }, Ct);
                seen.Name.ShouldBe(Extra);
                seen.ChildrenOf(ObjectKind.Schema).SelectMany(s => s.Children).ShouldBeEmpty();
                low.Server.Settings.ShouldNotContainKey("host_platform", "the host is a probe step the login may not read");
                seen.Children.ShouldNotContain(c => c.Kind == ObjectKind.Tablespace, "filegroups are a catalog the login may not read");
            }
        }
        finally
        {
            await server.AdminAsync($"ALTER DATABASE {Extra} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Extra}");
            await server.AdminAsync("IF USER_ID('covlib_low') IS NOT NULL DROP USER covlib_low");
            await server.AdminAsync("IF SUSER_ID('covlib_low') IS NOT NULL DROP LOGIN covlib_low");
        }
    }

    private async Task<SqlServerSession> OpenAsync()
    {
        await EnsureSchemaAsync();
        return await server.OpenAsync(server.Settings with { Database = Database });
    }

    private async Task<DbObject> InspectAsync(IntrospectionLevel level = IntrospectionLevel.Full)
    {
        await using var session = await OpenAsync();
        return await session.InspectAsync(new InspectionScope { Schemas = ["inv"], Level = level }, Ct);
    }

    [Fact]
    public async Task Lists_databases_with_their_options()
    {
        await using var session = await server.OpenAsync();
        var databases = await session.ListDatabasesAsync(Ct);
        var master = databases.Single(d => d.Name == "master");
        master.IsSystem.ShouldBeTrue();
        master.Owner.ShouldBe("sa");
        master.Properties["state"].ShouldBe("ONLINE");
        master.Properties.ShouldContainKey("compatibility_level");
        master.Properties.ShouldContainKey("recovery_model");
        master.Properties["containment"].ShouldBe("NONE");
        var shop = databases.Single(d => d.Name == "shop");
        shop.IsSystem.ShouldBeFalse();
        shop.Id.ShouldNotBeNull();
    }

    [Fact]
    public async Task Reads_schemas_and_hides_the_system_ones_unless_asked()
    {
        await using var session = await OpenAsync();
        var database = await session.InspectAsync(new InspectionScope { Level = IntrospectionLevel.NamesOnly }, Ct);
        database.Name.ShouldBe(Database);
        database.Properties["collation"].ShouldNotBeNullOrEmpty();
        var names = database.ChildrenOf(ObjectKind.Schema).Select(s => s.Name).ToList();
        names.ShouldContain("dbo");
        names.ShouldContain("inv");
        names.ShouldNotContain("sys");
        names.ShouldNotContain("db_owner");
        database.ChildrenOf(ObjectKind.Schema).Single(s => s.Name == "inv").Owner.ShouldBe("dbo");
        var all = await session.InspectAsync(new InspectionScope { IncludeSystem = true, Level = IntrospectionLevel.NamesOnly }, Ct);
        all.ChildrenOf(ObjectKind.Schema).Single(s => s.Name == "sys").IsSystem.ShouldBeTrue();
        all.ChildrenOf(ObjectKind.Schema).Single(s => s.Name == "db_owner").IsSystem.ShouldBeTrue();
    }

    [Fact]
    public async Task Reads_every_kind_of_object_of_a_schema()
    {
        var inv = (await InspectAsync()).ChildrenOf(ObjectKind.Schema).Single();
        DbObject Child(ObjectKind kind, string name) => inv.Children.Single(c => c.Kind == kind && c.Name == name);
        Child(ObjectKind.Table, "customers").Subtype.ShouldBeNull();
        Child(ObjectKind.Table, "prices").Subtype.ShouldBe("temporal");
        Child(ObjectKind.Table, "prices").Properties["history_table"].ShouldBe("inv.prices_history");
        Child(ObjectKind.Table, "prices_history").Subtype.ShouldBe("history");
        Child(ObjectKind.Table, "people").Subtype.ShouldBe("graph-node");
        Child(ObjectKind.Table, "knows").Subtype.ShouldBe("graph-edge");
        Child(ObjectKind.Table, "sessions").Subtype.ShouldBe("memory-optimized");
        Child(ObjectKind.Table, "sessions").Properties["durability"].ShouldBe("SCHEMA_ONLY");
        Child(ObjectKind.Table, "parts").Subtype.ShouldBe("partitioned");
        Child(ObjectKind.Table, "parts").Properties["partition_scheme"].ShouldBe("inv_ps");
        Child(ObjectKind.Table, "parts").Properties["partition_column"].ShouldBe("part");
        Child(ObjectKind.Table, "parts").Properties["partitions"].ShouldBe("3");
        Child(ObjectKind.Table, "heap").Properties["filegroup"].ShouldBe("inv_fg");
        if (Major is 0 or >= 16)
        {
            Child(ObjectKind.Table, "audit").Subtype.ShouldBe("ledger");
            Child(ObjectKind.Table, "audit").Properties["ledger_type"].ShouldBe("APPEND_ONLY_LEDGER_TABLE");
            inv.Children.ShouldContain(c => c.Kind == ObjectKind.View && c.Name.StartsWith("audit_Ledger", StringComparison.Ordinal));
        }

        Child(ObjectKind.View, "rich").Properties["check_option"].ShouldBe("true");
        Child(ObjectKind.View, "rich").Properties["schema_bound"].ShouldBe("true");
        Child(ObjectKind.View, "rich").Source!.ShouldContain("WITH SCHEMABINDING");
        Child(ObjectKind.View, "rich").ChildrenOf(ObjectKind.Column).Select(c => c.Name).ShouldBe(["id", "name", "balance"]);
        var procedure = Child(ObjectKind.Procedure, "add_order");
        // sys.parameters keeps no defaults of T-SQL parameters (only of CLR ones).
        procedure.Routine!.Arguments.ShouldBe("@customer int, @total money, @id int OUTPUT, @lines inv.lines READONLY");
        procedure.Routine.ReturnType.ShouldBeNull();
        procedure.Routine.Language.ShouldBe("SQL");
        procedure.Source!.ShouldContain("NEXT VALUE FOR");
        var twice = Child(ObjectKind.Function, "twice");
        twice.Subtype.ShouldBe("scalar");
        twice.Routine!.ReturnType.ShouldBe("int");
        twice.Routine.Volatility.ShouldBe("deterministic");
        Child(ObjectKind.Function, "now_ish").Routine!.Volatility.ShouldBe("nondeterministic");
        Child(ObjectKind.Function, "orders_of").Subtype.ShouldBe("inline-table");
        Child(ObjectKind.Function, "orders_of").Routine!.ReturnsSet.ShouldBeTrue();
        Child(ObjectKind.Function, "numbers_to").Subtype.ShouldBe("table");
        Child(ObjectKind.Function, "numbers_to").Routine!.ReturnType.ShouldBe("TABLE");
        Child(ObjectKind.Synonym, "buyers").Properties["target"].ShouldBe("[inv].[customers]");
        var numbers = Child(ObjectKind.Sequence, "numbers");
        numbers.Properties["data_type"].ShouldBe("bigint");
        numbers.Properties["start"].ShouldBe("100");
        numbers.Properties["increment"].ShouldBe("5");
        numbers.Properties["cycle"].ShouldBe("true");
        numbers.Properties["cache"].ShouldBe("20");
        Child(ObjectKind.Sequence, "plain").Properties["cache"].ShouldBe("none");
        Child(ObjectKind.Type, "code").Subtype.ShouldBe("alias");
        Child(ObjectKind.Type, "code").Properties["base_type"].ShouldBe("nvarchar(10)");
        Child(ObjectKind.Type, "code").Properties["nullable"].ShouldBe("false");
        Child(ObjectKind.Type, "lines").Subtype.ShouldBe("table");
    }

    [Fact]
    public async Task Reads_columns_keys_indexes_checks_foreign_keys_and_triggers()
    {
        var inv = (await InspectAsync()).ChildrenOf(ObjectKind.Schema).Single();
        var customers = inv.Find(ObjectKind.Table, "customers")!;
        customers.Comment.ShouldBe("People who buy");
        customers.RowEstimate.ShouldBeNull();
        customers.Properties["rows"].ShouldBe("0");
        var columns = customers.ChildrenOf(ObjectKind.Column).ToDictionary(c => c.Name);
        columns["id"].Column!.IsIdentity.ShouldBeTrue();
        columns["id"].Properties["identity_seed"].ShouldBe("10");
        columns["id"].Properties["identity_increment"].ShouldBe("2");
        columns["code"].Column!.DataType.ShouldBe("inv.code");
        columns["name"].Column!.DataType.ShouldBe("nvarchar(100)");
        columns["name"].Column!.Collation.ShouldBe("Latin1_General_BIN2");
        columns["name"].Column!.Default.ShouldBe("(N'anonymous')");
        columns["name"].Properties["default_name"].ShouldBe("df_customers_name");
        columns["name"].Comment.ShouldBe("Shown name");
        columns["email"].Column!.DataType.ShouldBe("varchar(max)");
        columns["email"].Column!.Nullable.ShouldBeTrue();
        columns["balance"].Column!.DataType.ShouldBe("decimal(12, 2)");
        columns["ratio"].Column!.DataType.ShouldBe("real", "float(24) is stored as real");
        columns["joined"].Column!.DataType.ShouldBe("datetime2(3)");
        columns["doubled"].Column!.GeneratedExpression.ShouldBe("([balance]*(2))");
        columns["doubled"].Properties["persisted"].ShouldBe("true");
        columns["label"].Properties.ShouldNotContainKey("persisted");
        columns["guid"].Properties["rowguidcol"].ShouldBe("true");
        columns["notes"].Properties["sparse"].ShouldBe("true");
        columns["secret"].Properties["masked"].ShouldBe("true");
        columns["id"].Column!.Position.ShouldBe(1);

        var key = customers.ChildrenOf(ObjectKind.PrimaryKey).Single();
        key.Name.ShouldBe("pk_customers");
        key.Key!.Columns.ShouldBe(["id"]);
        key.Source.ShouldBe("PRIMARY KEY CLUSTERED (id)");
        var unique = customers.ChildrenOf(ObjectKind.UniqueKey).Single();
        unique.Source.ShouldBe("UNIQUE NONCLUSTERED (code DESC)");
        customers.ChildrenOf(ObjectKind.CheckConstraint).Single().Key!.Expression.ShouldBe("([balance]>=(0))");
        var joined = customers.ChildrenOf(ObjectKind.Index).Single(i => i.Name == "ix_customers_joined");
        joined.Index!.Columns.ShouldBe(["joined", "name"]);
        joined.Index.Method.ShouldBe("nonclustered");
        joined.Index.Predicate.ShouldBe("([joined] IS NOT NULL)");
        joined.Properties["include"].ShouldBe("email");
        joined.Properties["fill_factor"].ShouldBe("80");
        joined.Source.ShouldBe("CREATE NONCLUSTERED INDEX ix_customers_joined ON inv.customers (joined DESC, name) INCLUDE (email) WHERE ([joined] IS NOT NULL)");
        customers.ChildrenOf(ObjectKind.Index).Single(i => i.Name == "pk_customers").Index!.IsPrimary.ShouldBeTrue();
        var trigger = customers.ChildrenOf(ObjectKind.Trigger).Single();
        trigger.Properties["timing"].ShouldBe("INSTEAD OF");
        trigger.Properties["event"].ShouldBe("DELETE");
        trigger.Properties["disabled"].ShouldBe("true");

        var orders = inv.Find(ObjectKind.Table, "orders")!;
        var foreignKey = orders.ChildrenOf(ObjectKind.ForeignKey).Single();
        foreignKey.Key!.ReferencedSchema.ShouldBe("inv");
        foreignKey.Key.ReferencedTable.ShouldBe("customers");
        foreignKey.Key.ReferencedColumns.ShouldBe(["id"]);
        foreignKey.Key.OnDelete.ShouldBe("SET NULL");
        foreignKey.Key.OnUpdate.ShouldBe("CASCADE");
        foreignKey.Properties["disabled"].ShouldBe("true");
        foreignKey.Properties["not_trusted"].ShouldBe("true");
        orders.ChildrenOf(ObjectKind.Index).Single(i => i.Name == "ncci_orders").Index!.Method.ShouldBe("nonclustered columnstore");
        orders.ChildrenOf(ObjectKind.Index).Single(i => i.Name == "ncci_orders").Index!.Columns.ShouldBe(["placed", "total"]);
        orders.ChildrenOf(ObjectKind.Trigger).Single().Properties["event"].ShouldBe("INSERT, UPDATE");
        orders.ChildrenOf(ObjectKind.Trigger).Single().Source!.ShouldContain("AFTER INSERT, UPDATE");
        inv.Find(ObjectKind.Table, "facts")!.ChildrenOf(ObjectKind.Index).Single().Index!.Method.ShouldBe("clustered columnstore");
        var sessions = inv.Find(ObjectKind.Table, "sessions")!;
        sessions.ChildrenOf(ObjectKind.Index).Select(i => i.Index!.Method).Order().ShouldBe(["nonclustered", "nonclustered hash"]);
        var prices = inv.Find(ObjectKind.Table, "prices")!.ChildrenOf(ObjectKind.Column).ToDictionary(c => c.Name);
        prices["valid_from"].Properties["generated_always"].ShouldBe("AS_ROW_START");
        prices["valid_from"].Properties["hidden"].ShouldBe("true");
    }

    [Fact]
    public async Task Reads_database_level_objects()
    {
        var database = await InspectAsync();
        var readers = database.Children.Single(c => c.Kind == ObjectKind.Role && c.Name == "inv_readers");
        readers.Subtype.ShouldBe("role");
        readers.IsSystem.ShouldBeFalse();
        database.Children.Single(c => c.Kind == ObjectKind.Role && c.Name == "db_owner").IsSystem.ShouldBeTrue();
        var user = database.Children.Single(c => c.Kind == ObjectKind.Role && c.Name == "inv_user");
        user.Subtype.ShouldBe("user");
        user.Properties["default_schema"].ShouldBe("inv");
        database.Children.Single(c => c.Kind == ObjectKind.Role && c.Name == "inv_login_user").Properties["login"].ShouldBe("inv_login");
        var ddl = database.Children.Single(c => c.Kind == ObjectKind.EventTrigger && c.Name == "inv_ddl");
        ddl.Subtype.ShouldBe("database");
        ddl.Properties["event"].ShouldBe("CREATE_TABLE, DROP_TABLE");
        ddl.Source!.ShouldContain("ON DATABASE");
        var function = database.Children.Single(c => c.Subtype == "partition-function" && c.Name == "inv_pf");
        function.Properties["data_type"].ShouldBe("int");
        function.Properties["range"].ShouldBe("RIGHT");
        function.Properties["partitions"].ShouldBe("3");
        function.Properties["boundaries"].ShouldBe("100, 200");
        database.Children.Single(c => c.Name == "inv_pfd").Properties["range"].ShouldBe("LEFT");
        var scheme = database.Children.Single(c => c.Subtype == "partition-scheme" && c.Name == "inv_ps");
        scheme.Properties["function"].ShouldBe("inv_pf");
        scheme.Properties["filegroups"].ShouldBe("PRIMARY, inv_fg, PRIMARY");
        database.Children.Single(c => c.Kind == ObjectKind.Tablespace && c.Name == "PRIMARY").Properties["default"].ShouldBe("true");
        database.Children.Single(c => c.Kind == ObjectKind.Tablespace && c.Name == "inv_mem").Subtype.ShouldBe("memory optimized data filegroup");
        database.Children.Single(c => c.Subtype == "assembly" && c.Name == "Microsoft.SqlServer.Types").IsSystem.ShouldBeTrue();
        var catalog = database.Children.Single(c => c.Subtype == "fulltext-catalog" && c.Name == "inv_ftc");
        catalog.Properties["default"].ShouldBe("true");
        catalog.Properties["accent_sensitive"].ShouldBe("true");
        var certificate = database.Children.Single(c => c.Subtype == "certificate" && c.Name == "inv_cert");
        certificate.Properties["subject"].ShouldBe("inventory signing");
        certificate.Properties["expiry"].ShouldStartWith("2040-01-01");
        certificate.Properties["private_key"].ShouldBe("ENCRYPTED_BY_MASTER_KEY");
        database.Children.Single(c => c.Subtype == "symmetric-key" && c.Name == "inv_sym").Properties["algorithm"].ShouldBe("AES_256");
        database.Children.Single(c => c.Subtype == "symmetric-key" && c.Name == "inv_sym").Properties["encrypted_by"].ShouldBe("CERTIFICATE [inv_cert]");
        database.Children.Single(c => c.Subtype == "symmetric-key" && c.Name == "##MS_DatabaseMasterKey##").IsSystem.ShouldBeTrue();
        database.Children.Single(c => c.Subtype == "asymmetric-key" && c.Name == "inv_asym").Properties["algorithm"].ShouldBe("RSA_2048");

        // Server-level DDL triggers and linked servers are listed with the database.
        await server.AdminAsync("CREATE TRIGGER inv_srv ON ALL SERVER FOR CREATE_LOGIN AS PRINT 'login'");
        // SQL Server 2017 on Linux allows only its own SQL Server provider for linked servers; 2019 and later take MSOLEDBSQL.
        var provider = Major is 0 or >= 15 ? "MSOLEDBSQL" : "SQLNCLI11";
        await server.AdminAsync($"EXEC sp_addlinkedserver @server = N'inv_link', @srvproduct = N'', @provider = N'{provider}', @datasrc = N'nowhere', @catalog = N'shop'");
        try
        {
            var again = await InspectAsync();
            var serverTrigger = again.Children.Single(c => c.Kind == ObjectKind.EventTrigger && c.Name == "inv_srv");
            (serverTrigger.Subtype, serverTrigger.Properties["event"]).ShouldBe(("server", "CREATE_LOGIN"));
            await using (var session = await OpenAsync())
            {
                (await session.GetDefinitionAsync(serverTrigger, Ct)).ShouldBe("CREATE TRIGGER inv_srv ON ALL SERVER FOR CREATE_LOGIN AS PRINT 'login'\n");
                (await session.GetDefinitionAsync(new DbObject(ObjectKind.EventTrigger, "no_such_trigger") { Subtype = "server" }, Ct)).ShouldBeNull();
            }

            var linked = again.Children.Single(c => c.Subtype == "linked-server" && c.Name == "inv_link");
            (linked.Properties["data_source"], linked.Properties["catalog"]).ShouldBe(("nowhere", "shop"));
        }
        finally
        {
            await server.AdminAsync("DROP TRIGGER inv_srv ON ALL SERVER");
            await server.AdminAsync("EXEC sp_dropserver N'inv_link'");
        }
    }

    [Fact]
    public async Task Names_only_skips_details_and_sources()
    {
        var inv = (await InspectAsync(IntrospectionLevel.NamesOnly)).ChildrenOf(ObjectKind.Schema).Single();
        inv.Find(ObjectKind.Table, "customers")!.Children.ShouldBeEmpty();
        inv.Find(ObjectKind.Procedure, "add_order")!.Routine.ShouldBeNull();
        inv.Find(ObjectKind.Procedure, "add_order")!.Source.ShouldBeNull();
        var noSources = (await InspectAsync(IntrospectionLevel.NoSources)).ChildrenOf(ObjectKind.Schema).Single();
        noSources.Find(ObjectKind.View, "rich")!.Source.ShouldBeNull();
        noSources.Find(ObjectKind.Table, "orders")!.ChildrenOf(ObjectKind.Trigger).Single().Source.ShouldBeNull();
        noSources.Find(ObjectKind.Procedure, "add_order")!.Routine.ShouldNotBeNull();
    }

    [Fact]
    public async Task Reloads_one_object()
    {
        var inv = (await InspectAsync(IntrospectionLevel.NamesOnly)).ChildrenOf(ObjectKind.Schema).Single();
        await using var session = await OpenAsync();
        var table = await session.InspectObjectAsync(inv.Find(ObjectKind.Table, "orders")!, Ct);
        table!.ChildrenOf(ObjectKind.Column).Count().ShouldBe(4);
        table.Parent.ShouldBeNull();
        table.RefreshedAt.ShouldNotBeNull();
        (await session.InspectObjectAsync(inv.Find(ObjectKind.Type, "code")!, Ct))!.Subtype.ShouldBe("alias");
        (await session.InspectObjectAsync(inv.Find(ObjectKind.Function, "twice")!, Ct))!.Routine!.ReturnType.ShouldBe("int");
        (await session.InspectObjectAsync(inv, Ct)).ShouldBeNull();
        (await session.InspectObjectAsync(new DbObject(ObjectKind.Table, "loose"), Ct)).ShouldBeNull();
        var gone = new DbObject(ObjectKind.Schema, "inv").Add(new DbObject(ObjectKind.Table, "missing"));
        (await session.InspectObjectAsync(gone, Ct)).ShouldBeNull();
        var renamed = new DbObject(ObjectKind.Schema, "inv").Add(new DbObject(ObjectKind.View, "customers"));
        (await session.InspectObjectAsync(renamed, Ct)).ShouldBeNull("a table of that name is not the view asked for");
    }

    [Fact]
    public async Task An_empty_scope_reads_no_objects()
    {
        await using var session = await server.OpenAsync();
        var database = await session.InspectAsync(InspectionScope.Of("no_such_schema"), Ct);
        database.ChildrenOf(ObjectKind.Schema).ShouldBeEmpty();
    }
}
