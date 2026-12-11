using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Query Store for secondary replicas in the Query Store tool: an availability group of two containers (no cluster),
/// Query Store on in the database and for its secondary replicas; a query that only the readable secondary runs shows
/// up in the reports when the secondary (or all replicas) is chosen in the replica drop-down, and not for the primary.
/// Another database, which has no secondary statistics, hides the drop-down and goes back to all replicas. A secondary
/// sends its statistics with its Query Store flush (every 15 minutes there, which it does not let the primary change),
/// so the test waits for them for up to 25 minutes.
/// </summary>
[Collection(SqlServerAgCollection.Name)]
public sealed class SqlServerQueryStoreReplicaUiTests(SqlServerAgServer server) : SqlServerToolUiTests(server)
{
    private SqlServerAgServer Group => (SqlServerAgServer)Server;

    private static Task Shown(QueryStoreViewModel qs, Func<bool> done, string what) => Until(() => !qs.IsBusy && (done() || qs.StatusIsError), what);

    [AvaloniaFact]
    [Feature("MONI-0107")]
    public async Task The_reports_show_the_statistics_of_the_replica_chosen()
    {
        await Group.EnsureGroupAsync();
        const string Db = SqlServerAgServer.Database;
        await Server.ExecuteAsync($"""
            ALTER DATABASE {Db} SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL, INTERVAL_LENGTH_MINUTES = 1);
            ALTER DATABASE {Db} FOR SECONDARY SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL);
            IF OBJECT_ID(N'dbo.t') IS NULL BEGIN CREATE TABLE dbo.t (id int PRIMARY KEY); INSERT dbo.t SELECT value FROM GENERATE_SERIES(1, 100); END;
            """, Db);
        var other = await Server.NewDatabaseAsync("qsone");
        await Server.ExecuteAsync("ALTER DATABASE CURRENT SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL);", other);

        // Work on each replica: the primary's query and the secondary's are told apart by their text.
        await BackupUserExtensions.UntilAsync(async () =>
        {
            for (var i = 0; i < 5; i++)
            {
                await Server.ExecuteAsync("SELECT COUNT(*) AS qs_on_primary FROM dbo.t;", Db);
                try
                {
                    await Group.OnSecondaryAsync("SELECT COUNT(*) AS qs_on_secondary FROM dbo.t;\nGO\nEXEC sys.sp_query_store_flush_db;", Db);
                }
                catch (Microsoft.Data.SqlClient.SqlException)
                {
                    // the table not on the secondary yet
                }
            }

            await Server.ExecuteAsync("EXEC sys.sp_query_store_flush_db;", Db);
            await Task.Delay(5000, TestContext.Current.CancellationToken);
            return await Server.ScalarAsync("""
                SELECT COUNT(*) FROM sys.query_store_runtime_stats rs JOIN sys.query_store_plan p ON p.plan_id = rs.plan_id
                JOIN sys.query_store_query q ON q.query_id = p.query_id JOIN sys.query_store_query_text t ON t.query_text_id = q.query_text_id
                WHERE rs.replica_group_id = 2 AND t.query_sql_text LIKE N'%qs[_]on[_]secondary%'
                """, Db) is > 0;
        }, "the secondary's statistics on the primary", 1500);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var qs = await OpenTool<QueryStoreViewModel>(h, u, "QueryStore.Menu");
                u.PickScrolling(T("Agent.Database"), Db);
                await Shown(qs, () => qs.Database == Db && qs.Replicas.Count == 3, "the replicas");
                qs.HasReplicas.ShouldBeTrue();
                qs.Replicas.Select(r => r.Label).ShouldBe([T("QueryStore.AllReplicas"), "PRIMARY", "SECONDARY"]);
                bool Shows(string marker) => qs.Table.Rows.Any(r => r[1].Contains(marker, StringComparison.Ordinal));

                // All replicas, then each one, in the top queries.
                await Shown(qs, () => Shows("qs_on_primary") && Shows("qs_on_secondary"), "both replicas' queries");
                u.Pick(T("QueryStore.Replica"), qs.Replicas[2].Label);
                await Shown(qs, () => Shows("qs_on_secondary") && !Shows("qs_on_primary"), "the secondary's queries only");
                h.Screenshot("mssql-query-store-replica");
                u.Pick(T("QueryStore.Replica"), qs.Replicas[1].Label);
                await Shown(qs, () => Shows("qs_on_primary") && !Shows("qs_on_secondary"), "the primary's queries only");

                // The other reports follow the replica too.
                u.Pick(T("QueryStore.Replica"), qs.Replicas[2].Label);
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Overall"));
                await Shown(qs, () => qs.Table.Rows.Count > 0, "the secondary's intervals");
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Waits"));
                await Shown(qs, () => !qs.IsBusy, "the secondary's waits");
                qs.StatusIsError.ShouldBeFalse(qs.Status);

                // A database without secondary statistics: nothing to choose, all replicas again.
                u.PickScrolling(T("Agent.Database"), other);
                await Shown(qs, () => qs.Database == other && qs.Replicas.Count <= 2, "the other database's replicas");
                qs.HasReplicas.ShouldBeFalse();
                qs.Replica.ShouldNotBeNull().Value.ShouldBeNull();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(other);
        }
    }
}
