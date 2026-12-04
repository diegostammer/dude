using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>The console's editor where users rarely go: no console behind it, odd keys, drops and clicks off the text.</summary>
public class QueryConsoleViewEdgeTests
{
    private static DataSource Unreachable(Harness h) =>
        h.Services.DataSources.Save(new DataSource { Name = "Edge", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    private static void Press(Window window, Point at, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.MouseDown(at, button, modifiers);
        window.MouseUp(at, button, modifiers);
        Harness.Pump();
    }

    [AvaloniaFact]
    public void A_console_view_without_a_console_ignores_input()
    {
        using var h = new Harness();
        var view = new QueryConsoleView();
        var window = new Window { Width = 800, Height = 600, Content = view };
        window.Show();
        Harness.Pump();
        view.StepCaret(); // nothing to animate yet
        var editor = view.GetVisualDescendants().OfType<TextEditor>().First();
        editor.TextArea.Focus();
        window.KeyTextInput("(");
        Harness.Pump();
        editor.Text.ShouldBe("(", "no console: no closing bracket");
        window.Close();

        // A view that let go of its console: clicks, the menu and the gutter do nothing.
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h));
        var shown = new QueryConsoleView { DataContext = console };
        window = h.Window;
        var main = window.Content;
        window.Content = shown;
        Harness.Pump();
        var shownEditor = shown.GetVisualDescendants().OfType<TextEditor>().First();
        shown.DataContext = null;
        Harness.Pump();
        var inside = shownEditor.TranslatePoint(new Point(60, 40), window)!.Value;
        var hit = window.InputHitTest(inside) as Visual;
        hit!.FindAncestorOfType<TextEditor>(includeSelf: true).ShouldBe(shownEditor);
        Press(window, inside, MouseButton.Left);
        Press(window, inside, MouseButton.Right);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        var margin = shown.GetVisualDescendants().OfType<AbstractMargin>().First(m => m.GetType().Name == "StatementMargin");
        margin.InvalidateVisual();
        Press(window, margin.TranslatePoint(new Point(5, 5), window)!.Value, MouseButton.Left);
        shown.DataContext = console;
        Harness.Pump();

        // The gutter drawn while the text's lines are being rebuilt draws nothing.
        shownEditor.Text = "SELECT 1;\nSELECT 2;";
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(20, 20));
        using (var context = bitmap.CreateDrawingContext())
        {
            margin.Render(context);
        }

        window.Content = main;
    }

    [AvaloniaFact]
    public void The_editor_handles_brackets_vim_keys_spelling_drops_and_clicks_off_the_text()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(Unreachable(h));
        var editor = h.EditorOf(console);
        var settings = h.Services.Settings.Current.Editor;
        string TypeAt(string text, int caret, string typed)
        {
            u.Write(h, console, text);
            editor.CaretOffset = caret;
            u.Type(typed);
            return editor.Text;
        }

        // Brackets close at the end, before a comma or semicolon, not before a word; quotes not after a letter.
        TypeAt("x", 1, "[").ShouldBe("x[]");
        TypeAt("a,b", 1, "(").ShouldBe("a(),b");
        TypeAt("a;", 1, "(").ShouldBe("a();");
        TypeAt("ab", 1, "(").ShouldBe("a(b");
        TypeAt("it", 2, "'").ShouldBe("it'");
        TypeAt("x = ", 4, "\"").ShouldBe("x = \"\"");
        TypeAt("x", 1, "ab").ShouldBe("xab");
        settings.AutoCloseBrackets = false;
        TypeAt("x", 1, "(").ShouldBe("x(");
        settings.AutoCloseBrackets = true;

        // Vim: keys it has no name for go to the editor.
        settings.VimMode = true;
        u.Write(h, console, "SELECT 1");
        u.Click(editor);
        u.Press(PhysicalKey.Digit4);
        u.Press(PhysicalKey.Digit0, RawInputModifiers.Shift);
        u.Press(PhysicalKey.X, RawInputModifiers.Control);
        u.Press(PhysicalKey.G, RawInputModifiers.Shift);
        u.Press(PhysicalKey.J);
        u.Press(PhysicalKey.Semicolon);
        settings.VimMode = false;

        // Spelling fixes for the word at the caret when the pointer is on a correct word.
        u.Write(h, console, "SELECT 1 -- Helo world");
        editor.CaretOffset = editor.Text.IndexOf("Helo", StringComparison.Ordinal) + 1;
        Harness.Pump();
        var textView = editor.TextArea.TextView;
        var start = textView.GetVisualPosition(new AvaloniaEdit.TextViewPosition(1, 2), AvaloniaEdit.Rendering.VisualYPosition.LineMiddle) - textView.ScrollOffset;
        Press(h.Window, textView.TranslatePoint(start, h.Window)!.Value, MouseButton.Right);
        h.Window.GetVisualDescendants().OfType<MenuItem>().Any(m => m.Classes.Contains("spelling")).ShouldBeTrue();
        u.Press(PhysicalKey.Escape);

        // Alt+click and a click on the gutter below the last line do nothing.
        var below = editor.TranslatePoint(new Point(80, editor.Bounds.Height - 10), h.Window)!.Value;
        Press(h.Window, below, MouseButton.Left, RawInputModifiers.Alt);
        console.ExtraCarets.ShouldBeEmpty();
        var margin = h.ViewOf(console).GetVisualDescendants().OfType<AbstractMargin>().First(m => m.GetType().Name == "StatementMargin");
        Press(h.Window, margin.TranslatePoint(new Point(5, margin.Bounds.Height - 10), h.Window)!.Value, MouseButton.Left);
        console.IsRunning.ShouldBeFalse();

        // A drop of something other than a database object is ignored; plain text is left to the editor.
        var folder = new DataTransferItem();
        folder.Set(ExplorerToolView.NodeFormat, "folder:Shop");
        var other = new DataTransfer();
        other.Add(folder);
        var text = new DataTransfer();
        text.Add(DataTransferItem.CreateText("plain"));
        var unknown = new DataTransferItem();
        unknown.Set(DataFormat.CreateStringApplicationFormat("dude-test-other"), "x");
        var neither = new DataTransfer();
        neither.Add(unknown);
        u.Write(h, console, "SELECT 1");
        h.DropOn(editor, other, RawInputModifiers.None);
        h.DropOn(editor, neither, RawInputModifiers.None);
        editor.Text.ShouldBe("SELECT 1");
        h.DropOn(editor, text, RawInputModifiers.None);
        editor.Text.ShouldEndWith("plain", Case.Sensitive, "plain text drops as the editor's own");
    }

    [AvaloniaFact]
    public void Panes_beside_hidden_and_maximized_the_gliding_caret_and_results_of_a_detached_view()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(Unreachable(h));
        var view = h.ViewOf(console);

        // Results beside the script: hidden, shown, filling the console.
        console.ResultsBeside = true;
        console.ToggleResults();
        view.FindControl<Panel>("ResultsPanel")!.IsVisible.ShouldBeFalse();
        console.ToggleResults();
        console.MaximizeResults();
        view.FindControl<Border>("EditorArea")!.IsVisible.ShouldBeFalse();
        console.MaximizeResults();
        console.ResultsBeside = false;

        // The caret: still, snappy, then still again (its timer stops).
        var settings = h.Services.Settings.Current.Editor;
        u.Write(h, console, "SELECT 1;\nSELECT 2;");
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.ArrowUp);
        settings.CaretAnimation = CaretAnimation.Snappy;
        u.Press(PhysicalKey.ArrowDown);
        view.CaretTarget.ShouldNotBeNull();
        Thread.Sleep(80);
        view.StepCaret();
        view.AnimatedCaret.ShouldBe(view.CaretTarget);
        settings.CaretAnimation = CaretAnimation.None;
        u.Press(PhysicalKey.ArrowUp);
        view.CaretTarget.ShouldBeNull();
        view.StepCaret();

        // A result that changes after the view let go of its console rebuilds the tabs without one.
        var result = new ResultTabViewModel("r", [], "select 1");
        console.Results.Add(result);
        console.Results.Remove(result);
        view.DataContext = null;
        result.IsPinned = true;
        view.FindControl<TabControl>("ResultTabs")!.Items.OfType<TabItem>().ShouldNotContain(t => t.Tag == result);
        view.DataContext = console;
    }
}
