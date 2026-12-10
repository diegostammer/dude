using Dude.Sdk.Plans;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Plans read from a live server in every format it has.</summary>
public abstract class PlanTests(ServerFixture server)
{
    private const string Query = "SELECT c.name, SUM(o.total) FROM pc c JOIN po o ON o.cid = c.id WHERE o.total > 1 GROUP BY c.name ORDER BY 2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<MySqlSession> PreparedAsync(ServerFixture server)
    {
        var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS pc, po");
        await OkAsync(session, "CREATE TABLE pc (id int PRIMARY KEY, name varchar(20)) ENGINE=InnoDB");
        await OkAsync(session, "CREATE TABLE po (id int PRIMARY KEY, cid int, total decimal(10,2), KEY ix (cid)) ENGINE=InnoDB");
        await OkAsync(session, "INSERT INTO pc VALUES (1, 'a'), (2, 'b')");
        await OkAsync(session, "INSERT INTO po VALUES (1, 1, 10), (2, 1, 20), (3, 2, 5)");
        return session;
    }

    [Fact]
    [Feature("MONI-0053")]
    public async Task Explains_in_the_traditional_table()
    {
        await using var session = await PreparedAsync(server);
        var plan = await session.ExplainAsync(Query + ";", new ExplainOptions { Format = "Traditional" }, Ct);
        plan.RawFormat.ShouldBe("text");
        plan.Analyzed.ShouldBeFalse();
        plan.RawText.ShouldStartWith("id\tselect_type\ttable");
        plan.Root.Operation.ShouldBe("Query");
        var reads = plan.Root.Children;
        reads.Select(r => r.Relation).ShouldBe(["o", "c"], ignoreOrder: true);
        // Each row's access type is named; which table drives the join, and whether the other is read through an index or
        // scanned into a join buffer, is the optimizer's choice (old versions scan tables this small).
        reads.ShouldAllBe(r => r.Details["select_type"] == "SIMPLE" && r.EstimatedRows > 0);
        reads.ShouldAllBe(r => r.Operation == MySqlSession.AccessName(r.Details["type"]));
        if (reads.SingleOrDefault(r => r.Operation.EndsWith("lookup", StringComparison.Ordinal)) is { } lookup)
        {
            lookup.Index.ShouldBe(lookup.Relation == "c" ? "PRIMARY" : "ix");
        }

        if (server.AtLeast(new Version(8, 0), null))
        {
            reads.Single(r => r.Relation == "c").Operation.ShouldBe("Unique index lookup");
        }
    }

    [Fact]
    [Feature("MONI-0053")]
    public async Task Explains_in_json_where_the_server_can()
    {
        await using var session = await PreparedAsync(server);
        if (!session.Server.Supports("explain-json"))
        {
            await Should.ThrowAsync<NotSupportedException>(() => session.ExplainAsync(Query, new ExplainOptions { Format = "json" }, Ct));
            (await session.ExplainAsync(Query, new ExplainOptions(), Ct)).RawFormat.ShouldBe("text", "without JSON the table is the default");
            return;
        }

        var plan = await session.ExplainAsync(Query, new ExplainOptions(), Ct);
        plan.RawFormat.ShouldBe("json");

        // MySQL 9 writes the iterator tree (JSON format version 2) by default; earlier servers write query blocks.
        if (plan.RawText.Contains("\"query_plan\"", StringComparison.Ordinal))
        {
            plan.Root.Operation.ShouldStartWith("Sort");
            plan.Root.Descendants().Single(n => n.Relation == "c").Index.ShouldBe("PRIMARY");
            plan.Root.Descendants().ShouldContain(n => n.Operation.StartsWith("Nested loop", StringComparison.Ordinal));
            return;
        }

        plan.Root.Operation.ShouldBe("Query block #1");
        var tables = plan.Root.Descendants().Where(n => n.Relation is not null).ToList();
        tables.Select(t => t.Relation).ShouldBe(["o", "c"], ignoreOrder: true);
        tables.ShouldAllBe(t => t.Index == null || t.Index == (t.Relation == "c" ? "PRIMARY" : "ix"), "old optimizers may scan both small tables");
        if (server.AtLeast(new Version(8, 0), null))
        {
            tables.Single(t => t.Relation == "c").Index.ShouldBe("PRIMARY");
        }

        // A join through an index is a nested loop; MariaDB joins two scanned tables with a join buffer (block-nl-join).
        plan.Root.Descendants().ShouldContain(n => n.Operation == "Nested loop" || n.Operation == "Block nl join");
    }

    [Fact]
    [Feature("MONI-0055")]
    public async Task Explains_as_a_tree_on_mysql_8()
    {
        await using var session = await PreparedAsync(server);
        if (!session.Server.Supports("explain-tree"))
        {
            (await Should.ThrowAsync<NotSupportedException>(() => session.ExplainAsync(Query, new ExplainOptions { Format = "tree" }, Ct))).Message.ShouldContain("'tree'");
            return;
        }

        var plan = await session.ExplainAsync(Query, new ExplainOptions { Format = "tree" }, Ct);
        plan.RawFormat.ShouldBe("text");
        plan.Analyzed.ShouldBeFalse();
        plan.Root.Operation.ShouldStartWith("Sort");
        var scan = plan.Root.Descendants().Single(n => n.Relation == "o");
        scan.Operation.ShouldBe("Table scan");
        scan.EstimatedRows.ShouldNotBeNull();

        // A join on columns without an index is a hash join from MySQL 8.0.18.
        var hash = await session.ExplainAsync("SELECT * FROM pc JOIN po ON po.total = pc.id", new ExplainOptions { Format = "tree" }, Ct);
        hash.Root.Descendants().Prepend(hash.Root).ShouldContain(n => n.Operation.Contains("hash join", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Analyze_measures_and_rolls_back_what_it_ran()
    {
        await using var session = await PreparedAsync(server);
        if (!session.Server.Supports("explain-analyze"))
        {
            await Should.ThrowAsync<NotSupportedException>(() => session.ExplainAsync(Query, new ExplainOptions { Analyze = true }, Ct));
            return;
        }

        var plan = await session.ExplainAsync(Query, new ExplainOptions { Analyze = true }, Ct);
        plan.Analyzed.ShouldBeTrue();
        plan.ExecutionMs.ShouldNotBeNull();
        plan.Root.Descendants().ShouldContain(n => n.ActualRows != null);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);

        // A measured UPDATE changes nothing in the end, in or out of a transaction.
        var update = "UPDATE po SET total = 0 WHERE id > 0";
        await session.ExplainAsync(update, new ExplainOptions { Analyze = true }, Ct);
        ((decimal)(await RowsAsync(session, "SELECT SUM(total) FROM po"))[0][0]!).ShouldBe(35m);
        await OkAsync(session, "START TRANSACTION");
        await OkAsync(session, "DELETE FROM po WHERE id = 3");
        await session.ExplainAsync(update, new ExplainOptions { Analyze = true }, Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Active, "the user's transaction stays open");
        ((decimal)(await RowsAsync(session, "SELECT SUM(total) FROM po"))[0][0]!).ShouldBe(30m, "only the measured statement is undone");
        await OkAsync(session, "ROLLBACK");
        await Should.ThrowAsync<ArgumentNullException>(() => session.ExplainAsync(null!, new ExplainOptions(), Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => session.ExplainAsync(Query, null!, Ct));
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlPlanTests(MySqlFixture server) : PlanTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbPlanTests(MariaDbFixture server) : PlanTests(server);

/// <summary>Plan parsing and statement choice, from recorded server output (no server needed).</summary>
public sealed class PlanParserTests
{
    private static ServerProfile Profile(string product, string version, params string[] features) => new()
    {
        Product = product,
        Version = Version.Parse(version),
        VersionText = version,
        Features = new HashSet<string>(features, StringComparer.OrdinalIgnoreCase),
    };

    [Fact]
    public void Reads_the_json_format_version_2_as_its_iterator_tree()
    {
        const string json = """
            {"query": "select 1", "query_type": "select", "json_schema_version": "2.0", "query_plan": {
              "operation": "Sort: sum(o.total)", "access_type": "sort", "sort_fields": ["sum(o.total)"], "inputs": [
                {"operation": "Nested loop inner join", "access_type": "join", "join_type": "inner join", "estimated_rows": 1.0, "estimated_total_cost": 0.9, "inputs": [
                  {"alias": "o", "table_name": "po", "operation": "Table scan on o", "access_type": "table", "estimated_rows": 3.0, "estimated_total_cost": 0.55,
                   "actual_rows": 3.0, "actual_loops": 2, "actual_first_row_ms": 0.01, "actual_last_row_ms": 0.04, "estimated_first_row_cost": 0.1},
                  {"table_name": "pc", "operation": "Single-row index lookup on c using PRIMARY (id = o.cid)", "index_name": "PRIMARY", "estimated_rows": 1.0},
                  "not an input"]},
                {"access_type": "x", "inputs": "none"}]}}
            """;
        var plan = MySqlSession.ParseJsonPlan(json, analyzed: true);
        plan.Analyzed.ShouldBeTrue();
        plan.Root.Operation.ShouldBe("Sort: sum(o.total)");
        plan.Root.Details["sort_fields"].ShouldBe("sum(o.total)");
        var join = plan.Root.Children[0];
        join.Details["join_type"].ShouldBe("inner join");
        join.TotalCost.ShouldBe(0.9);
        var scan = join.Children[0];
        (scan.Relation, scan.EstimatedRows, scan.ActualRows, scan.Loops, scan.ActualStartupMs, scan.ActualTotalMs, scan.StartupCost).ShouldBe(("o", 3.0, 3.0, 2L, 0.01, 0.04, 0.1));
        scan.Details.ShouldNotContainKey("table_name");
        var lookup = join.Children[1];
        (lookup.Relation, lookup.Index, lookup.Loops).ShouldBe(("pc", "PRIMARY", (long?)null));
        join.Children.Count.ShouldBe(2, "only objects are inputs");
        plan.Root.Children[1].Operation.ShouldBe("Operation", "a node without its text");
        plan.Root.Children[1].Children.ShouldBeEmpty();
    }

    [Fact]
    public void Chooses_the_explain_statement_by_version()
    {
        var mysql8 = Profile("MySQL", "8.4.0", "explain-json", "explain-tree", "explain-analyze");
        MySqlSession.ExplainStatement(mysql8, "SELECT 1", new ExplainOptions()).ShouldBe(("EXPLAIN FORMAT=JSON SELECT 1", "json"));
        MySqlSession.ExplainStatement(mysql8, "SELECT 1", new ExplainOptions { Format = "TREE" }).ShouldBe(("EXPLAIN FORMAT=TREE SELECT 1", "tree"));
        MySqlSession.ExplainStatement(mysql8, "SELECT 1", new ExplainOptions { Analyze = true, Format = "json" }).ShouldBe(("EXPLAIN ANALYZE SELECT 1", "tree"));
        MySqlSession.ExplainStatement(mysql8, "SELECT 1", new ExplainOptions { Format = "traditional" }).ShouldBe(("EXPLAIN FORMAT=TRADITIONAL SELECT 1", "traditional"));
        var mysql56 = Profile("MySQL", "5.6.51", "explain-json");
        MySqlSession.ExplainStatement(mysql56, "SELECT 1", new ExplainOptions { Format = "traditional" }).ShouldBe(("EXPLAIN EXTENDED SELECT 1", "traditional"));
        Should.Throw<NotSupportedException>(() => MySqlSession.ExplainStatement(mysql56, "SELECT 1", new ExplainOptions { Analyze = true })).Message.ShouldContain("MySQL 5.6.51");
        Should.Throw<NotSupportedException>(() => MySqlSession.ExplainStatement(mysql56, "SELECT 1", new ExplainOptions { Format = "tree" }));
        Should.Throw<NotSupportedException>(() => MySqlSession.ExplainStatement(mysql8, "SELECT 1", new ExplainOptions { Format = "xml" }));
        var mysql55 = Profile("MySQL", "5.5.62");
        MySqlSession.ExplainStatement(mysql55, "SELECT 1", new ExplainOptions()).ShouldBe(("EXPLAIN EXTENDED SELECT 1", "traditional"));
        Should.Throw<NotSupportedException>(() => MySqlSession.ExplainStatement(mysql55, "SELECT 1", new ExplainOptions { Format = "json" }));
        var maria = Profile("MariaDB", "10.0.38");
        MySqlSession.ExplainStatement(maria, "SELECT 1", new ExplainOptions()).ShouldBe(("EXPLAIN SELECT 1", "traditional"));
        var maria11 = Profile("MariaDB", "11.8.0", "explain-json", "explain-analyze");
        MySqlSession.ExplainStatement(maria11, "SELECT 1", new ExplainOptions { Analyze = true }).ShouldBe(("ANALYZE FORMAT=JSON SELECT 1", "json"));
    }

    [Fact]
    public void Names_access_types()
    {
        string?[] types = ["ALL", "index", "range", "ref", "eq_ref", "ref_or_null", "const", "system", "fulltext", "index_merge", "unique_subquery", "index_subquery", "hash", null, "odd"];
        types.Select(MySqlSession.AccessName).ShouldBe([
            "Full table scan", "Full index scan", "Index range scan", "Index lookup", "Unique index lookup", "Index lookup with nulls", "Single row", "Single row",
            "Full-text search", "Index merge", "Subquery index lookup", "Subquery index lookup", "Hash lookup", "Table", "odd",
        ]);
    }

    [Fact]
    public void Reads_the_traditional_table_and_mariadb_analyze_columns()
    {
        string[] columns = ["id", "select_type", "table", "type", "possible_keys", "key", "key_len", "ref", "rows", "r_rows", "filtered", "Extra"];
        var plan = MySqlSession.ParseTablePlan(columns, [
            [1L, "SIMPLE", "o", "ALL", "ix", null, null, null, 3L, 3.0, 100.0, "Using where"],
            [1L, "SIMPLE", "c", "eq_ref", "PRIMARY", "PRIMARY", "4", "shop.o.cid", "1", "n/a", 100.0, null],
        ]);
        plan.Analyzed.ShouldBeTrue();
        plan.RawText.Split('\n')[1].ShouldBe("1\tSIMPLE\to\tALL\tix\tNULL\tNULL\tNULL\t3\t3\t100\tUsing where");
        var scan = plan.Root.Children[0];
        scan.Operation.ShouldBe("Full table scan");
        scan.ActualRows.ShouldBe(3);
        scan.Details["extra"].ShouldBe("Using where");
        scan.Details.ShouldNotContainKey("key");
        var lookup = plan.Root.Children[1];
        lookup.Index.ShouldBe("PRIMARY");
        lookup.EstimatedRows.ShouldBe(1);
        lookup.ActualRows.ShouldBeNull("not a number");
        MySqlSession.ParseTablePlan(["id", "table"], []).Analyzed.ShouldBeFalse();
    }

    private const string MySqlJson = """
        {
          "query_block": {
            "select_id": 1,
            "cost_info": { "query_cost": "0.90" },
            "ordering_operation": {
              "using_filesort": true,
              "grouping_operation": {
                "using_temporary_table": true,
                "nested_loop": [
                  { "table": { "table_name": "o", "access_type": "ALL", "possible_keys": ["ix"], "rows_examined_per_scan": 3, "rows_produced_per_join": 1,
                      "filtered": "33.33", "cost_info": { "read_cost": "0.45", "eval_cost": "0.10", "prefix_cost": "0.55" }, "used_columns": ["id", "cid"],
                      "attached_condition": "(`shop`.`o`.`total` > 1.00)" } },
                  { "table": { "table_name": "c", "access_type": "eq_ref", "key": "PRIMARY", "rows_examined_per_scan": 1, "cost_info": { "prefix_cost": "0.90" } } }
                ]
              }
            },
            "union_result": { "using_temporary_table": true, "query_specifications": [ { "dependent": false, "select_id": 2, "table": { "message": "No tables used" } }, 5 ] },
            "flags": [1, 2]
          }
        }
        """;

    [Fact]
    public void Reads_mysql_json_plans()
    {
        var plan = MySqlSession.ParseJsonPlan(MySqlJson, analyzed: false);
        plan.RawFormat.ShouldBe("json");
        plan.Analyzed.ShouldBeFalse();
        plan.ExecutionMs.ShouldBeNull();
        plan.PlanningMs.ShouldBeNull();
        var root = plan.Root;
        root.Operation.ShouldBe("Query block #1");
        root.TotalCost.ShouldBe(0.90);
        root.Details["query_cost"].ShouldBe("0.90");
        root.Details["flags"].ShouldBe("1, 2");
        var ordering = root.Children[0];
        ordering.Operation.ShouldBe("Ordering operation");
        ordering.Details["using_filesort"].ShouldBe("true");
        var loop = ordering.Children[0].Children.Single();
        loop.Operation.ShouldBe("Nested loop");
        var scan = loop.Children[0];
        scan.Operation.ShouldBe("Full table scan");
        scan.Relation.ShouldBe("o");
        scan.EstimatedRows.ShouldBe(3);
        scan.TotalCost.ShouldBe(0.55);
        scan.Details["possible_keys"].ShouldBe("ix");
        scan.Details["used_columns"].ShouldBe("id, cid");
        scan.Details.ShouldNotContainKey("table_name");
        loop.Children[1].Index.ShouldBe("PRIMARY");
        var union = root.Children[1];
        union.Operation.ShouldBe("Union result");
        var specification = union.Children.Single();
        specification.Operation.ShouldBe("Query specifications", "an item with several properties is an operation itself");
        specification.Children.Single().Operation.ShouldBe("Table");
    }

    private const string MariaDbAnalyze = """
        {
          "query_optimization": { "r_total_time_ms": 0.048 },
          "query_block": {
            "select_id": 1,
            "cost": 0.0148,
            "r_loops": 1,
            "r_total_time_ms": 0.0709,
            "filesort": {
              "sort_key": "sum(o.total)",
              "r_loops": 1,
              "r_total_time_ms": 0.0057,
              "temporary_table": {
                "nested_loop": [
                  { "table": { "table_name": "o", "access_type": "ALL", "loops": 1, "r_loops": 1, "rows": 3, "r_rows": 3, "cost": 0.0113,
                      "r_table_time_ms": 0.0334, "filtered": 100, "r_filtered": 100 } },
                  { "table": { "table_name": "c", "access_type": "eq_ref", "key": "PRIMARY", "r_loops": 3, "rows": 1, "r_rows": 1,
                      "r_table_time_ms": "0.009", "r_engine_stats": { "pages_accessed": 2 } } },
                  { "table": { "table_name": "z", "access_type": "ALL", "r_loops": 0, "r_total_time_ms": 1, "rows": "many", "r_rows": null } }
                ]
              }
            }
          }
        }
        """;

    [Fact]
    public void Reads_mariadb_analyze_json_with_measurements()
    {
        var plan = MySqlSession.ParseJsonPlan(MariaDbAnalyze, analyzed: true);
        plan.Analyzed.ShouldBeTrue();
        plan.ExecutionMs.ShouldBe(0.0709);
        plan.PlanningMs.ShouldBe(0.048);
        plan.Root.TotalCost.ShouldBe(0.0148);
        plan.Root.Loops.ShouldBe(1);
        var sort = plan.Root.Children.Single();
        sort.Operation.ShouldBe("Filesort");
        sort.Details["sort_key"].ShouldBe("sum(o.total)");
        var tables = sort.Children.Single().Children.Single().Children;
        tables[0].ActualRows.ShouldBe(3);
        tables[0].ActualTotalMs.ShouldBe(0.0334);
        tables[0].TotalCost.ShouldBe(0.0113);
        tables[0].Details["r_filtered"].ShouldBe("100");
        tables[1].Loops.ShouldBe(3);
        tables[1].ActualTotalMs!.Value.ShouldBe(0.003, 1e-9, "the time per loop");
        tables[1].Children.Single().Operation.ShouldBe("R engine stats");
        tables[2].ActualTotalMs.ShouldBe(1, "no loops: the time as it is");
        tables[2].EstimatedRows.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => MySqlSession.ParseJsonPlan(null!, false));
        MySqlSession.ParseJsonPlan("""{"query_block": {}}""", false).Root.Operation.ShouldBe("Query block #");
        var sorted = MySqlSession.ParseJsonPlan("""{"query_block": {"select_id": 1, "ordering_operation": {"cost_info": {"sort_cost": "2.5"}, "r_total_time_ms": 4}}}""", true);
        sorted.Root.Children.Single().TotalCost.ShouldBe(2.5);
        sorted.Root.Children.Single().ActualTotalMs.ShouldBe(4, "no loops counted: the time as it is");
        var pair = MySqlSession.ParseJsonPlan("""{"query_block": {"select_id": 1, "steps": [{"a": {"x": 1}, "b": {"y": 2}}, {}]}}""", false);
        pair.Root.Children.Select(c => c.Operation).ShouldBe(["Steps", "Steps"], "items with several operations, or none, are operations themselves");
        pair.Root.Children[0].Children.Select(c => c.Operation).ShouldBe(["A", "B"]);
        var noTime = MySqlSession.ParseJsonPlan("""{"query_block": {"select_id": 1, "r_total_time_ms": "x"}}""", true);
        noTime.ExecutionMs.ShouldBeNull();
    }

    private const string Tree = """
        -> Sort: SUM(o.total)
            -> Table scan on <temporary>
                -> Aggregate using temporary table
                    -> Nested loop inner join  (cost=0.9 rows=1)
                        -> Filter: ((o.total > 1.00) and (o.cid is not null))  (cost=0.55 rows=1)
                            -> Table scan on o  (cost=0.55 rows=3)
                        -> Single-row index lookup on c using PRIMARY (id=o.cid)  (cost=0.35 rows=1)
        """;

    [Fact]
    public void Reads_tree_plans()
    {
        var plan = MySqlSession.ParseTreePlan(Tree);
        plan.Analyzed.ShouldBeFalse();
        plan.ExecutionMs.ShouldBeNull();
        var root = plan.Root;
        root.Operation.ShouldBe("Sort");
        root.Details["condition"].ShouldBe("SUM(o.total)");
        var temporary = root.Children.Single();
        temporary.Operation.ShouldBe("Table scan");
        temporary.Relation.ShouldBe("<temporary>");
        var join = temporary.Children.Single().Children.Single();
        join.Operation.ShouldBe("Nested loop inner join");
        join.TotalCost.ShouldBe(0.9);
        join.EstimatedRows.ShouldBe(1);
        join.Children.Count.ShouldBe(2);
        var filter = join.Children[0];
        filter.Operation.ShouldBe("Filter");
        filter.Details["condition"].ShouldBe("((o.total > 1.00) and (o.cid is not null))");
        filter.Children.Single().Relation.ShouldBe("o");
        var lookup = join.Children[1];
        lookup.Operation.ShouldBe("Single-row index lookup");
        lookup.Relation.ShouldBe("c");
        lookup.Index.ShouldBe("PRIMARY");
        lookup.Details["condition"].ShouldBe("(id=o.cid)");
        Should.Throw<ArgumentNullException>(() => MySqlSession.ParseTreePlan(null!));
        MySqlSession.ParseTreePlan(string.Empty).Root.Operation.ShouldBe("Query");
    }

    private const string Analyzed = """
        -> Sort: `SUM(o.total)`  (actual time=0.0624..0.0625 rows=2 loops=1)
            -> Filter: (o.total > 1.00
                and o.cid is not null)  (cost=0.55 rows=1) (actual time=0.0262..0.028 rows=3 loops=1)
                -> Index range scan on o using `ix` over (cid < 5)  (cost=0.55 rows=3) (never executed)
        -> Limit: 10 row(s)  (actual time=0.001..0.002 rows=0 loops=1)
        -> Materialize  (rows=4)
        """;

    [Fact]
    public void Reads_explain_analyze_with_measurements_and_several_roots()
    {
        var plan = MySqlSession.ParseTreePlan(Analyzed);
        plan.Analyzed.ShouldBeTrue();
        var root = plan.Root;
        root.Operation.ShouldBe("Query");
        root.Children.Select(c => c.Operation).ShouldBe(["Sort", "Limit", "Materialize"]);
        plan.ExecutionMs.ShouldBeNull("the synthetic root has no time");
        var sort = root.Children[0];
        sort.ActualStartupMs.ShouldBe(0.0624);
        sort.ActualTotalMs.ShouldBe(0.0625);
        sort.ActualRows.ShouldBe(2);
        sort.Loops.ShouldBe(1);
        var filter = sort.Children.Single();
        filter.Details["condition"].ShouldBe("(o.total > 1.00 and o.cid is not null)", "the wrapped line joins its node");
        filter.ActualRows.ShouldBe(3);
        var range = filter.Children.Single();
        range.Details["never_executed"].ShouldBe("true");
        range.Relation.ShouldBe("o");
        range.Index.ShouldBe("`ix`");
        range.Details["condition"].ShouldBe("over (cid < 5)");
        root.Children[2].EstimatedRows.ShouldBe(4);
        root.Children[2].TotalCost.ShouldBeNull();
        var single = MySqlSession.ParseTreePlan("-> Rows fetched before execution  (cost=0..0 rows=1) (actual time=0.1..0.2 rows=1 loops=1)\n");
        single.ExecutionMs.ShouldBe(0.2);
        single.Root.TotalCost.ShouldBe(0);
    }

    [Fact]
    public void Splits_tree_operations()
    {
        MySqlSession.SplitOperation("Table scan on t").ShouldBe(("Table scan", "t", null, null));
        MySqlSession.SplitOperation("Index lookup on c using idx (a=b)").ShouldBe(("Index lookup", "c", "idx", "(a=b)"));
        MySqlSession.SplitOperation("Filter: (x > 1)").ShouldBe(("Filter", null, null, "(x > 1)"));
        MySqlSession.SplitOperation("Filter: (a.x on b)").ShouldBe(("Filter", null, null, "(a.x on b)"), "an 'on' after the colon is part of the condition");
        MySqlSession.SplitOperation("Hash (x)").ShouldBe(("Hash", null, null, "(x)"));
        MySqlSession.SplitOperation("Stream results").ShouldBe(("Stream results", null, null, null));
        var odd = MySqlSession.TreeNode("Table scan on t  (cost=x rows=)");
        odd.TotalCost.ShouldBeNull();
        odd.EstimatedRows.ShouldBeNull();
        MySqlSession.TreeNode("Group (something else)").Details["condition"].ShouldBe("(something else)");
    }
}
