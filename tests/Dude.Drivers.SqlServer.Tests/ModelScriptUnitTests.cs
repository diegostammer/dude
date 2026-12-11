using Dude.Sdk.Modeling;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// SQL Server models without a server: a T-SQL script read into a model (ScriptDom) and the model written out again,
/// with drops, users, rows and comments.
/// </summary>
public sealed class ModelScriptUnitTests
{
    private static SqlServerModelSql Sql => SqlServerModelSql.Instance;

    /// <summary>A script with what the reader understands: schemas, types, tables of every kind, indexes, security and comments.</summary>
    private const string Script = """
        CREATE SCHEMA sales;
        GO
        CREATE TYPE sales.phone FROM nvarchar(20);
        CREATE TYPE dbo.pairs AS TABLE (a int, b int);
        CREATE PARTITION FUNCTION pf_events (int) AS RANGE RIGHT FOR VALUES (10, 20);
        CREATE PARTITION SCHEME ps_events AS PARTITION pf_events ALL TO ([PRIMARY]);
        CREATE PARTITION FUNCTION pf_left (int) AS RANGE LEFT FOR VALUES (5);
        CREATE PARTITION SCHEME ps_shared AS PARTITION pf_left ALL TO ([PRIMARY]);
        CREATE TABLE sales.customers (
            id int IDENTITY(5, 2) NOT NULL CONSTRAINT pk_customers PRIMARY KEY NONCLUSTERED,
            name nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL UNIQUE,
            phone sales.phone NULL,
            age int NULL CONSTRAINT ck_age CHECK (age > 0),
            code char(3) NULL INDEX ix_code,
            region int NULL
        ) ON fg_customers;
        ALTER TABLE sales.customers ADD CONSTRAINT df_region DEFAULT 1 FOR region;
        CREATE TABLE sales.events (
            id int NOT NULL,
            customer_id int NULL CONSTRAINT fk_events_customer REFERENCES sales.customers (id) ON DELETE SET DEFAULT ON UPDATE SET NULL,
            qty int NOT NULL DEFAULT ((0)),
            total AS (qty * 2) PERSISTED NOT NULL,
            note nvarchar(200) SPARSE NULL,
            valid_from datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,
            valid_to datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
            PERIOD FOR SYSTEM_TIME (valid_from, valid_to),
            CONSTRAINT pk_events PRIMARY KEY CLUSTERED (id DESC),
            CONSTRAINT ck_qty CHECK (qty >= 0),
            CHECK (qty < 1000),
            INDEX ix_qty NONCLUSTERED (qty) INCLUDE (note) WHERE qty > 0,
            INDEX cx_events NONCLUSTERED COLUMNSTORE (qty, total)
        ) ON ps_events (id) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = sales.events_history), DATA_COMPRESSION = ROW);
        CREATE TABLE dbo.ledger (
            id int NOT NULL,
            CONSTRAINT pk_ledger PRIMARY KEY (id),
            CONSTRAINT fk_ledger_events FOREIGN KEY (id) REFERENCES sales.events (id) ON DELETE CASCADE
        ) ON ps_shared (id) WITH (SYSTEM_VERSIONING = OFF);
        CREATE TABLE dbo.kept (id int NOT NULL PRIMARY KEY) ON [PRIMARY] WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.kept_log));
        CREATE TABLE dbo.sessions (
            id int NOT NULL CONSTRAINT pk_sessions PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 64),
            token char(8) NOT NULL INDEX ix_token HASH WITH (BUCKET_COUNT = 32),
            INDEX ix_cold CLUSTERED COLUMNSTORE
        ) WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY);
        CREATE TABLE dbo.carts (
            id int NOT NULL,
            CONSTRAINT pk_carts PRIMARY KEY NONCLUSTERED (id),
            CONSTRAINT uq_carts UNIQUE NONCLUSTERED HASH (id) WITH (BUCKET_COUNT = 16)
        ) WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_AND_DATA);
        CREATE TABLE dbo.docs (id int NOT NULL CONSTRAINT pk_docs PRIMARY KEY, body nvarchar(max) NULL, shape geography NULL, embedding vector(3) NULL);
        CREATE TABLE dbo.empty_default (id int NULL) ON "default";
        ALTER TABLE dbo.docs ADD extra int NULL, CONSTRAINT ck_extra CHECK (extra > 0);
        ALTER TABLE dbo.docs NOCHECK CONSTRAINT ck_extra, ck_missing;
        ALTER TABLE dbo.missing NOCHECK CONSTRAINT ck_extra;
        ALTER TABLE dbo.docs WITH CHECK CHECK CONSTRAINT ck_extra;
        CREATE UNIQUE NONCLUSTERED INDEX ix_docs ON dbo.docs (id DESC) INCLUDE (body) WHERE id > 0;
        CREATE CLUSTERED INDEX ix_docs_c ON dbo.docs (extra);
        CREATE INDEX ix_missing ON dbo.missing (id);
        CREATE NONCLUSTERED COLUMNSTORE INDEX cx_docs ON dbo.docs (id) WHERE id > 0;
        CREATE CLUSTERED COLUMNSTORE INDEX cx_missing ON dbo.missing;
        CREATE FULLTEXT INDEX ON dbo.docs (body) KEY INDEX pk_docs;
        CREATE FULLTEXT INDEX ON dbo.missing (body) KEY INDEX pk_missing;
        CREATE SPATIAL INDEX sx_docs ON dbo.docs (shape) WITH (CELLS_PER_OBJECT = 16);
        CREATE SPATIAL INDEX sx_plain ON dbo.docs (shape);
        CREATE SPATIAL INDEX sx_missing ON dbo.missing (shape);
        CREATE JSON INDEX jx_docs ON dbo.docs (body) FOR ('$.a', '$.b');
        CREATE JSON INDEX jx_plain ON dbo.docs (body);
        CREATE JSON INDEX jx_missing ON dbo.missing (body);
        CREATE VECTOR INDEX vx_docs ON dbo.docs (embedding) WITH (METRIC = 'cosine');
        CREATE VECTOR INDEX vx_plain ON dbo.docs (embedding);
        CREATE VECTOR INDEX vx_missing ON dbo.missing (embedding);
        CREATE SEQUENCE sales.numbers AS bigint START WITH 10 INCREMENT BY 1 NO MINVALUE NO MAXVALUE NO CYCLE NO CACHE;
        CREATE SEQUENCE dbo.tickets START WITH 1 INCREMENT BY 5 MINVALUE 1 MAXVALUE 99 CYCLE CACHE 10;
        CREATE SYNONYM dbo.purchases FOR sales.events;
        GO
        CREATE VIEW sales.big AS SELECT id FROM sales.events WHERE qty > 10 WITH CHECK OPTION;
        GO
        CREATE PROCEDURE sales.touch AS SET NOCOUNT ON;
        GO
        CREATE FUNCTION dbo.twice (@x int) RETURNS int AS BEGIN RETURN @x * 2; END;
        GO
        CREATE TRIGGER sales.trg_events ON sales.events INSTEAD OF DELETE AS SET NOCOUNT ON;
        GO
        CREATE TRIGGER dbo.trg_missing ON dbo.missing AFTER INSERT AS SET NOCOUNT ON;
        GO
        CREATE TRIGGER trg_ddl ON DATABASE FOR CREATE_TABLE AS SET NOCOUNT ON;
        GO
        CREATE ROLE readers;
        CREATE USER ann FOR LOGIN ann_login;
        CREATE USER bot WITHOUT LOGIN;
        ALTER ROLE readers ADD MEMBER ann;
        ALTER ROLE readers DROP MEMBER bot;
        GRANT SELECT ON SCHEMA::sales TO readers;
        GRANT VIEW DEFINITION TO bot;
        GRANT SELECT, INSERT ON sales.events TO ann WITH GRANT OPTION;
        GRANT EXECUTE ON twice TO bot;
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Sales', @level0type = N'SCHEMA', @level0name = N'sales';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Customers', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'TABLE', @level1name = N'customers';
        EXEC sp_addextendedproperty N'MS_Description', N'Their name', N'SCHEMA', N'sales', N'TABLE', N'customers', N'COLUMN', N'name';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Big ones', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'VIEW', @level1name = N'big';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Touches', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'PROCEDURE', @level1name = N'touch';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Doubles', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'FUNCTION', @level1name = N'twice';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Numbers', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'SEQUENCE', @level1name = N'numbers';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Nowhere', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'TABLE', @level1name = N'nowhere';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Odd', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'TYPE', @level1name = N'phone';
        EXEC sys.sp_addextendedproperty @name = N'Owner', @value = N'Ann', @level0type = N'SCHEMA', @level0name = N'sales';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = NULL, @level0type = N'SCHEMA', @level0name = N'sales';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'No schema';
        EXEC sp_addextendedproperty N'MS_Description', N'Extra', N'SCHEMA', N'dbo', NULL, NULL, NULL, NULL, N'more';
        CREATE TYPE plain FROM int;
        CREATE TABLE plain_table (
            id int IDENTITY(1, 1) NOT NULL INDEX ix_plain_id,
            age int NULL CHECK (age > 0) INDEX ix_plain_age NONCLUSTERED,
            parent int NULL REFERENCES plain_table (id),
            CONSTRAINT pk_gone PRIMARY KEY (gone),
            INDEX ix_plain_u UNIQUE NONCLUSTERED (age) WHERE age > 1,
            INDEX ix_plain_cs NONCLUSTERED COLUMNSTORE (age, parent)
        );
        CREATE TABLE plain_ids (
            n int IDENTITY,
            INDEX ix_ids CLUSTERED (n)
        );
        ALTER TABLE plain_table ADD CONSTRAINT fk_plain FOREIGN KEY (parent) REFERENCES dbo.plain_table (id);
        ALTER TABLE plain_table ADD CONSTRAINT df_gone DEFAULT 0 FOR gone;
        ALTER TABLE dbo.missing ADD other int NULL;
        GO
        CREATE VIEW plain_view AS SELECT 1 AS one;
        GO
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'x', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'TABLE', @level1name = N'plain_table', @level2type = N'COLUMN', @level2name = N'gone';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'x', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'VIEW', @level1name = N'gone';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'x', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'PROCEDURE', @level1name = N'gone';
        EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'x', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'SEQUENCE', @level1name = N'gone';
        EXEC sales.touch;
        EXEC (N'SELECT 1');
        """;

    [Fact]
    [Feature("MODL-0102", "MODL-0113")]
    public void A_script_is_read_into_a_model_with_its_tables_indexes_security_partitions_and_comments()
    {
        var model = Sql.ImportScript(Script, "dbo");
        var sales = model.Schemas.Single(s => s.Name == "sales");
        var dbo = model.Schemas.Single(s => s.Name == "dbo");
        sales.Comment.ShouldBe("Sales");
        dbo.Comment.ShouldBe("Extra");
        model.DataTypes.Select(t => (t.Name, t.Kind)).ShouldBe([("sales.phone", DataTypeKind.Distinct), ("pairs", DataTypeKind.Structured), ("plain", DataTypeKind.Distinct)]);
        (model.DataTypes[0].BaseType, model.DataTypes[1].Fields.Count).ShouldBe(("NVARCHAR(20)", 2));

        var customers = sales.Table("customers")!;
        (customers.Comment, customers.Filegroup, customers.Column("name")!.Comment, customers.Column("name")!.Collation).ShouldBe(("Customers", "fg_customers", "Their name", "Latin1_General_100_CI_AS"));
        var id = customers.Column("id")!;
        (id.AutoIncrement, id.IdentitySeed, id.IdentityIncrement, id.NotNull).ShouldBe((true, "5", "2", true));
        customers.Column("region")!.Default.ShouldBe("1");
        customers.Checks.Single().Name.ShouldBe("ck_age");
        customers.Indexes.Select(i => (i.Name, i.Kind, i.Clustered)).ShouldBe([("pk_customers", IndexKind.Primary, (bool?)false), (string.Empty, IndexKind.Unique, null), ("ix_code", IndexKind.Index, null)]);

        var events = sales.Table("events")!;
        (events.SystemVersioned, events.HistoryTable, events.Compression).ShouldBe((true, (string?)null, "ROW"));
        (events.Partitioning!.Method, events.Partitioning.Scheme, events.Partitioning.Expression).ShouldBe(("RANGE RIGHT", (string?)null, "id"));
        events.Partitioning.Partitions.Select(p => p.Values).ShouldBe(["10", "20"]);
        (events.Column("valid_from")!.GeneratedAlways, events.Column("valid_from")!.Hidden, events.Column("valid_to")!.GeneratedAlways).ShouldBe(("ROW START", true, "ROW END"));
        (events.Column("total")!.Generated, events.Column("total")!.Stored, events.Column("note")!.Sparse, events.Column("qty")!.Default).ShouldBe(("qty * 2", true, true, "0"));
        var key = events.ForeignKeys.Single();
        (key.ReferencedSchema, key.ReferencedTable, key.OnDelete, key.OnUpdate).ShouldBe(((string?)null, "customers", "SET DEFAULT", "SET NULL"));
        events.Checks.Select(c => c.Name).ShouldBe(["ck_qty", string.Empty]);
        events.Indexes.Select(i => (i.Name, i.Kind, i.Clustered, i.Filter)).ShouldBe([
            ("pk_events", IndexKind.Primary, (bool?)true, (string?)null), ("ix_qty", IndexKind.Index, false, "qty > 0"), ("cx_events", IndexKind.Columnstore, false, null)]);
        events.Indexes[0].Columns[0].Descending.ShouldBeTrue();
        events.Triggers.Single().Timing.ShouldBe("INSTEAD OF");

        var ledger = dbo.Table("ledger")!;
        (ledger.SystemVersioned, ledger.Partitioning!.Method, ledger.Partitioning.Scheme).ShouldBe((false, "SCHEME", "ps_shared"));
        (ledger.ForeignKeys.Single().ReferencedSchema, ledger.ForeignKeys.Single().OnDelete).ShouldBe(("sales", "CASCADE"));
        (dbo.Table("kept")!.HistoryTable, dbo.Table("kept")!.Filegroup).ShouldBe(("dbo.kept_log", (string?)null));
        dbo.Table("empty_default")!.Filegroup.ShouldBe("default");
        var plain = dbo.Table("plain_table")!;
        plain.Indexes.Select(i => (i.Name, i.Clustered)).ShouldBe([("ix_plain_id", (bool?)null), ("ix_plain_age", false), ("pk_gone", null), ("ix_plain_u", false), ("ix_plain_cs", false)]);
        (plain.Column("id")!.IdentitySeed, plain.Column("id")!.IdentityIncrement, plain.Indexes[^1].Kind).ShouldBe(((string?)null, (string?)null, IndexKind.Columnstore), "IDENTITY(1, 1) is the default");
        var ids = dbo.Table("plain_ids")!;
        (ids.Columns.Single().AutoIncrement, ids.Columns.Single().IdentitySeed, ids.Indexes.Single().Clustered).ShouldBe((true, (string?)null, (bool?)true));
        plain.Indexes[^2].ShouldSatisfyAllConditions(i => i.Kind.ShouldBe(IndexKind.Unique), i => i.Filter.ShouldBe("age > 1"));
        (plain.Checks.Single().Name, plain.ForeignKeys.Count, plain.ForeignKeys[1].ReferencedSchema).ShouldBe((string.Empty, 2, (string?)null));
        plain.Columns.ShouldAllBe(c => c.GeneratedAlways == null && c.Comment == null);
        dbo.Views.Single().ShouldSatisfyAllConditions(v => v.CheckOption.ShouldBeNull(), v => v.Comment.ShouldBeNull());

        var sessions = dbo.Table("sessions")!;
        (sessions.MemoryOptimized, sessions.Durability).ShouldBe((true, "SCHEMA_ONLY"));
        sessions.Indexes.Select(i => (i.Name, i.Kind, i.Using, i.BucketCount, i.Clustered)).ShouldBe([
            ("pk_sessions", IndexKind.Primary, "HASH", (int?)64, (bool?)false), ("ix_token", IndexKind.Index, "HASH", 32, false), ("ix_cold", IndexKind.Columnstore, null, null, true)]);
        var carts = dbo.Table("carts")!;
        carts.Durability.ShouldBe("SCHEMA_AND_DATA");
        carts.Indexes.Select(i => (i.Kind, i.Using, i.BucketCount)).ShouldBe([(IndexKind.Primary, (string?)null, (int?)null), (IndexKind.Unique, "HASH", 16)]);

        var docs = dbo.Table("docs")!;
        docs.Column("extra").ShouldNotBeNull();
        docs.Checks.Single().Enforced.ShouldBeFalse("NOCHECK, and WITH CHECK CHECK is not read");
        docs.Indexes.Select(i => (i.Name, i.Kind, i.Options)).ShouldBe([
            ("pk_docs", IndexKind.Primary, (string?)null), ("ix_docs", IndexKind.Unique, null), ("ix_docs_c", IndexKind.Index, null), ("cx_docs", IndexKind.Columnstore, null), ("pk_docs", IndexKind.FullText, null),
            ("sx_docs", IndexKind.Spatial, "WITH (CELLS_PER_OBJECT = 16)"), ("sx_plain", IndexKind.Spatial, null), ("jx_docs", IndexKind.Json, "FOR ('$.a', '$.b')"), ("jx_plain", IndexKind.Json, null),
            ("vx_docs", IndexKind.Vector, "WITH (METRIC = 'cosine')"), ("vx_plain", IndexKind.Vector, null)]);
        (docs.Indexes[1].Clustered, docs.Indexes[1].Included.Single(), docs.Indexes[1].Filter, docs.Indexes[2].Clustered, docs.Indexes[3].Filter).ShouldBe(((bool?)false, "body", "id > 0", (bool?)true, "id > 0"));
        dbo.Tables.ShouldNotContain(t => t.Name == "missing");

        var numbers = sales.Sequences.Single();
        (numbers.Type, numbers.Start, numbers.Increment, numbers.Minimum, numbers.Maximum, numbers.Cycle, numbers.Cache, numbers.Comment)
            .ShouldBe(("BIGINT", "10", (string?)null, (string?)null, (string?)null, false, "0", "Numbers"));
        var tickets = dbo.Sequences.Single();
        (tickets.Increment, tickets.Minimum, tickets.Maximum, tickets.Cycle, tickets.Cache).ShouldBe(("5", "1", "99", true, "10"));
        dbo.Synonyms.Single().Target.ShouldBe("sales.events");
        (sales.Views.Single().CheckOption, sales.Views.Single().Comment).ShouldBe(("CASCADED", "Big ones"));
        sales.Routines.Single().Comment.ShouldBe("Touches");
        (dbo.Routines.Single().Kind, dbo.Routines.Single().Comment).ShouldBe(("function", "Doubles"));

        model.Users.Select(u => (u.Name, u.IsRole, u.Host)).ShouldBe([("readers", true, "%"), ("ann", false, "ann_login"), ("bot", false, "%")]);
        model.Users[1].Roles.ShouldBe(["readers"]);
        model.Users[0].Privileges.Single().ShouldSatisfyAllConditions(p => p.Schema.ShouldBe("sales"), p => p.Object.ShouldBe("*"));
        model.Users[2].Privileges.Select(p => (p.Schema, p.Object, string.Join(",", p.Privileges))).ShouldBe([("*", "*", "VIEW DEFINITION"), ("dbo", "twice", "EXECUTE")]);
        model.Users[1].Privileges.Single().ShouldSatisfyAllConditions(p => (p.Schema, p.Object, p.GrantOption).ShouldBe(("sales", "events", true)), p => p.Privileges.ShouldBe(["SELECT", "INSERT"]));
    }

    [Fact]
    [Feature("MODL-0092")]
    public void The_engine_describes_its_choices_and_scripts_single_objects()
    {
        var sql = SqlServerModelSql.Instance;
        SqlServerDriver.Instance.ModelSql.ShouldBeSameAs(sql);
        sql.StorageEngines.ShouldBeEmpty();
        sql.EngineName.ShouldBe("SQL Server / Azure SQL");
        sql.Features.HasFlag(ModelFeatures.Temporal).ShouldBeTrue();
        (sql.DefaultSchema, sql.MaxNameLength).ShouldBe(("dbo", 128));
        sql.DataTypesFor("2025").ShouldContain("JSON");
        sql.DataTypesFor("2022").ShouldNotContain("JSON");
        sql.ReferentialActions.ShouldContain("SET DEFAULT");
        sql.TriggerTimings.ShouldBe(["AFTER", "INSTEAD OF"]);
        sql.PartitionMethods.ShouldContain("SCHEME");
        sql.DefaultValues.ShouldContain("NEWID()");
        sql.NewTriggerBody.ShouldContain("SET NOCOUNT ON;");
        sql.NewProcedure("p").ShouldStartWith("CREATE PROCEDURE p\nAS");
        var options = new ModelOptions();
        sql.ApplyDefaults(options);
        (options.TargetVersion, options.PrimaryKeyType, options.ColumnType, options.ForeignKeyOnDelete).ShouldBe(("2022", "INT", "NVARCHAR(50)", "NO ACTION"));
        Should.Throw<ArgumentNullException>(() => sql.ApplyDefaults(null!));
        sql.ViewScript("dbo", new ModelView { Name = "v", Definition = "SELECT 1;" }).ShouldStartWith("CREATE OR ALTER VIEW [dbo].[v] AS\nSELECT 1");
        sql.RoutineScript("dbo", new ModelRoutine { Name = "p", Kind = "procedure", Definition = "CREATE PROCEDURE p AS SELECT 1" }).ShouldStartWith("DROP PROCEDURE IF EXISTS [dbo].[p];\nGO");
        sql.DropScript("dbo", "view", "v").ShouldBe("DROP VIEW IF EXISTS [dbo].[v];");
        Should.Throw<ArgumentNullException>(() => sql.ViewScript("dbo", null!));
        Should.Throw<ArgumentNullException>(() => sql.RoutineScript("dbo", null!));
        Should.Throw<ArgumentNullException>(() => sql.DropScript("dbo", null!, "v"));
    }

    [Fact]
    [Feature("MODL-0102")]
    public void A_script_the_parser_cannot_read_names_its_line()
    {
        Should.Throw<InvalidDataException>(() => Sql.ImportScript("SELECT 1;\nCREATE TABLE (", "dbo")).Message.ShouldStartWith("Line 2: ");
        Should.Throw<ArgumentNullException>(() => Sql.ImportScript(null!, "dbo"));
    }

    [Fact]
    [Feature("MODL-0092", "DSGN-0003")]
    public void The_script_of_a_read_model_drops_and_creates_it_again_with_users_rows_and_comments()
    {
        var model = Sql.ImportScript(Script, "dbo");
        var sales = model.Schemas.Single(s => s.Name == "sales");
        var dbo = model.Schemas.Single(s => s.Name == "dbo");
        var customers = sales.Table("customers")!;
        customers.Inserts = [["1", "N'Ann'"], ["2", null]];
        dbo.Table("kept")!.Inserts = [["7"]];
        dbo.Table("ledger")!.Checks.Add(new ModelCheck { Name = string.Empty, Expression = "(id) > (0)", Enforced = false });
        dbo.Table("ledger")!.Checks.Add(new ModelCheck { Name = "ck_off", Expression = "id < 9", Enforced = false });
        dbo.Tables.Add(new ModelTable { Name = "nothing" });
        dbo.Tables.Add(new ModelTable { Name = "nodes", Graph = "node", Columns = [new ModelColumn { Name = "id", Type = "INT" }], Partitioning = new ModelPartitioning { Method = "SCHEME", Expression = "id" } });
        dbo.Tables.Add(new ModelTable { Name = "loose", Partitioning = new ModelPartitioning { Method = "RANGE RIGHT", Expression = "gone", Partitions = [new ModelPartition { Name = "p1", Values = "(1)" }] } });
        dbo.Tables.Add(new ModelTable { Name = "links", Graph = "edge", Columns = [new ModelColumn { Name = "w", Type = "INT" }] });
        dbo.Tables.Add(new ModelTable
        {
            Name = "spread",
            Columns = [new ModelColumn { Name = "k", Type = "sales.phone", NotNull = true }, new ModelColumn { Name = "v", Type = "flag", Default = "(1)" }, new ModelColumn { Name = "c", Type = "INT", Generated = "k + 1", Stored = true, NotNull = true }, new ModelColumn { Name = "l", Type = "spots" }],
            Partitioning = new ModelPartitioning { Method = "RANGE LEFT", Expression = "[k]", Partitions = [new ModelPartition { Name = "p1", Values = "LESS THAN (100)" }, new ModelPartition { Name = "p2", Values = "MAXVALUE" }] },
            MemoryOptimized = false,
        });
        dbo.Tables.Add(new ModelTable { Name = "hot", MemoryOptimized = true, Columns = [new ModelColumn { Name = "id", Type = "INT", NotNull = true }], Indexes = [new ModelIndex { Name = "pk_hot", Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "id" }] }, new ModelIndex { Name = "ix_hot", Kind = IndexKind.Index, Columns = [new ModelIndexColumn { Column = "id" }] }] });
        model.DataTypes.Add(new ModelDataType { Name = "flag", Kind = DataTypeKind.Logical, BaseType = "BIT" });
        model.DataTypes.Add(new ModelDataType { Name = "spots", Kind = DataTypeKind.Collection, BaseType = "INT" });
        sales.Views.Single().Definition = "SELECT id FROM sales.events WHERE qty > 10;";
        sales.Routines.Single().Definition += "\nGO";
        sales.Table("events")!.Triggers.Single().Timing = "BEFORE";
        model.Users.Add(new ModelUser { Name = "eve", Host = string.Empty });
        model.Users[0].Comment = "Readers";

        var options = new ForwardOptions { TargetVersion = "2016", DropObjects = true, IncludeUsers = true, IncludeInserts = true, SortAlphabetically = true };
        var script = Sql.CreateScript(model, options);
        foreach (var part in new[]
        {
            "-- import: SQL Server 2016 script written by DUDE", "DROP VIEW IF EXISTS [sales].[big];", "DROP PROCEDURE IF EXISTS [sales].[touch];", "DROP SYNONYM IF EXISTS [dbo].[purchases];",
            "IF OBJECT_ID(N'[sales].[fk_events_customer]', N'F') IS NOT NULL ALTER TABLE [sales].[events] DROP CONSTRAINT [fk_events_customer];",
            "IF OBJECTPROPERTY(OBJECT_ID(N'[sales].[events]'), N'TableTemporalType') = 2 ALTER TABLE [sales].[events] SET (SYSTEM_VERSIONING = OFF);",
            "DROP TABLE IF EXISTS [sales].[events_history];", "DROP TABLE IF EXISTS [dbo].[kept_log];",
            "IF EXISTS (SELECT 1 FROM sys.partition_schemes WHERE name = N'ps_events') DROP PARTITION SCHEME [ps_events];", "DROP SEQUENCE IF EXISTS [sales].[numbers];",
            "DROP TYPE IF EXISTS [sales].[phone];", "DROP TYPE IF EXISTS [dbo].[pairs];", "DROP ROLE IF EXISTS [readers];", "DROP USER IF EXISTS [ann];", "DROP SCHEMA IF EXISTS [sales];",
            "EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Sales', @level0type = N'SCHEMA', @level0name = N'sales';",
            "CREATE PARTITION FUNCTION [pf_spread] (NVARCHAR(20)) AS RANGE LEFT FOR VALUES (100);", "CREATE PARTITION FUNCTION [pf_loose] (INT) AS RANGE RIGHT FOR VALUES (1);", "[k] [sales].[phone] NOT NULL", "[v] BIT NULL DEFAULT (1)", "[c] AS (k + 1) PERSISTED NOT NULL", "[l] NVARCHAR(MAX) NULL",
            ") ON [ps_spread] ([k]);", "CREATE TABLE [dbo].[nothing];", "CREATE TABLE [dbo].[links] (\n    [w] INT NULL\n);",
            "CONSTRAINT [pk_hot] PRIMARY KEY NONCLUSTERED ([id])", "INDEX [ix_hot] NONCLUSTERED ([id])", "WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_AND_DATA)",
            "CHECK ((id) > (0))", "ALTER TABLE [dbo].[ledger] NOCHECK CONSTRAINT [ck_off];",
            "SET IDENTITY_INSERT [sales].[customers] ON;\nINSERT INTO [sales].[customers] ([id], [name]) VALUES (1, N'Ann');\nINSERT INTO [sales].[customers] ([id], [name]) VALUES (2, NULL);\nSET IDENTITY_INSERT [sales].[customers] OFF;",
            "INSERT INTO [dbo].[kept] ([id]) VALUES (7);", "WITH CHECK OPTION;", "EXEC sys.sp_addextendedproperty @name = N'MS_Description', @value = N'Big ones', @level0type = N'SCHEMA', @level0name = N'sales', @level1type = N'VIEW', @level1name = N'big';",
            "@level1type = N'PROCEDURE', @level1name = N'touch';", "@level1type = N'FUNCTION', @level1name = N'twice';", "CREATE TRIGGER [sales].[trg_events] ON [sales].[events] INSTEAD OF DELETE AS",
            "CREATE ROLE [readers];", "CREATE USER [ann] FOR LOGIN [ann_login];", "CREATE USER [bot] WITHOUT LOGIN;", "CREATE USER [eve] WITHOUT LOGIN;", "ALTER ROLE [readers] ADD MEMBER [ann];",
            "GRANT SELECT ON SCHEMA::[sales] TO [readers];", "GRANT VIEW DEFINITION TO [bot];", "GRANT SELECT, INSERT ON [sales].[events] TO [ann] WITH GRANT OPTION;",
            "CREATE SEQUENCE [sales].[numbers] AS BIGINT START WITH 10 INCREMENT BY 1 NO MINVALUE NO MAXVALUE NO CYCLE NO CACHE",
            "CREATE SEQUENCE [dbo].[tickets] AS BIGINT START WITH 1 INCREMENT BY 5 MINVALUE 1 MAXVALUE 99 CYCLE CACHE 10",
        })
        {
            script.ShouldContain(part, Case.Sensitive, script);
        }

        script.Contains("AS EDGE", StringComparison.Ordinal).ShouldBeFalse("SQL Server 2016 has no graph tables");
        script.ShouldNotContain("\nGO\nGO\n");
        script.ShouldContain("CREATE TABLE [dbo].[nodes] (\n    [id] INT NULL\n);", Case.Sensitive, "SQL Server 2016 has no node tables");
        script.IndexOf("[dbo].[carts]", StringComparison.Ordinal).ShouldBeLessThan(script.IndexOf("CREATE TABLE [dbo].[docs]", StringComparison.Ordinal), "alphabetically");

        // Without comments and storage: no descriptions, partitions or filegroups.
        var bare = Sql.CreateScript(model, new ForwardOptions { IncludeComments = false, IncludeStorage = false });
        (bare.Contains("MS_Description", StringComparison.Ordinal), bare.Contains("PARTITION", StringComparison.Ordinal), bare.Contains("fg_customers", StringComparison.Ordinal)).ShouldBe((false, false, false));

        // Users and rows are left out unless asked for; the other versions write graph tables.
        options = new ForwardOptions { TargetVersion = "2017", DropSchemas = true };
        script = Sql.CreateScript(model, options);
        (script.Contains("CREATE ROLE", StringComparison.Ordinal), script.Contains("INSERT INTO", StringComparison.Ordinal), script.Contains(") AS EDGE;", StringComparison.Ordinal)).ShouldBe((false, false, true));
        Sql.CreateScript(model, new ForwardOptions { IncludeUsers = true, IncludeTables = false, IncludeViews = false, IncludeRoutines = false, IncludeSequences = false })
            .ShouldSatisfyAllConditions(s => s.ShouldNotContain("CREATE TABLE"), s => s.ShouldNotContain("CREATE VIEW"), s => s.ShouldNotContain("CREATE PROCEDURE"), s => s.ShouldNotContain("CREATE SEQUENCE"), s => s.ShouldContain("CREATE ROLE"));
        model.Users.Clear();
        Sql.CreateScript(model, new ForwardOptions { IncludeUsers = true, DropObjects = true }).ShouldNotContain("CREATE ROLE");
        Should.Throw<ArgumentNullException>(() => Sql.CreateScript(null!, options));
        Should.Throw<ArgumentNullException>(() => Sql.CreateScript(model, null!));
    }

    [Theory]
    [Feature("MODL-0092")]
    [InlineData(null, 16)]
    [InlineData("2016", 13)]
    [InlineData("2017", 14)]
    [InlineData("2019", 15)]
    [InlineData("2022", 16)]
    [InlineData("2025", 17)]
    [InlineData("Azure SQL", 17)]
    [InlineData("vNext", 16)]
    public void Target_versions_map_to_the_engines_major_version(string? version, int major) => SqlServerModelSql.Major(version).ShouldBe(major);

    [Fact]
    [Feature("MODL-0113", "DSGN-0003")]
    public void Single_objects_names_types_expressions_and_indexes_are_written_as_SQL_Server_takes_them()
    {
        (Sql.MaxNameLength, Sql.ShowCreateTable("dbo", "t")).ShouldBe((128, "SELECT N'dbo', OBJECT_DEFINITION(OBJECT_ID(N'dbo.t'))"));
        Sql.RoutineScript("dbo", new ModelRoutine { Name = "p", Kind = "procedure", Definition = "CREATE PROCEDURE p AS SELECT 1\nGO" })
            .ShouldBe("DROP PROCEDURE IF EXISTS [dbo].[p];\nGO\nCREATE PROCEDURE p AS SELECT 1\nGO");
        Should.Throw<ArgumentNullException>(() => Sql.RoutineScript("dbo", null!));
        (SqlServerModelSql.TypeName("t"), SqlServerModelSql.TypeName("s.t")).ShouldBe(("[dbo].[t]", "[s].[t]"));
        (SqlServerModelSql.Parenthesized("(a) + (b)"), SqlServerModelSql.Parenthesized("(a)"), SqlServerModelSql.Parenthesized(")a("), SqlServerModelSql.Parenthesized("((a)"))
            .ShouldBe(("((a) + (b))", "(a)", "()a()", "(((a))"));
        SqlServerModelSql.ColumnSql(null, new ModelColumn { Name = "c", Type = "INT", Default = "0" }, withDefault: false).ShouldBe("[c] INT NULL");
        SqlServerModelSql.ColumnSql(null, new ModelColumn { Name = "c", Generated = "a + 1", Stored = false, NotNull = true }).ShouldBe("[c] AS (a + 1)");
        SqlServerModelSql.History("dbo", new ModelTable { Name = "t", HistoryTable = "[h].[t_old]" }).ShouldBe("[h].[t_old]");
        SqlServerModelSql.History("dbo", new ModelTable { Name = "t", HistoryTable = "[t_old]" }).ShouldBe("[dbo].[t_old]");

        var hot = new ModelIndex { Name = "u", Kind = IndexKind.Unique, Columns = [new ModelIndexColumn { Column = "a" }] };
        SqlServerModelSql.ConstraintSql(hot, "t", memory: true).ShouldBe("CONSTRAINT [u] UNIQUE NONCLUSTERED ([a])");
        SqlServerModelSql.InlineIndexSql(hot).ShouldBe("INDEX [u] UNIQUE NONCLUSTERED ([a])");
        SqlServerModelSql.InlineIndexSql(new ModelIndex { Name = "cs", Kind = IndexKind.Columnstore }).ShouldBe("INDEX [cs] CLUSTERED COLUMNSTORE");
        (SqlServerModelSql.IsSeparate(hot, memory: true), SqlServerModelSql.IsSeparate(new ModelIndex { Kind = IndexKind.FullText }, memory: true), SqlServerModelSql.IsSeparate(new ModelIndex { Kind = IndexKind.Index }, memory: false))
            .ShouldBe((false, true, true), "keys are constraints; memory-optimized tables hold their indexes");
        SqlServerModelSql.IsSeparate(new ModelIndex { Kind = IndexKind.Index }, memory: true).ShouldBeFalse();

        string Index(IndexKind kind, string? options = null, bool? clustered = null, params string[] columns) =>
            SqlServerModelSql.CreateIndex("dbo", "t", new ModelIndex { Name = "x", Kind = kind, Options = options, Clustered = clustered, Columns = [.. columns.Select(c => new ModelIndexColumn { Column = c })] });
        Index(IndexKind.FullText, null, null, "a", "b").ShouldEndWith("CREATE FULLTEXT INDEX ON [dbo].[t] ([a], [b]) KEY INDEX [x];");
        Index(IndexKind.Spatial, "WITH (CELLS_PER_OBJECT = 8)", null, "g").ShouldBe("CREATE SPATIAL INDEX [x] ON [dbo].[t] ([g]) WITH (CELLS_PER_OBJECT = 8);");
        Index(IndexKind.Spatial).ShouldBe("CREATE SPATIAL INDEX [x] ON [dbo].[t] ([]);");
        Index(IndexKind.Json).ShouldBe("CREATE JSON INDEX [x] ON [dbo].[t] ([]);");
        Index(IndexKind.Vector, "WITH (METRIC = 'cosine')", null, "e").ShouldBe("CREATE VECTOR INDEX [x] ON [dbo].[t] ([e]) WITH (METRIC = 'cosine');");
        Index(IndexKind.Vector).ShouldBe("CREATE VECTOR INDEX [x] ON [dbo].[t] ([]);");
        Index(IndexKind.Columnstore, null, null).ShouldBe("CREATE CLUSTERED COLUMNSTORE INDEX [x] ON [dbo].[t];");
        Index(IndexKind.Columnstore, null, false, "a").ShouldBe("CREATE NONCLUSTERED COLUMNSTORE INDEX [x] ON [dbo].[t] ([a]);");
        Index(IndexKind.Unique, null, true, "a").ShouldBe("CREATE UNIQUE CLUSTERED INDEX [x] ON [dbo].[t] ([a]);");

        SqlServerModelSql.ForeignKeySql("dbo", new ModelForeignKey { Columns = ["a"], ReferencedTable = "p", ReferencedColumns = ["id"], OnDelete = "RESTRICT", OnUpdate = "no action" })
            .ShouldBe("FOREIGN KEY ([a]) REFERENCES [dbo].[p] ([id])");
        SqlServerModelSql.CreateSequence("dbo", new ModelSequence { Name = "s", Type = "INT", Cache = string.Empty }).ShouldBe("CREATE SEQUENCE [dbo].[s] AS INT START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE NO CYCLE");
    }
}
