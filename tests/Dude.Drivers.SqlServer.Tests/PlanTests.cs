using Dude.Sdk.Plans;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Estimated and actual showplans from a live server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PlanTests(SqlServerFixture server)
{
    private static readonly SemaphoreSlim Once = new(1, 1);
    private static bool _created;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<SqlServerSession> OpenAsync()
    {
        await Once.WaitAsync(Ct);
        try
        {
            if (!_created)
            {
                await server.AdminAsync(
                    "DROP TABLE IF EXISTS dbo.plan_items; DROP TABLE IF EXISTS dbo.plan_groups; " +
                    "CREATE TABLE dbo.plan_groups (id int PRIMARY KEY, name nvarchar(20) NOT NULL); " +
                    "CREATE TABLE dbo.plan_items (id int IDENTITY PRIMARY KEY, grp int NOT NULL, code int NOT NULL, label varchar(40) NOT NULL); " +
                    "INSERT dbo.plan_groups SELECT TOP (50) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), N'g' FROM sys.all_objects; " +
                    "INSERT dbo.plan_items (grp, code, label) SELECT TOP (20000) ABS(CHECKSUM(NEWID())) % 50 + 1, ROW_NUMBER() OVER (ORDER BY (SELECT 1)), 'item' " +
                    "FROM sys.all_objects a CROSS JOIN sys.all_objects b; UPDATE STATISTICS dbo.plan_items",
                    "shop");
                _created = true;
            }
        }
        finally
        {
            Once.Release();
        }

        return await server.OpenAsync();
    }

    [Fact]
    public async Task The_estimated_plan_shows_the_operator_tree_without_running_the_query()
    {
        await using var session = await OpenAsync();
        var plan = await session.ExplainAsync(
            "SELECT g.name, COUNT(*) FROM dbo.plan_items i JOIN dbo.plan_groups g ON g.id = i.grp WHERE g.id = 7 GROUP BY g.name",
            new ExplainOptions(), Ct);
        plan.Analyzed.ShouldBeFalse();
        plan.RawFormat.ShouldBe("xml");
        plan.RawText.ShouldContain("ShowPlanXML");
        plan.ExecutionMs.ShouldBeNull();
        plan.PlanningMs.ShouldNotBeNull();
        var root = plan.Root;
        root.Operation.ShouldBe("SELECT");
        root.Details["Statement"].ShouldStartWith("SELECT g.name");
        root.TotalCost!.Value.ShouldBeGreaterThan(0);
        var nodes = root.Descendants().ToList();
        nodes.ShouldContain(n => n.Operation == "Clustered Index Seek" && n.Relation == "dbo.plan_groups" && n.Index != null);
        nodes.ShouldContain(n => n.Operation == "Clustered Index Scan" && n.Relation == "dbo.plan_items" && n.Details.ContainsKey("Predicate"));
        nodes.Where(n => n != root).ShouldAllBe(n => n.EstimatedRows != null && n.ActualRows == null);

        // SHOWPLAN_XML is off again: the session runs statements as before.
        (await RowsAsync(session, "SELECT 3"))[0][0].ShouldBe(3);
    }

    [Fact]
    public async Task The_actual_plan_runs_the_batch_and_rolls_its_changes_back()
    {
        await using var session = await OpenAsync();
        var plan = await session.ExplainAsync(
            "UPDATE dbo.plan_groups SET name = N'changed' WHERE id <= 10; SELECT COUNT(*) FROM dbo.plan_items WHERE grp <= 10",
            new ExplainOptions { Analyze = true }, Ct);
        plan.Analyzed.ShouldBeTrue();
        plan.Root.Operation.ShouldBe("Batch");
        plan.Root.Children.Select(c => c.Operation).ShouldBe(["UPDATE", "SELECT"]);
        plan.ExecutionMs.ShouldNotBeNull();
        var update = plan.Root.Children[0].Descendants().Single(n => n.Operation == "Clustered Index Update");
        update.ActualRows.ShouldBe(10);
        update.Loops.ShouldBe(1);
        var scan = plan.Root.Children[1].Descendants().First(n => n.Relation == "dbo.plan_items");
        scan.ActualRows!.Value.ShouldBeGreaterThan(0);
        scan.Details.ShouldContainKey("Actual logical reads");
        (await RowsAsync(session, "SELECT COUNT(*) FROM dbo.plan_groups WHERE name = N'changed'"))[0][0].ShouldBe(0);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        var statements = await OkAsync(session, "SELECT 1 AS plain");
        statements.OfType<ResultSetStarted>().Single().Columns[0].Name.ShouldBe("plain", "STATISTICS XML is off again");
    }

    [Fact]
    public async Task An_actual_plan_inside_an_open_transaction_rolls_back_to_a_savepoint()
    {
        await using var session = await OpenAsync();
        await OkAsync(session, "BEGIN TRANSACTION; UPDATE dbo.plan_groups SET name = N'kept' WHERE id = 1");
        await session.ExplainAsync("UPDATE dbo.plan_groups SET name = N'undone' WHERE id = 2", new ExplainOptions { Analyze = true }, Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        (await RowsAsync(session, "SELECT name FROM dbo.plan_groups WHERE id IN (1, 2) ORDER BY id")).Select(r => r[0]).ShouldBe(["kept", "g"]);
        await session.RollbackAsync(Ct);
    }

    [Fact]
    public async Task Missing_index_suggestions_become_index_statements()
    {
        await using var session = await OpenAsync();
        var trivial = await session.ExplainAsync("SELECT id, label FROM dbo.plan_items WHERE code = 12345", new ExplainOptions(), Ct);
        trivial.Root.Details.ShouldNotContainKey("Missing indexes", "trivial plans are not optimized far enough to ask for indexes");
        var plan = await session.ExplainAsync(
            "SELECT i.id, i.label, g.name FROM dbo.plan_items i JOIN dbo.plan_groups g ON g.id = i.grp WHERE i.code = 12345", new ExplainOptions(), Ct);
        var missing = plan.Root.Details["Missing indexes"];
        missing.ShouldStartWith("CREATE NONCLUSTERED INDEX [IX_suggested] ON [dbo].[plan_items] ([code])");
        missing.ShouldContain("-- impact ");
    }

    [Fact]
    public async Task A_batch_that_fails_to_compile_reports_the_error_and_leaves_the_options_off()
    {
        await using var session = await OpenAsync();
        await Should.ThrowAsync<SqlException>(() => session.ExplainAsync("SELECT * FROM dbo.no_such_table", new ExplainOptions(), Ct));
        await Should.ThrowAsync<SqlException>(() => session.ExplainAsync("SELECT * FROM dbo.no_such_table", new ExplainOptions { Analyze = true }, Ct));
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await OkAsync(session, "SELECT 1 AS plain")).OfType<ResultSetStarted>().Single().Columns[0].Name.ShouldBe("plain");
        await Should.ThrowAsync<InvalidOperationException>(() => session.ExplainAsync("SET NOCOUNT ON", new ExplainOptions { Analyze = true }, Ct));
    }
}
