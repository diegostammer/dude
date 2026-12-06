using System.Xml.Linq;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.Tests;

/// <summary>
/// The tuning advisor: workloads split and taken from the plan cache, Query Store or a trace table, plans read for
/// costs, missing indexes and statistics, a real workload analyzed with its recommendations rolled back, and hints
/// tried on a statement within a time budget.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class TuningAdvisorTests(SqlServerTestServer server)
{
    private const string Plan = """
        <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements>
          <StmtSimple StatementSubTreeCost="1.5"><QueryPlan>
            <MissingIndexes>
              <MissingIndexGroup Impact="90.5"><MissingIndex Database="[d]" Schema="[dbo]" Table="[t]">
                <ColumnGroup Usage="INEQUALITY"><Column Name="[b]" /></ColumnGroup>
                <ColumnGroup Usage="EQUALITY"><Column Name="[a]" /></ColumnGroup>
                <ColumnGroup Usage="INCLUDE"><Column Name="[c]" /></ColumnGroup>
              </MissingIndex></MissingIndexGroup>
              <MissingIndexGroup Impact="?"><MissingIndex Schema="[dbo]" Table="[t]"><ColumnGroup Usage="EQUALITY"><Column Name="[a]" /><Column Name="[b]" /></ColumnGroup></MissingIndex></MissingIndexGroup>
            </MissingIndexes>
            <Warnings><ColumnsWithNoStatistics><ColumnReference Schema="[dbo]" Table="[t]" Column="x" /><ColumnReference Column="y" /></ColumnsWithNoStatistics></Warnings>
            <RelOp><IndexScan><Object Index="[dude_ix_t_a_b]" /><Object Table="[t]" /></IndexScan></RelOp>
          </QueryPlan></StmtSimple>
          <StmtSimple StatementSubTreeCost="x" /><StmtSimple StatementSubTreeCost="0.25" /><StmtSimple />
        </Statements></Batch></BatchSequence></ShowPlanXML>
        """;

    [Fact]
    public void Workloads_are_split_and_made_to_compile()
    {
        TuningAdvisor.Split("USE db;\nGO\nSELECT 1\ngo -- next\n\n-- only a comment\nGO\nSELECT 2;\nGO").ShouldBe(["SELECT 1", "SELECT 2;"]);
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.Split(null!));
        TuningAdvisor.Declared("(@1 decimal(5,2),@2 int)SELECT @1, @2").ShouldBe("DECLARE @1 decimal(5,2),@2 int;\nSELECT @1, @2");
        TuningAdvisor.Declared("(@1 int").ShouldBe("(@1 int");
        TuningAdvisor.Declared("SELECT 1").ShouldBe("SELECT 1");
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.Declared(null!));
        TuningAdvisor.FromPlanCache("(@1 int)SELECT a FROM t WHERE b = @1", " SELECT a FROM t WHERE b = @1 ").ShouldBe("DECLARE @1 int;\nSELECT a FROM t WHERE b = @1");
        TuningAdvisor.FromPlanCache("(@1 int)SELECT 1", "(@1 int)SELECT 1").ShouldBe("(@1 int)SELECT 1");
        TuningAdvisor.FromPlanCache("SELECT 1; SELECT 2", "SELECT 2").ShouldBe("SELECT 2");
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.FromPlanCache(null!, ""));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.FromPlanCache("", null!));
        TuningAdvisor.PlanCacheQuery(5).ShouldContain("SELECT TOP (5) t.text AS batch");
        TuningAdvisor.QueryStoreQuery(7).ShouldContain("SELECT TOP (7) t.query_sql_text");
        TuningAdvisor.TraceTableQuery("dbo.[my trace]").ShouldBe("SELECT CAST(TextData AS nvarchar(max)) AS statement FROM [dbo].[my trace] WHERE EventClass IN (10, 12) AND TextData IS NOT NULL ORDER BY RowNumber;");
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.TraceTableQuery(null!));
        TuningAdvisor.WithHint(" SELECT 1; ", "").ShouldBe("SELECT 1;");
        TuningAdvisor.WithHint("SELECT 1", "MAXDOP 1").ShouldBe("SELECT 1\nOPTION (MAXDOP 1);");
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.WithHint(null!, ""));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.WithHint("", null!));
    }

    [Fact]
    public void Plans_give_costs_missing_indexes_statistics_and_the_indexes_they_use()
    {
        var plan = XDocument.Parse(Plan);
        TuningAdvisor.Cost(plan).ShouldBe(1.75);
        var missing = TuningAdvisor.MissingIndexes(plan);
        missing.Select(m => (m.Schema, m.Table, string.Join(",", m.Keys), string.Join(",", m.Include), m.Impact)).ShouldBe([("dbo", "t", "a,b", "c", 90.5), ("dbo", "t", "a,b", "", 0)]);
        missing[0].Name.ShouldBe("dude_ix_t_a_b");
        missing[0].Create.ShouldBe("CREATE NONCLUSTERED INDEX [dude_ix_t_a_b] ON [dbo].[t] ([a], [b]) INCLUDE ([c]);");
        missing[1].Create.ShouldBe("CREATE NONCLUSTERED INDEX [dude_ix_t_a_b] ON [dbo].[t] ([a], [b]);");
        var merged = TuningAdvisor.Merge([missing[1], missing[0], missing[0] with { Include = ["C", "d"] }]).ShouldHaveSingleItem();
        (merged.Impact, string.Join(",", merged.Include)).ShouldBe((90.5, "c,d"));
        new IndexRecommendation("s", new string('t', 130), ["a"], [], 1).Name.Length.ShouldBe(120);
        new IndexRecommendation("s", "t", ["a"], [], 1).Create.ShouldBe("CREATE NONCLUSTERED INDEX [dude_ix_t_a] ON [s].[t] ([a]);");
        new IndexRecommendation("s", "t", ["a"], ["b"], 1).Create.ShouldEndWith(" INCLUDE ([b]);");
        var statistics = TuningAdvisor.MissingStatistics(plan).ShouldHaveSingleItem();
        statistics.Create.ShouldBe("CREATE STATISTICS [dude_st_t_x] ON [dbo].[t] ([x]);");
        TuningAdvisor.IndexesUsed(plan, missing).ShouldBe(["dude_ix_t_a_b", "dude_ix_t_a_b"]);
        TuningAdvisor.IndexesUsed(plan, [new IndexRecommendation("dbo", "u", ["z"], [], 1)]).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.Cost(null!));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.MissingIndexes(null!));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.MissingStatistics(null!));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.IndexesUsed(null!, []));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.IndexesUsed(plan, null!));
        Should.Throw<ArgumentNullException>(() => TuningAdvisor.Merge(null!));
    }

    [Fact]
    public void Reports_sum_up_the_workload_and_hints()
    {
        var index = new IndexRecommendation("dbo", "t", ["a"], [], 80);
        var stats = new StatisticsRecommendation("dbo", "t", "x");
        var report = new TuningReport(
            [new TunedStatement(1, "SELECT 1", 4, 1, [index.Name]), new TunedStatement(2, "SELECT 2", 0, 0, []), new TunedStatement(3, "bad", 0, 0, [], "Invalid object")],
            [index], [stats], true);
        report.Improvement.ShouldBe(0.75);
        report.Statements[0].Improvement.ShouldBe(0.75);
        report.Statements[1].Improvement.ShouldBe(0);
        report.Script.ShouldBe(index.Create + "\n" + stats.Create);
        var summary = report.Summary();
        summary.ShouldContain("Statements analyzed: 2 of 3 (time budget reached)");
        summary.ShouldContain("Estimated improvement: 75.0");
        summary.ShouldContain("3\tnot analyzed: Invalid object");
        summary.ShouldContain("dude_ix_t_a\t1");
        new TuningReport([], [], [], false).Summary().ShouldContain("Statements analyzed: 0 of 0\n");
        new TuningReport([], [], [], false).Improvement.ShouldBe(0);

        new HintReport([new HintTrial("", 100), new HintTrial("A", 95), new HintTrial("B", 50), new HintTrial("C", 0, "no plan")], false).Best!.Hint.ShouldBe("B");
        new HintReport([new HintTrial("", 100), new HintTrial("A", 95)], false).Best.ShouldBeNull();
        new HintReport([new HintTrial("", 0, "bad"), new HintTrial("A", 5)], false).Best.ShouldBeNull();
    }

    [Fact]
    public async Task A_workload_is_analyzed_and_its_recommendations_rolled_back()
    {
        var db = await server.NewDatabaseAsync("tune", """
            ALTER DATABASE CURRENT SET AUTO_CREATE_STATISTICS OFF;
            CREATE TABLE dbo.orders (id int IDENTITY PRIMARY KEY, customer int NOT NULL, amount decimal(9, 2) NOT NULL, note nvarchar(100) NULL, pad char(200) NOT NULL DEFAULT 'x');
            INSERT dbo.orders (customer, amount, note) SELECT TOP (20000) ABS(CHECKSUM(NEWID())) % 500, ABS(CHECKSUM(NEWID())) % 1000, CONCAT(N'n', ABS(CHECKSUM(NEWID())) % 50) FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            CREATE TABLE dbo.customers (id int PRIMARY KEY, name nvarchar(50) NOT NULL);
            INSERT dbo.customers SELECT DISTINCT customer, CONCAT(N'c', customer) FROM dbo.orders;
            """);
        try
        {
            await using var connection = new SqlConnection(server.ConnectionString(db));
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            string[] workload =
            [
                "SELECT c.name, o.amount FROM dbo.orders o JOIN dbo.customers c ON c.id = o.customer WHERE o.customer = 7",
                "SELECT * FROM dbo.nothing_here",
                "(@1 int)SELECT c.name, SUM(o.amount) FROM dbo.orders o JOIN dbo.customers c ON c.id = o.customer WHERE o.customer = @1 GROUP BY c.name",
                "SELECT c.name, COUNT(*) FROM dbo.orders o JOIN dbo.customers c ON c.id = o.customer WHERE o.note = N'n3' AND o.amount > 5 GROUP BY c.name",
            ];
            var report = await TuningAdvisor.AnalyzeAsync(connection, workload, indexes: true, statistics: true, TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
            report.OutOfTime.ShouldBeFalse();
            report.Statements.Count.ShouldBe(4);
            report.Statements[1].Error.ShouldNotBeNull().ShouldContain("nothing_here");
            report.Statements[2].Text.ShouldStartWith("DECLARE @1 int;");
            var customer = report.Indexes.Single(i => i.Keys[0] == "customer");
            customer.Include.ShouldContain("amount");
            report.Statistics.ShouldContain(new StatisticsRecommendation("dbo", "customers", "name"));
            report.Statements[0].Uses.ShouldContain(customer.Name);
            report.Statements[0].After.ShouldBeLessThan(report.Statements[0].Before);
            report.Improvement.ShouldBeGreaterThan(0.3);

            // The indexes and statistics were only tried: nothing is left behind.
            (await server.ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE name LIKE N'dude_ix_%'", db)).ShouldBe(0);
            (await server.ScalarAsync("SELECT COUNT(*) FROM sys.stats WHERE name LIKE N'dude_st_%'", db)).ShouldBe(0);

            // Without recommendations to make, or out of time.
            var none = await TuningAdvisor.AnalyzeAsync(connection, workload, indexes: false, statistics: false, TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
            (none.Indexes.Count, none.Statistics.Count, none.Statements[0].After).ShouldBe((0, 0, none.Statements[0].Before));
            var late = await TuningAdvisor.AnalyzeAsync(connection, workload, indexes: true, statistics: true, TimeSpan.Zero, TestContext.Current.CancellationToken);
            (late.OutOfTime, late.Statements.Count).ShouldBe((true, 0));
            await Should.ThrowAsync<ArgumentNullException>(() => TuningAdvisor.AnalyzeAsync(null!, workload, true, true, TimeSpan.Zero, TestContext.Current.CancellationToken));
            await Should.ThrowAsync<ArgumentNullException>(() => TuningAdvisor.AnalyzeAsync(connection, null!, true, true, TimeSpan.Zero, TestContext.Current.CancellationToken));

            // Hints: each is tried; the ones that make no plan say so, and a change is rolled back.
            var hints = await TuningAdvisor.RecommendHintsAsync(connection, "SELECT COUNT(*) FROM dbo.orders a JOIN dbo.orders b ON a.id < b.id AND b.id < a.id + 3 WHERE a.id < 2000", TimeSpan.FromMinutes(2), runs: 2, TestContext.Current.CancellationToken);
            hints.OutOfTime.ShouldBeFalse();
            hints.Trials.Select(t => t.Hint).ShouldBe(TuningAdvisor.Hints);
            hints.Baseline.ShouldNotBeNull().Milliseconds.ShouldBeGreaterThan(0);
            hints.Trials.Single(t => t.Hint == "MERGE JOIN").Error.ShouldNotBeNull();
            var amount = await server.ScalarAsync("SELECT amount FROM dbo.orders WHERE id = 1", db);
            var update = await TuningAdvisor.RecommendHintsAsync(connection, "UPDATE dbo.orders SET amount = amount + 1 WHERE id = 1;", TimeSpan.FromMinutes(1), runs: 1, TestContext.Current.CancellationToken);
            update.Trials.Count.ShouldBe(TuningAdvisor.Hints.Count);
            (await server.ScalarAsync("SELECT amount FROM dbo.orders WHERE id = 1", db)).ShouldBe(amount);
            var timedOut = await TuningAdvisor.RecommendHintsAsync(connection, "SELECT 1", TimeSpan.Zero, cancellation: TestContext.Current.CancellationToken);
            (timedOut.OutOfTime, timedOut.Trials.Count).ShouldBe((true, 0));
            await Should.ThrowAsync<ArgumentNullException>(() => TuningAdvisor.RecommendHintsAsync(null!, "SELECT 1", TimeSpan.Zero, cancellation: TestContext.Current.CancellationToken));
            await Should.ThrowAsync<ArgumentNullException>(() => TuningAdvisor.RecommendHintsAsync(connection, null!, TimeSpan.Zero, cancellation: TestContext.Current.CancellationToken));

            // A server that refuses a recommended index mid-tuning fails the analysis and keeps nothing it tried.
            await server.ExecuteAsync("CREATE TRIGGER no_indexes ON DATABASE FOR CREATE_INDEX AS RAISERROR (N'No new indexes here.', 16, 1);", db);
            (await Should.ThrowAsync<SqlException>(() => TuningAdvisor.AnalyzeAsync(connection, workload, indexes: true, statistics: true, TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken)))
                .Message.ShouldContain("No new indexes here.");
            (await server.ScalarAsync("SELECT COUNT(*) FROM sys.indexes WHERE name LIKE N'dude_ix_%'", db)).ShouldBe(0);
            await server.ExecuteAsync("DROP TRIGGER no_indexes ON DATABASE;", db);

            // A hint whose error ends the transaction on the server leaves nothing to roll back.
            var aborted = await TuningAdvisor.RecommendHintsAsync(connection, "SET XACT_ABORT ON; SELECT 1 / 0", TimeSpan.FromMinutes(1), runs: 1, TestContext.Current.CancellationToken);
            aborted.Trials.ShouldAllBe(t => t.Error != null && t.Error.Contains("zero", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await server.DropDatabaseAsync(db);
        }
    }
}
