using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Activity Monitor as a user watches a real server: the overview charts, a blocked process and its head blocker
/// found by filtering and sorting the processes, the blocked query's live plan, the blocker killed, the lock wait in
/// the resource waits, the database's files in the file I/O pane, an expensive query with its cached plan, and the
/// refresh interval with auto-refresh on and off.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ActivityMonitorUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("MONI-0081", "MONI-0089", "MONI-0090", "MONI-0091", "MONI-0092", "MONI-0093", "MONI-0094", "MONI-0095", "MONI-0096")]
    public async Task Processes_waits_files_and_expensive_queries_are_watched_and_a_blocker_is_killed()
    {
        var db = await Server.NewDatabaseAsync("am", "CREATE TABLE dbo.t (id int PRIMARY KEY, v int); INSERT dbo.t VALUES (1, 1);");
        var app = Unique("dude_am");
        var marker = Unique("am_marker");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            // One session holds a lock in an open transaction; another waits for it.
            await using var holder = new SqlConnection(new SqlConnectionStringBuilder(Server.ConnectionString(db)) { ApplicationName = app + "_holder" }.ConnectionString);
            await holder.OpenAsync(ct);
            await using (var update = new SqlCommand("BEGIN TRAN; UPDATE dbo.t SET v = 2 WHERE id = 1;", holder))
            {
                await update.ExecuteNonQueryAsync(ct);
            }

            await using var waiter = new SqlConnection(new SqlConnectionStringBuilder(Server.ConnectionString(db)) { ApplicationName = app + "_waiter" }.ConnectionString);
            await waiter.OpenAsync(ct);
            await using var blocked = new SqlCommand("SELECT v FROM dbo.t WHERE id = 1", waiter) { CommandTimeout = 0 };
            var read = blocked.ExecuteScalarAsync(ct);

            // An expensive query, run a few times.
            for (var i = 0; i < 3; i++)
            {
                await Server.RowsAsync($"SELECT /* {marker} */ COUNT_BIG(*) FROM sys.all_objects a CROSS JOIN sys.all_objects b WHERE a.object_id > b.object_id", db);
            }

            var (h, u, _) = Open();
            using (h)
            {
                var monitor = await OpenTool<ActivityMonitorViewModel>(h, u, "Activity.Menu");
                monitor.Title.ShouldBe(Format("Activity.Title", "Ms"));
                u.Click(u.Find<CheckBox>(T("Monitor.AutoRefresh"))); // still while the test looks
                monitor.AutoRefresh.ShouldBeFalse();

                // The overview: processor time, waiting tasks, database I/O and batch requests, charted over the refreshes.
                await RefreshUntil(u, monitor, () => monitor.Tiles.All(t => t.History.Count >= 2), "two samples");
                monitor.Tiles.Select(t => t.Title).ShouldBe([T("Activity.Cpu"), T("Activity.Waiting"), T("Activity.Io"), T("Activity.Batches")]);
                monitor.Tiles.ShouldAllBe(t => !string.IsNullOrEmpty(t.Value));
                monitor.Tiles[0].Value.ShouldEndWith(" %");
                monitor.Tiles[1].History[^1].ShouldBeGreaterThanOrEqualTo(1); // the waiter waits

                // Panes fold away and come back.
                foreach (var pane in new[] { "Activity.Overview", "Activity.Processes", "Activity.Waits", "Activity.Files", "Activity.Queries" })
                {
                    var expander = u.Find<Expander>(T(pane));
                    for (var i = 0; i < 2; i++)
                    {
                        u.Click(expander.GetVisualDescendants().OfType<ToggleButton>().First());
                    }

                    expander.IsExpanded.ShouldBeTrue();
                }

                // The processes, filtered to this test's two sessions: the waiter is blocked by the holder, the head blocker.
                u.TypeInto(u.Find<TextBox>(T("Agent.Filter")), app);
                await RefreshUntil(u, monitor, () => monitor.Processes.Any(p => p.BlockedBy != 0), "the blocked process");
                monitor.Processes.Count.ShouldBe(2);
                var holding = monitor.Processes.Single(p => p.Application == app + "_holder");
                var waiting = monitor.Processes.Single(p => p.Application == app + "_waiter");
                waiting.BlockedBy.ShouldBe(holding.Session);
                waiting.WaitType.ShouldStartWith("LCK_M_");
                waiting.WaitResource.ShouldNotBeEmpty();
                waiting.Database.ShouldBe(db);
                waiting.Login.ShouldBe("sa");
                waiting.Command.ShouldBe("SELECT");
                waiting.Active.ShouldBeTrue();
                holding.HeadBlocker.ShouldBeTrue();
                waiting.HeadBlocker.ShouldBeFalse();
                holding.MemoryKb.ShouldBeGreaterThan(0);
                monitor.Waits.Single(w => w.Row.Category == "Lock").Waiters.ShouldBeGreaterThanOrEqualTo(1); // waiting now

                // Sorted by session, the latest first.
                var grid = u.Find<DataGrid>(T("Activity.Processes"));
                var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(c => c.Content as string == T("Monitor.Pid"));
                u.Click(header);
                u.Click(header);
                Harness.Pump();
                grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible).OrderBy(r => r.Bounds.Top).Select(r => ((Dude.Tools.SqlServer.ProcessRow)r.DataContext!).Session)
                    .ShouldBe(new[] { holding.Session, waiting.Session }.OrderDescending());

                // The waiter's live plan opens in a tab of its own.
                u.ClickCell(grid, monitor.Processes.IndexOf(waiting), T("Monitor.Pid"));
                monitor.SelectedProcess.ShouldBe(waiting);
                u.Click(u.Find<Button>(T("Activity.LivePlan")));
                await Until(() => h.ViewModel.Factory.ActiveDocument is SqlPlanViewModel || monitor.StatusIsError, "the live plan");
                monitor.StatusIsError.ShouldBeFalse($"[{monitor.Status}]");
                var live = (SqlPlanViewModel)h.ViewModel.Factory.ActiveDocument!;
                live.Title.ShouldBe(Format("Activity.LivePlanTitle", waiting.Session));
                live.Plan.All.ShouldContain(r => r.Node.Relation == "dbo.t");
                h.Screenshot("sqlserver-activity-live-plan");
                u.Click(u.TabHeader(h, monitor));
                Harness.Pump();

                // The head blocker is killed: the waiter reads, the holder is gone.
                u.ClickCell(u.Find<DataGrid>(T("Activity.Processes")), monitor.Processes.IndexOf(monitor.Processes.Single(p => p.Session == holding.Session)), T("Monitor.Pid"));
                u.Click(u.Find<Button>(T("Monitor.Terminate")));
                h.ViewModel.Confirm.Message.ShouldBe(Format("Monitor.TerminateConfirm", holding.Session, "sa"));
                await Yes(h, u);
                (await read.WaitAsync(TimeSpan.FromSeconds(30), ct)).ShouldBe(1); // the update was rolled back
                await RefreshUntil(u, monitor, () => monitor.Processes.Count == 1, "the holder to be gone");
                monitor.Processes.Single().Application.ShouldBe(app + "_waiter");

                // The waiter, idle now, runs nothing to show; filtered by its session number it is still found.
                u.TypeInto(u.Find<TextBox>(T("Agent.Filter")), waiting.Session.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var idle = monitor.Processes.Single(p => p.Session == waiting.Session);
                monitor.Processes.ShouldNotContain(p => p.Application.StartsWith(app, StringComparison.Ordinal) && p != idle);
                u.ClickCell(u.Find<DataGrid>(T("Activity.Processes")), monitor.Processes.IndexOf(idle), T("Monitor.Pid"));
                u.Click(u.Find<Button>(T("Activity.LivePlan")));
                await Until(() => !monitor.IsBusy, "the live plan");
                monitor.Status.ShouldBe(T("Activity.NoPlan"));
                monitor.StatusIsError.ShouldBeTrue();

                // The lock wait shows in the resource waits of the last interval.
                await RefreshUntil(u, monitor, () => monitor.Waits.Any(w => w.Row.Category == "Lock" && w.Recent > 0), "the lock wait", 30);
                var lockWait = monitor.Waits.First(w => w.Row.Category == "Lock");
                lockWait.Category.ShouldBe(T("Activity.Wait.Lock"));
                lockWait.Cumulative.ShouldBeGreaterThanOrEqualTo(lockWait.Recent);
                lockWait.Rate.ShouldNotBeEmpty();
                u.ClickCell(u.Find<DataGrid>(T("Activity.Waits")), monitor.Waits.IndexOf(lockWait), T("Activity.Category"));

                // The database's data and log files are in the data file I/O pane.
                var files = monitor.Files.Where(f => f.Database == db).ToList();
                files.Count.ShouldBe(2);
                files.ShouldContain(f => f.File.EndsWith(".mdf", StringComparison.Ordinal));
                files.ShouldAllBe(f => f.Read.Length > 0 && f.Written.Length > 0 && f.Response.Length > 0);
                u.ClickCell(u.Find<DataGrid>(T("Activity.Files")), monitor.Files.IndexOf(files[0]), T("Activity.File"));

                // The expensive query, its cached plan and its text.
                var expensive = monitor.Queries.First(q => q.Query.Contains(marker, StringComparison.Ordinal));
                expensive.Database.ShouldBe(db);
                expensive.Plans.ShouldBeGreaterThanOrEqualTo(1);
                expensive.Duration.ShouldNotBeEmpty();
                new[] { expensive.Executions, expensive.Cpu, expensive.PhysicalReads, expensive.LogicalReads, expensive.LogicalWrites }.ShouldAllBe(v => v.Length > 0);
                u.ClickCell(u.Find<DataGrid>(T("Activity.Queries")), monitor.Queries.IndexOf(expensive), T("Monitor.Query"));
                monitor.SelectedQuery.ShouldBe(expensive);
                u.Click(u.Find<Button>(T("Reports.CopyQuery")));
                (await h.ClipboardText()).ShouldNotBeNull().ShouldContain(marker);
                u.Click(u.Find<Button>(T("Activity.ShowPlan")));
                await Until(() => (h.ViewModel.Factory.ActiveDocument is SqlPlanViewModel plan && plan != live) || monitor.StatusIsError, "the cached plan");
                monitor.StatusIsError.ShouldBeFalse($"[{monitor.Status}]");
                var cached = (SqlPlanViewModel)h.ViewModel.Factory.ActiveDocument!;
                cached.Title.ShouldBe(T("Plan.Title"));
                cached.Plan.All.ShouldContain(r => r.Node.Operation.Contains("Nested Loops", StringComparison.Ordinal) || r.Node.Operation.Contains("Join", StringComparison.Ordinal));

                // With no host to open a tab in (the tab was closed under it), the plan is read and nothing opens.
                var open = monitor.OpenDocument;
                monitor.OpenDocument = null;
                var before = h.ViewModel.Factory.ActiveDocument;
                await monitor.ShowPlanCommand.ExecuteAsync(null);
                h.ViewModel.Factory.ActiveDocument.ShouldBe(before);
                monitor.OpenDocument = open;
                u.Click(u.TabHeader(h, monitor));
                Harness.Pump();
                h.Screenshot("sqlserver-activity-monitor");

                // Every second, on its own; and still again when auto-refresh is off.
                u.Pick(u.Find<ComboBox>(T("Monitor.Interval")), Format("Monitor.Seconds", 1));
                monitor.Interval.Seconds.ShouldBe(1);
                u.Click(u.Find<CheckBox>(T("Monitor.AutoRefresh")));
                var samples = monitor.Tiles[0].History.Count;
                await Until(() => monitor.Tiles[0].History.Count >= samples + 2, "two refreshes on their own");
                u.Click(u.Find<CheckBox>(T("Monitor.AutoRefresh")));
                await Until(() => !monitor.IsBusy, "the last refresh");
                samples = monitor.Tiles[0].History.Count;
                await Task.Delay(2500, ct);
                monitor.Tiles[0].History.Count.ShouldBe(samples);
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Server.DropDatabaseAsync(db);
        }
    }
}
