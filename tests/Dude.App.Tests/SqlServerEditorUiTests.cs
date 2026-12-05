using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Dude.App.ViewModels;
using Dude.Sdk.Dialects;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL editor of a SQL Server console as a user works in it: the status bar and the tab title, sqlcmd's :connect,
/// QUOTED_IDENTIFIER followed from the session.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerEditorUiTests(SqlServerUi ms)
{
    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    private static int Int(object? value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    internal static async Task Run(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Settled(console, () => console.Log.Count > before, "the script to run");
    }

    /// <summary>Waits for the console to finish with <paramref name="done"/>; a timeout tells what the console printed.</summary>
    internal static async Task Settled(QueryConsoleViewModel console, Func<bool> done, string what)
    {
        try
        {
            await Until(() => !console.IsRunning && done(), what);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException(e.Message + ": " + string.Join(" | ", console.Output), e);
        }
    }

    private static string Status(Harness h, QueryConsoleViewModel console, string name) => h.In<TextBlock>(console, name).Text ?? string.Empty;

    [AvaloniaFact]
    [Feature("EDIT-0009", "EDIT-0113", "EDIT-0217", "EDIT-0218", "CODE-0189")]
    public async Task The_status_bar_and_the_tab_title_show_the_connection_the_last_run_and_the_problems()
    {
        var db = await ms.NewDatabaseAsync("stat", "CREATE TABLE dbo.t (n int); INSERT dbo.t VALUES (1), (2), (3);");
        try
        {
            using var h = new Harness();
            var u = new User(h);

            // The tab title names the database, the login and the session; the status bar takes the data source's colour.
            u.OpenSettingsPage(T("Settings.Page.Editor"));
            u.TypeInto(u.Find<TextBox>(T("Settings.ConsoleTitle")), "{database} {login} {session}");
            u.Check(T("Settings.ColorStatusBar"));
            var source = h.Services.DataSources.Save(ms.Add(h, database: db) with { Color = "#D29922" });
            var console = h.ViewModel.OpenConsole(source);
            console.Title.ShouldBe($"{db} sa");
            Status(h, console, "StatusState").ShouldBe(T("Console.StatusDisconnected"));
            Status(h, console, "StatusServer").ShouldBe($"{ms.Host},{ms.Port}");
            Status(h, console, "StatusLogin").ShouldBe("sa");
            Status(h, console, "StatusDatabase").ShouldBe(db);
            ((ISolidColorBrush)h.In<Border>(console, "ConsoleStatusBar").Background!).Color.ShouldBe(Color.Parse("#D29922"));

            // A run: the session id in the title and the status bar, the time and the rows of the run.
            await Run(u, h, console, "SELECT @@SPID AS spid FROM dbo.t;");
            var spid = Int(console.Results.Single().Rows[0][0]).ToString(System.Globalization.CultureInfo.InvariantCulture);
            console.Title.ShouldBe($"{db} sa {spid}");
            Status(h, console, "StatusSession").ShouldBe(Loc("Console.StatusSession", spid));
            Status(h, console, "StatusState").ShouldBe(T("Console.StatusSucceeded"));
            Status(h, console, "StatusRows").ShouldBe(Loc("Console.StatusRows", 3));
            Status(h, console, "StatusElapsed").ShouldMatch(@"^\d\d:\d\d:\d\d\.\d{3}$");
            h.Screenshot("mssql-console-status-bar");

            // The health marker counts the problems of the text and opens their list.
            var marker = h.In<Button>(console, T("Console.HealthMarker"));
            marker.Content.ShouldBe(T("Console.NoIssues"));
            u.Write(h, console, "SELECT 'café' FROM dbo.t;\nSELECT 'thé' FROM dbo.t;");
            await Until(() => console.IssueCount == 2, "two problems");
            marker.Content.ShouldBe(Loc("Console.Issues", 2));
            u.Click(marker);
            h.ViewOf(console).FindControl<TabControl>("ResultTabs")!.SelectedItem.ShouldBe(h.ViewOf(console).FindControl<TabItem>("ProblemsTab"));

            // A failed run says so; a closed connection too.
            u.Write(h, console, "SELECT * FROM dbo.missing;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => console.Question is not null, "the error question");
            u.Click(h.In<Button>(console, T("Console.Stop")));
            await Settled(console, () => true, "the stop");
            Status(h, console, "StatusState").ShouldBe(T("Console.StatusFailed"));
            await console.CloseConnectionAsync();
            Status(h, console, "StatusSession").ShouldBeEmpty();
            console.Title.ShouldBe($"{db} sa");

            // Off in Settings, the status bar is not coloured.
            u.OpenSettingsPage(T("Settings.Page.Editor"));
            u.Check(T("Settings.ColorStatusBar"), false);
            console.StatusBarBrush.ShouldBe("#00000000");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0221", "EDIT-0001")]
    public async Task Connect_moves_the_rest_of_a_script_to_another_server_and_quoted_identifier_follows_the_session()
    {
        var db = await ms.NewDatabaseAsync("conn");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, name: "Reports", database: "master");
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));
            await Run(u, h, console, "SELECT @@SPID AS spid;");
            var own = Int(console.Results.Single().Rows[0][0]);

            // :connect a saved data source by name, then a server by address with a login and password.
            var other = ms.Host == "localhost" ? "127.0.0.1" : "localhost";
            await Run(u, h, console, $"""
                SELECT DB_NAME() AS db
                GO
                :connect Reports
                SELECT DB_NAME() AS db
                GO
                :connect {other},{ms.Port} -l 20 -U sa -P {SqlServerUi.SaPassword}
                SELECT @@SPID AS spid, DB_NAME() AS db
                GO
                """);
            console.Results.Select(r => r.Rows[0][^1]).ShouldBe([db, "master", db]);
            var moved = Int(console.Results[2].Rows[0][0]);
            moved.ShouldNotBe(own);
            console.Output.ShouldContain("Connected to Reports: the batches after :connect run there.");
            h.Screenshot("mssql-sqlcmd-connect");

            // The sessions of the script end with it; the console's own goes on.
            await Until(() => Int(ms.Scalar($"SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = {moved}", "master")) == 0, "the script's session to close");
            await Run(u, h, console, "SELECT @@SPID AS spid;");
            Int(console.Results.Single().Rows[0][0]).ShouldBe(own);

            // A server that cannot be reached stops the script.
            u.Write(h, console, ":connect nowhere.invalid -l 2\nSELECT 1 AS one\nGO");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Settled(console, () => console.Output.Any(o => o.StartsWith(":connect nowhere.invalid", StringComparison.Ordinal)), "the script to stop");
            console.Results.ShouldBeEmpty();

            // SET QUOTED_IDENTIFIER OFF: "…" is a string for the server and for the editor, until it is set ON again.
            await Run(u, h, console, "SET QUOTED_IDENTIFIER OFF;");
            ((TSqlDialect)console.Dialect).QuotedIdentifier.ShouldBeFalse();
            await Run(u, h, console, "SELECT \"double\" AS word;");
            console.Results.Single().Rows[0][0].ShouldBe("double");
            await Run(u, h, console, "SET QUOTED_IDENTIFIER ON;");
            ((TSqlDialect)console.Dialect).QuotedIdentifier.ShouldBeTrue();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
