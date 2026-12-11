using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Query Store as a user tunes a real database: the settings saved and the data purged; a query that got slower when
/// its index went away found in the regressed, top consuming, high variation and overall reports; its two plans
/// compared, the old one forced and unforced; the lock wait in the wait statistics; the query tracked per interval with
/// times local or in UTC; and its hints set and cleared.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class QueryStoreUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Setup = """
        CREATE TABLE dbo.t (id int IDENTITY PRIMARY KEY, n int NOT NULL, pad char(200) NOT NULL DEFAULT '');
        INSERT dbo.t (n) SELECT TOP (20000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 500 FROM sys.all_objects a CROSS JOIN sys.all_objects b;
        """;

    /// <summary>The query, with a variable so that it is not parameterized and keeps its marker.</summary>
    private const string Query = "DECLARE @n int = 7; SELECT COUNT(*) /* qsui_marker */ FROM dbo.t WHERE n = @n;";

    private static Task Shown(QueryStoreViewModel qs, Func<bool> done, string what) => Until(() => !qs.IsBusy && (done() || qs.StatusIsError), what);

    private static int RowOf(TextTable table, Func<string[], bool> match) =>
        table.Rows.Select((r, i) => (r, i)).First(x => match(x.r)).i;

    private static string N(long value) => value.ToString("#,0", CultureInfo.CurrentCulture);

    /// <summary>The application's work: fast with an index for a minute, slow without it the next, then blocked for a while.</summary>
    private async Task WorkloadAsync(string db)
    {
        var ct = TestContext.Current.CancellationToken;
        await Server.ExecuteAsync("CREATE INDEX ix_n ON dbo.t (n)", db);
        for (var i = 0; i < 3; i++)
        {
            await Server.RowsAsync(Query, db);
        }

        await Task.Delay(TimeSpan.FromSeconds(61 - DateTime.UtcNow.Second), ct);
        await Server.ExecuteAsync("DROP INDEX ix_n ON dbo.t", db);
        for (var i = 0; i < 3; i++)
        {
            await Server.RowsAsync(Query, db);
        }

        await using (var holder = new SqlConnection(Server.ConnectionString(db)))
        {
            await holder.OpenAsync(ct);
            await using var tran = (SqlTransaction)await holder.BeginTransactionAsync(ct);
            await using (var update = new SqlCommand("UPDATE dbo.t SET n = n + 1 WHERE id = 1", holder, tran))
            {
                await update.ExecuteNonQueryAsync(ct);
            }

            var blocked = Server.RowsAsync("SELECT n /* qsui_blocked */ FROM dbo.t WHERE id = 1", db);
            await Task.Delay(1500, ct);
            await tran.CommitAsync(ct);
            await blocked;
        }

        await Server.ExecuteAsync("EXEC sys.sp_query_store_flush_db", db);
    }

    [AvaloniaFact]
    [Feature("MONI-0097", "MONI-0098", "MONI-0099", "MONI-0100", "MONI-0101", "MONI-0102", "MONI-0103", "MONI-0104", "MONI-0105", "MONI-0106", "MONI-0108", "MONI-0109")]
    public async Task A_query_that_got_slower_is_found_compared_forced_tracked_and_hinted()
    {
        var db = await Server.NewDatabaseAsync("qsui", Setup);
        var first = await Server.NewDatabaseAsync("aaqs"); // listed first: the tab opens on it, and picking ours reads ours
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var qs = await OpenTool<QueryStoreViewModel>(h, u, "QueryStore.Menu");
                qs.Title.ShouldBe(Format("QueryStore.Title", "Ms"));

                // The database is picked from the list (the tab opened on another one).
                await Shown(qs, () => qs.Options is not null, "the first database's settings");
                qs.Database.ShouldNotBe(db);
                u.PickScrolling(T("Agent.Database"), db);
                await Shown(qs, () => qs.Database == db && qs.Options is not null, "the database's settings");

                // Settings: on, every query captured, one-minute intervals.
                u.Tab("QueryStore.Settings");
                u.Pick(T("QueryStore.Mode"), "READ_WRITE");
                u.Pick(T("QueryStore.CaptureMode"), "ALL");
                u.SetNumber(T("QueryStore.MaxStorage"), 100);
                u.SetNumber(T("QueryStore.StaleDays"), 10);
                u.SetNumber(T("QueryStore.FlushSeconds"), 60);
                u.Pick(T("QueryStore.IntervalMinutes"), "1");
                u.SetNumber(T("QueryStore.MaxPlans"), 50);
                u.Pick(T("QueryStore.SizeCleanup"), "OFF");
                u.Pick(T("QueryStore.SizeCleanup"), "AUTO");
                u.Check(T("QueryStore.WaitStats"), false);
                u.Check(T("QueryStore.WaitStats"));
                u.Click(u.Find<Button>(T("QueryStore.Save")));
                await Done(qs, T("QueryStore.Saved"));
                var saved = (await Rows("""
                    SELECT desired_state_desc, query_capture_mode_desc, max_storage_size_mb, stale_query_threshold_days, flush_interval_seconds, interval_length_minutes,
                      max_plans_per_query, size_based_cleanup_mode_desc, wait_stats_capture_mode_desc
                    FROM sys.database_query_store_options
                    """, db)).ShouldHaveSingleItem();
                saved.ShouldBe(["READ_WRITE", "ALL", 100L, 10L, 60L, 1L, 50L, "AUTO", "ON"]);
                qs.Options!.Actual.ShouldBe("READ_WRITE");
                h.Screenshot("sqlserver-query-store-settings");

                // What it recorded so far is purged, once the user agrees.
                u.Click(u.Find<Button>(T("QueryStore.Clear")));
                h.ViewModel.Confirm.Message.ShouldBe(Format("QueryStore.ClearConfirm", db));
                await No(h, u);
                qs.Status.ShouldNotBe(T("QueryStore.Cleared"));
                u.Click(u.Find<Button>(T("QueryStore.Clear")));
                h.ViewModel.Confirm.Message.ShouldBe(Format("QueryStore.ClearConfirm", db));
                await Yes(h, u);
                await Done(qs, T("QueryStore.Cleared"));

                await WorkloadAsync(db);
                var queryId = Convert.ToInt64(await Scalar(
                    "SELECT q.query_id FROM sys.query_store_query q JOIN sys.query_store_query_text t ON t.query_text_id = q.query_text_id WHERE t.query_sql_text LIKE N'%qsui[_]marker%'",
                    db), CultureInfo.InvariantCulture);
                bool IsOurs(string[] row) => row[0] == N(queryId);

                // Regressed: in the latest interval its reads are above those before.
                u.Tab("QueryStore.Reports");
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Regressed"));
                u.Pick(T("QueryStore.Metric"), T("QueryStore.Metric.LogicalReads"));
                u.Pick(T("QueryStore.Period"), Format("QueryStore.Hours", 1));
                await Shown(qs, () => qs.Table.Rows.Any(IsOurs), "the regressed query");
                qs.Table.Columns[^1].ShouldBe(T("QueryStore.Before"));
                var regressed = qs.Table.Rows.First(IsOurs);
                regressed[1].ShouldContain("qsui_marker");
                double.Parse(regressed[6], CultureInfo.CurrentCulture).ShouldBeGreaterThan(double.Parse(regressed[^1], CultureInfo.CurrentCulture));

                // Top consumers: two plans, six executions.
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Top"));
                await Shown(qs, () => qs.Table.Columns[^1] != T("QueryStore.Before") && qs.Table.Rows.Any(IsOurs), "the top consuming query"); // not the regressed table still shown
                var top = qs.Table.Rows.First(IsOurs);
                (top[3], top[4]).ShouldBe(("2", "6"));
                h.Screenshot("sqlserver-query-store");

                // Its plans, both compared side by side.
                var queries = u.Find<DataGrid>(T("QueryStore.Queries"));
                u.ClickCell(queries, RowOf(qs.Table, IsOurs), T("QueryStore.QueryId"));
                await Shown(qs, () => qs.SelectedQuery == queryId && qs.PlanTable.Rows.Count == 2, "the query's plans");
                var plans = u.Find<DataGrid>(T("QueryStore.Plans"));
                u.ClickCell(plans, 0, T("QueryStore.PlanId"));
                u.ClickCell(plans, 1, T("QueryStore.PlanId"), RawInputModifiers.Control);
                u.Click(u.Find<Button>(T("QueryStore.ShowPlans")));
                await Until(() => h.ViewModel.Factory.ActiveDocument is SqlPlanViewModel || qs.StatusIsError, "the plans");
                qs.StatusIsError.ShouldBeFalse(qs.Status);
                var compared = (SqlPlanViewModel)h.ViewModel.Factory.ActiveDocument!;
                compared.IsComparing.ShouldBeTrue();
                compared.Title.ShouldBe(Format("QueryStore.PlanTitle", queryId, qs.PlanTable.Rows[0][0]));
                compared.OtherTitle.ShouldBe(Format("QueryStore.PlanTitle", queryId, qs.PlanTable.Rows[1][0]));
                compared.Plan!.All.Count.ShouldBeGreaterThan(0);
                compared.Other!.All.Count.ShouldBeGreaterThan(0);
                u.Click(u.TabHeader(h, qs));
                Harness.Pump();

                // The scan plan forced: listed as forced, and in the forced plans report.
                var scanId = (await Rows($"SELECT plan_id FROM sys.query_store_plan WHERE query_id = {queryId} AND CONVERT(nvarchar(max), query_plan) NOT LIKE N'%ix[_]n%'", db))
                    .ShouldHaveSingleItem()[0];
                var scan = N(Convert.ToInt64(scanId, CultureInfo.InvariantCulture));
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Plans")), RowOf(qs.PlanTable, r => r[0] == scan), T("QueryStore.PlanId"));
                u.Click(u.Find<Button>(T("QueryStore.Force")));
                await Done(qs, Format("QueryStore.ForcedDone", scanId!, queryId));
                qs.PlanTable.Rows.Single(r => r[0] == scan)[1].ShouldBe(T("Common.Yes"));
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Forced"));
                await Shown(qs, () => qs.Table.Rows.Any(IsOurs), "the forced plan");
                qs.Table.Rows.Single(IsOurs)[2].ShouldBe(scan);

                // ... and unforced from that report.
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), RowOf(qs.Table, IsOurs), T("QueryStore.QueryId"));
                await Shown(qs, () => qs.SelectedQuery == queryId && qs.PlanTable.Rows.Count == 2, "the query's plans");
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Plans")), RowOf(qs.PlanTable, r => r[0] == scan), T("QueryStore.PlanId"));
                u.Click(u.Find<Button>(T("QueryStore.Unforce")));
                await Done(qs, Format("QueryStore.UnforcedDone", scanId!, queryId));
                (await Rows("SELECT COUNT(*) FROM sys.query_store_plan WHERE is_forced_plan = 1", db))[0][0].ShouldBe(0);
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Shown(qs, () => !qs.Table.Rows.Any(IsOurs), "no forced plan");

                // High variation: its reads went from an index seek to a scan.
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Variation"));
                await Shown(qs, () => qs.Table.Rows.Any(IsOurs), "the varying query");
                double.Parse(qs.Table.Rows.First(IsOurs)[8], CultureInfo.CurrentCulture).ShouldBeGreaterThan(0);

                // Overall, per interval; waits, by category.
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Overall"));
                await Shown(qs, () => qs.Table.Rows.Count >= 2, "two intervals");
                qs.Table.Columns[1].ShouldBe(T("QueryStore.PlanCount"));
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), 0, T("QueryStore.Start")); // an interval is no query: nothing to act on
                await Shown(qs, () => !qs.HasQuery, "no query");
                qs.PlanTable.Rows.ShouldBeEmpty();
                u.Find<Button>(T("QueryStore.ShowPlans")).IsEffectivelyEnabled.ShouldBeFalse();
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Waits"));
                await Shown(qs, () => qs.Table.Rows.Any(r => r[0] == "Lock"), "the lock wait");
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), RowOf(qs.Table, r => r[0] == "Lock"), T("Activity.Category"));
                qs.HasQuery.ShouldBeFalse();

                // Tracked from the top report: per interval and plan, times local then in UTC.
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Top"));
                await Shown(qs, () => qs.Table.Rows.Any(IsOurs), "the top consuming query");
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), RowOf(qs.Table, IsOurs), T("QueryStore.QueryId"));
                await Shown(qs, () => qs.SelectedQuery == queryId, "the query");
                u.Click(u.Find<Button>(T("QueryStore.Track")));
                await Shown(qs, () => qs.IsTracked && qs.Table.Rows.Count >= 2, "the tracked query");
                qs.TrackedId.ShouldBe(queryId);
                qs.Table.Rows.Select(r => r[1]).Distinct().Count().ShouldBe(2);
                qs.Table.Rows.ShouldAllBe(r => !r[0].EndsWith("UTC", StringComparison.Ordinal));
                u.Check(T("QueryStore.Utc"));
                await Shown(qs, () => qs.Table.Rows.All(r => r[0].EndsWith(" UTC", StringComparison.Ordinal)), "times in UTC");
                u.SetNumber(T("QueryStore.QueryId"), 999999);
                await Shown(qs, () => qs.Table.Rows.Count == 0, "an unknown query to have no intervals");
                u.SetNumber(T("QueryStore.QueryId"), queryId);
                await Shown(qs, () => qs.Table.Rows.Count >= 2, "the tracked query again");
                h.Screenshot("sqlserver-query-store-tracked");
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), 0, T("QueryStore.Start"));
                await Shown(qs, () => !qs.HasQuery, "no query");
                u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Top"));
                await Shown(qs, () => qs.Table.Rows.Any(IsOurs), "the top consuming query");
                u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), RowOf(qs.Table, IsOurs), T("QueryStore.QueryId"));
                await Shown(qs, () => qs.SelectedQuery == queryId, "the query");

                // Hints (SQL Server 2022 and later) set on the query, then cleared.
                var hints = u.Find<TextBox>(T("QueryStore.Hints"));
                if (Server.Major >= 16)
                {
                    u.TypeInto(hints, "OPTION (MAXDOP 1)");
                    u.Click(u.Find<Button>(T("QueryStore.SaveHints")));
                    await Done(qs, Format("QueryStore.HintsSaved", queryId));
                    ((string)(await Scalar($"SELECT query_hint_text FROM sys.query_store_query_hints WHERE query_id = {queryId}", db))!).ShouldContain("MAXDOP 1");

                    // Chosen again, the query shows the hints the server keeps.
                    u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Overall"));
                    await Shown(qs, () => qs.Table.Columns[1] == T("QueryStore.PlanCount"), "the overall report");
                    u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), 0, T("QueryStore.Start"));
                    await Shown(qs, () => !qs.HasQuery && qs.Hints.Length == 0, "no query");
                    u.Pick(T("QueryStore.Report"), T("QueryStore.Report.Top"));
                    await Shown(qs, () => qs.Table.Rows.Any(IsOurs), "the top consuming query");
                    u.ClickCell(u.Find<DataGrid>(T("QueryStore.Queries")), RowOf(qs.Table, IsOurs), T("QueryStore.QueryId"));
                    await Shown(qs, () => qs.SelectedQuery == queryId && qs.Hints.Contains("MAXDOP 1", StringComparison.Ordinal), "the query's hints");
                    hints = u.Find<TextBox>(T("QueryStore.Hints"));
                    u.TypeInto(hints, string.Empty);
                    u.Click(u.Find<Button>(T("QueryStore.SaveHints")));
                    await Done(qs, Format("QueryStore.HintsSaved", queryId));
                    (await Rows($"SELECT 1 FROM sys.query_store_query_hints WHERE query_id = {queryId}", db)).ShouldBeEmpty();
                }
                else
                {
                    hints.IsEffectivelyEnabled.ShouldBeFalse();
                }

                // Off again.
                u.Tab("QueryStore.Settings");
                u.Pick(T("QueryStore.Mode"), "OFF");
                u.Click(u.Find<Button>(T("QueryStore.Save")));
                await Done(qs, T("QueryStore.Saved"));
                qs.Options!.Actual.ShouldBe("OFF");
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(first);
            await Server.DropDatabaseAsync(db);
        }
    }
}
