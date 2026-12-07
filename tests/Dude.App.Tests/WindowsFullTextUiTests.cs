using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Full-text search managed from the administration tab on SQL Server on Windows (DUDE_TEST_MSSQL_WINDOWS), which has
/// the full-text engine: a catalog made the default, an index on two columns with manual change tracking, populated in
/// full, from its tracked changes and incrementally (the table has a rowversion column), stopped, its tracking made
/// automatic, its population scheduled as an Agent job and unscheduled, disabled and enabled; the catalog populated and
/// scheduled as a whole, reorganized, rebuilt with another accent sensitivity; and both dropped. The searches find what
/// each population put in. Skipped without the server.
/// </summary>
[Collection(WindowsServerCollection.Name)]
public sealed class WindowsFullTextUiTests(WindowsTestServer server) : SqlServerToolUiTests(server)
{
    /// <summary>Clicks Refresh until the tab's list shows what is wanted.</summary>
    private static async Task RefreshUntil(User u, MsAdminViewModel admin, Func<bool> done, string what)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (true)
        {
            await Until(() => !admin.IsBusy, "the list");
            if (done())
            {
                return;
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, $"waiting for {what}: {string.Join(" | ", admin.Objects.Select(o => o.Detail))}");
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
        }
    }

    private async Task<int> Found(string db, string word) =>
        (int)(await Server.ScalarAsync($"SELECT COUNT(*) FROM dbo.docs WHERE CONTAINS((title, body), N'{word}')", db))!;

    [AvaloniaFact]
    [Feature("ADMN-0127")]
    public async Task Catalogs_and_indexes_are_made_populated_scheduled_and_dropped()
    {
        ((WindowsTestServer)Server).Require();
        var db = await Server.NewDatabaseAsync("ftw", """
            CREATE TABLE dbo.docs (id int NOT NULL CONSTRAINT pk_docs PRIMARY KEY, title nvarchar(100) NOT NULL, body nvarchar(max) NULL, version rowversion);
            INSERT dbo.docs (id, title, body) VALUES (1, N'Pens', N'Blue ink pens'), (2, N'Paper', N'White paper'), (3, N'Pads', N'Yellow sticky pads');
            """);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "fulltext-catalogs");
                await u.Database(admin, db);
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "docs_catalog");
                u.Check("AS DEFAULT");
                await u.RunForm(admin);

                // The index, with manual change tracking: nothing is searchable until a population runs.
                await u.Category(admin, "fulltext-indexes");
                await u.NewObject(admin);
                u.Pick(T("Import.Table"), "dbo.docs");
                u.Pick("KEY INDEX", "pk_docs");
                await u.Tick("title");
                await u.Tick("body");
                u.Pick("ON", "docs_catalog");
                u.Pick("CHANGE_TRACKING", "OFF, NO POPULATION");
                await u.RunForm(admin);
                var row = admin.Objects.ShouldHaveSingleItem();
                (row.Name, row["catalog"], row["key_index"], row["columns"], row["change_tracking"], row["stoplist"]).ShouldBe(("dbo.docs", "docs_catalog", "pk_docs", "title, body", "OFF", "SYSTEM"));

                // A full population.
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.Populate");
                u.Pick("POPULATION", "FULL");
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects[0]["population"] == "IDLE" && admin.Objects[0]["items"] == "3", "the full population");
                (await Found(db, "ink")).ShouldBe(1);

                // Manual tracking: a new row is searchable once the tracked changes are applied.
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.ChangeTracking");
                u.Pick("CHANGE_TRACKING", "MANUAL");
                await u.RunForm(admin);
                admin.Objects[0]["change_tracking"].ShouldBe("MANUAL");
                await Server.ExecuteAsync("INSERT dbo.docs (id, title, body) VALUES (4, N'Clips', N'Paper clips');", db);
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.Populate");
                u.Pick("POPULATION", "UPDATE");
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects[0]["population"] == "IDLE" && admin.Objects[0]["items"] == "4", "the tracked changes");
                (await Found(db, "clips")).ShouldBe(1);

                // An incremental population (the rowversion column says what changed), then stopped.
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.ChangeTracking");
                u.Pick("CHANGE_TRACKING", "OFF");
                await u.RunForm(admin);
                await Server.ExecuteAsync("UPDATE dbo.docs SET body = N'Red ink pens' WHERE id = 1;", db);
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.Populate");
                u.Pick("POPULATION", "INCREMENTAL");
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects[0]["population"] == "IDLE", "the incremental population");
                (await Found(db, "red")).ShouldBe(1);
                u.Select(admin, "dbo.docs");
                await u.Do(admin, "Ms.A.StopPopulation");
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.ChangeTracking");
                u.Pick("CHANGE_TRACKING", "AUTO");
                await u.RunForm(admin);
                admin.Objects[0]["change_tracking"].ShouldBe("AUTO");

                // The index's population on a schedule: an Agent job, shown on the index, then removed.
                u.Select(admin, "dbo.docs");
                await u.Act(admin, "Ms.A.SchedulePopulation");
                u.Pick("POPULATION", "INCREMENTAL");
                u.Pick(T("Ms.F.Schedule"), "WEEKLY");
                u.Fill(T("Ms.F.At"), "03:15");
                await u.RunForm(admin);
                admin.Objects[0]["schedule"].ShouldBe("SCHEDULED");
                var job = $"Full-text population: {db}.dbo.docs";
                (await Server.RowsAsync($"""
                    SELECT s.freq_type, s.active_start_time, c.name FROM msdb.dbo.sysjobs j JOIN msdb.dbo.sysjobschedules js ON js.job_id = j.job_id
                    JOIN msdb.dbo.sysschedules s ON s.schedule_id = js.schedule_id JOIN msdb.dbo.syscategories c ON c.category_id = j.category_id WHERE j.name = N'{job}'
                    """)).Single().ShouldBe([8, 31500, "Full-Text"]);
                await Server.ExecuteAsync($"EXEC msdb.dbo.sp_start_job @job_name = N'{job}';");
                for (var tries = 0; tries < 120 && await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysjobhistory h JOIN msdb.dbo.sysjobs j ON j.job_id = h.job_id WHERE j.name = N'{job}' AND h.step_id = 0 AND h.run_status = 1") is 0; tries++)
                {
                    await Task.Delay(1000, TestContext.Current.CancellationToken);
                }

                (await Server.ScalarAsync($"SELECT COUNT(*) FROM msdb.dbo.sysjobhistory h JOIN msdb.dbo.sysjobs j ON j.job_id = h.job_id WHERE j.name = N'{job}' AND h.step_id = 0 AND h.run_status = 1")).ShouldBe(1, "the scheduled job ran and succeeded");
                u.Select(admin, "dbo.docs");
                await u.Do(admin, "Ms.A.Unschedule");
                admin.Objects[0]["schedule"].ShouldBeEmpty();

                // Disabled and enabled.
                u.Select(admin, "dbo.docs");
                await u.Do(admin, "Design.Action.disable");
                admin.Objects[0]["state"].ShouldBe("DISABLED");
                u.Select(admin, "dbo.docs");
                await u.Do(admin, "Design.Action.enable");
                admin.Objects[0]["state"].ShouldBe("ENABLED");

                // The catalog: populated and scheduled as a whole, reorganized, rebuilt accent-insensitive.
                await u.Category(admin, "fulltext-catalogs");
                u.Select(admin, "docs_catalog");
                await u.Act(admin, "Ms.A.Populate");
                u.Pick("POPULATION", "FULL");
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects[0]["status"] == "IDLE", "the catalog's population");
                u.Select(admin, "docs_catalog");
                await u.Act(admin, "Ms.A.SchedulePopulation");
                u.Pick(T("Ms.F.Schedule"), "DAILY");
                await u.RunForm(admin);
                admin.Objects[0]["schedule"].ShouldBe("SCHEDULED");
                u.Select(admin, "docs_catalog");
                await u.Do(admin, "Ms.A.Unschedule");
                u.Select(admin, "docs_catalog");
                await u.Do(admin, "Design.Action.reorganize");
                u.Select(admin, "docs_catalog");
                await u.Act(admin, "Properties.Title");
                u.Pick("ACCENT_SENSITIVITY", "OFF");
                await u.RunForm(admin);
                await RefreshUntil(u, admin, () => admin.Objects[0]["accent"] == "ACCENT_SENSITIVITY = OFF" && admin.Objects[0]["status"] == "IDLE", "the rebuild");
                u.Select(admin, "docs_catalog");
                await u.Do(admin, "Design.Action.rebuild");
                h.Screenshot("mssql-fulltext-windows");

                // Dropped: the index, then its catalog.
                await u.Category(admin, "fulltext-indexes");
                u.Select(admin, "dbo.docs");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();
                await u.Category(admin, "fulltext-catalogs");
                u.Select(admin, "docs_catalog");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"""
                DECLARE @job sysname;
                DECLARE jobs CURSOR LOCAL FOR SELECT name FROM msdb.dbo.sysjobs WHERE name LIKE N'Full-text population: {db}.%';
                OPEN jobs; FETCH NEXT FROM jobs INTO @job;
                WHILE @@FETCH_STATUS = 0 BEGIN EXEC msdb.dbo.sp_delete_job @job_name = @job; FETCH NEXT FROM jobs INTO @job; END;
                """);
            await Server.DropDatabaseAsync(db);
        }
    }
}
