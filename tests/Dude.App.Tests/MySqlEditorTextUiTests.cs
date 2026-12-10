using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Sql.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlEditorTextUiTests(MySqlServerUi my) : MySqlEditorTextUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbEditorTextUiTests(MySqlServerUi my) : MySqlEditorTextUiTestsBase(my, mariaDb: true);

/// <summary>
/// The SQL editor of a console on MySQL and MariaDB: keyword case, comments, invisible characters, word wrap and the
/// editor's own zoom, matching brackets, indentation settings, and more query tabs for one data source.
/// </summary>
public abstract class MySqlEditorTextUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    [AvaloniaFact]
    [Feature("EDIT-0140", "EDIT-0093", "EDIT-0141", "EDIT-0142", "EDIT-0143", "EDIT-0144", "EDIT-0136")]
    public async Task The_mysql_editor_recases_keywords_comments_cleans_wraps_zooms_and_indents()
    {
        using var h = new Harness();
        var u = new User(h);

        // Indentation from Settings: Tab inserts two spaces.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.TabSpaces"), true);
        u.SetNumber(T("Settings.TabSize"), 2);

        var source = My.Add(h);
        await u.ExpandSource(h, "Shop");
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "SELECT 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Dialect.Name == "MySQL" && console.Results.Count == 1, "the session's dialect");
        var editor = h.EditorOf(console);

        // Keywords change case; names in backticks, strings and # comments stay.
        u.Write(h, console, "select `from`, 'select' from t # select");
        u.SelectAll();
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.KeywordsUpper"));
        console.Text.ShouldBe("SELECT `from`, 'select' FROM t # select");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.KeywordsLower"));
        console.Text.ShouldBe("select `from`, 'select' from t # select");

        // Comments on and off.
        u.Write(h, console, "SELECT 2");
        u.SelectAll();
        u.Press(PhysicalKey.Slash, Ctrl);
        console.Text.ShouldBe("-- SELECT 2");
        u.Press(PhysicalKey.Slash, Ctrl);
        console.Text.ShouldBe("SELECT 2");

        // Invisible characters are marked and removed; odd spaces become plain ones.
        u.Write(h, console, "SELECT 1​, 2");
        SqlEditing.InvisibleCharacters(console.Text).Count().ShouldBe(3);
        h.Screenshot(MariaDb ? "mariadb-invisible-characters" : "mysql-invisible-characters");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.RemoveInvisible"));
        console.Text.ShouldBe("SELECT 1, 2");

        // Matching brackets: a parenthesis inside a backticked name does not count.
        u.Write(h, console, "SELECT COUNT(`a(b`) FROM t");
        console.Caret = "SELECT COUNT".Length;
        SqlEditing.MatchingBracket(console.Text, console.Caret, console.Dialect).ShouldBe(("SELECT COUNT".Length, "SELECT COUNT(`a(b`".Length));

        // Tab indents by the settings.
        u.Write(h, console, string.Empty);
        u.Press(PhysicalKey.Tab);
        console.Text.ShouldBe("  ");

        // Word wrap and zoom of this editor only.
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.WordWrap"));
        editor.WordWrap.ShouldBeTrue();
        var size = editor.FontSize;
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.ZoomIn"));
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.ZoomIn"));
        editor.FontSize.ShouldBe(size * 1.2, 0.01);
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.ZoomOut"));
        editor.FontSize.ShouldBe(size * 1.1, 0.01);
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.ZoomReset"));
        editor.FontSize.ShouldBe(size, 0.01);
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.ZoomIn"));

        // Another query tab for the same data source keeps its own editor.
        u.Click(u.TreeRow("Shop"));
        u.Click(u.Find<Avalonia.Controls.Button>(T("Explorer.Console")));
        var second = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        second.ShouldNotBe(console);
        second.Source.Id.ShouldBe(source.Id);
        h.EditorOf(second).FontSize.ShouldBe(size, 0.01);
        h.EditorOf(second).WordWrap.ShouldBeFalse();
        console.EditorZoom.ShouldBe(1.1, "the first console keeps its zoom");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
