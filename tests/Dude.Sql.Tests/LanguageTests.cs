using Dude.Sdk.Metadata;
using Dude.Sql.Completion;
using Dude.Sql.Formatting;

namespace Dude.Sql.Tests;

public class FormatterTests
{
    private static string F(string sql, FormatOptions? options = null) => SqlFormatter.Format(sql, Dialects.Pg, options);

    [Fact]
    [Feature("EDIT-0032", "EDIT-0091", "EDIT-0105", "EDIT-0135", "EDIT-0036", "EDIT-0037")]
    public void Lays_out_queries_one_clause_per_line()
    {
        F("select id, name, count(*) from orders o join customers c on c.id = o.customer_id and c.active where o.total > 10 and o.status = 'paid' or o.vip group by id, name having count(*) > 1 order by 3 desc limit 10;")
            .ShouldBe("""
                SELECT id,
                    name,
                    count(*)
                FROM orders o
                JOIN customers c
                    ON c.id = o.customer_id
                    AND c.active
                WHERE o.total > 10
                    AND o.status = 'paid'
                    OR o.vip
                GROUP BY id,
                    name
                HAVING count(*) > 1
                ORDER BY 3 DESC
                LIMIT 10;

                """);
    }

    [Fact]
    [Feature("EDIT-0038", "EDIT-0040", "EDIT-0041")]
    public void Indents_subqueries_and_case_blocks()
    {
        F("SELECT a, CASE WHEN x > 1 THEN 'big' ELSE 'small' END AS size FROM (select a, x from t where y between 1 and 2) s WHERE a IN (1, 2)")
            .ShouldBe("""
                SELECT a,
                    CASE
                        WHEN x > 1 THEN 'big'
                        ELSE 'small'
                    END AS size
                FROM (
                    SELECT a,
                        x
                    FROM t
                    WHERE y BETWEEN 1 AND 2
                ) s
                WHERE a IN (1, 2)

                """);
    }

    [Fact]
    public void Formats_changes_and_ctes()
    {
        F("with recent as (select * from orders) insert into archive (id, total) select id, total from recent on conflict (id) do update set total = excluded.total returning id;")
            .ShouldBe("""
                WITH recent AS (
                    SELECT *
                    FROM orders
                )
                INSERT INTO archive (id, total)
                SELECT id,
                    total
                FROM recent
                ON CONFLICT (id) DO UPDATE SET total = excluded.total
                RETURNING id;

                """);
        F("update t set a = 1, b = 2 where id = 3; delete from t where id = 4").ShouldBe("""
            UPDATE t
            SET a = 1,
                b = 2
            WHERE id = 3;

            DELETE FROM t
            WHERE id = 4

            """);
        F("insert into t default values; values (1, 'a'), (2, 'b'); table t").ShouldBe("INSERT INTO t DEFAULT VALUES;\n\nVALUES (1, 'a'),\n    (2, 'b');\n\nTABLE t\n");
        F("select key, name from t").ShouldBe("SELECT key,\n    name\nFROM t\n");
        F("select a.b::int, arr[1], f(x), 'it''s' from s.t union all select 1, 2, 3, 4 from x left outer join y using (id) cross join z")
            .ShouldBe("""
                SELECT a.b::INT,
                    arr[1],
                    f(x),
                    'it''s'
                FROM s.t
                UNION ALL
                SELECT 1,
                    2,
                    3,
                    4
                FROM x
                LEFT OUTER JOIN y USING (id)
                CROSS JOIN z

                """);
    }

    [Fact]
    [Feature("EDIT-0034", "EDIT-0117", "EDIT-0033", "EDIT-0035")]
    public void Follows_the_code_style_and_leaves_marked_fragments_alone()
    {
        var style = new FormatOptions { KeywordCase = WordCase.Lower, IdentifierCase = WordCase.Upper, IndentSize = 2, LeadingCommas = true, BreakBeforeLogicalOperators = false, BlankLineBetweenStatements = false };
        F("SELECT a, b FROM t WHERE x AND y; SELECT 1", style).ShouldBe("select A\n  , B\nfrom T\nwhere X and Y;\nselect 1\n");
        F("SELECT a, b FROM t", new FormatOptions { OneItemPerLine = false, UseTabs = true }).ShouldBe("SELECT a, b\nFROM t\n");
        F("SELECT a FROM t WHERE (SELECT 1)", new FormatOptions { UseTabs = true }).ShouldBe("SELECT a\nFROM t\nWHERE (\n\tSELECT 1\n)\n");
        F("select 1;\n-- @formatter:off\nselect   keep,\n   this from t;\n-- @formatter:on\nselect 2").ShouldBe("SELECT 1;\n-- @formatter:off\nselect   keep,\n   this from t;\n-- @formatter:on\n\nSELECT 2\n");
        F("select 1; -- @formatter:off\nselect  x").ShouldBe("SELECT 1;\n-- @formatter:off\nselect  x\n");
        F("select a -- why\n, b from t").ShouldBe("SELECT a -- why\n    ,\n    b\nFROM t\n");
        F("select /* inline */ a from t").ShouldBe("SELECT /* inline */ a\nFROM t\n");
        F("-- only a comment").ShouldBe("-- only a comment\n");
        F("-- note\nselect a and b, x = (1), (2) from t").ShouldBe("-- note\nSELECT a AND b,\n    x = (1),\n    (2)\nFROM t\n");
        F("-- @formatter:off\nselect  x").ShouldBe("-- @formatter:off\nselect  x\n");
        F("insert into \"T\" (a) values (1)").ShouldBe("INSERT INTO \"T\" (a)\nVALUES (1)\n");
        F("insert into t (a) select (1)").ShouldBe("INSERT INTO t (a)\nSELECT (1)\n");
    }

    [Fact]
    public void Keeps_the_layout_of_ddl_and_other_statements()
    {
        F("create table t (\n  id int primary key,\n  name text\n);\nbegin;").ShouldBe("CREATE TABLE t (\n  id INT PRIMARY KEY,\n  name TEXT\n);\n\nBEGIN;\n");
        F("create function f() returns int as $$ select   1 $$ language sql").ShouldBe("CREATE FUNCTION f() RETURNS INT AS $$ select   1 $$ LANGUAGE sql\n");
        F("   ").ShouldBe(string.Empty);
        F("").ShouldBe(string.Empty);
        F("select (1").ShouldBe("SELECT (1\n");
        F("select 1)").ShouldBe("SELECT 1)\n");
        Should.Throw<ArgumentNullException>(() => SqlFormatter.Format(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => SqlFormatter.Format("x", null!));
    }

    [Fact]
    [Feature("EDIT-0154")]
    public void Minifies()
    {
        SqlFormatter.Minify("SELECT a,  b -- c\nFROM /* x */ t\nWHERE a >= - 1 AND s = 'x  y'", Dialects.Pg).ShouldBe("SELECT a,b FROM t WHERE a >= - 1 AND s = 'x  y'");
        Should.Throw<ArgumentNullException>(() => SqlFormatter.Minify(null!, Dialects.Pg));
        Should.Throw<ArgumentNullException>(() => SqlFormatter.Minify("x", null!));
    }
}

public class CompletionTests
{
    private static readonly DbObject Database = Build();

    private static DbObject Build()
    {
        var db = new DbObject(ObjectKind.Database, "shop");
        var pub = db.Add(new DbObject(ObjectKind.Schema, "public"));
        var customers = pub.Add(new DbObject(ObjectKind.Table, "customers"));
        customers.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("bigint", false, 1) });
        customers.Add(new DbObject(ObjectKind.Column, "email") { Column = new ColumnDetails("text", false, 2) });
        var orders = pub.Add(new DbObject(ObjectKind.Table, "orders"));
        orders.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("bigint", false, 1) });
        orders.Add(new DbObject(ObjectKind.Column, "customer_id") { Column = new ColumnDetails("bigint", false, 2) });
        orders.Add(new DbObject(ObjectKind.Column, "Total") { Column = new ColumnDetails("numeric", true, 3) });
        orders.Add(new DbObject(ObjectKind.ForeignKey, "orders_customer_fk") { Key = new KeyDetails(["customer_id"]) { ReferencedSchema = "public", ReferencedTable = "customers", ReferencedColumns = ["id"] } });
        pub.Add(new DbObject(ObjectKind.View, "big_orders"));
        pub.Add(new DbObject(ObjectKind.Function, "order_total") { Routine = new RoutineDetails("p_id bigint", "numeric") });
        pub.Add(new DbObject(ObjectKind.Function, "opaque"));
        pub.Add(new DbObject(ObjectKind.ForeignTable, "remote_orders"));
        var sales = db.Add(new DbObject(ObjectKind.Schema, "sales"));
        var leads = sales.Add(new DbObject(ObjectKind.Table, "leads"));
        leads.Add(new DbObject(ObjectKind.Column, "score"));
        db.Add(new DbObject(ObjectKind.Schema, "pg_catalog") { IsSystem = true }).Add(new DbObject(ObjectKind.Table, "pg_class"));
        return db;
    }

    /// <summary>Completes at the "|" marker.</summary>
    private static CompletionResult C(string textWithCaret, string? schema = "public")
    {
        var caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        return new CompletionEngine(Dialects.Pg).Complete(textWithCaret.Remove(caret, 1), caret, Database, schema);
    }

    private static List<string> Labels(CompletionResult result) => [.. result.Items.Select(i => i.Label)];

    [Fact]
    [Feature("EDIT-0239", "UIUX-0019")]
    public void Suggests_tables_after_from_and_columns_in_expressions()
    {
        Labels(C("SELECT * FROM |")).ShouldContain("customers");
        Labels(C("SELECT * FROM |")).ShouldContain("big_orders");
        Labels(C("SELECT * FROM |")).ShouldNotContain("pg_class");
        var other = C("SELECT * FROM |").Items.Single(i => i.Label == "leads");
        other.InsertText.ShouldBe("sales.leads");
        C("SELECT * FROM |").Items.Single(i => i.Label == "sales").Kind.ShouldBe(CompletionKind.Schema);
        C("SELECT * FROM cu|").Items[0].Label.ShouldBe("customers");

        var columns = C("SELECT | FROM orders o");
        columns.Items.Where(i => i.Kind == CompletionKind.Column).Select(i => i.InsertText).ShouldBe(["customer_id", "id", "\"Total\""]);
        columns.Items.ShouldContain(i => i.Kind == CompletionKind.Alias && i.Label == "o");
        columns.Items.ShouldContain(i => i.Label == "order_total" && i.Detail == "(p_id bigint) → numeric");
        columns.Items.ShouldContain(i => i.Kind == CompletionKind.Function && i.Label == "now");
        columns.Items.ShouldContain(i => i.Label == "WHERE");

        var two = C("SELECT * FROM orders o JOIN customers c ON true WHERE em|");
        two.Items[0].InsertText.ShouldBe("c.email");
        two.ReplaceLength.ShouldBe(2);
    }

    [Fact]
    public void Completes_after_qualifiers()
    {
        Labels(C("SELECT o.| FROM orders o")).ShouldBe(["customer_id", "id", "Total"]);
        Labels(C("SELECT orders.| FROM orders")).ShouldBe(["customer_id", "id", "Total"]);
        Labels(C("SELECT * FROM sales.|")).ShouldBe(["leads"]);
        Labels(C("SELECT * FROM public.|")).ShouldContain("order_total");
        Labels(C("SELECT public.orders.| FROM public.orders")).ShouldBe(["customer_id", "id", "Total"]);
        Labels(C("SELECT x.| FROM nothing x")).ShouldBeEmpty();
        Labels(C("SELECT \"o\".T| FROM orders \"o\""))[0].ShouldBe("Total", "prefix matches rank before fuzzy ones");
    }

    [Fact]
    public void Handles_quoting_aliases_nesting_and_unknown_names()
    {
        Labels(C("SELECT * FROM \"cu|"))[0].ShouldBe("customers");
        C("SELECT * FROM |").Items.Single(i => i.Label == "remote_orders").Kind.ShouldBe(CompletionKind.Table);
        C("SELECT | FROM orders").Items.Single(i => i.Label == "opaque").Detail.ShouldBeNull();
        Labels(C("SELECT \"order\".| FROM orders AS \"order\"")).ShouldBe(["customer_id", "id", "Total"]);
        Labels(C("SELECT (1).|")).ShouldContain("now");
        Labels(C("SELECT nothing.|")).ShouldBeEmpty();
        Labels(C("SELECT * FROM t WHERE f(x) = |")).ShouldContain("now");
        Labels(C("SELECT coalesce(|")).ShouldContain("now");
        C("SELECT * FROM unknown u JOIN orders o ON |").Items.ShouldNotContain(i => i.Kind == CompletionKind.JoinCondition);
        Labels(C("WITH RECURSIVE tree AS (SELECT 1 AS node) SELECT t.| FROM tree t")).ShouldBe(["node"]);
        Labels(C("WITH x AS (SELECT f(1) AS v) SELECT | FROM x")).ShouldContain("v");
        Labels(C("WITH x AS (SELECT 1, a FROM t) SELECT x.| FROM x")).ShouldBe(["a"]);
        Labels(C("WITH x AS (SELECT 1) SELECT x.| FROM x")).ShouldBeEmpty();
        Labels(C("WITH |")).ShouldContain("now");
        Labels(C("WITH select |")).ShouldContain("now");
        Labels(C("WITH \"Q\" AS (SELECT 1 AS z) SELECT q.| FROM \"Q\" q")).ShouldBe(["z"]);
        Labels(C("CREATE TABLE IF NOT EXISTS;\nCREATE TABLE y;\nCREATE TABLE z (a int);\nSELECT | FROM z")).ShouldContain("a");
    }

    [Fact]
    [Feature("CODE-0148")]
    public void Knows_tables_created_and_ctes_defined_in_the_script()
    {
        const string script = "CREATE TABLE IF NOT EXISTS draft (id int, note text, CONSTRAINT pk PRIMARY KEY (id), price numeric(10, 2));\nSELECT | FROM draft";
        Labels(C(script)).Where(l => l is "id" or "note" or "price").ShouldBe(["id", "note", "price"]);
        Labels(C("CREATE TABLE draft (id int);\nSELECT * FROM |")).ShouldContain("draft");
        Labels(C("WITH totals AS (SELECT customer_id, sum(x) AS amount FROM orders GROUP BY 1), other AS (SELECT 1 one) SELECT t.| FROM totals t"))
            .ShouldBe(["amount", "customer_id"]);
        Labels(C("WITH c AS (SELECT a, (SELECT 1) AS b FROM t) SELECT | FROM c")).ShouldContain("b");
        Labels(C("CREATE TABLE x AS SELECT 1;\nCREATE VIEW v AS SELECT 1;\nCREATE TABLE y (a int\nSELECT * FROM |")).ShouldNotContain("x");
    }

    [Fact]
    public void Suggests_join_conditions_insert_columns_and_statement_starts()
    {
        var on = C("SELECT * FROM orders o JOIN customers c ON |");
        on.Items[0].Label.ShouldBe("o.customer_id = c.id");
        on.Items[0].Kind.ShouldBe(CompletionKind.JoinCondition);
        C("SELECT * FROM customers c JOIN orders o ON |").Items[0].Label.ShouldBe("o.customer_id = c.id");
        C("SELECT * FROM orders ON |").Items.ShouldNotContain(i => i.Kind == CompletionKind.JoinCondition);
        Labels(C("INSERT INTO orders (|")).ShouldBe(["customer_id", "id", "Total"]);
        Labels(C("INSERT INTO orders (id, |")).ShouldContain("customer_id");
        Labels(C("INSERT INTO orders (id) VALUES (|")).ShouldContain("now", "inside VALUES the general expression context applies");
        Labels(C("|")).ShouldContain("SELECT");
        Labels(C("sel|")).ShouldBe(["SELECT"]);
        Labels(C("SELECT * FROM orders o |")).ShouldContain("WHERE");
        Labels(C("SELECT * FROM (|")).ShouldBe(["SELECT", "VALUES", "WITH"]);
        Labels(C("SELECT * FROM t WHERE id IN (|")).ShouldContain("SELECT");
        Labels(C("SELECT * FROM ONLY |")).ShouldContain("orders");
        Labels(C("UPDATE ONLY orders SET |")).ShouldContain("Total");
        C("SELECT 1; SELECT * FROM |", schema: null).Items.Single(i => i.Label == "orders").InsertText.ShouldBe("public.orders");
        new CompletionEngine(Dialects.Pg).Complete("SELECT |", 7, null).Items.ShouldContain(i => i.Label == "now");
        new CompletionEngine(Dialects.Pg).Complete("SELECT 1", 999, Database).Items.ShouldNotBeEmpty();
        Should.Throw<ArgumentNullException>(() => new CompletionEngine(Dialects.Pg).Complete(null!, 0, Database));
    }
}
