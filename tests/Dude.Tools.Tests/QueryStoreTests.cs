using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Query Store's T-SQL on a live server: settings, the reports over a query that got slower, plans forced and hints.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class QueryStoreTests(SqlServerTestServer server)
{
    private const string Setup = """
        CREATE TABLE dbo.t (id int IDENTITY PRIMARY KEY, n int NOT NULL, pad char(200) NOT NULL DEFAULT '');
        INSERT dbo.t (n) SELECT TOP (20000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 500 FROM sys.all_objects a CROSS JOIN sys.all_objects b;
        """;

    private async Task<QueryStoreOptions> OptionsAsync(string db) => QueryStore.Options((await server.RowsAsync(QueryStore.OptionsQuery, db))[0]);

    [Fact]
    [Feature("MONI-0097", "MONI-0098", "MONI-0099", "MONI-0100", "MONI-0101", "MONI-0102", "MONI-0103", "MONI-0104", "MONI-0105", "MONI-0109")]
    public async Task Settings_reports_forcing_and_hints_work_on_a_query_that_got_slower()
    {
        var db = await server.NewDatabaseAsync("qs", Setup);
        var ct = TestContext.Current.CancellationToken;
        try
        {
            // Settings: on, capturing every query in one-minute intervals.
            var wanted = new QueryStoreOptions
            {
                Mode = "READ_WRITE",
                CaptureMode = "ALL",
                MaxStorageMb = 100,
                StaleQueryDays = 10,
                FlushSeconds = 60,
                IntervalMinutes = 1,
                MaxPlansPerQuery = 50,
                SizeCleanup = "AUTO",
                WaitStats = true,
            };
            await server.ExecuteAsync(QueryStore.Save(db, wanted));
            await server.ExecuteAsync(QueryStore.Clear(db));
            var read = await OptionsAsync(db);
            (read.Mode, read.Actual, read.CaptureMode, read.MaxStorageMb, read.StaleQueryDays, read.FlushSeconds, read.IntervalMinutes, read.MaxPlansPerQuery, read.SizeCleanup, read.WaitStats)
                .ShouldBe(("READ_WRITE", "READ_WRITE", "ALL", 100L, 10L, 60L, 1L, 50L, "AUTO", true));
            read.CurrentStorageMb.ShouldBeGreaterThanOrEqualTo(0);

            // Fast with an index in one interval, slow without it in the next.
            const string query = "DECLARE @n int = 7; SELECT COUNT(*) /* qs_marker */ FROM dbo.t WHERE n = @n;"; // a variable: no simple parameterization
            await server.ExecuteAsync("CREATE INDEX ix_n ON dbo.t (n)", db);
            for (var i = 0; i < 3; i++)
            {
                await server.RowsAsync(query, db);
            }

            await Task.Delay(TimeSpan.FromSeconds(61 - DateTime.UtcNow.Second), ct); // the next interval
            await server.ExecuteAsync("DROP INDEX ix_n ON dbo.t", db);
            for (var i = 0; i < 3; i++)
            {
                await server.RowsAsync(query, db);
            }

            // A query blocked for a while: a lock wait.
            await using (var holder = new Microsoft.Data.SqlClient.SqlConnection(server.ConnectionString(db)))
            {
                await holder.OpenAsync(ct);
                await using var tran = (Microsoft.Data.SqlClient.SqlTransaction)await holder.BeginTransactionAsync(ct);
                await using (var update = new Microsoft.Data.SqlClient.SqlCommand("UPDATE dbo.t SET n = n + 1 WHERE id = 1", holder, tran))
                {
                    await update.ExecuteNonQueryAsync(ct);
                }

                var blocked = server.RowsAsync("SELECT n /* qs_blocked */ FROM dbo.t WHERE id = 1", db);
                await Task.Delay(1500, ct);
                await tran.CommitAsync(ct);
                await blocked;
            }

            await server.ExecuteAsync(QueryStore.Flush, db);
            var from = DateTimeOffset.UtcNow.AddHours(-1);

            // Top consumers, for every metric.
            foreach (var metric in Enum.GetValues<QueryStoreMetric>())
            {
                (await server.RowsAsync(QueryStore.TopQuery(metric, from), db)).Select(QueryStore.Row).ShouldContain(r => r.Text.Contains("qs_marker", StringComparison.Ordinal), metric.ToString());
            }

            var top = (await server.RowsAsync(QueryStore.TopQuery(QueryStoreMetric.LogicalReads, from), db)).Select(QueryStore.Row).First(r => r.Text.Contains("qs_marker", StringComparison.Ordinal));
            (top.Plans, top.Executions).ShouldBe((2L, 6L));
            top.Total.ShouldBe(top.Average * 6, 0.01);
            top.Max.ShouldBeGreaterThan(top.Average);
            top.Object.ShouldBeEmpty();

            // It got slower: regressed; its reads vary: high variation.
            var regressed = (await server.RowsAsync(QueryStore.RegressedQuery(QueryStoreMetric.LogicalReads, from), db)).Select(QueryStore.Row).Single(r => r.QueryId == top.QueryId);
            regressed.Average.ShouldBeGreaterThan(regressed.Before);
            (await server.RowsAsync(QueryStore.VariationQuery(QueryStoreMetric.LogicalReads, from), db)).Select(QueryStore.Row).Single(r => r.QueryId == top.QueryId)
                .StdDev.ShouldBeGreaterThan(0);

            // The database per interval, the query per interval and plan, and the waits.
            (await server.RowsAsync(QueryStore.OverallQuery(from), db)).Select(QueryStore.Interval).Count().ShouldBeGreaterThanOrEqualTo(2);
            var tracked = (await server.RowsAsync(QueryStore.TrackedQuery(top.QueryId, from), db)).Select(QueryStore.Interval).ToList();
            tracked.Select(t => t.PlanId).Distinct().Count().ShouldBe(2);
            tracked.Sum(t => t.Executions).ShouldBe(6);
            tracked[0].Start.ShouldBeLessThan(tracked[^1].Start);
            tracked[^1].LogicalReads.ShouldBeGreaterThan(tracked[0].LogicalReads);
            var waits = (await server.RowsAsync(QueryStore.WaitsQuery(from), db)).Select(QueryStore.Wait).ToList();
            waits.ShouldAllBe(w => w.Category.Length > 0 && w.Queries > 0);
            waits.Single(w => w.Category == "Lock").WaitMs.ShouldBeGreaterThan(1000);

            // The primary's statistics only (replica group 1; a server without readable secondaries has no other), and a
            // replica the database has no statistics of.
            (await server.RowsAsync(QueryStore.ReplicasQuery, db)).ShouldHaveSingleItem().ShouldBe([1L, "PRIMARY"]);
            (await server.RowsAsync(QueryStore.TopQuery(QueryStoreMetric.LogicalReads, from, replica: 1), db)).Select(QueryStore.Row).ShouldContain(r => r.QueryId == top.QueryId);
            (await server.RowsAsync(QueryStore.RegressedQuery(QueryStoreMetric.LogicalReads, from, replica: 2), db)).ShouldBeEmpty();
            (await server.RowsAsync(QueryStore.OverallQuery(from, 2), db)).ShouldBeEmpty();
            (await server.RowsAsync(QueryStore.TrackedQuery(top.QueryId, from, 1), db)).Count.ShouldBe(tracked.Count);
            (await server.RowsAsync(QueryStore.WaitsQuery(from, 2), db)).ShouldBeEmpty(); // statistics not flushed yet included

            // The scan plan forced, listed, then unforced.
            var plans = (await server.RowsAsync(QueryStore.PlansQuery(top.QueryId), db)).Select(QueryStore.Plan).ToList();
            plans.Count.ShouldBe(2);
            plans.ShouldAllBe(p => !p.Forced && p.Executions == 3 && p.LastRun > DateTimeOffset.UtcNow.AddHours(-1) && p.ForceFailures == 0 && p.ForceFailureReason == string.Empty);
            QueryStorePlan? scan = null;
            foreach (var plan in plans)
            {
                var xml = (string)(await server.ScalarAsync(QueryStore.PlanXmlQuery(plan.PlanId), db))!;
                xml.ShouldContain("ShowPlanXML");
                scan = xml.Contains("ix_n", StringComparison.Ordinal) ? scan : plan;
            }

            scan.ShouldNotBeNull();
            await server.ExecuteAsync(QueryStore.Force(top.QueryId, scan.PlanId), db);
            var forced = (await server.RowsAsync(QueryStore.ForcedQuery, db)).Select(QueryStore.Forced).ShouldHaveSingleItem();
            (forced.QueryId, forced.PlanId, forced.Failures, forced.FailureReason).ShouldBe((top.QueryId, scan.PlanId, 0L, string.Empty));
            forced.Text.ShouldContain("qs_marker");
            (await server.RowsAsync(QueryStore.PlansQuery(top.QueryId), db)).Select(QueryStore.Plan).Single(p => p.PlanId == scan.PlanId).Forced.ShouldBeTrue();
            await server.ExecuteAsync(QueryStore.Unforce(top.QueryId, scan.PlanId), db);
            (await server.RowsAsync(QueryStore.ForcedQuery, db)).ShouldBeEmpty();

            // Hints, from SQL Server 2022.
            if (server.Major >= 16)
            {
                await server.ExecuteAsync(QueryStore.SetHints(top.QueryId, " OPTION (MAXDOP 1) "), db);
                ((string)(await server.ScalarAsync(QueryStore.HintsQuery(top.QueryId), db))!).ShouldContain("MAXDOP 1");
                await server.ExecuteAsync(QueryStore.SetHints(top.QueryId, " "), db);
                (await server.RowsAsync(QueryStore.HintsQuery(top.QueryId), db)).ShouldBeEmpty();
            }

            // Off again.
            await server.ExecuteAsync(QueryStore.Save(db, new QueryStoreOptions { Mode = "OFF" }));
            (await OptionsAsync(db)).Mode.ShouldBe("OFF");
        }
        finally
        {
            await server.DropDatabaseAsync(db);
        }
    }

    [Fact]
    public void Odd_settings_and_rows_are_refused_or_read_as_nothing()
    {
        new QueryStoreOptions().ShouldSatisfyAllConditions(
            o => o.Mode.ShouldBe("OFF"), o => o.Actual.ShouldBe("OFF"), o => o.CaptureMode.ShouldBe("AUTO"), o => o.MaxStorageMb.ShouldBe(1000),
            o => o.CurrentStorageMb.ShouldBe(0), o => o.StaleQueryDays.ShouldBe(30), o => o.FlushSeconds.ShouldBe(900), o => o.IntervalMinutes.ShouldBe(60),
            o => o.MaxPlansPerQuery.ShouldBe(200), o => o.SizeCleanup.ShouldBe("AUTO"), o => o.WaitStats.ShouldBeTrue());
        Should.Throw<ArgumentException>(() => QueryStore.Save("db", new QueryStoreOptions { Mode = "READ_WRITE", CaptureMode = "ALL); DROP TABLE x; --" }));
        Should.Throw<ArgumentException>(() => QueryStore.Save("db", new QueryStoreOptions { Mode = "ON" }));
        Should.Throw<ArgumentException>(() => QueryStore.Save("db", new QueryStoreOptions { Mode = "READ_ONLY", SizeCleanup = "x" }));
        QueryStore.Save("d]b", new QueryStoreOptions { Mode = "READ_ONLY", WaitStats = false }).ShouldContain("ALTER DATABASE [d]]b] SET QUERY_STORE = ON (OPERATION_MODE = READ_ONLY");
        QueryStore.Save("db", new QueryStoreOptions { Mode = "READ_ONLY", WaitStats = false }).ShouldContain("WAIT_STATS_CAPTURE_MODE = OFF");
        Should.Throw<ArgumentNullException>(() => QueryStore.Save("db", null!));
        Should.Throw<ArgumentNullException>(() => QueryStore.SetHints(1, null!));

        var options = QueryStore.Options([null, null, null, null, null, null, null, null, null, null, null]);
        (options.Mode, options.Actual, options.CaptureMode, options.MaxStorageMb, options.SizeCleanup, options.WaitStats).ShouldBe(("OFF", "OFF", "AUTO", 0L, "AUTO", false));
        QueryStore.Row([1L, "q", null, 1L, 2L, DBNull.Value, 1.5, 2, null, 0.5]).ShouldBe(new QueryStoreRow(1, "q", string.Empty, 1, 2, 0, 1.5, 2, 0) { Before = 0.5 });
        QueryStore.Row([null, null, null, null, null, null, null, null, null]).ShouldBe(new QueryStoreRow(0, string.Empty, string.Empty, 0, 0, 0, 0, 0, 0));
        var at = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);
        QueryStore.Interval([at, null, null, null, null, null, null, null]).Start.ShouldBe(new DateTimeOffset(at, TimeSpan.Zero));
        QueryStore.Interval(["not a time", 1L, 2L, 3.0, 4.0, 5.0, 6.0, 7.0]).ShouldBe(new QueryStoreInterval(default, 1, 2, 3, 4, 5, 6, 7));
        QueryStore.Wait([null, null, null]).ShouldBe(new QueryStoreWait(string.Empty, 0, 0));
        QueryStore.Forced([null, null, null, null, null, null]).ShouldBe(new QueryStoreForced(0, string.Empty, 0, 0, string.Empty, default));
        QueryStore.Plan([null, null, null, null, null, null, null]).ShouldBe(new QueryStorePlan(0, false, 0, 0, default));
        foreach (var parse in new Action[]
        {
            () => QueryStore.Options(null!), () => QueryStore.Row(null!), () => QueryStore.Interval(null!), () => QueryStore.Wait(null!), () => QueryStore.Forced(null!),
            () => QueryStore.Plan(null!),
        })
        {
            Should.Throw<ArgumentNullException>(parse);
        }
    }
}
