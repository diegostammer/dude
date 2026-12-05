using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Query shortcuts as a user sets them up in Settings and runs them on SQL Server: a statement with the selected name as
/// its argument, a statement alone, and a shortcut with nothing set.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerQueryShortcutUiTests(SqlServerUi ms)
{
    private static async Task Settled(QueryConsoleViewModel console, int before) =>
        await Until(() => !console.IsRunning && console.Log.Count > before, "the shortcut's statement");

    [AvaloniaFact]
    [Feature("UIUX-0116")]
    public async Task Query_shortcuts_run_their_statements_with_the_selection_as_argument()
    {
        var db = await ms.NewDatabaseAsync("shortcut", "CREATE TABLE dbo.words (id int PRIMARY KEY, name nvarchar(20));");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.TypeInto(u.Find<TextBox>(string.Format(T("Console.QueryShortcut"), 1)), "EXEC sp_help;");
            u.TypeInto(u.Find<TextBox>(string.Format(T("Console.QueryShortcut"), 4)), "SELECT 6 * 7 AS answer");
            h.Services.Settings.Current.Execution.QueryShortcuts.ShouldBe(["EXEC sp_help;", string.Empty, string.Empty, "SELECT 6 * 7 AS answer"]);

            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));

            // The selected name goes to the procedure as a string.
            u.Write(h, console, "dbo.words");
            u.Click(h.EditorOf(console));
            u.Press(PhysicalKey.A, RawInputModifiers.Control);
            var before = console.Log.Count;
            u.Press(PhysicalKey.Digit1, RawInputModifiers.Control | RawInputModifiers.Shift);
            await Settled(console, before);
            console.Log[^1].Sql.ShouldBe("EXEC sp_help 'dbo.words'");
            console.Results.ShouldContain(r => r.Columns.Any(c => c.Name == "Column_name"));
            console.Text.ShouldBe("dbo.words");

            // Without a selection the statement runs alone.
            u.Press(PhysicalKey.End, RawInputModifiers.None);
            before = console.Log.Count;
            u.Press(PhysicalKey.Digit4, RawInputModifiers.Control | RawInputModifiers.Shift);
            await Settled(console, before);
            console.Results.ShouldHaveSingleItem().Rows.ShouldHaveSingleItem()[0].ShouldBe(42);

            // A shortcut with no statement says so.
            u.Press(PhysicalKey.Digit2, RawInputModifiers.Control | RawInputModifiers.Shift);
            console.Output[^1].ShouldBe(string.Format(T("Console.NoQueryShortcut"), 2));
            u.Press(PhysicalKey.Digit9, RawInputModifiers.Control | RawInputModifiers.Shift);
            console.Output[^1].ShouldBe(string.Format(T("Console.NoQueryShortcut"), 9));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
