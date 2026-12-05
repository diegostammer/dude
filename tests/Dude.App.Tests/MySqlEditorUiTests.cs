using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL editor's M3 features on MySQL and MariaDB, as a user drives them: inspections, error markers, help, snippets,
/// the statement chooser and the run progress. Servers come from <see cref="MySqlConsoleServers"/> (one at a time).
/// </summary>
[Collection(MySqlConsoleCollection.Name)]
public class MySqlEditorUiTests(MySqlConsoleServers servers)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    /// <summary>A console on <paramref name="image"/> that has run once, so that its dialect follows the server.</summary>
    private async Task<(Harness H, User U, QueryConsoleViewModel Console)> ConsoleAsync(string image, string name)
    {
        await servers.StartAsync(image);
        var h = new Harness();
        var u = new User(h);
        var source = servers.Add(h, name);
        await u.ExpandSource(h, name);
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "SELECT 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the first run");
        return (h, u, console);
    }

    [AvaloniaFact]
    [Feature("CODE-0121")]
    public Task Mysql_inspections_flag_load_paths_old_syntax_and_function_spacing() => InspectionsAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("CODE-0121")]
    public Task Mariadb_inspections_flag_load_paths_and_function_spacing() => InspectionsAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task InspectionsAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        var mariaDb = console.Dialect.Product == "MariaDB";
        var old = !mariaDb && console.Dialect.ServerVersion!.Major < 8;

        u.Write(h, console, "LOAD DATA INFILE 'C:\\temp\\orders.csv' INTO TABLE orders;\nSELECT COUNT (*) FROM orders;\nWITH t AS (SELECT 1 AS a) SELECT a FROM t;");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.FunctionSpace", "COUNT")), "the spacing warning");
        h.ViewModel.Toasts.ShouldContain(t => t.Message == Loc("Inspect.LoadBackslash", "'C:\\temp\\orders.csv'"));
        (h.Services.Notifications.History.Any(n => n.Message == Loc("Inspect.MySql8", "WITH", console.Dialect.ServerVersion!))).ShouldBe(old, "CTEs only before MySQL 8.0");
        h.Screenshot(mariaDb ? "mariadb-inspections" : "mysql-inspections");

        // The fixes change the script in place.
        u.Click(u.Find<Button>(T("Inspect.RemoveSpace")));
        console.Text.ShouldContain("SELECT COUNT(*) FROM orders;");
        u.DismissToasts();
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => u.TryFind<Button>(T("Inspect.UseSlashes")) is not null, "the path warning again");
        u.Click(u.Find<Button>(T("Inspect.UseSlashes")));
        console.Text.ShouldStartWith("LOAD DATA INFILE 'C:/temp/orders.csv'");
        u.DismissToasts();

        // A relative path without LOCAL is read on the server; with LOCAL it is fine. IGNORE_SPACE allows the space.
        u.Write(h, console, "SET SESSION sql_mode = CONCAT(@@sql_mode, ',IGNORE_SPACE')");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Dialect.Modes.Contains("IGNORE_SPACE"), "the new sql_mode");
        u.Write(h, console, "LOAD DATA INFILE 'orders.csv' INTO TABLE orders;\nLOAD DATA LOCAL INFILE 'more.csv' INTO TABLE orders;\nSELECT COUNT (*) FROM orders;");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.LoadRelative", "'orders.csv'")), "the relative path warning");
        h.Services.Notifications.History.ShouldNotContain(n => n.Message == Loc("Inspect.LoadRelative", "'more.csv'"));
        h.Services.Notifications.History.Count(n => n.Message == Loc("Inspect.FunctionSpace", "COUNT")).ShouldBe(1, "fixed, then allowed by IGNORE_SPACE");
        u.DismissToasts();
        await h.Services.Connections.DisconnectAllAsync();
    }
}
