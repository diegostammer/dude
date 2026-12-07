using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Data collection as a user sets it up from the data source's SQL Server tools, against msdb's real data collector:
/// the management data warehouse created from the server's own instmdw.sql and chosen with a cache, the collector
/// enabled and disabled, a collection set's mode and retention changed, a set collected now, started and stopped, and
/// the warehouse's reports (server activity, disk usage, query statistics) read over two windows from snapshots
/// stored as the collector stores them. On Linux the collection jobs cannot run SSIS, so the reports' rows are put in
/// the warehouse by the test; the live collection runs on Windows (DUDE_TEST_MSSQL_WINDOWS).
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class DataCollectorUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    /// <summary>Two snapshots, three hours and ten minutes old, of a database growing, a wait, a counter and a query.</summary>
    private const string Seed = """
        SET NOCOUNT ON;
        DECLARE @source int, @old int, @new int, @told int, @tnew int, @counter int;
        DECLARE @then datetimeoffset = DATEADD(hour, -3, SYSDATETIMEOFFSET()), @now datetimeoffset = DATEADD(minute, -10, SYSDATETIMEOFFSET());
        INSERT core.source_info_internal (collection_set_uid, instance_name, days_until_expiration, operator) VALUES ('7B191952-8ECF-4E12-AEB2-EF646EF79FEF', N'dbhost', 730, N'sa');
        SET @source = SCOPE_IDENTITY();
        INSERT core.snapshot_timetable_internal (snapshot_time) VALUES (@then); SET @told = SCOPE_IDENTITY();
        INSERT core.snapshot_timetable_internal (snapshot_time) VALUES (@now); SET @tnew = SCOPE_IDENTITY();
        INSERT core.snapshots_internal (snapshot_time_id, source_id, log_id) VALUES (@told, @source, 1); SET @old = SCOPE_IDENTITY();
        INSERT core.snapshots_internal (snapshot_time_id, source_id, log_id) VALUES (@tnew, @source, 2); SET @new = SCOPE_IDENTITY();
        INSERT snapshots.disk_usage (dbsize, logsize, ftsize, reservedpages, usedpages, pages, database_name, collection_time, snapshot_id)
        VALUES (1280, 128, 0, 1100, 1000, 900, N'SalesDb', @then, @old), (2560, 256, 0, 2000, 1920, 1800, N'SalesDb', @now, @new);
        INSERT snapshots.os_wait_stats (wait_type, waiting_tasks_count, wait_time_ms, signal_wait_time_ms, collection_time, snapshot_id)
        VALUES (N'PAGEIOLATCH_SH', 10, 1000, 50, @then, @old), (N'PAGEIOLATCH_SH', 60, 6000, 300, @now, @new), (N'LCK_M_X', 5, 70, 1, @then, @old), (N'LCK_M_X', 5, 70, 1, @now, @new);
        INSERT snapshots.performance_counter_instances (path, object_name, counter_name, instance_name, counter_type)
        VALUES (N'\SQLServer:General Statistics\User Connections', N'SQLServer:General Statistics', N'User Connections', NULL, 65792);
        SET @counter = SCOPE_IDENTITY();
        INSERT snapshots.performance_counter_values (performance_counter_instance_id, snapshot_id, collection_time, formatted_value, raw_value_first, raw_value_second)
        VALUES (@counter, @old, @then, 10, 10, NULL), (@counter, @new, @now, 30, 30, NULL);
        INSERT snapshots.notable_query_text (sql_handle, database_id, object_id, object_name, sql_text, source_id) VALUES (0x01, 1, NULL, NULL, N'SELECT * FROM dbo.Orders', @source);
        INSERT snapshots.query_stats (sql_handle, statement_start_offset, statement_end_offset, plan_generation_num, plan_handle, creation_time, last_execution_time,
            execution_count, snapshot_execution_count, total_worker_time, snapshot_worker_time, max_worker_time, total_physical_reads, snapshot_physical_reads, max_physical_reads,
            total_logical_writes, snapshot_logical_writes, max_logical_writes, total_logical_reads, snapshot_logical_reads, max_logical_reads, total_elapsed_time, snapshot_elapsed_time,
            max_elapsed_time, collection_time, snapshot_id)
        VALUES (0x01, 0, -1, 1, 0x02, @then, @then, 5, 5, 2000000, 2000000, 1, 1, 1, 1, 0, 0, 0, 100, 100, 1, 4000000, 4000000, 1, @then, @old),
               (0x01, 0, -1, 1, 0x02, @then, @now, 12, 7, 5000000, 3000000, 1, 3, 2, 1, 0, 0, 0, 300, 200, 1, 10000000, 6000000, 1, @now, @new);
        """;

    private static DataCollectorViewModel Tool(Harness h) => h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataCollectorViewModel>();

    /// <summary>Says yes to the statements shown and waits until they ran and the tab reloaded.</summary>
    private static async Task<string> Yes(User u, DataCollectorViewModel tool, int seconds = 60)
    {
        await Until(() => u.TryFind<Button>("ConfirmYes") is not null, "the confirmation");
        var changed = false;
        void Seen(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => changed |= e.PropertyName == nameof(tool.Status);
        tool.PropertyChanged += Seen;
        try
        {
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => changed && !tool.IsBusy && tool.Status != T("SqlTools.Working"), "the statements to run", seconds);
            return tool.Status!;
        }
        finally
        {
            tool.PropertyChanged -= Seen;
        }
    }

    private static async Task Ran(User u, DataCollectorViewModel tool, int statements = 1)
    {
        var shown = await Yes(u, tool);
        tool.StatusIsError.ShouldBeFalse(shown);
        shown.ShouldBe(Format("Admin.Done", statements));
    }

    /// <summary>Waits until the upload job of Server Activity has no pending or running request, ending one if needed.</summary>
    private async Task NoPendingUploadAsync()
    {
        const string Pending = """
            SELECT COUNT(*) FROM msdb.dbo.sysjobactivity a JOIN msdb.dbo.sysjobs j ON j.job_id = a.job_id
            WHERE j.name = N'collection_set_2_upload' AND a.stop_execution_date IS NULL
              AND (a.run_requested_date IS NOT NULL OR a.start_execution_date IS NOT NULL)
              AND a.session_id = (SELECT MAX(session_id) FROM msdb.dbo.syssessions);
            """;
        for (var attempt = 0; attempt < 60; attempt++)
        {
            if (Convert.ToInt32((await Server.RowsAsync(Pending))[0][0], CultureInfo.InvariantCulture) == 0)
            {
                return;
            }

            try
            {
                await Server.ExecuteAsync("EXEC msdb.dbo.sp_stop_job @job_name = N'collection_set_2_upload';");
            }
            catch (Microsoft.Data.SqlClient.SqlException)
            {
                // Requested but not started yet: Agent refuses to stop it, so wait for it to start or go.
            }

            await Task.Delay(1000, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("The upload job of Server Activity still has a pending request.");
    }

    private async Task<List<string>> JobsAsync() => [.. (await Server.RowsAsync("SELECT name FROM msdb.dbo.sysjobs")).Select(r => (string)r[0]!)];

    /// <summary>Puts the collector back as it was: disabled, without a warehouse or its jobs, the sets as they ship.</summary>
    private async Task ResetAsync(IReadOnlyCollection<string> jobs, string? warehouse)
    {
        await Server.ExecuteAsync("""
            DELETE msdb.dbo.syscollector_execution_log_internal WHERE operator = N'sa' AND collection_set_id = 1;
            EXEC msdb.dbo.sp_syscollector_disable_collector;
            EXEC msdb.dbo.sp_syscollector_cleanup_collector;
            EXEC msdb.dbo.sp_syscollector_update_collection_set @collection_set_id = 1, @collection_mode = 1, @days_until_expiration = 730;
            """);
        foreach (var job in (await JobsAsync()).Except(jobs))
        {
            await Server.ExecuteAsync($"EXEC msdb.dbo.sp_delete_job @job_name = N'{job.Replace("'", "''", StringComparison.Ordinal)}';");
        }

        if (warehouse is not null)
        {
            await Server.DropDatabaseAsync(warehouse);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0118")]
    public async Task The_warehouse_is_created_the_collector_and_its_sets_managed_and_the_reports_read()
    {
        var jobs = await JobsAsync();
        var warehouse = Unique("MDW");
        try
        {
            var (h, u, _) = Open();
            using var _h = h;
            var tool = await OpenTool<DataCollectorViewModel>(h, u, "Collector.Menu");
            tool.Title.ShouldBe(Format("Collector.Title", "Ms"));
            tool.TabIcon.ShouldBe("Activity");
            tool.Status.ShouldBe(T("Collector.NoWarehouse"));
            tool.ReportStatus.ShouldBe(T("Collector.NoReports"));
            tool.Sets.Select(s => s.Name).ShouldBe(["Disk Usage", "Query Statistics", "Server Activity", "Utility Information"]);
            var serverName = (string)(await Server.ScalarAsync("SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(256))"))!;
            tool.WarehouseServer.ShouldBe(serverName);

            // The warehouse: a name is needed; saying no changes nothing; then created from the server's instmdw.sql.
            u.Click(u.Find<TabItem>(T("Collector.Warehouse")));
            u.Fill(T("Collector.WarehouseDatabase"), string.Empty);
            tool.WarehouseDatabase.ShouldBeEmpty();
            u.Click(u.Find<Button>(T("Collector.CreateWarehouse")));
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            u.Fill(T("Collector.WarehouseDatabase"), warehouse);
            u.Click(u.Find<Button>(T("Collector.CreateWarehouse")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldBe(Format("Collector.CreateConfirm", warehouse));
            u.Click(u.Find<Button>("ConfirmNo"));
            (await Server.ScalarAsync($"SELECT DB_ID(N'{warehouse}')")).ShouldBeNull();
            u.Click(u.Find<Button>(T("Collector.CreateWarehouse")));
            (await Yes(u, tool, 300)).ShouldBe(Format("Collector.Created", warehouse));
            tool.StateText.ShouldBe(Format("Collector.DisabledTo", serverName, warehouse));
            tool.ReportStatus.ShouldBeNull();
            tool.Disk.Rows.ShouldBeEmpty();
            tool.Disk.Columns.ShouldBe([T("MsReports.Col.instance"), T("MsReports.Col.database"), T("MsReports.Col.data_mb"), T("MsReports.Col.log_mb"), T("MsReports.Col.used_mb"), T("MsReports.Col.growth_mb")]);
            (await Server.ScalarAsync("SELECT COUNT(*) FROM core.supported_collector_types", warehouse)).ShouldBe(4);

            // Its settings: a cache window that is not a number is refused; then the cache directory and window saved.
            u.Fill(T("Collector.CacheWindow"), "x");
            u.Click(u.Find<Button>(T("Collector.SaveWarehouse")));
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            u.Fill(T("Collector.CacheWindow"), "2");
            u.Fill(T("Collector.WarehouseServer"), serverName);
            u.Fill(T("Collector.CacheDirectory"), "/var/opt/mssql/data/dc");
            u.Click(u.Find<Button>(T("Collector.SaveWarehouse")));
            await Ran(u, tool, 4);
            tool.Config.CacheDirectory.ShouldBe("/var/opt/mssql/data/dc");
            tool.Config.CacheWindow.ShouldBe(2);
            tool.CacheWindow.ShouldBe("2");

            // The collector enabled.
            u.Click(u.Find<Button>(T("Collector.Enable")));
            await Ran(u, tool);
            tool.Config.Enabled.ShouldBeTrue();
            tool.StateText.ShouldBe(Format("Collector.EnabledTo", serverName, warehouse));

            // Disk Usage: its mode and retention changed (a negative retention refused), then collected now.
            u.Click(u.Find<TabItem>(T("Collector.Sets")));
            var sets = u.Find<DataGrid>(T("Collector.Sets"));
            u.Find<Button>(T("Collector.Start")).IsEffectivelyEnabled.ShouldBeFalse(); // nothing chosen
            u.ClickCell(sets, 0, T("Agent.Name"));
            await Until(() => !tool.IsBusy, "the set's runs");
            tool.Set!.Name.ShouldBe("Disk Usage");
            tool.SetMode.ShouldBe(1);
            tool.RetentionDays.ShouldBe("730");
            u.Fill(T("Collector.Retention"), "-1");
            u.Click(u.Find<Button>(T("Collector.SaveSet")));
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            u.Fill(T("Collector.Retention"), "90");
            u.Pick(T("Collector.Mode"), T("Collector.Cached"));
            u.Click(u.Find<Button>(T("Collector.SaveSet")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("@collection_set_id = 1, @collection_mode = 0, @days_until_expiration = 90;");
            await Ran(u, tool);
            tool.Set.Name.ShouldBe("Disk Usage");
            tool.Set.IsCached.ShouldBeTrue();
            u.Fill(T("Collector.Retention"), "730");
            u.Pick(T("Collector.Mode"), T("Collector.NonCached"));
            u.Click(u.Find<Button>(T("Collector.SaveSet")));
            await Ran(u, tool);
            tool.Set.RetentionDays.ShouldBe(730);
            u.Click(u.Find<Button>(T("Collector.CollectNow")));
            await Ran(u, tool);
            (await JobsAsync()).ShouldContain("collection_set_1_noncached_collect_and_upload");

            // Its runs as the collector logs them (on Linux its jobs cannot run the collection packages): one failed, one running.
            await Server.ExecuteAsync("""
                DECLARE @failed bigint, @running bigint;
                EXEC msdb.dbo.sp_syscollector_event_oncollectionstart @collection_set_id = 1, @operator = N'sa', @log_id = @failed OUTPUT;
                EXEC msdb.dbo.sp_syscollector_event_onerror @log_id = @failed, @message = N'The disk is full.';
                EXEC msdb.dbo.sp_syscollector_event_oncollectionend @log_id = @failed;
                EXEC msdb.dbo.sp_syscollector_event_oncollectionstart @collection_set_id = 1, @operator = N'sa', @log_id = @running OUTPUT;
                """);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !tool.IsBusy && tool.Log.Rows.Count == 2, "the runs in the log");
            tool.Log.Columns.ShouldBe([T("MsReports.Col.started"), T("MsReports.Col.finished"), T("MsReports.Col.state"), T("MsReports.Col.message")]);
            tool.Log.Rows.Select(r => (r[2], r[3])).ShouldBe([(T("Collector.Run.0"), string.Empty), (T("Collector.Run.2"), "The disk is full.")]);

            // Server Activity (cached): started, then stopped; uploading waits until it runs.
            u.ClickCell(sets, 2, T("Agent.Name"));
            await Until(() => !tool.IsBusy, "the set's runs");
            tool.Set.Name.ShouldBe("Server Activity");
            u.Click(u.Find<Button>(T("Collector.Start")));
            await Ran(u, tool);
            (await JobsAsync()).ShouldContain("collection_set_2_collection");

            // Running (marked so: on Linux the collection job cannot run the collection package, so it stops the set and
            // starts the upload job, which cannot run either), its cached data is uploaded on demand. Those jobs race
            // with the click here, so the server may answer that the set has stopped again or that an upload is
            // pending; on Windows the live test uploads for real.
            for (var attempt = 0; attempt < 20 && tool.Set?.IsRunning != true; attempt++)
            {
                await Server.ExecuteAsync("UPDATE msdb.dbo.syscollector_collection_sets_internal SET is_running = 1 WHERE collection_set_id = 2;");
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !tool.IsBusy, "the reload");
            }

            tool.Set!.IsRunning.ShouldBeTrue();
            u.Click(u.Find<Button>(T("Collector.Upload")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("sp_syscollector_upload_collection_set @collection_set_id = 2;");
            var uploaded = await Yes(u, tool);
            if (tool.StatusIsError)
            {
                uploaded.ShouldMatch("Server Activity|collection_set_2_upload");
            }
            else
            {
                uploaded.ShouldBe(Format("Admin.Done", 1));
            }

            // On Linux the upload job never runs, so its request stays pending and stopping the set (which uploads once
            // more) would be refused; on Windows the job finishes. End it here as a finished run would.
            await NoPendingUploadAsync();
            u.Click(u.Find<Button>(T("Collector.Stop")));
            await Ran(u, tool);
            tool.Set.IsRunning.ShouldBeFalse();
            u.Find<Button>(T("Collector.Upload")).IsEnabled.ShouldBeFalse();
            h.Screenshot("mssql-data-collector");

            // The reports, from snapshots as the collector stores them: the last day, then the last hour (only the newer one).
            await Server.ExecuteAsync(Seed, warehouse);
            u.Click(u.Find<TabItem>(T("Collector.Reports")));
            u.Click(u.Find<Button>(T("Collector.RefreshReports")));
            await Until(() => !tool.IsBusy && tool.Disk.Rows.Count == 1, "the reports");
            tool.Disk.Rows.Single().ShouldBe(["dbhost", "SalesDb", "20.00", "2.00", "15.00", "11.00"]);
            tool.Waits.Rows.Single().ShouldBe(["dbhost", "PAGEIOLATCH_SH", "5000", "250", "50"]);
            tool.Waits.Columns[1].ShouldBe(T("MsReports.Col.wait_type"));
            tool.Counters.Rows.Single().ShouldBe(["dbhost", @"\SQLServer:General Statistics\User Connections", "20.00", "30.00"]);
            tool.Queries.Rows.Single().ShouldBe(["dbhost", "SELECT * FROM dbo.Orders", "12", "5000", "10000", "300", "3"]);
            u.Click(u.Find<TabItem>(T("Collector.ServerActivity")));
            u.Click(u.Find<TabItem>(T("Collector.DiskUsage")));
            u.Find<Avalonia.Controls.DataGrid>(T("Collector.DiskUsage")).ShouldNotBeNull();
            u.Click(u.Find<TabItem>(T("Collector.QueryStatistics")));
            h.Screenshot("mssql-data-collector-reports");
            u.Pick(T("Collector.Window"), T("Collector.Window.1"));
            await Until(() => !tool.IsBusy && tool.Waits.Rows.Count == 0, "the last hour");
            tool.Disk.Rows.Single()[5].ShouldBe("0.00");
            tool.Queries.Rows.Single()[2].ShouldBe("7");

            // The collector disabled.
            u.Click(u.Find<Button>(T("Collector.Disable")));
            await Ran(u, tool);
            tool.StateText.ShouldBe(Format("Collector.DisabledTo", serverName, warehouse));
        }
        finally
        {
            await ResetAsync(jobs, warehouse);
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0118")]
    public async Task Commands_without_a_set_do_nothing_and_a_refused_upload_or_missing_script_is_reported()
    {
        var jobs = await JobsAsync();
        string? empty = null;
        try
        {
            var (h, u, _) = Open();
            using var _h = h;
            var tool = await OpenTool<DataCollectorViewModel>(h, u, "Collector.Menu");
            await tool.StartSet();
            await tool.StopSet();
            await tool.CollectNow();
            await tool.UploadNow();
            await tool.SaveSet();
            h.ViewModel.Confirm.IsOpen.ShouldBeFalse();
            tool.Log.ShouldBe(TextTable.Empty);

            // An inactive set refuses an upload (the button waits for it to run; the catalog says why).
            tool.Confirm = null;
            tool.Set = tool.Sets.Single(s => s.Name == "Server Activity");
            await Until(() => !tool.IsBusy, "the set's runs");
            tool.RetentionDays = "two weeks";
            await tool.SaveSet();
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            await tool.UploadNow();
            tool.StatusIsError.ShouldBeTrue();
            tool.Status!.ShouldContain("Server Activity");

            // A warehouse chosen on another server: no reports here; an empty server name is refused.
            tool.WarehouseServer = string.Empty;
            await tool.SaveWarehouse();
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            tool.WarehouseServer = "elsewhere";
            tool.WarehouseDatabase = "NoSuchMdw";
            tool.CacheDirectory = string.Empty;
            await tool.SaveWarehouse();
            tool.StatusIsError.ShouldBeFalse(tool.Status);
            tool.Config.WarehouseServer.ShouldBe("elsewhere");
            tool.Config.CacheDirectory.ShouldBeNull();
            tool.ReportStatus.ShouldBe(T("Collector.NoReports"));
            await tool.RefreshReports();
            tool.Waits.ShouldBe(TextTable.Empty);

            // A server that returns no warehouse script (its stored copy emptied): the database is made, the warehouse is not.
            await Server.ExecuteAsync("EXEC msdb.dbo.sp_syscollector_get_instmdw; UPDATE msdb.dbo.syscollector_blobs_internal SET parameter_value = 0x WHERE parameter_name = N'InstMDWScript';");
            empty = Unique("MDW");
            tool.WarehouseDatabase = empty;
            await tool.CreateWarehouse();
            tool.StatusIsError.ShouldBeTrue();
            tool.Status.ShouldBe(T("Collector.NoScript"));
        }
        finally
        {
            await Server.ExecuteAsync("DELETE msdb.dbo.syscollector_blobs_internal WHERE parameter_name = N'InstMDWScript';");
            await ResetAsync(jobs, empty);
        }
    }

    [AvaloniaFact]
    public void The_collector_view_without_a_tool_shows_nothing()
    {
        var window = new Window { Content = new Dude.App.Views.DataCollectorView() };
        window.Show();
        Harness.Pump();
        window.Close();
    }
}
