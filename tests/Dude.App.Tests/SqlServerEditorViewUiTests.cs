using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Search;
using Dude.App.ViewModels;
using Dude.App.Views;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>
/// The SQL editor around a T-SQL script as a user moves through it: go to a line, the matching bracket, back and forward
/// through the changes, folded blocks, line numbers, wrapping and virtual space, fast scrolling, incremental and regular
/// expression search, find and replace in the selection, named bookmarks in a Bookmarks window, the database and data
/// source of the editor, printing, and the colours of each SQL element.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerEditorViewUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private const string Script = "IF 1 = 1\nBEGIN\n    SELECT (1 + 2) AS three;\nEND\nGO\nSELECT 'x' AS y;";

    private static int Offset(string text, int line, int column) => text.Split('\n').Take(line - 1).Sum(l => l.Length + 1) + column - 1;

    [AvaloniaFact]
    [Feature("EDIT-0204", "EDIT-0200", "EDIT-0210", "EDIT-0205", "EDIT-0212")]
    public async Task Lines_brackets_changes_folds_margins_and_scrolling_move_through_a_t_sql_script()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        var editor = h.EditorOf(console);

        // Go to line:column.
        u.Write(h, console, Script);
        u.Press(PhysicalKey.G, Ctrl);
        h.ViewModel.Prompt.Text.ShouldBe("6:17");
        u.Answer("3:5");
        console.Caret.ShouldBe(Offset(Script, 3, 5));
        u.Press(PhysicalKey.G, Ctrl);
        u.Answer("not a line");
        console.Caret.ShouldBe(Offset(Script, 3, 5));
        u.Press(PhysicalKey.G, Ctrl);
        u.Answer("99");
        console.Caret.ShouldBe(Offset(Script, 6, 1), "past the end: the last line");

        // The matching bracket, and BEGIN … END.
        u.Press(PhysicalKey.G, Ctrl);
        u.Answer("3:12");
        u.Press(PhysicalKey.M, Ctrl | Alt);
        console.Caret.ShouldBe(Script.IndexOf(')', StringComparison.Ordinal) + 1);
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.MatchingBracket"));
        console.Caret.ShouldBe(Script.IndexOf('(', StringComparison.Ordinal));
        u.Press(PhysicalKey.G, Ctrl);
        u.Answer("2:1");
        u.Press(PhysicalKey.M, Ctrl | Alt);
        console.Caret.ShouldBe(Script.IndexOf("END", StringComparison.Ordinal) + 3);
        u.Press(PhysicalKey.G, Ctrl);
        u.Answer("5:1");
        u.Press(PhysicalKey.M, Ctrl | Alt);
        console.Caret.ShouldBe(Offset(Script, 5, 1), "GO pairs with nothing");

        // Back and forward through the places changed.
        u.Press(PhysicalKey.G, Ctrl);
        u.Answer("1:9");
        u.Type(" -- first");
        u.Press(PhysicalKey.End, Ctrl);
        u.Type(" -- last");
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.Minus, Ctrl | Alt);
        console.LineText(LineOf(console)).ShouldStartWith("IF 1 = 1 -- first");
        u.Press(PhysicalKey.Minus, Ctrl | Alt | Shift);
        LineOf(console).ShouldBe(6);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.Minus, Ctrl | Alt | Shift);
        LineOf(console).ShouldBe(1, "nothing after the last change");
        for (var i = 0; i < 10; i++)
        {
            u.Press(PhysicalKey.Minus, Ctrl | Alt);
        }

        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.Minus, Ctrl | Alt);
        LineOf(console).ShouldBe(1, "nothing before the first change");
        for (var i = 0; i < 10; i++)
        {
            u.Press(PhysicalKey.Minus, Ctrl | Alt | Shift);
        }

        LineOf(console).ShouldBe(6);
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.NavigateBack"));
        LineOf(console).ShouldBe(1);
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.NavigateForward"));
        LineOf(console).ShouldBe(6);

        // The BEGIN … END block folds from its marker in the margin.
        var margin = editor.TextArea.LeftMargins.OfType<FoldingMargin>().Single();
        var folds = margin.FoldingManager;
        await Until(() => folds.AllFoldings.Any(), "the folds");
        var block = folds.AllFoldings.First(f => editor.Document.GetLineByOffset(f.StartOffset).LineNumber <= 2);
        var y = editor.TextArea.TextView.GetVisualPosition(new AvaloniaEdit.TextViewPosition(editor.Document.GetLocation(block.StartOffset)), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle).Y
            - editor.TextArea.TextView.ScrollOffset.Y;
        u.ClickAt(margin, new Point(margin.Bounds.Width / 2, y));
        block.IsFolded.ShouldBeTrue();
        h.Screenshot("mssql-folded-block");
        u.ClickAt(margin, new Point(margin.Bounds.Width / 2, y));
        block.IsFolded.ShouldBeFalse();

        // Line numbers, word wrap and virtual space.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.ShowLineNumbers"), false);
        u.Check(T("Settings.VirtualSpace"));
        u.Click(u.TabHeader(h, console));
        editor = h.EditorOf(console);
        editor.ShowLineNumbers.ShouldBeFalse();
        u.Click(editor);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.End);
        var end = editor.TextArea.Caret.VisualColumn;
        u.Press(PhysicalKey.ArrowRight);
        u.Press(PhysicalKey.ArrowRight);
        editor.TextArea.Caret.Line.ShouldBe(1);
        editor.TextArea.Caret.VisualColumn.ShouldBe(end + 2, "past the end of the line");
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.ShowLineNumbers"));
        u.Check(T("Settings.VirtualSpace"), false);
        u.Click(u.TabHeader(h, console));
        editor = h.EditorOf(console);
        editor.ShowLineNumbers.ShouldBeTrue();
        editor.Options.EnableVirtualSpace.ShouldBeFalse();
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.WordWrap"));
        editor.WordWrap.ShouldBeTrue();
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.WordWrap"));

        // Alt with the wheel scrolls faster.
        u.Write(h, console, string.Join("\n", Enumerable.Range(1, 400).Select(i => $"SELECT {i} AS n;")));
        u.Press(PhysicalKey.Home, Ctrl);
        u.Wheel(editor, new Vector(0, -1));
        var plain = editor.VerticalOffset;
        plain.ShouldBeGreaterThan(0);
        u.Wheel(editor, new Vector(0, 100));
        editor.VerticalOffset.ShouldBe(0);
        u.Wheel(editor, new Vector(0, -1), RawInputModifiers.Alt);
        editor.VerticalOffset.ShouldBeGreaterThan(plain * 3);
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.SetNumber(T("Settings.FastScrollMultiplier"), 1);
        u.Click(u.TabHeader(h, console));
        editor = h.EditorOf(console);
        u.Wheel(editor, new Vector(0, 100));
        editor.VerticalOffset.ShouldBe(0);
        u.Wheel(editor, new Vector(0, -1), RawInputModifiers.Alt);
        editor.VerticalOffset.ShouldBeLessThan(plain * 2, "a multiplier of one scrolls as usual");
    }

    private static int LineOf(QueryConsoleViewModel console) => console.Text[..console.Caret].Count(c => c == '\n') + 1;

    [AvaloniaFact]
    [Feature("EDIT-0203", "EDIT-0202", "EDIT-0059")]
    public void Search_follows_typing_takes_regular_expressions_and_finds_and_replaces_in_the_selection()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        var editor = h.EditorOf(console);
        const string text = "SELECT col1, col22 FROM t1;\nSELECT col3 FROM t2;\nSELECT col4 FROM t3;";
        u.Write(h, console, text);
        u.Press(PhysicalKey.Home, Ctrl);

        // Incremental: each letter typed moves to the first match.
        u.Press(PhysicalKey.F, Ctrl);
        var panel = h.ViewOf(console).GetVisualDescendants().OfType<SearchPanel>().Single();
        var box = panel.GetVisualDescendants().OfType<TextBox>().First();
        u.Click(box);
        u.Type("c");
        editor.SelectedText.ShouldBe("C", "the C of SELECT");
        u.Type("o");
        editor.SelectedText.ShouldBe("co");
        u.Type("l2");
        editor.SelectedText.ShouldBe("col2");
        editor.SelectionStart.ShouldBe(text.IndexOf("col22", StringComparison.Ordinal));

        // A regular expression.
        var regex = panel.GetVisualDescendants().OfType<ToggleButton>().First(t => ToolTip.GetTip(t)?.ToString()?.Contains("egular", StringComparison.OrdinalIgnoreCase) == true);
        u.Click(regex);
        panel.UseRegex.ShouldBeTrue();
        u.Click(box);
        u.SelectAllAndType("col\\d{2}");
        editor.SelectedText.ShouldBe("col22");
        h.Screenshot("mssql-regex-search");
        u.Press(PhysicalKey.Escape);

        // Find and replace in the selection only: the second and third lines.
        u.Click(editor);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.ArrowDown);
        u.Press(PhysicalKey.End, Ctrl | Shift);
        u.ChooseFromMenu(editor, T("Console.FindInSelection"));
        h.In<Border>(console, "SelectionFindPanel").IsVisible.ShouldBeTrue();
        u.TypeInto(h.In<TextBox>(console, T("Console.SelectionFindText")), "COL");
        h.In<TextBlock>(console, "SelectionMatches").Text.ShouldBe(Localization.Loc.Instance.Format("Console.SelectionMatches", 2));
        u.Click(h.In<CheckBox>(console, T("Console.SelectionFindCase")));
        h.In<TextBlock>(console, "SelectionMatches").Text.ShouldBe(Localization.Loc.Instance.Format("Console.SelectionMatches", 0));
        u.Click(h.In<CheckBox>(console, T("Console.SelectionFindCase")));
        u.Click(h.In<Button>(console, T("Console.FindNextInSelection")));
        editor.SelectedText.ShouldBe("col");
        editor.SelectionStart.ShouldBe(text.IndexOf("col3", StringComparison.Ordinal));
        u.Click(h.In<Button>(console, T("Console.FindNextInSelection")));
        editor.SelectionStart.ShouldBe(text.IndexOf("col4", StringComparison.Ordinal));
        u.Click(h.In<Button>(console, T("Console.FindNextInSelection")));
        editor.SelectionStart.ShouldBe(text.IndexOf("col3", StringComparison.Ordinal), "after the last it starts again");
        u.Click(h.In<CheckBox>(console, T("Console.SelectionFindRegex")));
        u.TypeInto(h.In<TextBox>(console, T("Console.SelectionFindText")), "col(\\d)");
        u.TypeInto(h.In<TextBox>(console, T("Console.SelectionReplaceText")), "c_$1");
        u.Click(h.In<Button>(console, T("Console.ReplaceAllInSelection")));
        console.Text.ShouldBe("SELECT col1, col22 FROM t1;\nSELECT c_3 FROM t2;\nSELECT c_4 FROM t3;");
        console.Output[^1].ShouldBe(Localization.Loc.Instance.Format("Console.Replaced", 2));
        u.TypeInto(h.In<TextBox>(console, T("Console.SelectionFindText")), "col(");
        h.In<TextBlock>(console, "SelectionMatches").Text.ShouldBe(T("Console.BadPattern"));
        u.Click(h.In<Button>(console, T("Console.ReplaceAllInSelection")));
        u.Click(h.In<Button>(console, T("Console.FindNextInSelection")));
        u.TypeInto(h.In<TextBox>(console, T("Console.SelectionFindText")), string.Empty);
        h.In<TextBlock>(console, "SelectionMatches").Text.ShouldBe(Localization.Loc.Instance.Format("Console.SelectionMatches", 0));
        u.Click(h.In<Button>(console, T("Console.CloseSelectionFind")));
        console.ShowSelectionFind.ShouldBeFalse();

        // Without a selection the whole text is searched.
        u.Click(editor);
        u.Press(PhysicalKey.F, Ctrl | Alt | Shift);
        u.TypeInto(h.In<TextBox>(console, T("Console.SelectionFindText")), "c_");
        h.In<TextBlock>(console, "SelectionMatches").Text.ShouldBe(Localization.Loc.Instance.Format("Console.SelectionMatches", 2));
        u.Click(h.In<Button>(console, T("Console.CloseSelectionFind")));
    }

    [AvaloniaFact]
    [Feature("EDIT-0201")]
    public void Bookmarks_are_named_put_in_folders_and_reached_from_the_bookmarks_window_across_consoles()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = ms.Add(h, database: "master");
        var first = h.ViewModel.OpenConsole(source);
        u.Write(h, first, "SELECT 1 AS a;\nSELECT 2 AS b;\nSELECT 3 AS c;");
        u.Press(PhysicalKey.F2, Ctrl);
        var second = h.ViewModel.OpenConsole(source);
        u.Write(h, second, "SELECT 'x' AS x;\nSELECT 'y' AS y;");
        u.Press(PhysicalKey.F2, Ctrl);

        // Both consoles' bookmarks in one window.
        u.Press(PhysicalKey.B, Ctrl | Alt | Shift);
        var tool = h.ViewModel.Factory.Bookmarks;
        h.ViewModel.Factory.IsToolVisible(tool).ShouldBeTrue();
        tool.Rows.Select(r => (r.Console, r.Line)).ShouldBe([(second, 2), (first, 3)], "by name: Line 2, Line 3");
        tool.Rows[1].Name.ShouldBe(Localization.Loc.Instance.Format("Bookmarks.Line", 3));
        tool.Rows[1].Where.ShouldBe(Localization.Loc.Instance.Format("Bookmarks.Where", first.Title, 3, "SELECT 3 AS c;"));
        var view = h.Window.GetVisualDescendants().OfType<BookmarksToolView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        var list = (ListBox)Of(T("Bookmarks.Title"));

        // Named and put in a folder; the list follows folder then name.
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => (i.DataContext as BookmarkRow)?.Line == 2));
        u.Click(Of(T("Bookmarks.Rename")));
        u.Answer("Totals");
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => (i.DataContext as BookmarkRow)?.Line == 3));
        u.Click(Of(T("Bookmarks.Folder")));
        u.Answer("Checks");
        Harness.Pump();
        tool.Rows.Select(r => r.Name).ShouldBe(["Totals", "Checks / " + Localization.Loc.Instance.Format("Bookmarks.Line", 3)]);
        h.Screenshot("mssql-bookmarks-window");
        u.TypeInto(Of(T("Bookmarks.Filter")), "check");
        tool.Rows.ShouldHaveSingleItem().Line.ShouldBe(3);
        u.TypeInto(Of(T("Bookmarks.Filter")), "AS y");
        tool.Rows.ShouldHaveSingleItem().Name.ShouldBe("Totals");
        u.TypeInto(Of(T("Bookmarks.Filter")), string.Empty);

        // Going to a bookmark shows its console at its line; a double click does the same.
        h.ViewModel.Factory.ActiveDocument.ShouldBe(second);
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().Last());
        u.Click(Of(T("Bookmarks.GoTo")));
        Harness.Pump();
        h.ViewModel.Factory.ActiveDocument.ShouldBe(first);
        first.Caret.ShouldBe(first.Text.IndexOf("SELECT 3", StringComparison.Ordinal));
        u.DoubleClick(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        h.ViewModel.Factory.ActiveDocument.ShouldBe(second);

        // A rename left empty keeps the name; removing takes the bookmark off its line.
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(Of(T("Bookmarks.Rename")));
        u.Answer(" ");
        tool.Rows[0].Name.ShouldBe("Totals");
        u.Click(Of(T("Bookmarks.Remove")));
        Harness.Pump();
        second.Bookmarks.ShouldBeEmpty();
        tool.Rows.ShouldHaveSingleItem().Console.ShouldBe(first);
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(Of(T("Bookmarks.Folder")));
        u.Answer(string.Empty);
        Harness.Pump();
        tool.Rows[0].Name.ShouldBe(Localization.Loc.Instance.Format("Bookmarks.Line", 3));
        h.ViewModel.Factory.SetActiveDockable(first);
        u.Click(h.EditorOf(first));
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.End, Ctrl);
        u.Press(PhysicalKey.F2, Ctrl);
        Harness.Pump();
        tool.Rows.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0008", "EDIT-0219", "EDIT-0215", "EDIT-0207")]
    public async Task The_editor_changes_database_and_data_source_prints_and_takes_the_colours_of_each_element()
    {
        var db = await ms.NewDatabaseAsync("sel");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var console = h.ViewModel.OpenConsole(ms.Add(h, "Main", database: "master"));
            ms.Add(h, "Other", database: db);

            // The database list switches the editor's database.
            await Run(u, h, console, "SELECT DB_NAME() AS db;");
            console.Results.Single().Rows.Single()[0].ShouldBe("master");
            u.Pick(h.In<ComboBox>(console, T("Console.Database")), db);
            await Run(u, h, console, "SELECT DB_NAME() AS db;");
            console.Results.Single().Rows.Single()[0].ShouldBe(db);

            // Another data source for the same editor: its text stays.
            u.Pick(h.In<ComboBox>(console, T("Console.DataSource")), "Other");
            await Until(() => console.Source.Name == "Other", "the other data source");
            console.Text.ShouldBe("SELECT DB_NAME() AS db;");
            await Run(u, h, console, "SELECT DB_NAME() AS db;");
            console.Results.Single().Rows.Single()[0].ShouldBe(db);

            // The script and a result print to PDF.
            var folder = Directory.CreateDirectory(Path.Combine(h.Root, "print")).FullName;
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "script.pdf"));
            u.ChooseFromMenu(h.EditorOf(console), T("Console.PrintScript"));
            await Until(() => File.Exists(Path.Combine(folder, "script.pdf")), "the printed script");
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "result.pdf"));
            u.Click(h.In<Button>(console, T("Console.PrintResult")));
            await Until(() => File.Exists(Path.Combine(folder, "result.pdf")), "the printed result");
            File.ReadAllBytes(Path.Combine(folder, "result.pdf")).Take(4).ShouldBe("%PDF"u8.ToArray());

            // Each SQL element takes a colour of its own; a wrong or empty one keeps the scheme's.
            u.OpenSettingsPage(T("Settings.Page.Appearance"));
            u.Fill(T("Settings.EditorFont"), "DejaVu Sans Mono");
            u.SetNumber(T("Settings.EditorFontSize"), 15);
            u.Fill(T("Settings.SyntaxColor.Keyword"), "#FF0000");
            u.Fill(T("Settings.SyntaxColor.Comment"), "not a colour");
            u.Find<ItemsControl>("SyntaxPreview").ItemsSource.ShouldBeAssignableTo<IReadOnlyList<SyntaxSample>>()!.First().Brush
                .ShouldBeOfType<Avalonia.Media.SolidColorBrush>().Color.ShouldBe(Avalonia.Media.Color.Parse("#FF0000"));
            h.Services.Settings.Current.Appearance.SyntaxColorOverrides.ShouldBe(["#FF0000", string.Empty, string.Empty, "not a colour"]);
            ((Avalonia.Media.SolidColorBrush)Services.ThemeService.SyntaxBrushes[0]).Color.ShouldBe(Avalonia.Media.Color.Parse("#FF0000"));
            ((Avalonia.Media.SolidColorBrush)Services.ThemeService.SyntaxBrushes[3]).Color.ShouldBe(Avalonia.Media.Color.Parse(Services.ThemeService.SyntaxColors[Core.Settings.SyntaxScheme.Default][3]));
            u.Click(u.TabHeader(h, console));
            h.EditorOf(console).FontFamily.Name.ShouldBe("DejaVu Sans Mono");
            h.EditorOf(console).FontSize.ShouldBe(15);
            h.Screenshot("mssql-element-colours");
            u.OpenSettingsPage(T("Settings.Page.Appearance"));
            u.Fill(T("Settings.SyntaxColor.Keyword"), string.Empty);
            ((Avalonia.Media.SolidColorBrush)Services.ThemeService.SyntaxBrushes[0]).Color.ShouldBe(Avalonia.Media.Color.Parse("#4F8FE8"));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
