using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server console's editor as a user works with its text: the scrollbar as a map with changed lines and server
/// errors, and selected text dragged to another place, copied with Ctrl, or moved to another console beside it.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerEditorTextToolsUiTests(SqlServerUi ms)
{
    private static readonly string Script = string.Join('\n', Enumerable.Range(1, 30).Select(i => $"-- line {i:00} " + new string('x', 110)));

    private static DataTransfer Dragged(QueryConsoleViewModel console, TextEditor editor)
    {
        var item = new DataTransferItem();
        item.Set(QueryConsoleView.TextDragFormat, $"{console.Id}\n{editor.SelectionStart}\n{editor.SelectionLength}");
        item.Set(DataFormat.Text, editor.SelectedText);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    private static DataTransfer PlainText(string text)
    {
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, text);
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }

    /// <summary>Where line <paramref name="line"/> (1-based) starts, in window coordinates.</summary>
    private static Point LineStart(Harness h, TextEditor editor, int line)
    {
        Harness.Pump();
        var view = editor.TextArea.TextView;
        var at = view.GetVisualPosition(new TextViewPosition(line, 1), VisualYPosition.LineMiddle) - view.ScrollOffset + new Point(2, 0);
        return view.TranslatePoint(at, h.Window)!.Value;
    }

    /// <summary>A point a little into line <paramref name="line"/> (1-based), in the editor's text area's coordinates.</summary>
    private static Point OnLine(Harness h, TextEditor editor, int line) => h.Window.TranslatePoint(Inside(h, editor, line), editor.TextArea)!.Value;

    /// <summary>A point a little into line <paramref name="line"/> (1-based), in window coordinates: on its text.</summary>
    private static Point Inside(Harness h, TextEditor editor, int line) => LineStart(h, editor, line) + new Point(30, 0);

    /// <summary>Selects lines <paramref name="first"/> to <paramref name="last"/> (1-based, whole lines) with the keyboard.</summary>
    private static void SelectLines(User u, int first, int last)
    {
        u.Press(PhysicalKey.Home, RawInputModifiers.Control);
        for (var i = 1; i < first; i++)
        {
            u.Press(PhysicalKey.ArrowDown);
        }

        for (var i = first; i <= last; i++)
        {
            u.Press(PhysicalKey.ArrowDown, RawInputModifiers.Shift);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0211")]
    public async Task The_scrollbar_map_marks_changed_lines_and_errors_and_scrolls_where_clicked()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.ScrollbarMap"));
        h.Services.Settings.Current.Editor.ScrollbarMap.ShouldBeTrue();
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"), Script + "\nSELECT * FROM dbo.not_there;");
        var editor = h.EditorOf(console);
        var map = h.ViewOf(console).GetVisualDescendants().OfType<ScrollMapBar>().Single();
        map.IsEffectivelyVisible.ShouldBeTrue();
        editor.VerticalScrollBarVisibility.ShouldBe(ScrollBarVisibility.Hidden);
        map.LineLengths!.Count.ShouldBe(31);
        map.ChangedLines.ShouldBeEmpty();

        // An edited line and a server error are marked.
        u.Click(editor);
        u.Press(PhysicalKey.Home, RawInputModifiers.Control);
        u.Press(PhysicalKey.ArrowDown);
        u.Press(PhysicalKey.End);
        u.Type(" changed");
        await Until(() => map.ChangedLines!.SetEquals([1]), "the changed line on the map");
        u.Press(PhysicalKey.End, RawInputModifiers.Control);
        u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
        await Until(() => console.Question is { IsError: true }, "the failed statement");
        u.Click(h.In<Button>(console, T("Console.Stop")));
        await Until(() => !console.IsRunning, "the end of the run");
        await Until(() => map.ProblemLines!.Contains(30), "the error on the map");
        h.Screenshot("mssql-scrollbar-map");

        // A click near the top scrolls there; the frame follows.
        u.Click(map);
        await Until(() => map.Viewport.From > 0.1, "the editor scrolled");
        var middle = map.Viewport;
        middle.To.ShouldBeGreaterThan(middle.From);
        u.ClickAt(map, new Point(10, 1), MouseButton.Right);
        map.Viewport.ShouldBe(middle, "only the left button scrolls");
        u.Slide(map, new Point(10, map.Bounds.Height / 2), new Point(10, 0));
        await Until(() => map.Viewport.From == 0, "dragged back to the top");

        // Off: the scrollbar is back.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.ScrollbarMap"), false);
        h.Services.Settings.Current.Editor.ScrollbarMap.ShouldBeFalse();
        h.ViewModel.Factory.Show(console);
        map = h.ViewOf(console).GetVisualDescendants().OfType<ScrollMapBar>().Single();
        await Until(() => !map.IsVisible, "the map hidden");
        editor.VerticalScrollBarVisibility.ShouldBe(ScrollBarVisibility.Auto);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0214")]
    public void Selected_text_is_dragged_within_an_editor_and_to_another_console()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = ms.Add(h, database: "master");
        var console = h.ViewModel.OpenConsole(source, Script);
        var editor = h.EditorOf(console);
        string[] lines = Script.Split('\n');

        // A click in the selection only moves the caret there.
        editor.TextArea.Focus();
        SelectLines(u, 3, 14);
        u.ClickAt(editor.TextArea, OnLine(h, editor, 5));
        editor.SelectionLength.ShouldBe(0);
        editor.TextArea.Caret.Line.ShouldBe(5);

        // A double click in the selection selects a word; Alt with a click there adds a caret instead of dragging.
        SelectLines(u, 3, 14);
        u.ClickAt(editor.TextArea, OnLine(h, editor, 5), clicks: 2);
        editor.SelectedText.ShouldNotContain("\n");
        SelectLines(u, 3, 14);
        u.ClickAt(editor.TextArea, OnLine(h, editor, 5), modifiers: RawInputModifiers.Alt);
        console.ExtraCarets.ShouldHaveSingleItem();
        u.ClickAt(editor.TextArea, OnLine(h, editor, 1));
        console.ExtraCarets.ShouldBeEmpty();

        // Moved to the top of the script.
        SelectLines(u, 3, 14);
        var block = editor.SelectedText;
        block.ShouldStartWith("-- line 03");
        u.Drag(editor.TextArea, Dragged(console, editor), at: LineStart(h, editor, 1), grab: Inside(h, editor, 5));
        console.Text.ShouldBe(block + lines[0] + "\n" + lines[1] + "\n" + string.Join('\n', lines.Skip(14)));
        editor.SelectedText.ShouldBe(block);

        // Copied with Ctrl: the text stays where it was too.
        SelectLines(u, 3, 14);
        var copied = editor.SelectedText;
        var before = console.Text;
        u.Drag(editor.TextArea, Dragged(console, editor), at: LineStart(h, editor, 1), modifiers: RawInputModifiers.Control, grab: Inside(h, editor, 5));
        console.Text.ShouldBe(copied + before);

        // Dropped on itself: nothing changes.
        SelectLines(u, 3, 14);
        before = console.Text;
        u.Drag(editor.TextArea, Dragged(console, editor), at: LineStart(h, editor, 5), grab: Inside(h, editor, 4));
        console.Text.ShouldBe(before);

        // Text from elsewhere is inserted where it was dropped.
        u.Drag(editor.TextArea, PlainText("SELECT 1;\n"), at: LineStart(h, editor, 1), grab: Inside(h, editor, 1));
        console.Text.ShouldStartWith("SELECT 1;\n");

        // An explorer object dropped is no text drag: its name goes in.
        h.DropOn(editor.TextArea, QueryConsoleUserExtensions.ObjectDrag(source.Id, "dbo.spt_values"), RawInputModifiers.None);
        console.Text.ShouldContain("dbo.spt_values");

        // Moved further down: the line goes where it was dropped.
        before = console.Text;
        SelectLines(u, 1, 1);
        u.Drag(editor.TextArea, Dragged(console, editor), at: LineStart(h, editor, 5), grab: Inside(h, editor, 1));
        var was = before.Split('\n');
        console.Text.Split('\n')[..4].ShouldBe([was[1], was[2], was[3], was[0]]);

        // Moved to another console beside this one.
        var other = h.ViewModel.OpenConsole(source, "-- other\n");
        u.Press(PhysicalKey.Backslash, RawInputModifiers.Control);
        var target = h.EditorOf(other);

        // A press below the text of a selected script puts the caret at the end: nothing to drag there.
        u.Click(target);
        u.Press(PhysicalKey.A, RawInputModifiers.Control);
        u.Click(target.TextArea);
        target.SelectionLength.ShouldBe(0);
        target.CaretOffset.ShouldBe(other.Text.Length);
        h.ViewModel.Factory.Show(console);
        u.Click(editor);
        SelectLines(u, 2, 3);
        var moved = editor.SelectedText;
        before = console.Text;
        u.Drag(editor.TextArea, Dragged(console, editor), to: target.TextArea, grab: Inside(h, editor, 2)); // below its text: at the end
        other.Text.ShouldBe("-- other\n" + moved);
        console.Text.ShouldBe(before.Remove(before.IndexOf(moved, StringComparison.Ordinal), moved.Length));
        h.Screenshot("mssql-drag-text");
    }
}
