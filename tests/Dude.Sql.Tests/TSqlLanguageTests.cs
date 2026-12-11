using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sql.Analysis;
using Dude.Sql.Completion;
using Dude.Sql.Editing;
using Dude.Sql.Formatting;
using Dude.Sql.Scripts;

namespace Dude.Sql.Tests;

public class TSqlFormatterTests
{
    private static string F(string sql, FormatOptions? options = null) => SqlFormatter.Format(sql, TSqlDialects.Any, options);

    [Fact]
    public void Lays_out_batches_statements_and_blocks()
    {
        F("set nocount on\nselect top (5) id, name from dbo.orders o cross apply dbo.f(o.id) x where o.total > $10 order by id\ngo\n:setvar Db shop\nif @x = 1 begin update t set a = 1 output inserted.a where id = 2 end else if @x = 2 print 'two' else begin try delete from t where id = 3 end try begin catch throw end catch\nGO 2")
            .ShouldBe("""
                SET NOCOUNT ON

                SELECT TOP (5) id,
                    name
                FROM dbo.orders o
                CROSS APPLY dbo.f(o.id) x
                WHERE o.total > $10
                ORDER BY id
                go

                :setvar Db shop
                IF @x = 1
                BEGIN
                    UPDATE t
                    SET a = 1
                    OUTPUT inserted.a
                    WHERE id = 2
                END
                ELSE IF @x = 2
                    PRINT 'two'
                ELSE
                BEGIN TRY
                    DELETE FROM t
                    WHERE id = 3
                END TRY
                BEGIN CATCH
                    THROW
                END CATCH
                GO 2

                """);
    }

    [Fact]
    public void Nested_headers_and_comments_keep_their_place()
    {
        F("while @i < 3\nif @i = 1\nset @i += 2\n-- @formatter:off\nselect   1\n-- @formatter:on\nselect 2 -- tail\n-- only a comment")
            .ShouldBe("""
                WHILE @i < 3
                    IF @i = 1
                        SET @i += 2
                -- @formatter:off
                select   1
                -- @formatter:on

                SELECT 2 -- tail
                    -- only a comment

                """);
        F("-- just this").ShouldBe("-- just this\n");
        F("begin tran\nselect 1\ncommit").ShouldBe("BEGIN TRAN\n\nSELECT 1\n\nCOMMIT\n");
        F("end").ShouldBe("END\n");
    }

    [Fact]
    public void Routines_get_their_parameters_and_bodies_laid_out()
    {
        var style = new FormatOptions { FormatProceduralBodies = true, ParametersOnePerLine = true };
        F("create or alter procedure dbo.p @a int, @b nvarchar(10) = null output with execute as owner as begin set nocount on; select @a, @b; end", style)
            .ShouldBe("""
                CREATE OR ALTER PROCEDURE dbo.p
                    @a INT,
                    @b NVARCHAR(10) = NULL OUTPUT
                WITH EXECUTE AS OWNER
                AS
                BEGIN
                    SET NOCOUNT ON;
                    SELECT @a,
                        @b;
                END

                """);
        F("create function f(@a int, @b int) returns int as begin return @a + @b end", style)
            .ShouldBe("CREATE FUNCTION f (\n    @a INT,\n    @b INT\n)\nRETURNS INT\nAS\nBEGIN\n    RETURN @a + @b\nEND\n");
        F("create procedure p as select 1", style).ShouldBe("CREATE PROCEDURE p\nAS\nSELECT 1\n");
        F("create view v as select a from t", new FormatOptions { FormatProceduralBodies = true }).ShouldBe("CREATE VIEW v\nAS\nSELECT a\nFROM t\n");
        F("create view v as\n  select a from t", new FormatOptions { ParametersOnePerLine = true }).ShouldBe("CREATE VIEW v\nAS\nselect a from t\n".Replace("select a from t", "SELECT a FROM t", StringComparison.Ordinal));
        F("create procedure p", style).ShouldBe("CREATE PROCEDURE p\n", "no body yet");
        F("create default d as 0", style).ShouldBe("CREATE DEFAULT d AS 0\n");
        F("create procedure p as select 1").ShouldBe("CREATE PROCEDURE p AS SELECT 1\n", "without the code style's options the author's layout stays");
    }

    [Fact]
    public void Uses_the_code_style()
    {
        F("SELECT a, b FROM t", new FormatOptions { KeywordCase = WordCase.Lower, LeadingCommas = true, UseTabs = true })
            .ShouldBe("select a\n\t, b\nfrom t\n");
        F("if 1 = 1 select 1", new FormatOptions { UseTabs = true }).ShouldBe("IF 1 = 1\n\tSELECT 1\n");
        SqlFormatter.Minify("SELECT  [a] -- x\n FROM #t", TSqlDialects.Any).ShouldBe("SELECT [a] FROM #t");
    }

    [Fact]
    public void Joins_aliases_alignment_and_brackets_follow_the_formatter_options()
    {
        const string sql = "select [o].[id] oid, sum(i.price) as total, [order date] d from [sales].[orders] o join items i on i.order_id = o.id";
        F(sql, new FormatOptions { BreakBeforeOn = false }).ShouldBe(
            "SELECT [o].[id] oid,\n    sum(i.price) AS total,\n    [order date] d\nFROM [sales].[orders] o\nJOIN items i ON i.order_id = o.id\n");
        F(sql, new FormatOptions { AliasStyle = AliasStyle.WithAs, Brackets = BracketStyle.Remove, AlignAliases = true }).ShouldBe(
            "SELECT o.id      AS oid,\n    sum(i.price) AS total,\n    [order date] AS d\nFROM sales.orders AS o\nJOIN items AS i\n    ON i.order_id = o.id\n");
        F(sql, new FormatOptions { AliasStyle = AliasStyle.WithoutAs, KeywordCase = WordCase.Lower }).ShouldBe(
            "select [o].[id] oid,\n    sum(i.price) total,\n    [order date] d\nfrom [sales].[orders] o\njoin items i\n    on i.order_id = o.id\n");

        // Not aliases: TOP's count, names after a dot, values in brackets or CASE, AS of CAST.
        F("select top 5 a, top (5) b from t", new FormatOptions { AliasStyle = AliasStyle.WithAs, OneItemPerLine = false }).ShouldBe("SELECT TOP 5 a, TOP (5) b\nFROM t\n");
        F("select cast(a as int) x, (select 1) y, case when a = 1 then b end c from t", new FormatOptions { AliasStyle = AliasStyle.WithoutAs, OneItemPerLine = false })
            .ShouldBe("SELECT cast(a AS INT) x, (\n    SELECT 1\n) y, CASE\n    WHEN a = 1 THEN b\nEND c\nFROM t\n");
        F("select 1 as [x y], 'a' b from t", new FormatOptions { AliasStyle = AliasStyle.WithAs, OneItemPerLine = false }).ShouldBe("SELECT 1 AS [x y], 'a' AS b\nFROM t\n");
        F("select x from (select a b from t) s", new FormatOptions { AliasStyle = AliasStyle.WithAs, OneItemPerLine = false })
            .ShouldBe("SELECT x\nFROM (\n    SELECT a AS b\n    FROM t\n) AS s\n");
        F("select 1 as [x], 2 as 'y' from t", new FormatOptions { AliasStyle = AliasStyle.WithoutAs, OneItemPerLine = false }).ShouldBe("SELECT 1 [x], 2 AS 'y'\nFROM t\n");
        F("select case a as b end from t", new FormatOptions { AliasStyle = AliasStyle.WithoutAs }).ShouldContain("a AS b", Case.Sensitive, "not an alias inside CASE");
        F("select a from t order by a b", new FormatOptions { AliasStyle = AliasStyle.WithAs }).ShouldEndWith("ORDER BY a b\n", Case.Sensitive, "no aliases in ORDER BY");
        F("select a) b from t", new FormatOptions { AliasStyle = AliasStyle.WithAs }).ShouldBe("SELECT a) AS b\nFROM t\n", "an unopened bracket");
        F("select [select], [a], [1a], [] from t", new FormatOptions { Brackets = BracketStyle.Remove, OneItemPerLine = false }).ShouldBe("SELECT [select], a, [1a], []\nFROM t\n");

        // Alignment needs two aliased items in a row and leaves comments alone.
        F("select a as x, b from t", new FormatOptions { AlignAliases = true }).ShouldBe("SELECT a AS x,\n    b\nFROM t\n");
        F("select a as x, bb as y, c from t", new FormatOptions { AlignAliases = true }).ShouldBe("SELECT a AS x,\n    bb   AS y,\n    c\nFROM t\n");
        F("select a -- as z\n as x, b as y from t", new FormatOptions { AlignAliases = true }).ShouldBe("SELECT a -- as z\n    AS x,\n    b AS y\nFROM t\n");
    }
}

public class TSqlCompletionTests
{
    private static readonly DbObject Shop = Build();

    private static DbObject Build()
    {
        var server = new DbObject(ObjectKind.DataSource, "server");
        var shop = server.Add(new DbObject(ObjectKind.Database, "shop"));
        var dbo = shop.Add(new DbObject(ObjectKind.Schema, "dbo"));
        var orders = dbo.Add(new DbObject(ObjectKind.Table, "orders"));
        orders.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        orders.Add(new DbObject(ObjectKind.Column, "total") { Column = new ColumnDetails("money", true, 2) });
        dbo.Add(new DbObject(ObjectKind.Procedure, "tidy"));
        var sales = shop.Add(new DbObject(ObjectKind.Schema, "sales"));
        sales.Add(new DbObject(ObjectKind.Table, "invoices")).Add(new DbObject(ObjectKind.Column, "number"));
        sales.Add(new DbObject(ObjectKind.Procedure, "bill"));
        var hr = server.Add(new DbObject(ObjectKind.Database, "hr"));
        var hrDbo = hr.Add(new DbObject(ObjectKind.Schema, "dbo"));
        hrDbo.Add(new DbObject(ObjectKind.Table, "staff")).Add(new DbObject(ObjectKind.Column, "name"));
        hr.Add(new DbObject(ObjectKind.Schema, "pay")).Add(new DbObject(ObjectKind.Table, "rates")).Add(new DbObject(ObjectKind.Column, "rate"));
        return shop;
    }

    /// <summary>Completes at the "‸" marker.</summary>
    private static List<string> C(string textWithCaret, SqlDialect? dialect = null, DbObject? database = null)
    {
        var caret = textWithCaret.IndexOf('‸', StringComparison.Ordinal);
        return [.. new CompletionEngine(dialect ?? TSqlDialects.Any).Complete(textWithCaret.Remove(caret, 1), caret, database ?? Shop, "dbo").Items.Select(i => i.Label)];
    }

    [Fact]
    [Feature("CODE-0180")]
    public void Offers_statements_procedures_variables_and_functions()
    {
        C("‸").ShouldContain("BEGIN TRY");
        C("‸").ShouldContain("CREATE OR ALTER");
        C("‸", TSqlDialects.Server("12.0.6024")).ShouldNotContain("CREATE OR ALTER", "SQL Server 2014 has no CREATE OR ALTER");
        C("EXEC ‸").ShouldContain("tidy");
        C("EXEC ‸").ShouldContain("bill");
        C("EXEC ‸").ShouldContain("sp_executesql");
        C("EXEC ‸").ShouldContain("sales");
        C("SELECT @@ROW‸").ShouldBe(["@@ROWCOUNT"]);
        C("DECLARE @total money, @count int\nSET @co‸").ShouldBe(["@count"]);
        C("DECLARE @total money\nGO\nSELECT @to‸").ShouldBeEmpty("variables live in their batch");
        C("DECLARE @a int\nSET ‸").ShouldContain("@a");
        C("DECLARE @a int\nSET ‸").ShouldContain("NOCOUNT ON");
        C("SELECT * FROM orders WHERE ‸").ShouldContain("total");
        C("SELECT * FROM orders WHERE ‸").ShouldContain("iif");
        C("SELECT * FROM orders WHERE ‸").ShouldContain("CROSS APPLY");
        C("SELECT 1\n‸").ShouldContain("INSERT INTO", "a statement may follow without a semicolon");
        C("SELECT * FROM orders\nGO\n‸").ShouldContain("SELECT");
        C("‸\nGO\nSELECT 1").ShouldContain("SELECT");
        C("EXECUTE AS ‸ ").ShouldNotContain("tidy");
    }

    [Fact]
    [Feature("CODE-0127", "CODE-0187")]
    public void Offers_the_words_of_each_version_and_of_azure()
    {
        C("DECLARE @v ‸", TSqlDialects.Server("17.0.900")).ShouldContain("VECTOR");
        C("DECLARE @v ‸", TSqlDialects.Server("17.0.900")).ShouldContain("JSON");
        C("DECLARE @v ‸", TSqlDialects.Server("16.0.4135")).ShouldNotContain("VECTOR");
        C("SELECT ‸", TSqlDialects.Server("17.0.900")).ShouldContain("regexp_like");
        C("SELECT ‸", TSqlDialects.Server("17.0.900")).ShouldContain("vector_distance");
        C("SELECT ‸", TSqlDialects.Server("16.0.4135")).ShouldNotContain("regexp_like");
        C("SELECT ‸", TSqlDialects.Server("16.0.4135")).ShouldContain("greatest");
        C("SELECT ‸", TSqlDialects.Server("13.0.6300")).ShouldNotContain("string_agg");
        C("SELECT ‸", TSqlDialects.Server("10.50.6000")).ShouldNotContain("iif");
        C("SELECT ‸", TSqlDialects.Server("10.50.6000")).ShouldContain("getdate");
        C("SELECT ‸", TSqlDialects.AzureSqlDatabase).ShouldContain("regexp_like");
        C("SELECT ‸", TSqlDialects.AzureSqlDatabase).ShouldContain("vector_search");
        C("SELECT ‸", TSqlDialects.Server("17.0.900")).ShouldNotContain("vector_search");
        C("‸", TSqlDialects.AzureSqlDatabase).ShouldNotContain("BACKUP DATABASE", "Azure SQL Database has no backups to disk");
        C("‸", TSqlDialects.AzureSqlDatabase).ShouldNotContain("USE");
        C("EXEC ‸", TSqlDialects.AzureSqlDatabase).ShouldNotContain("sp_add_job");
        C("EXEC ‸", TSqlDialects.AzureSqlDatabase).ShouldContain("sp_set_database_firewall_rule");
        C("EXEC ‸", TSqlDialects.Server("16.0.4135")).ShouldNotContain("sp_set_database_firewall_rule");
        C("EXEC ‸", TSqlDialects.Server("16.0.4135")).ShouldContain("sp_add_job");
        C("EXEC ‸", TSqlDialects.Server("10.0.6000")).ShouldContain("sp_dboption");
        C("EXEC ‸", TSqlDialects.Server("11.0.7001")).ShouldNotContain("sp_dboption");
        C("SET ‸", TSqlDialects.Server("11.0.7001")).ShouldNotContain("FMTONLY ON");
        C("SELECT ‸", TSqlDialects.Server("16.0.1", edition: "8")).ShouldContain("regexp_like", "Managed Instance speaks the latest language");
        C("SELECT ‸", TSqlDialects.Server("12.0.1", edition: "6")).ShouldContain("string_split");
        C("SELECT ‸", TSqlDialects.Server("12.0.1", edition: "6")).ShouldContain("string_agg", "Azure Synapse follows Azure SQL Database's list");
        C("SELECT ‸", TSqlDialects.Server("15.0.1", edition: "9")).ShouldNotContain("greatest", "Azure SQL Edge runs SQL Server 2019's engine");
        C("SELECT ‸", TSqlDialects.Server("15.0.1", edition: null)).ShouldContain("approx_count_distinct");
        ((TSqlDialect)TSqlDialect.Instance.ForServer(new Sdk.Servers.ServerProfile { Product = "Azure SQL Managed Instance", Version = new Version(12, 0) })).IsManagedInstance.ShouldBeTrue();
        ((TSqlDialect)TSqlDialects.AzureSqlDatabase).LanguageVersion.ShouldBe(TSqlDialect.Latest);
        ((TSqlDialect)TSqlDialects.Server(edition: null)).EngineEdition.ShouldBeNull();
        ((TSqlDialect)TSqlDialect.Instance.ForServer(new Sdk.Servers.ServerProfile { Product = "Microsoft SQL Server", Version = new Version(16, 0), Settings = new Dictionary<string, string> { ["compatibility_level"] = "150" } })).CompatibilityLevel.ShouldBe(150);
    }

    [Fact]
    public void Completes_three_and_four_part_names_and_temp_tables()
    {
        C("SELECT * FROM hr.‸").ShouldBe(["dbo", "pay"]);
        C("SELECT * FROM hr.pay.‸").ShouldBe(["rates"]);
        C("SELECT * FROM srv.hr.pay.‸").ShouldBe(["rates"]);
        C("SELECT * FROM hr..‸").ShouldBe(["staff"]);
        C("SELECT * FROM shop.sales.‸").ShouldContain("invoices");
        C("SELECT * FROM sales.‸").ShouldContain("invoices");
        C("SELECT * FROM sales.invoices.‸").ShouldBe(["number"]);
        C("SELECT s.‸ FROM hr.pay.rates s").ShouldBe(["rate"]);
        C("SELECT s.‸ FROM hr..staff s").ShouldBe(["name"]);
        C("SELECT s.‸ FROM nowhere.dbo.orders s").ShouldBe(["id", "total"], "an unknown database: the current one's tables");
        C("SELECT * FROM a.b.c.d.‸").ShouldBeEmpty();
        C("SELECT * FROM nowhere..‸").ShouldContain("orders", "an unknown database: the current one");
        C("SELECT * FROM x..‸", database: new DbObject(ObjectKind.Database, "x")).ShouldBeEmpty();
        C("CREATE TABLE #work (id int, amount money)\nINSERT INTO #work SELECT 1, 2\nSELECT ‸ FROM #work").ShouldContain("amount");
        C("SELECT id AS ref, total INTO #copy FROM orders\nSELECT * FROM ‸").ShouldContain("#copy");
        C("SELECT id AS ref, total INTO #copy FROM orders\nSELECT ‸ FROM #copy").ShouldContain("ref");
        C("DECLARE @t TABLE (code int, label nvarchar(10))\nSELECT ‸ FROM @t").ShouldContain("label");
        C("DECLARE @t TABLE (code int)\nSELECT * FROM ‸").ShouldContain("@t");
        C("DECLARE @t TABLE (code ‸").ShouldContain("INT");
        C("CREATE PROCEDURE p @a ‸").ShouldContain("NVARCHAR");
        C("SELECT CAST(1 AS ‸").ShouldContain("DATETIME2");
        C("DECLARE @a int, @b ‸").ShouldContain("BIT");
        C("SELECT @a, @b ‸").ShouldNotContain("BIT");
        C("SELECT * FROM ‸", database: new DbObject(ObjectKind.Database, "alone")).ShouldBeEmpty();
    }

    [Fact]
    [Feature("CODE-0188")]
    public void Use_switches_the_database_names_come_from()
    {
        C("USE ‸").ShouldBe(["hr", "shop"]);
        C("USE hr\nGO\nSELECT * FROM ‸").ShouldContain("staff");
        C("USE hr\nGO\nSELECT * FROM ‸").ShouldNotContain("orders");
        C("USE nowhere\nGO\nSELECT * FROM ‸").ShouldContain("orders");
        C("USE ‸", database: new DbObject(ObjectKind.Database, "alone")).ShouldBe(["alone"]);
        C("USE x\nSELECT * FROM ‸", database: new DbObject(ObjectKind.Database, "alone")).ShouldBeEmpty();
        Resolution.SchemaAt("USE hr\nSELECT 1", 15, TSqlDialects.Any).ShouldBeNull("in SQL Server USE switches the database, not the schema");
    }
}

public class TSqlInspectionTests
{
    private static List<SqlInspection> I(string script, SqlDialect? dialect = null) => [.. SqlInspections.Inspect(script, dialect ?? TSqlDialects.Server("13.0.6300"), null)];

    [Fact]
    [Feature("CODE-0107")]
    public void Unicode_text_needs_the_n_prefix()
    {
        var found = I("SELECT 'café', N'thé', 'plain'").Single();
        (found.Id, found.Subject, found.Fix, found.Start).ShouldBe((SqlInspections.NationalText, "'café'", "N'café'", 7));
    }

    [Fact]
    [Feature("CODE-0123")]
    public void Flags_order_by_in_subqueries_and_misused_functions()
    {
        I("SELECT * FROM (SELECT a FROM t ORDER BY a) d").Single().Id.ShouldBe(SqlInspections.OrderByInSubquery);
        I("SELECT * FROM (SELECT TOP 5 a FROM t ORDER BY a) d").ShouldBeEmpty();
        I("SELECT * FROM (SELECT a FROM t ORDER BY a OFFSET 0 ROWS) d").ShouldBeEmpty();
        I("SELECT (SELECT a FROM t ORDER BY a FOR XML PATH('')) x").ShouldBeEmpty();
        I("SELECT ROW_NUMBER() OVER (ORDER BY a) FROM t ORDER BY 1").ShouldBeEmpty();
        I("WITH c AS (SELECT a FROM t ORDER BY a) SELECT * FROM c").Single().Id.ShouldBe(SqlInspections.OrderByInSubquery);
        I("SELECT 1\nGO\nCREATE VIEW v AS SELECT a FROM t ORDER BY a").Single().Id.ShouldBe(SqlInspections.OrderByInSubquery);
        I("CREATE VIEW v AS SELECT TOP 100 PERCENT a FROM t ORDER BY a").ShouldBeEmpty();
        var version = I("SELECT STRING_AGG(a, ',') FROM t").Single();
        (version.Id, version.Subject, version.Detail).ShouldBe((SqlInspections.FunctionVersion, "STRING_AGG", "2017"));
        I("SELECT STRING_AGG(a, ',') FROM t", TSqlDialects.Server("14.0.1000")).ShouldBeEmpty();
        I("SELECT dbo.string_agg(a) FROM t").ShouldBeEmpty("a user function of the same name");
        var arity = I("SELECT ISNULL(a), LEFT(b, 2), GETDATE(), IIF(a > 1, 2, 3), CONCAT(a, b, c) FROM t").Single();
        (arity.Id, arity.Subject, arity.Detail).ShouldBe((SqlInspections.ArgumentCount, "ISNULL", "2|1"));
        I("SELECT GETDATE(1), ROUND(1), CONCAT(1), CHARINDEX('a')").Select(i => i.Detail).ShouldBe(["0|1", "2-3|1", "2+|1", "2-3|1"]);
        I("SELECT SUBSTRING('abc', 2)").Single().Detail.ShouldBe("3|2");
        I("SELECT SUBSTRING('abc', 2), LTRIM('xa', 'x')", TSqlDialects.Server("17.0.900")).ShouldBeEmpty();
        I("SELECT LTRIM('xa', 'x')", TSqlDialects.Server("16.0.1")).ShouldBeEmpty();
        I("SELECT LEN(a, b) FROM t", TSqlDialects.Any).Single().Detail.ShouldBe("1|2");
        I("SELECT LEN(").ShouldBeEmpty("an unfinished call is not counted");
    }

    [Fact]
    public void Routines_must_start_their_batch()
    {
        var found = I("SELECT 1\nCREATE OR ALTER PROCEDURE p AS SELECT 2").Single();
        (found.Id, found.Subject, found.Fix, found.Start).ShouldBe((SqlInspections.FirstInBatch, "CREATE OR ALTER PROCEDURE", "GO\nCREATE OR ALTER PROCEDURE", 9));
        I("SELECT 1\nGO\nCREATE PROCEDURE p AS SELECT 2").ShouldBeEmpty();
        I("PRINT 1 CREATE SCHEMA s").Single().Subject.ShouldBe("CREATE SCHEMA");
        I("SELECT f() FROM t", Dialects.Pg).ShouldBeEmpty("other dialects keep their own inspections");
        I(":setvar a 1\nSELECT 'ü'").Single().Id.ShouldBe(SqlInspections.NationalText);
    }
}

public class TSqlEdgeTests
{
    private static List<string> C(string textWithCaret, DbObject? database)
    {
        var caret = textWithCaret.IndexOf('‸', StringComparison.Ordinal);
        return [.. new CompletionEngine(TSqlDialects.Any).Complete(textWithCaret.Remove(caret, 1), caret, database, "dbo").Items.Select(i => i.Label)];
    }

    private static DbObject Server()
    {
        var server = new DbObject(ObjectKind.DataSource, "server");
        var shop = server.Add(new DbObject(ObjectKind.Database, "shop"));
        shop.Add(new DbObject(ObjectKind.Schema, "dbo")).Add(new DbObject(ObjectKind.Table, "orders")).Add(new DbObject(ObjectKind.Column, "id"));
        server.Add(new DbObject(ObjectKind.Database, "hr")).Add(new DbObject(ObjectKind.Schema, "pay")).Add(new DbObject(ObjectKind.Table, "rates")).Add(new DbObject(ObjectKind.Column, "rate"));
        return shop;
    }

    [Fact]
    public void Completion_works_without_metadata_and_around_separators()
    {
        C("SELECT * FROM ‸", null).ShouldNotContain("orders");
        C("USE hr\nSELECT * FROM ‸", null).ShouldBeEmpty();
        C("SELECT * FROM hr.‸", null).ShouldBeEmpty();
        C("USE ‸", null).ShouldBeEmpty();
        C("SELECT hr.pay.rates.‸", Server()).ShouldBe(["rate"]);
        C("SELECT 1\n\nGO 2\nSELECT * FROM ‸", Server()).ShouldContain("orders");
        C("DECLARE @xyz int\nGO -- next\nSELECT @xy‸", Server()).ShouldBeEmpty();
        C("DECLARE @xyz int\nGO x\nSELECT @xy‸", Server()).ShouldBe(["@xyz"], "GO x is no separator");
        C("DECLARE @xyz int\nSELECT @xy‸\nGO 3\nSELECT 2", Server()).ShouldBe(["@xyz"]);
        C("CREATE PROCEDURE p WITH EXECUTE ‸", Server()).ShouldNotContain("sp_executesql");
        C("DECLARE @a int = @b ‸", Server()).ShouldNotContain("BIT");
        C("DECLARE @t TABLE (code int, PRIMARY ‸", Server()).ShouldNotContain("BIT");
        C("DECLARE @t TABLE (code int, 5 ‸", Server()).ShouldNotContain("BIT");
        C("DECLARE @t TABLE (code int) foo ‸", Server()).ShouldNotContain("BIT");
        C("DECLARE @a int, x ‸", Server()).ShouldNotContain("BIT");
        C("DECLARE @t TABLE (code int NOT ‸", Server()).ShouldNotContain("BIT");
        TSqlLanguage.Functions(new SqlDialect { Name = TSqlDialect.DialectName }).ShouldContain("regexp_like", "a SQL Server dialect of another class has every word");
        TSqlLanguage.ReleaseName(10).ShouldBe("2008");
        TSqlLanguage.ReleaseName(9).ShouldBe("9");
        TSqlLanguage.ReleaseName(18).ShouldBe("18");
    }

    [Fact]
    public void Odd_statements_inspections_and_layouts()
    {
        StatementAnalyzer.Analyze("UPDATE TOP (10)", TSqlDialects.Any).Target.ShouldBeNull();
        static List<SqlInspection> I(string sql, SqlDialect dialect) => [.. SqlInspections.Inspect(sql, dialect, null)];
        I("SELECT * FROM (SELECT a FROM t) d", TSqlDialects.Any).ShouldBeEmpty();
        I("CREATE VIEW v AS SELECT a FROM t ORDER BY a FOR", TSqlDialects.Any).Single().Id.ShouldBe(SqlInspections.OrderByInSubquery);
        I("SELECT CONCAT(a, LEFT(b, 2))", TSqlDialects.Any).ShouldBeEmpty();
        I("SELECT (SELECT a FROM t ORDER BY a FOR JSON PATH) j", TSqlDialects.Any).ShouldBeEmpty();
        I("SELECT * FROM (SELECT a FROM t ORDER BY a FOR BROWSE) d", TSqlDialects.Any).Single().Id.ShouldBe(SqlInspections.OrderByInSubquery);
        Parameters.DeclaredVariables("CREATE @a PROCEDURE p", TSqlDialects.Any).ShouldBeEmpty();
        Parameters.DeclaredVariables("CREATE PROCEDURE p @a int OUTPUT @b int AS SELECT 1", TSqlDialects.Any).ShouldBe(["@a"]);
        TSqlStatements.Split("SELECT 1 WITH [c] AS (SELECT 2) SELECT * FROM c", TSqlDialects.Any).Count.ShouldBe(2);
        TSqlStatements.Split("SELECT 1 WITH x y", TSqlDialects.Any).Count.ShouldBe(1);
        I("SELECT LEN(a, b)", new SqlDialect { Name = "t", OptionalTerminators = true }).Single().Detail.ShouldBe("1|2");
        I("SELECT RTRIM('xa', 'x')", TSqlDialects.Server("16.0.1")).ShouldBeEmpty();
        I("SELECT RTRIM('xa', 'x')", TSqlDialects.Server("15.0.1")).Single().Detail.ShouldBe("1|2");
        Parameters.DeclaredVariables("CREATE PROCEDURE [dbo].[p] @a int AS SELECT 1", TSqlDialects.Any).ShouldBe(["@a"]);
        Parameters.DeclaredVariables("CREATE PROCEDURE \"p\" @a int AS SELECT 1", TSqlDialects.Any).ShouldBe(["@a"]);
        TSqlStatements.Split("ALTER TABLE t ALTER", TSqlDialects.Any).Count.ShouldBe(1);
        TSqlStatements.Split("WITH [c] AS (SELECT 1 a) SELECT * FROM c", TSqlDialects.Any).Count.ShouldBe(1);
        TSqlStatements.Split("SELECT 1 WITH x", TSqlDialects.Any).Count.ShouldBe(1);
        SqlFormatter.Format("select 1\n-- @formatter:off\nselect   2", TSqlDialects.Any).ShouldBe("SELECT 1\n-- @formatter:off\nselect   2\n");
        SqlFormatter.Format("select 1 begin", TSqlDialects.Any).ShouldBe("SELECT 1\n\nBEGIN\n");
        SqlFormatter.Format("create procedure p @a int as select 1", TSqlDialects.Any, new FormatOptions { ParametersOnePerLine = true, UseTabs = true })
            .ShouldBe("CREATE PROCEDURE p\n\t@a INT\nAS\nSELECT 1\n");
    }
}
