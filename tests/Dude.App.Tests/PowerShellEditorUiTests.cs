using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Scripting;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>User steps of the PowerShell editor tests.</summary>
internal static class PowerShellUserExtensions
{
    /// <summary>PowerShell 7 and PowerShell Editor Services for the window (as Settings, Terminal sets them).</summary>
    public static void UsePowerShell(AppServices services)
    {
        services.Settings.Current.PowerShell.Executable = PowerShellForTests.Pwsh;
        services.Settings.Current.PowerShell.EditorServices = PowerShellForTests.EditorServices;
    }

    /// <summary>Opens a script (as from the Open File dialog) and returns its tab.</summary>
    public static FileDocumentViewModel OpenScript(this Harness h, string name, string text)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(h.Root, "scripts")).FullName, name);
        File.WriteAllText(path, text);
        h.ViewModel.OpenFiles([path]);
        Harness.Pump();
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
    }

    public static PowerShellEditorView ScriptView(this Harness h)
    {
        Harness.Pump();
        return h.Window.GetVisualDescendants().OfType<PowerShellEditorView>().Single(v => v.IsEffectivelyVisible);
    }

    /// <summary>Where a line and column (1-based) are shown, in the coordinates of the editor's text view.</summary>
    public static Point At(this PowerShellEditorView view, int line, int column)
    {
        var textView = view.Editor.TextArea.TextView;
        textView.EnsureVisualLines();
        return textView.GetVisualPosition(new TextViewPosition(line, column), VisualYPosition.LineMiddle) - textView.ScrollOffset;
    }

    /// <summary>The gutter of breakpoints.</summary>
    public static AbstractMargin Gutter(this PowerShellEditorView view) =>
        view.Editor.TextArea.LeftMargins.OfType<AbstractMargin>().Single(m => m.GetType().Name == "BreakpointMargin");

    /// <summary>Clicks the gutter beside a line (1-based).</summary>
    public static void ClickGutter(this User u, PowerShellEditorView view, int line)
    {
        var gutter = view.Gutter();
        var textView = view.Editor.TextArea.TextView;
        var y = view.At(line, 1).Y;
        u.ClickAt(gutter, new Point(gutter.Bounds.Width / 2, textView.TranslatePoint(new Point(0, y), gutter)!.Value.Y));
    }

    /// <summary>Clicks into the script's text and puts the caret at the end.</summary>
    public static void ClickToEnd(this User u, PowerShellEditorView view)
    {
        u.Click(view.Editor);
        u.Press(PhysicalKey.End, RawInputModifiers.Control);
    }

    /// <summary>The open completion list, if any.</summary>
    public static CompletionList? CompletionList(this PowerShellEditorView view) => view.Completion?.CompletionList;
}

/// <summary>
/// PowerShell scripts end to end: editing (highlighting, folding, comments, brackets), IntelliSense from PowerShell
/// Editor Services (completion, hover, problems), debugging (breakpoints in the gutter, steps, call stack, variables)
/// and running in the terminal, with a real PowerShell 7 and PSES.
/// </summary>
public class PowerShellEditorUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_script_is_edited_with_highlighting_folding_comments_brackets_and_breakpoints()
    {
        using var h = new Harness(s =>
        {
            s.Settings.Current.PowerShell.Executable = Path.Combine(Path.GetTempPath(), "no-such-pwsh");
            s.Settings.Current.PowerShell.EditorServices = string.Empty;
        });
        var u = new User(h);
        var file = h.OpenScript("edit.ps1", "function Get-Twice($n) {\n  $n * 2\n}\n");
        var view = h.ScriptView();
        h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FileText").IsEffectivelyVisible.ShouldBeFalse("the PowerShell editor has the text");
        h.Window.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == T("File.DataSource")).ShouldBeFalse("a script runs in PowerShell, not on a data source");

        // Without PowerShell 7 and PSES the editor still edits, and says what is missing and where to get it.
        await Until(() => view.FindControl<SelectableTextBlock>("LanguageStatus")!.Text?.Contains(PowerShellTools.EditorServicesUrl, StringComparison.Ordinal) == true, "what is missing");
        view.FindControl<SelectableTextBlock>("LanguageStatus")!.Text!.ShouldContain(PowerShellTools.InstallUrl);

        // Typing: the text follows, coloured by DUDE's lexer, and the function folds.
        u.ClickToEnd(view);
        u.Type("$x = [int]'4' # four\n");
        file.Text.ShouldEndWith("$x = [int]'4' # four\n");
        file.IsModified.ShouldBeTrue();
        view.Tokens.Select(t => t.Kind).ShouldContain(PsTokenKind.Command);
        view.Tokens.Select(t => t.Kind).ShouldContain(PsTokenKind.Type);
        view.Folding.AllFoldings.Single().StartOffset.ShouldBe(file.Text.IndexOf('{', StringComparison.Ordinal));
        h.Screenshot("190-powershell-editor");

        // Comments: the button and Ctrl+/ comment the caret's line and take it back.
        u.Press(PhysicalKey.Home, Ctrl);
        u.Click(T("Console.ToggleComment"));
        file.Text.ShouldStartWith("# function Get-Twice");
        u.Press(PhysicalKey.Slash, Ctrl);
        file.Text.ShouldStartWith("function Get-Twice");

        // Brackets: the caret at "{" finds the "}" that closes it.
        var open = file.Text.IndexOf('{', StringComparison.Ordinal);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.End);
        PowerShellEditing.MatchingBracket(file.Text, view.Tokens, view.Editor.CaretOffset).ShouldBe((open, file.Text.IndexOf('}', StringComparison.Ordinal)));

        // Breakpoints: F9 at the caret's line, a click in the gutter beside a line; a second click clears it.
        var script = file.PowerShell!;
        u.Press(PhysicalKey.F9);
        script.Breakpoints.ShouldBe([1]);
        u.ClickGutter(view, 4);
        script.Breakpoints.ShouldBe([1, 4]);
        u.ClickGutter(view, 2);
        u.ClickGutter(view, 4);
        script.Breakpoints.ShouldBe([1, 2]);
        h.Screenshot("191-powershell-breakpoints");

        // Running or debugging without PowerShell 7 says so.
        u.Click(T("PowerShell.Debug"));
        view.FindControl<TextBlock>("DebugStatus")!.Text!.ShouldContain(PowerShellTools.InstallUrl);
        script.DebugStatusIsError.ShouldBeTrue();
        u.Click(T("PowerShell.RunSelection"));
        u.Click(T("PowerShell.Run"));
        h.ViewModel.Factory.Terminal.Output.ShouldBeEmpty();

        // Reloaded from disk, the editor shows the file's text; renamed to a text file, the plain editor takes over.
        file.Save();
        File.WriteAllText(file.Path!, "Get-Date\n");
        File.SetLastWriteTimeUtc(file.Path!, DateTime.UtcNow.AddSeconds(5));
        await Until(() => view.Editor.Text == "Get-Date\n", "the reload");
        u.Click(T("File.Rename"));
        u.Answer("notes.txt");
        await Until(() => file.PowerShell is null, "the plain editor");
        u.Find<TextBox>(file.Title!).Text.ShouldBe("Get-Date\n");
        u.Click(T("File.Rename"));
        u.Answer("again.psm1");
        await Until(() => file.PowerShell is not null, "the PowerShell editor again");
        h.ScriptView().Editor.Text.ShouldBe("Get-Date\n");
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task PowerShell_7_and_editor_services_are_set_up_in_settings()
    {
        using var h = new Harness(s => s.Settings.Current.PowerShell.Executable = Path.Combine(Path.GetTempPath(), "no-such-pwsh"));
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Terminal"));
        var status = u.Find<SelectableTextBlock>("PowerShellStatus");
        status.Text!.ShouldContain(PowerShellTools.EditorServicesUrl);
        u.Fill(T("Settings.PowerShellPath"), PowerShellForTests.Pwsh);
        u.Fill(T("Settings.EditorServicesPath"), PowerShellForTests.EditorServices);
        h.Services.Settings.Current.PowerShell.Executable.ShouldBe(PowerShellForTests.Pwsh);
        h.Services.Settings.Current.PowerShell.EditorServices.ShouldBe(PowerShellForTests.EditorServices);
        status.Text.ShouldBe(Loc.Instance.Format("Settings.PowerShellFound", Path.GetFullPath(PowerShellForTests.Pwsh), Path.GetFullPath(PowerShellForTests.EditorServices)));
        h.Screenshot("192-powershell-settings");
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task IntelliSense_completes_explains_and_underlines_problems()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("intel.ps1", "Write-Output 'hi'\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;
        await Until(() => script.LanguageStatus is null, "PowerShell Editor Services", 120);

        // Completion: Ctrl+Space lists what fits, Enter takes the first match.
        u.ClickToEnd(view);
        u.Type("Get-ChildI");
        u.Press(PhysicalKey.Space, Ctrl);
        await Until(() => view.CompletionList() is { } list && list.CompletionData.Any(d => d.Text == "Get-ChildItem"), "the completion list");
        h.Screenshot("193-powershell-completion");
        u.Press(PhysicalKey.Enter);
        file.Text.ShouldContain("Get-ChildItem");

        // Typing "$" opens the list by itself.
        u.Type("\n$");
        await Until(() => view.CompletionList() is not null, "the variables");
        u.Type("P");
        u.Press(PhysicalKey.Escape);

        // Problems: PSScriptAnalyzer warns about an alias; the list says where, and choosing a problem goes there.
        u.Type("SVersionTable\ngci\n");
        await Until(() => script.Problems.Any(p => p.Message.Contains("gci", StringComparison.Ordinal)), "the problem", 120);
        var problem = script.Problems.First(p => p.Message.Contains("gci", StringComparison.Ordinal));
        problem.Line.ShouldBe(4);
        u.Click(T("PowerShell.Problems"));
        var list = u.Find<ListBox>(T("PowerShell.ProblemList"));
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => Equals(i.DataContext, problem)));
        file.CaretLine.ShouldBe(4);
        h.Screenshot("194-powershell-problems");

        // Hover: help about the command under the pointer, and the problem there.
        u.Hover(view.Editor.TextArea.TextView, view.At(1, 4));
        var popup = view.FindControl<Popup>("HoverPopup")!;
        await Until(() => popup.IsOpen, "the hover help");
        view.FindControl<SelectableTextBlock>("HoverText")!.Text!.ShouldContain("Write-Output");
        popup.IsOpen = false;
        u.Hover(view.Editor.TextArea.TextView, view.At(4, 2));
        await Until(() => popup.IsOpen, "the problem's hover");
        view.FindControl<SelectableTextBlock>("HoverText")!.Text!.ShouldContain(problem.Message);

        // Settings change: the language server starts again and the script opens in it.
        popup.IsOpen = false;
        u.OpenSettingsPage(T("Settings.Page.Terminal"));
        u.Fill(T("Settings.EditorServicesPath"), Path.Combine(PowerShellForTests.EditorServices, "PowerShellEditorServices"));
        h.ViewModel.Factory.Show(file);
        await Until(() => script.LanguageStatus is null && script.Problems.Count > 0, "the restarted server", 120);

        // The tab closes: the script leaves the language server; it comes back with the tab.
        u.Press(PhysicalKey.W, Ctrl);
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(file);
        u.Menu("_Window", T("Cmd.ReopenClosedTab"));
        h.ViewModel.Factory.OpenDocuments.ShouldContain(file);
        await Until(() => script.LanguageStatus is null, "the reopened script", 120);
    }

    private const string Debuggee = "function Twice($n) {\n  $m = $n * 2\n  $m\n}\n$greeting = 'hello'\n$y = Twice 21\n$z = $y + 1\nWrite-Output \"$greeting $y $z\"\n";

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_script_is_debugged_with_breakpoints_steps_the_call_stack_and_variables()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("debug.ps1", Debuggee);
        var view = h.ScriptView();
        var script = file.PowerShell!;

        // A breakpoint from the gutter; debugging stops there with the call stack and the variables.
        u.ClickGutter(view, 6);
        u.Click(T("PowerShell.Debug"));
        await Until(() => script.IsPaused && script.CurrentLine == 6, "the breakpoint", 120);
        await Until(() => script.Variables.Any(v => v.Name == "$greeting"), "the variables");
        script.Variables.First(v => v.Name == "$greeting").Value.ShouldBe("\"hello\"");
        view.FindControl<TabItem>("DebugTab")!.IsSelected.ShouldBeTrue();
        h.Screenshot("195-powershell-debugging");
        u.Click(T("PowerShell.Problems"));
        u.Click(T("PowerShell.Debugging"));
        u.Pick(T("PowerShell.Scope"), "Script");
        await Until(() => script.SelectedScope?.Name == "Script" && script.Variables.Count > 0, "the script scope");
        var variables = u.Find<ListBox>(T("Debugger.Variables"));
        u.Click(variables.GetVisualDescendants().OfType<ListBoxItem>().First());
        var stack = u.Find<ListBox>(T("Debugger.Stack"));
        u.Click(stack.GetVisualDescendants().OfType<ListBoxItem>().First());

        // Steps: into the function (button), over a line (F10), out again (Shift+F11), over (button).
        u.Click(T("Debugger.StepInto"));
        await Until(() => script.IsPaused && script.CurrentLine < 5, "inside Twice");
        var inner = script.CurrentLine!.Value;
        u.Click(view.Editor);
        u.Press(PhysicalKey.F10);
        await Until(() => script.IsPaused && script.CurrentLine > inner && script.CurrentLine < 5, "the function's next line");
        u.Press(PhysicalKey.F11, Shift);
        await Until(() => script.IsPaused && script.CurrentLine >= 6, "back in the script");
        var line = script.CurrentLine!.Value;
        u.Click(T("Debugger.StepOver"));
        await Until(() => script.IsPaused && script.CurrentLine > line, "the next line");

        // A breakpoint set while paused counts; continuing (F5) ends the script.
        u.Click(view.Editor);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.F9);
        script.Breakpoints.ShouldBe([1, 6]);
        u.Press(PhysicalKey.F5);
        await Until(() => !script.IsDebugging, "the end of the script");
        script.DebugStatus.ShouldBe(T("PowerShell.DebugFinished"));

        // Stopping a paused session: the Stop button, then Shift+F5.
        u.ClickGutter(view, 1);
        script.Breakpoints.ShouldBe([6]);
        u.Click(T("PowerShell.Debug"));
        await Until(() => script.IsPaused, "the breakpoint again", 120);
        u.Click(T("Debugger.StepInto"));
        await Until(() => script.IsPaused && script.CurrentLine < 5, "inside Twice again");
        u.Click(T("Debugger.StepOut"));
        await Until(() => script.IsPaused && script.CurrentLine >= 6, "the step out");
        u.Click(T("Debugger.Stop"));
        await Until(() => !script.IsDebugging, "the stopped session");
        script.DebugStatus.ShouldBe(T("PowerShell.DebugStopped"));
        u.Click(view.Editor);
        u.Press(PhysicalKey.F5);
        await Until(() => script.IsPaused, "the third session", 120);
        u.Press(PhysicalKey.F5, Shift);
        await Until(() => !script.IsDebugging, "the session stopped from the keyboard");

        // Closing the tab ends a running session.
        u.Press(PhysicalKey.F5);
        await Until(() => script.IsPaused, "the fourth session", 120);
        u.Press(PhysicalKey.W, Ctrl);
        await Until(() => !script.IsDebugging, "the session of the closed tab");
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_script_or_its_selection_runs_in_the_terminal()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("run.ps1", "$a = 20 + 22\n\"answer $a\"\n");
        var view = h.ScriptView();
        var terminal = h.ViewModel.Factory.Terminal;

        // The changed script is saved, then run in PowerShell 7 in the terminal.
        u.ClickToEnd(view);
        u.Type("\"done\"\n");
        u.Click(T("PowerShell.Run"));
        file.IsModified.ShouldBeFalse();
        h.ViewModel.Factory.IsToolVisible(terminal).ShouldBeTrue();
        await Until(() => terminal.Output.Contains("answer 42", StringComparison.Ordinal) && terminal.Output.Contains("done", StringComparison.Ordinal), "the script's output", 120);
        h.Screenshot("196-powershell-run");

        // The selection (F8), then the caret's line (the button), in the same PowerShell.
        terminal.Clear();
        u.Click(view.Editor);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.End, Shift);
        u.Press(PhysicalKey.F8);
        u.Press(PhysicalKey.ArrowDown);
        u.Click(T("PowerShell.RunSelection"));
        await Until(() => terminal.Output.Contains("answer 42", StringComparison.Ordinal), "the selection's output", 120);
        terminal.Output.ShouldContain("> $a = 20 + 22");
    }
}
