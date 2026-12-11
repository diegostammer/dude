using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.History;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>
/// Running T-SQL as a user does it: the statement at the caret, the selection or the whole script, messages with row
/// counts, prints, errors that lead back to the script and the time taken, the statement timeout, cancelling a statement
/// or a connection being made, the query history of a console, the notice after a long run and an open transaction
/// settled when its console closes.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerExecutionUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static void SetOnError(User u, Harness h, QueryConsoleViewModel console, string policy)
    {
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Pick(h.In<ComboBox>(console, T("Console.OnError")), policy);
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
    }

    [AvaloniaFact]
    [Feature("EXEC-0001", "EXEC-0003", "EXEC-0158", "EXEC-0085")]
    public async Task The_statement_the_selection_or_the_script_runs_and_its_messages_lead_back_to_the_script()
    {
        var db = await ms.NewDatabaseAsync("run", "CREATE TABLE dbo.t (id int NOT NULL)");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));
            const string script = "SELECT 1 AS a\nGO\nPRINT 'hello'\nGO\nSELECT 2 AS b\nGO\nINSERT dbo.t VALUES (1)";

            // The batch at the caret: one result.
            u.Write(h, console, script);
            u.Press(PhysicalKey.Home, Ctrl);
            for (var i = 0; i < 4; i++)
            {
                u.Press(PhysicalKey.ArrowDown);
            }

            u.Press(PhysicalKey.Enter, Ctrl);
            await Settled(console, () => console.Log.Count == 1, "the statement at the caret");
            console.Results.ShouldHaveSingleItem().Columns.Single().Name.ShouldBe("b");

            // The selection.
            u.Press(PhysicalKey.Home, Ctrl);
            u.Press(PhysicalKey.End, Shift);
            u.Press(PhysicalKey.Enter, Ctrl);
            await Settled(console, () => console.Log.Count == 2, "the selection");
            console.Results.ShouldHaveSingleItem().Columns.Single().Name.ShouldBe("a");

            // The whole script: a result per row-returning statement, messages with the print, the rows affected and the time.
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Settled(console, () => console.Log.Count == 6, "the script");
            console.Results.Select(r => r.Columns.Single().Name).ShouldBe(["a", "b"]);
            console.Output.ShouldContain(o => o.EndsWith("hello", StringComparison.Ordinal));
            console.Output.ShouldContain(o => o.Contains("1 row", StringComparison.Ordinal));
            var summary = Localization.Loc.Instance.Format("Console.Summary", 4, 0, 0, 0d);
            var counts = summary[..summary.LastIndexOf(',')];
            console.Output.ShouldContain(o => o.StartsWith(counts, StringComparison.Ordinal));
            console.Log.TakeLast(4).ShouldAllBe(r => r.Status == RunStatus.Succeeded);
            ms.Scalar("SELECT COUNT(*) FROM dbo.t", db).ShouldBe(1);

            // An error in the messages: double-clicking it leads to its statement.
            SetOnError(u, h, console, "Continue");
            const string failing = "SELECT 1 AS one\nGO\nSELECT *\nFROM dbo.missing";
            u.ResultTab(h, console, T("Console.Output"));
            u.Click(h.In<Button>(console, T("Console.ClearOutput")));
            console.Output.ShouldBeEmpty();
            u.Write(h, console, failing);
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Settled(console, () => console.Log.Count == 8, "the failing script");
            console.Log[^1].Status.ShouldBe(RunStatus.Failed);
            u.Press(PhysicalKey.Home, Ctrl);
            console.Caret.ShouldBe(0);
            u.ResultTab(h, console, T("Console.Output"));
            var output = h.In<ListBox>(console, T("Console.Output"));
            Harness.Pump();
            u.DoubleClick(output.GetVisualDescendants().OfType<ListBoxItem>().First(i => (i.Content as string)?.Contains("dbo.missing", StringComparison.Ordinal) == true));
            console.Caret.ShouldBeInRange(failing.IndexOf("SELECT *", StringComparison.Ordinal), failing.IndexOf("FROM", StringComparison.Ordinal));
            u.Press(PhysicalKey.Home, Ctrl);
            u.DoubleClick(output.GetVisualDescendants().OfType<ListBoxItem>().Last());
            console.Caret.ShouldBe(0, "the summary leads nowhere");
            h.Screenshot("mssql-messages");

            // A statement timeout of one second stops a longer statement.
            u.SetNumber(T("Console.Timeout"), 1);
            await Run(u, h, console, "WAITFOR DELAY '00:00:05';");
            console.Log[^1].Status.ShouldNotBe(RunStatus.Succeeded);
            console.Log[^1].Milliseconds.ShouldBeLessThan(4500);
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXEC-0002", "EXEC-0150", "EXEC-0001")]
    public async Task Cancel_stops_a_running_statement_the_rest_of_the_script_and_a_connection_being_made()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        u.Write(h, console, "SELECT 1 AS one\nGO\nWAITFOR DELAY '00:01:00'\nGO\nSELECT 2 AS two");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.Log.Count == 1, "the first statement");
        u.Click(h.In<Button>(console, T("Console.Cancel")));
        await Settled(console, () => console.Log.Count == 2, "the cancel");
        console.Log[^1].Status.ShouldBe(RunStatus.Cancelled);
        console.Results.Select(r => r.Columns.Single().Name).ShouldBe(["one"], "the script stops at the cancelled statement");

        // A server that takes the connection but never answers: Cancel ends the attempt.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var accepted = new List<TcpClient>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                accepted.Add(await silent.AcceptTcpClientAsync());
            }
        });
        var source = h.Services.DataSources.Save(new Core.Connections.DataSource
        {
            Name = "Silent",
            DriverId = "sqlserver",
            Host = "127.0.0.1",
            Port = ((IPEndPoint)silent.LocalEndpoint).Port,
            User = "sa",
            Database = "master",
            PasswordSource = Core.Connections.PasswordSource.None,
            ConnectTimeoutSeconds = 120,
        });
        var waiting = h.ViewModel.OpenConsole(source);
        u.Write(h, waiting, "SELECT 1;");
        u.Click(h.In<Button>(waiting, T("Console.RunScript")));
        await Until(() => accepted.Count > 0, "the connection attempt");
        waiting.IsRunning.ShouldBeTrue();
        var started = DateTime.UtcNow;
        u.Click(h.In<Button>(waiting, T("Console.Cancel")));
        await Settled(waiting, () => true, "the cancelled connection");
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(30));
        waiting.Output.ShouldContain(T("Console.Cancelled"));
        silent.Stop();
        foreach (var client in accepted.ToList())
        {
            client.Dispose();
        }

        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EXEC-0004", "EXEC-0005", "EXEC-0006")]
    public async Task A_consoles_history_is_searched_pasted_back_deleted_capped_and_run_by_a_double_click()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.MaxHistoryEntries"), 3);
        u.Pick(T("Settings.HistoryDoubleClick"), T("Enum.HistoryAction.Run"));
        h.Services.Settings.Current.Execution.MaxHistoryEntries.ShouldBe(3);
        var source = ms.Add(h, database: "master");
        var first = h.ViewModel.OpenConsole(source);
        await Run(u, h, first, "SELECT 'a1' AS v;");
        var second = h.ViewModel.OpenConsole(source);
        await Run(u, h, second, "SELECT 'b1' AS v;");
        h.ViewModel.Factory.SetActiveDockable(first);
        await Run(u, h, first, "SELECT 'a2' AS v;");
        await Run(u, h, first, "SELECT 'a3' AS v;");
        h.Services.History.Search().Select(e => e.Sql).ShouldBe(["SELECT 'a3' AS v;", "SELECT 'a2' AS v;", "SELECT 'b1' AS v;"], "three are kept");

        // This console's own entries, searched.
        u.Press(PhysicalKey.H, Ctrl | Alt);
        var history = h.ViewModel.Factory.HistoryTool;
        var view = h.Window.GetVisualDescendants().OfType<HistoryToolView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        u.Click(Of(T("History.ThisConsole")));
        await Until(() => history.Entries.Count == 2, "this console's entries");
        u.TypeInto(Of(T("History.Search")), "a2");
        history.Entries.ShouldHaveSingleItem().Entry.Sql.ShouldBe("SELECT 'a2' AS v;");
        h.Screenshot("mssql-console-history");

        // Deleted, then pasted back into the console at its caret.
        var list = (ListBox)Of(T("History.Title"));
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(Of(T("History.DeleteEntry")));
        history.Entries.ShouldBeEmpty();
        u.TypeInto(Of(T("History.Search")), string.Empty);
        history.Entries.ShouldHaveSingleItem().Entry.Sql.ShouldBe("SELECT 'a3' AS v;");
        u.Write(h, first, "-- again\n");
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(Of(T("History.InsertIntoConsole")));
        first.Text.ShouldBe("-- again\nSELECT 'a3' AS v;");

        // A double click runs the entry in a new console (Settings → Execution).
        u.DoubleClick(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        var rerun = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        rerun.ShouldNotBe(first);
        await Settled(rerun, () => rerun.Results.Count == 1, "the double-clicked entry to run");
        u.Click(Of(T("History.ThisConsole")));
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EXEC-0147", "EXEC-0148")]
    public async Task A_query_on_a_folder_runs_on_every_server_at_once_and_counts_those_connected()
    {
        var db = await ms.NewDatabaseAsync("grp");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, "Alpha", database: "master", folder: "Fleet");
            ms.Add(h, "Beta", database: db, folder: "Fleet/East");
            int closed;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                closed = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            h.Services.DataSources.Save(new Core.Connections.DataSource
            {
                Name = "Gamma",
                Folder = "Fleet",
                DriverId = "sqlserver",
                Host = "127.0.0.1",
                Port = closed,
                User = "sa",
                Database = "master",
                PasswordSource = Core.Connections.PasswordSource.None,
                ConnectTimeoutSeconds = 3,
            });
            ms.Add(h, "Elsewhere", database: "master");

            u.ChooseFromMenu(u.TreeRow("Fleet"), T("Explorer.QueryGroup"));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Group.Select(s => s.Name).ShouldBe(["Alpha", "Beta", "Gamma"]);
            console.Title.ShouldStartWith(Localization.Loc.Instance.Format("Console.GroupTitle", "Fleet", 3));
            h.In<TextBlock>(console, "GroupStatus").Text.ShouldBe(Localization.Loc.Instance.Format("Console.GroupConnected", 0, 3));

            // Every server at once: one result per statement, with the server's name first.
            u.Write(h, console, "PRINT 'hi';\nSELECT DB_NAME() AS db;\nSELECT 2 AS two;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Settled(console, () => console.Output.Any(o => o.StartsWith("Ran on", StringComparison.Ordinal)), "the group run");
            console.Results.Count.ShouldBe(2);
            console.Results[1].Rows.Select(r => r[1]!.ToString()).ShouldBe(["2", "2"]);
            var result = console.Results[0];
            console.SelectedResult.ShouldBe(result);
            result.Columns.Select(c => c.Name).ShouldBe([T("Console.GroupServer"), "db"]);
            result.Rows.Select(r => $"{r[0]}={r[1]}").Order().ShouldBe(["Alpha=master", $"Beta={db}"]);
            console.Output.ShouldContain(o => o.StartsWith("Gamma: ", StringComparison.Ordinal));
            console.Output.ShouldContain("Alpha: hi");
            h.In<TextBlock>(console, "GroupStatus").Text.ShouldBe(Localization.Loc.Instance.Format("Console.GroupConnected", 2, 3));
            h.Screenshot("mssql-group-query");

            // An error on each server (the run goes on as the console says), then a run cancelled on all.
            SetOnError(u, h, console, "Continue");
            u.Write(h, console, "SELECT 1/0 AS x;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Settled(console, () => console.Output.Count(o => o.StartsWith("Ran on", StringComparison.Ordinal)) == 2, "the failing run");
            console.Output.ShouldContain(o => o.StartsWith("Alpha: ", StringComparison.Ordinal) && o.Contains("zero", StringComparison.OrdinalIgnoreCase));
            u.Write(h, console, "WAITFOR DELAY '00:01:00';");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => console.GroupConnected == 2, "the servers to be reached");
            u.Click(h.In<Button>(console, T("Console.Cancel")));
            await Settled(console, () => console.Output.Contains(T("Console.Cancelled")), "the cancel");

            // A folder without data sources opens nothing.
            var consoles = h.ViewModel.Factory.OpenDocuments.Count;
            h.Services.DataSources.CreateFolder("Empty");
            Harness.Pump();
            u.ChooseFromMenu(u.TreeRow("Empty"), T("Explorer.QueryGroup"));
            h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(consoles);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXEC-0019")]
    public async Task A_long_run_posts_a_notification_when_it_ends()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.NotifyAfterSeconds"), 1);
        var console = h.ViewModel.OpenConsole(ms.Add(h, "Long", database: "master"));
        await Run(u, h, console, "WAITFOR DELAY '00:00:01.500';");
        var notice = h.Services.Notifications.History.ShouldHaveSingleItem();
        (notice.Title, notice.Severity).ShouldBe((T("Console.LongRunDone"), Core.Notifications.NotificationSeverity.Info));
        notice.Message.ShouldContain("Long");

        // A failed long run says so; a short one says nothing.
        SetOnError(u, h, console, "Continue");
        await Run(u, h, console, "WAITFOR DELAY '00:00:01.500'; SELECT * FROM dbo.not_here;");
        h.Services.Notifications.History.Count.ShouldBe(2);
        h.Services.Notifications.History.ShouldContain(n => n.Title == T("Console.LongRunFailed"));
        await Run(u, h, console, "SELECT 1;");
        h.Services.Notifications.History.Count.ShouldBe(2);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.NotifyAfterSeconds"), 0);
        h.ViewModel.Factory.SetActiveDockable(console);
        await Run(u, h, console, "WAITFOR DELAY '00:00:01.500';");
        h.Services.Notifications.History.Count.ShouldBe(2);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EXEC-0154")]
    public async Task Closing_a_console_with_an_open_transaction_asks_to_commit_or_roll_it_back()
    {
        var db = await ms.NewDatabaseAsync("close", "CREATE TABLE dbo.t (id int NOT NULL)");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = ms.Add(h, database: db);
            var console = h.ViewModel.OpenConsole(source);
            await Run(u, h, console, "BEGIN TRANSACTION; INSERT dbo.t VALUES (1);");
            console.InTransaction.ShouldBeTrue();

            // Cancel keeps the console; roll back undoes the insert and closes it.
            u.Menu("_Window", T("Cmd.CloseTab"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the question");
            h.ViewModel.Choice.Message.ShouldBe(Localization.Loc.Instance.Format("Console.OpenTransactionClose", console.Title));
            h.Screenshot("mssql-close-open-transaction");
            u.Answer(h, T("Common.Cancel"));
            await Until(() => !h.ViewModel.Choice.IsOpen, "the answer");
            h.ViewModel.Factory.OpenDocuments.ShouldContain(console);
            u.Menu("_Window", T("Cmd.CloseTab"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the question again");
            u.Answer(h, T("Console.Rollback"));
            await Until(() => !h.ViewModel.Factory.OpenDocuments.Contains(console), "the console to close");
            ms.Scalar("SELECT COUNT(*) FROM dbo.t", db).ShouldBe(0);

            // Commit keeps it.
            var other = h.ViewModel.OpenConsole(source);
            await Run(u, h, other, "BEGIN TRANSACTION; INSERT dbo.t VALUES (2);");
            u.Menu("_Window", T("Cmd.CloseTab"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the question");
            u.Answer(h, T("Console.Commit"));
            await Until(() => !h.ViewModel.Factory.OpenDocuments.Contains(other), "the console to close");
            ms.Scalar("SELECT COUNT(*) FROM dbo.t", db).ShouldBe(1);

            // Without a transaction it closes at once.
            var idle = h.ViewModel.OpenConsole(source);
            await Run(u, h, idle, "SELECT 1;");
            u.Menu("_Window", T("Cmd.CloseTab"));
            h.ViewModel.Factory.OpenDocuments.ShouldNotContain(idle);
            h.ViewModel.Choice.IsOpen.ShouldBeFalse();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
