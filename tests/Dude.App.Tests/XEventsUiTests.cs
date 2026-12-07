using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Extended Events and the Profiler as a user works with them on a real server: sessions made in the dialog and in the
/// wizard, started, stopped and dropped; live data watched with columns chosen and merged, filters, grouping, bookmarks,
/// find, a plan shown and the events exported to CSV and to a table; the XEvent Profiler's quick sessions; a Profiler
/// trace filtered, replayed and stopped; and the .xel files of a session opened.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class XEventsUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private Task<List<object?[]>> Sessions(string name) => Rows(
        $"SELECT s.name, CASE WHEN r.name IS NULL THEN 0 ELSE 1 END, s.startup_state, s.track_causality, s.max_dispatch_latency FROM sys.server_event_sessions s LEFT JOIN sys.dm_xe_sessions r ON r.name = s.name WHERE s.name = N'{name}'",
        "master");

    private async Task DropAsync(params string[] names)
    {
        foreach (var name in names)
        {
            await Sql($"IF EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = N'{name}') DROP EVENT SESSION [{name}] ON SERVER", "master");
        }
    }

    /// <summary>Runs batches as an application of a name.</summary>
    private async Task RunAsAsync(string app, string database, params string[] batches)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(Server.ConnectionString(database)) { ApplicationName = app }.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        foreach (var batch in batches)
        {
            await using var command = new SqlCommand(batch, connection);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    private static async Task<XEventSessionsViewModel> OpenAsync(Harness h, User u)
    {
        var tool = await OpenTool<XEventSessionsViewModel>(h, u, "XEvents.Menu");
        await Loaded(tool);
        return tool;
    }

    private static void SelectSession(User u, XEventSessionsViewModel tool, string name)
    {
        u.ClickCell(u.Find<DataGrid>(T("XEvents.Sessions")), tool.Sessions.IndexOf(tool.Sessions.Single(s => s.Name == name)), T("Agent.Name"));
        tool.SelectedSession!.Name.ShouldBe(name);
    }

    [AvaloniaFact]
    [Feature("DBUG-0003", "DBUG-0031", "DBUG-0032", "DBUG-0033")]
    public async Task Sessions_are_made_in_the_dialog_and_the_wizard_then_started_stopped_and_dropped()
    {
        var name = Unique("dude_xs");
        var wizard = Unique("dude_xw");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var tool = await OpenAsync(h, u);

                // The dialog: every page at once, from a template, with an event added and one removed.
                u.Click(u.Find<Button>(T("XEvents.NewSession")));
                await Until(() => tool.IsEditing && !tool.IsBusy, "the new session dialog");
                (tool.ShowsGeneral, tool.ShowsEvents, tool.ShowsStorage, tool.ShowsOptions).ShouldBe((true, true, true, true));
                tool.CanBack.ShouldBeFalse();
                u.TypeInto(u.Find<TextBox>(T("XEvents.SessionName")), name);
                u.Pick(T("XEvents.Template"), T("XEvents.Template.Errors"));
                tool.ChosenEvents.ShouldBe(["sqlserver.error_reported", "sqlserver.attention"]);
                u.TypeInto(u.Find<TextBox>(T("XEvents.SearchEvents")), "sql_batch_completed");
                tool.AvailableEvents.ShouldContain("sqlserver.sql_batch_completed");
                ClickItem(u, T("XEvents.Available"), "sqlserver.sql_batch_completed");
                u.Click(u.Find<Button>(T("XEvents.Add")));
                ClickItem(u, T("XEvents.Selected"), "sqlserver.attention");
                u.Click(u.Find<Button>(T("XEvents.Remove")));
                tool.ChosenEvents.ShouldBe(["sqlserver.error_reported", "sqlserver.sql_batch_completed"]);
                u.TypeInto(u.Find<TextBox>(T("XEvents.SearchActions")), "sql_text");
                u.Click(u.Find<CheckBox>("sqlserver.sql_text"));
                u.TypeInto(u.Find<TextBox>(T("XEvents.Predicate")), "sqlserver.database_name = N'master'");
                u.Check(T("XEvents.ToFile"));
                u.TypeInto(u.Find<TextBox>(T("XEvents.FilePath")), "/var/opt/mssql/log/" + name);
                u.SetNumber(T("XEvents.MaxFileMb"), 5);
                u.Check(T("XEvents.RingBuffer"), false);
                u.Check(T("XEvents.RingBuffer"));
                u.Check(T("XEvents.StartWithServer"));
                u.Check(T("XEvents.TrackCausality"));
                u.SetNumber(T("XEvents.Latency"), 2);
                u.Check(T("XEvents.WatchNow"), false);

                // Its script opens in a console.
                u.Click(u.Find<Button>(T("XEvents.Script")));
                var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
                console.Text.ShouldContain($"CREATE EVENT SESSION [{name}] ON SERVER");
                console.Text.ShouldContain("ADD EVENT sqlserver.sql_batch_completed (ACTION (package0.event_sequence, ");
                console.Text.ShouldContain("sqlserver.sql_text");
                console.Text.ShouldContain("WHERE (sqlserver.database_name = N'master'))");
                console.Text.ShouldContain($"filename = N'/var/opt/mssql/log/{name}', max_file_size = 5");
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                u.Click(u.Find<Button>(T("XEvents.Finish")));
                await Done(tool, Format("XEvents.Created", name));
                tool.IsEditing.ShouldBeFalse();
                (await Sessions(name)).ShouldHaveSingleItem().ShouldBe([name, 1, true, true, 2000]);
                var row = tool.Sessions.Single(s => s.Name == name);
                row.ShouldBe(new XeSessionRow(name, true, true, 2, "event_file, ring_buffer"));
                h.Screenshot("sqlserver-xevents-sessions");

                // Stopped, started, dropped.
                SelectSession(u, tool, name);
                u.Click(u.Find<Button>(T("Agent.Stop")));
                await Done(tool, Format("XEvents.Stopped", name));
                (await Sessions(name))[0][1].ShouldBe(0);
                u.Click(u.Find<Button>(T("Agent.Start")));
                await Done(tool, Format("XEvents.Started", name));
                (await Sessions(name))[0][1].ShouldBe(1);
                u.Click(u.Find<Button>(T("Agent.Delete")));
                h.ViewModel.Confirm.Message.ShouldBe(Format("Agent.DeleteConfirm", name));
                await Yes(h, u);
                await Done(tool, Format("XEvents.Dropped", name));
                (await Sessions(name)).ShouldBeEmpty();

                // The wizard: a page at a time.
                u.Click(u.Find<Button>(T("XEvents.Wizard")));
                await Until(() => tool.IsEditing && !tool.IsBusy, "the wizard");
                (tool.ShowsGeneral, tool.ShowsEvents, tool.ShowsStorage, tool.ShowsOptions).ShouldBe((true, false, false, false));
                u.Find<Button>(T("XEvents.Back")).IsEffectivelyEnabled.ShouldBeFalse();
                u.Find<Button>(T("XEvents.Finish")).IsEffectivelyEnabled.ShouldBeFalse();
                u.TypeInto(u.Find<TextBox>(T("XEvents.SessionName")), wizard);
                u.Pick(T("XEvents.Template"), T("XEvents.Template.Tuning"));
                u.Click(u.Find<Button>(T("XEvents.Next")));
                (tool.ShowsGeneral, tool.ShowsEvents).ShouldBe((false, true));
                tool.ChosenEvents.Count.ShouldBe(4);
                u.Click(u.Find<Button>(T("XEvents.Next")));
                tool.ShowsStorage.ShouldBeTrue();
                u.Click(u.Find<Button>(T("XEvents.Back")));
                tool.ShowsEvents.ShouldBeTrue();
                u.Click(u.Find<Button>(T("XEvents.Next")));
                u.Click(u.Find<Button>(T("XEvents.Next")));
                tool.ShowsOptions.ShouldBeTrue();
                u.Find<Button>(T("XEvents.Next")).IsEffectivelyEnabled.ShouldBeFalse();
                u.Check(T("XEvents.StartNow"), false);
                u.Find<CheckBox>(T("XEvents.WatchNow")).IsEffectivelyEnabled.ShouldBeFalse();
                u.Click(u.Find<Button>(T("XEvents.Finish")));
                await Done(tool, Format("XEvents.Created", wizard));
                (await Sessions(wizard)).ShouldHaveSingleItem()[1].ShouldBe(0);

                // A new session given up.
                u.Click(u.Find<Button>(T("XEvents.NewSession")));
                await Until(() => tool.IsEditing && !tool.IsBusy, "the new session dialog");
                u.Click(u.Find<Button>(T("XEvents.CancelEdit")));
                tool.IsEditing.ShouldBeFalse();
            }
        }
        finally
        {
            await DropAsync(name, wizard);
        }
    }

    [AvaloniaFact]
    [Feature("DBUG-0034", "DBUG-0035", "DBUG-0036", "DBUG-0037", "DBUG-0038", "DBUG-0039", "DBUG-0040", "DBUG-0044")]
    public async Task Live_data_is_filtered_grouped_bookmarked_found_exported_and_shows_a_plan()
    {
        var name = Unique("dude_xl");
        var app = Unique("dude_xl_app");
        var table = Unique("xl_saved");
        try
        {
            var (h, u, dialogs) = Open();
            using (h)
            {
                var tool = await OpenAsync(h, u);
                u.Click(u.Find<Button>(T("XEvents.NewSession")));
                await Until(() => tool.IsEditing && !tool.IsBusy, "the new session dialog");
                u.TypeInto(u.Find<TextBox>(T("XEvents.SessionName")), name);
                u.Pick(T("XEvents.Template"), T("XEvents.Template.QueryPlans"));
                u.TypeInto(u.Find<TextBox>(T("XEvents.Predicate")), $"sqlserver.client_app_name = N'{app}'");
                u.Click(u.Find<Button>(T("XEvents.Finish")));
                await Done(tool, Format("XEvents.Created", name));
                tool.StatusIsError.ShouldBeFalse(tool.Status);

                // It starts and its live data opens.
                await Until(() => h.ViewModel.Factory.ActiveDocument is XEventViewerViewModel, "the live data");
                var viewer = (XEventViewerViewModel)h.ViewModel.Factory.ActiveDocument!;
                viewer.Title.ShouldStartWith(Format("XEvents.ViewerTitle", name));
                viewer.Watching.ShouldBeTrue();
                await RunAsAsync(app, "master", "SELECT 1 AS one, 2 AS two /* xl_first */", "SELECT COUNT(*) FROM sys.objects /* xl_second */", "SELECT 3 AS three /* xl_third */");
                await RefreshUntil(u, viewer, () => viewer.Table.Rows.Count(r => r[1] == "sql_batch_completed") == 3 && viewer.Table.Rows.Any(r => r[1] == "query_post_execution_showplan"), "the events");
                await RefreshUntil(u, viewer, () => viewer.CountersTable.Rows.Count >= 1, "a counters sample");
                u.Click(u.Find<CheckBox>(T("XEvents.Watching")));
                viewer.Watching.ShouldBeFalse();
                viewer.Status.ShouldBe(Format("XEvents.EventCount", viewer.Table.Rows.Count));
                viewer.Table.Columns.Take(3).ShouldBe(["★", "name", "timestamp"]);
                viewer.Table.Columns.ShouldContain("batch_text");
                viewer.Table.Columns.ShouldNotContain("cpu_time");

                // Columns: one more shown; two merged into one.
                u.Click(u.Find<CheckBox>("cpu_time"));
                viewer.Table.Columns.ShouldContain("cpu_time");
                u.Pick(T("XEvents.MergeFirst"), "batch_text");
                u.Pick(T("XEvents.MergeSecond"), "client_app_name");
                u.TypeInto(u.Find<TextBox>(T("XEvents.MergeName")), "text_and_app");
                u.Click(u.Find<Button>(T("XEvents.Merge")));
                var merged = viewer.Table.Columns.ToList().IndexOf("text_and_app");
                viewer.Table.Rows.First(r => r[1] == "sql_batch_completed")[merged].ShouldBe($"SELECT 1 AS one, 2 AS two /* xl_first */ {app}");

                // A merge needs a new name: none, or one already shown, adds nothing.
                var shown = viewer.Table.Columns.Count;
                u.TypeInto(u.Find<TextBox>(T("XEvents.MergeName")), "name");
                u.Click(u.Find<Button>(T("XEvents.Merge")));
                u.TypeInto(u.Find<TextBox>(T("XEvents.MergeName")), " ");
                u.Click(u.Find<Button>(T("XEvents.Merge")));
                viewer.Table.Columns.Count.ShouldBe(shown);

                // Filtered to the batches.
                u.Pick(T("XEvents.FilterColumn"), "name");
                u.Pick(T("XEvents.FilterOperator"), T("XEvents.Op.Equals"));
                u.TypeInto(u.Find<TextBox>(T("XEvents.FilterValue")), "sql_batch_completed");
                u.Click(u.Find<Button>(T("XEvents.AddFilter")));
                viewer.Filters.ShouldHaveSingleItem().ToString().ShouldBe($"name {T("XEvents.Op.Equals")} sql_batch_completed");
                viewer.Table.Rows.Count.ShouldBe(3);
                h.Screenshot("sqlserver-xevents-live");

                // Bookmarks, and find.
                var grid = u.Find<DataGrid>(T("XEvents.Events"));
                u.ClickCell(grid, 0, "name");
                u.Click(u.Find<Button>(T("XEvents.Bookmark")));
                u.ClickCell(grid, 2, "name");
                u.Click(u.Find<Button>(T("XEvents.Bookmark")));
                viewer.Table.Rows.Select(r => r[0]).ShouldBe(["★", string.Empty, "★"]);
                u.Click(u.Find<Button>(T("XEvents.NextBookmark")));
                viewer.SelectedIndex.ShouldBe(0);
                u.Click(u.Find<Button>(T("XEvents.PreviousBookmark")));
                viewer.SelectedIndex.ShouldBe(2);
                u.Click(u.Find<Button>(T("XEvents.Bookmark")));
                viewer.Table.Rows[2][0].ShouldBeEmpty();
                u.TypeInto(u.Find<TextBox>(T("XEvents.Find")), "xl_second");
                u.Click(u.Find<Button>(T("XEvents.FindNext")));
                viewer.SelectedEvent!["batch_text"].ShouldContain("xl_second");
                viewer.Details.Rows.ShouldContain(r => r[0] == "batch_text" && r[1].Contains("xl_second", StringComparison.Ordinal));
                u.ClickCell(u.Find<DataGrid>(T("XEvents.Details")), 0, T("XEvents.Field"));
                viewer.SelectedSample.ShouldBeGreaterThanOrEqualTo(0); // the counters at the time of the event
                u.ClickCell(u.Find<DataGrid>(T("XEvents.Counters")), 0, T("XEvents.Time"));
                u.TypeInto(u.Find<TextBox>(T("XEvents.Find")), "no such text");
                u.Click(u.Find<Button>(T("XEvents.FindNext")));
                viewer.Status.ShouldBe(Format("XEvents.NotFound", "no such text"));
                viewer.Status = null;
                u.TypeInto(u.Find<TextBox>(T("XEvents.Find")), string.Empty);
                u.Click(u.Find<Button>(T("XEvents.FindNext")));
                viewer.Status.ShouldBeNull("nothing to find");

                // Exported as CSV, and saved to a table.
                var csv = Path.Combine(h.Root, "events.csv");
                dialogs.SaveAs.Enqueue(csv);
                u.Click(u.Find<Button>(T("XEvents.Export")));
                await Done(viewer, Format("XEvents.Exported", 3, csv));
                var lines = File.ReadAllLines(csv);
                lines.Length.ShouldBe(4);
                lines[0].ShouldStartWith("name,timestamp,");
                lines[0].ShouldEndWith(",text_and_app");
                lines[0].ShouldContain(",cpu_time,");
                lines.ShouldContain(l => l.Contains("\"SELECT 1 AS one, 2 AS two /* xl_first */\"", StringComparison.Ordinal), "a value with a comma is quoted");
                u.Click(u.Find<Button>(T("XEvents.SaveToTable")));
                await u.AnswerPrompt(h, $"tempdb.dbo.{table}");
                await Done(viewer, Format("XEvents.Saved", 3, $"tempdb.dbo.{table}"));
                (await Rows($"SELECT batch_text FROM dbo.{table} ORDER BY [timestamp]", "tempdb")).Select(r => (string)r[0]!).ShouldBe(
                    ["SELECT 1 AS one, 2 AS two /* xl_first */", "SELECT COUNT(*) FROM sys.objects /* xl_second */", "SELECT 3 AS three /* xl_third */"]);

                // Grouped by event, with the total duration.
                u.Click(u.Find<Button>(T("XEvents.ClearFilters")));
                viewer.Filters.ShouldBeEmpty();
                u.Pick(T("XEvents.GroupBy"), "name");
                viewer.IsGrouped.ShouldBeTrue();
                viewer.Table.Rows.Select(r => r[0]).ShouldBe(["query_post_execution_showplan", "sql_batch_completed"], ignoreOrder: true);
                viewer.Table.Rows.Single(r => r[0] == "sql_batch_completed")[1].ShouldBe("3");
                u.Pick(T("XEvents.Aggregate"), T("XEvents.Agg.Sum"));
                viewer.Table.Rows.ShouldAllBe(r => r[2].Length == 0); // no field to sum yet
                u.Pick(T("XEvents.AggregateColumn"), "duration");
                foreach (var aggregate in new[] { "Average", "Min", "Max", "Count", "Sum" })
                {
                    u.Pick(T("XEvents.Aggregate"), T("XEvents.Agg." + aggregate));
                }

                viewer.Table.Columns[2].ShouldBe($"{T("XEvents.Agg.Sum")} duration");
                viewer.Table.Rows.ShouldAllBe(r => r[2].Length > 0);
                u.Pick(T("XEvents.AggregateColumn"), "batch_text");
                viewer.Table.Rows.ShouldAllBe(r => r[2].Length == 0 || r[2] == "0", "text does not add up");
                u.Pick(T("XEvents.AggregateColumn"), "duration");
                u.Click(u.Find<Button>(T("XEvents.Ungroup")));
                viewer.IsGrouped.ShouldBeFalse();

                // The plan an event carries.
                u.ClickCell(u.Find<DataGrid>(T("XEvents.Events")), viewer.Table.Rows.ToList().FindIndex(r => r[1] == "query_post_execution_showplan"), "name");
                viewer.HasPlan.ShouldBeTrue();
                var at = viewer.SelectedEvent![ExtendedEvents.TimestampColumn];
                u.Click(u.Find<Button>(T("Activity.ShowPlan")));
                await Until(() => h.ViewModel.Factory.ActiveDocument is SqlPlanViewModel, "the plan");
                h.ViewModel.Factory.ActiveDocument!.Title.ShouldBe(Format("XEvents.PlanTitle", "query_post_execution_showplan", at));
                u.Click(u.TabHeader(h, viewer));
                Harness.Pump();

                // With no tab host the plan opens nowhere.
                var open = viewer.OpenDocument;
                viewer.OpenDocument = null;
                var before = h.ViewModel.Factory.ActiveDocument;
                u.ClickCell(u.Find<DataGrid>(T("XEvents.Events")), viewer.Table.Rows.ToList().FindIndex(r => r[1] == "query_post_execution_showplan"), "name");
                viewer.HasPlan.ShouldBeTrue();
                viewer.ShowPlan();
                await Until(() => !viewer.IsBusy, "the plan read again");
                h.ViewModel.Factory.ActiveDocument.ShouldBe(before);
                viewer.OpenDocument = open;

                // Cleared, then the session stopped.
                u.Click(u.Find<Button>(T("XEvents.Clear")));
                viewer.Table.Rows.ShouldBeEmpty();
                u.Click(u.Find<Button>(T("XEvents.StopSession")));
                await Done(viewer, Format("XEvents.Stopped", name));
                (await Sessions(name))[0][1].ShouldBe(0);
            }
        }
        finally
        {
            await DropAsync(name);
            await Sql($"DROP TABLE IF EXISTS dbo.{table}", "tempdb");
        }
    }

    [AvaloniaFact]
    [Feature("DBUG-0001", "DBUG-0002", "DBUG-0030", "DBUG-0041", "DBUG-0042", "DBUG-0043")]
    public async Task Profiler_traces_quick_sessions_and_event_files()
    {
        var db = await Server.NewDatabaseAsync("xp", "CREATE TABLE dbo.log (v int)");
        var app = Unique("dude_xp_app");
        var files = Unique("dude_xf");
        var bare = Unique("dude_xb");
        var quick = new[] { ExtendedEvents.QuickSessionName("Standard"), ExtendedEvents.QuickSessionName("TSQL") };
        const string Traces = "SELECT name FROM sys.server_event_sessions WHERE name LIKE N'DUDE[_]Trace[_]%'";
        var before = (await Rows(Traces, "master")).Select(r => (string)r[0]!).ToHashSet();
        try
        {
            await DropAsync(quick);
            await Sql(ExtendedEvents.Create(new XeSessionSpec(files, [new XeEventSpec("sqlserver.sql_batch_completed", [], $"sqlserver.client_app_name = N'{app}_f'")])
            {
                RingBuffer = false,
                FilePath = "/var/opt/mssql/log/" + files,
            }), "master");
            await Sql(ExtendedEvents.Start(files), "master");
            await Sql($"CREATE EVENT SESSION [{bare}] ON SERVER ADD EVENT sqlserver.login", "master");
            var (h, u, _) = Open(db);
            using (h)
            {
                var tool = await OpenAsync(h, u);

                // A trace of one application's batches in one database.
                u.Click(u.Find<Button>(T("XEvents.NewTrace")));
                tool.IsTracing.ShouldBeTrue();
                u.Find<TextBox>(T("XEvents.TraceDatabase")).Text.ShouldBe(db);
                u.Click(u.Find<Button>(T("XEvents.CancelTrace")));
                tool.IsTracing.ShouldBeFalse();
                u.Click(u.Find<Button>(T("XEvents.NewTrace")));
                u.Pick(T("XEvents.TraceTemplate"), T("XEvents.Template.Standard"));
                u.TypeInto(u.Find<TextBox>(T("XEvents.TraceDatabase")), db);
                u.TypeInto(u.Find<TextBox>(T("XEvents.Application")), app);
                u.TypeInto(u.Find<TextBox>(T("XEvents.TraceLogin")), "sa");
                u.SetNumber(T("XEvents.MinDuration"), 0);
                u.Click(u.Find<Button>(T("XEvents.RunTrace")));
                await Until(() => !tool.IsBusy, "the trace to start");
                tool.StatusIsError.ShouldBeFalse(tool.Status);
                await Until(() => h.ViewModel.Factory.ActiveDocument is XEventViewerViewModel, "the trace");
                var viewer = (XEventViewerViewModel)h.ViewModel.Factory.ActiveDocument!;
                var trace = viewer.SessionName!;
                viewer.IsTrace.ShouldBeTrue();
                viewer.Title.ShouldStartWith(Format("XEvents.TraceTitle", trace));
                await RunAsAsync(app, db, "INSERT dbo.log VALUES (1)", "INSERT dbo.log VALUES (2)");
                await RunAsAsync(app + "_other", db, "INSERT dbo.log VALUES (3)");
                await RefreshUntil(u, viewer, () => viewer.Table.Rows.Count(r => r[1] == "sql_batch_completed") == 2, "the traced batches");
                var appColumn = viewer.Table.Columns.ToList().IndexOf("client_app_name");
                viewer.Table.Rows.ShouldAllBe(r => r[appColumn] == app);

                // Replayed in the database: the inserts run again.
                u.Click(u.Find<Button>(T("XEvents.Replay")));
                await u.AnswerPrompt(h, db);
                await Until(() => viewer.Status == Format("XEvents.Replayed", 2, 0), "the replay");
                (await Scalar("SELECT COUNT(*) FROM dbo.log WHERE v IN (1, 2)", db)).ShouldBe(4);

                // A database that is not there: each batch fails; no answer replays nothing.
                u.Click(u.Find<Button>(T("XEvents.Replay")));
                await u.AnswerPrompt(h, "no_such_database_xe");
                await Until(() => viewer.Status == Format("XEvents.Replayed", 2, 2), "the failed replay");
                viewer.Status = null;
                u.Click(u.Find<Button>(T("XEvents.Replay")));
                await u.AnswerPrompt(h, string.Empty);
                viewer.Status.ShouldNotBe(Format("XEvents.Replayed", 2, 2));
                h.Screenshot("sqlserver-xevents-trace");

                // Saved to a table in the database.
                u.Click(u.Find<Button>(T("XEvents.SaveToTable")));
                await u.AnswerPrompt(h, $"{db}.dbo.trace");
                await Done(viewer, Format("XEvents.Saved", viewer.Table.Rows.Count, $"{db}.dbo.trace"));
                (await Scalar("SELECT COUNT(*) FROM dbo.trace WHERE name = N'sql_batch_completed' AND batch_text LIKE N'INSERT dbo.log%'", db)).ShouldBe(2);

                // Stopped: its session goes.
                u.Click(u.Find<Button>(T("XEvents.StopSession")));
                await Done(viewer, Format("XEvents.TraceStopped", trace));
                (await Sessions(trace)).ShouldBeEmpty();
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                // The quick sessions: made, started and watched.
                foreach (var (button, session) in new[] { ("XEvents.QuickStandard", quick[0]), ("XEvents.QuickTsql", quick[1]) })
                {
                    u.Click(u.Find<Button>(T(button)));
                    await Until(() => h.ViewModel.Factory.ActiveDocument is XEventViewerViewModel v && v.SessionName == session, "the quick session");
                    (await Sessions(session)).ShouldHaveSingleItem()[1].ShouldBe(1);
                    u.Click(u.TabHeader(h, tool));
                    Harness.Pump();
                }

                // Opened again, a quick session that was stopped starts.
                await Sql(ExtendedEvents.Stop(quick[0]), "master");
                u.Click(u.Find<Button>(T("XEvents.QuickStandard")));
                await Until(() => !tool.IsBusy && h.ViewModel.Factory.ActiveDocument is XEventViewerViewModel v && v.SessionName == quick[0], "the quick session again");
                (await Sessions(quick[0]))[0][1].ShouldBe(1);
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                // A session that writes files only: watched from its files.
                await RunAsAsync(app + "_f", "master", "SELECT 1 AS one /* xf_first */");
                await Sql(ExtendedEvents.Stop(files), "master"); // flushes the files
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !tool.IsBusy && tool.Sessions.Any(s => s.Name == files), "the sessions");
                SelectSession(u, tool, files);
                u.Click(u.Find<Button>(T("XEvents.Watch")));
                await Until(() => h.ViewModel.Factory.ActiveDocument is XEventViewerViewModel v && v.FilePattern is not null, "the event files");
                var fileViewer = (XEventViewerViewModel)h.ViewModel.Factory.ActiveDocument!;
                fileViewer.IsLive.ShouldBeFalse();
                fileViewer.FilePattern.ShouldBe($"/var/opt/mssql/log/{files}*.xel");
                fileViewer.Title.ShouldStartWith(Format("XEvents.FileTitle", fileViewer.FilePattern!));
                await Until(() => !fileViewer.IsBusy && fileViewer.Table.Rows.Count == 1, "the file's events");
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Until(() => !fileViewer.IsBusy, "the refresh");
                fileViewer.Table.Rows.Count.ShouldBe(1); // read once
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                // The same files opened by their path.
                u.Click(u.Find<Button>(T("XEvents.OpenFile")));
                await u.AnswerPrompt(h, $"/var/opt/mssql/log/{files}*.xel");
                await Until(() => h.ViewModel.Factory.ActiveDocument is XEventViewerViewModel v && v != fileViewer, "the opened files");
                var opened = (XEventViewerViewModel)h.ViewModel.Factory.ActiveDocument!;
                await Until(() => !opened.IsBusy && opened.Table.Rows.Count == 1, "the opened files' events");
                opened.Table.Rows[0][opened.Table.Columns.ToList().IndexOf("batch_text")].ShouldContain("xf_first");
                u.Click(u.TabHeader(h, tool));
                Harness.Pump();

                // A session without a target has nothing to watch.
                SelectSession(u, tool, bare);
                u.Click(u.Find<Button>(T("XEvents.Watch")));
                await Until(() => !tool.IsBusy && tool.StatusIsError, "the refusal");
                tool.Status.ShouldBe(T("XEvents.NoTarget"));
            }
        }
        finally
        {
            var traces = (await Rows(Traces, "master")).Select(r => (string)r[0]!).Where(t => !before.Contains(t)); // a trace that never opened too
            await DropAsync([.. quick, files, bare, .. traces]);
            await Server.DropDatabaseAsync(db);
        }
    }
}
