using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Scripting;
using Dude.Core.Settings;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The PowerShell editor's edge cases: labels, offsets, a script that cannot be saved, a detached editor.</summary>
public class PowerShellEditorUnitTests
{
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    [Fact]
    [Feature("EDIT-0014")]
    public void Labels_offsets_and_extensions()
    {
        new ScriptProblem(2, 3, 2, 5, ScriptSeverity.Hint, "use a full name", null).Label.ShouldBe("Hint · line 2:3 · use a full name");
        new ScriptFrameRow(new DebugFrameInfo(1, "<ScriptBlock>", null, 4)).Label.ShouldBe("<ScriptBlock>");
        PowerShellScriptViewModel.IsScript(null).ShouldBeFalse();
        PowerShellScriptViewModel.IsScript("/x/module.PSD1").ShouldBeTrue();
        PowerShellScriptViewModel.Offset("a\nbc", 5, 0).ShouldBe(4, "past the last line: the end of the text");
        PowerShellScriptViewModel.Offset("a\nbc", 1, -3).ShouldBe(2);
        PowerShellEditorView.WordStart("x Get-Ch", 8).ShouldBe(2);
        PowerShellEditorView.WordStart("$env:Pa", 7).ShouldBe(0);
        PowerShellEditorView.WordStart("($a_b-c:d.e9", 12).ShouldBe(1);
        PowerShellScriptViewModel.Position("ab", 0).ShouldBe((0, 0));
        foreach (var stop in " (=[{~/%!")
        {
            PowerShellEditorView.WordStart(stop + "ab", 3).ShouldBe(1);
        }

        new PowerShellEditorView.ScriptCompletion(new CompletionEntry("$x", "$x", null, 6, null)).Description.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public void A_script_that_cannot_be_saved_does_not_run()
    {
        using var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var u = new User(h);
        var file = h.OpenScript("gone.ps1", "'x'\n");
        var view = h.ScriptView();
        u.ClickToEnd(view);
        u.Type("'y'\n");
        Directory.Delete(Path.GetDirectoryName(file.Path!)!, recursive: true);
        u.Click(T("PowerShell.Run"));
        var script = file.PowerShell!;
        script.DebugStatusIsError.ShouldBeTrue();
        script.DebugStatus.ShouldBe(file.Error);
        u.Click(T("PowerShell.Debug"));
        script.IsDebugging.ShouldBeFalse();
        h.ViewModel.Factory.Terminal.Output.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public async Task A_debugging_session_ends_with_the_application()
    {
        var h = new Harness(PowerShellUserExtensions.UsePowerShell);
        var disposed = false;
        try
        {
            var language = h.Services.PowerShell;
            var start = language.StartDebugger;
            DebugAdapterClient? adapter = null;
            language.StartDebugger = (setup, folder) => adapter = start(setup, folder);
            var u = new User(h);
            var script = h.OpenScript("left.ps1", "'one'\n'two'\n").PowerShell!;
            var view = h.ScriptView();
            u.Click(view.Editor);
            u.Press(PhysicalKey.Home, RawInputModifiers.Control);
            u.Press(PhysicalKey.F9);
            u.Press(PhysicalKey.F5);
            await Until(() => script.IsPaused, "the breakpoint", 120);
            h.Dispose();
            disposed = true;
            adapter!.IsClosed.ShouldBeTrue("the debug adapter ended with DUDE");
        }
        finally
        {
            if (!disposed)
            {
                h.Dispose();
            }
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public void The_terminal_keeps_a_profile_of_the_same_name_and_adds_one_named_by_path()
    {
        using var h = new Harness();
        var terminal = h.ViewModel.Factory.Terminal;
        terminal.Profiles.Add(new TerminalProfile { Name = "PowerShell 7", Command = "/opt/other/pwsh" });
        terminal.Run("/opt/mine/pwsh", []);
        terminal.Profile!.Name.ShouldBe("/opt/mine/pwsh");
        terminal.Profiles.Count(p => p.Name == "PowerShell 7").ShouldBe(1);
        terminal.Run("/opt/mine/pwsh", []);
        terminal.Profiles.Count(p => p.Command == "/opt/mine/pwsh").ShouldBe(1, "the profile is reused");
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public void Keys_and_text_the_editor_leaves_alone_and_a_closed_text_file()
    {
        using var h = new Harness(s => s.Settings.Current.PowerShell.Executable = Path.Combine(Path.GetTempPath(), "no-such-pwsh"));
        var u = new User(h);
        var file = h.OpenScript("keys.ps1", "# note\n");
        var view = h.ScriptView();
        var script = file.PowerShell!;

        // Other modifiers on the editor's keys do nothing of the editor's.
        u.ClickToEnd(view);
        foreach (var key in new[] { PhysicalKey.F5, PhysicalKey.F8, PhysicalKey.F10, PhysicalKey.F11, PhysicalKey.F9 })
        {
            u.Press(key, Alt);
        }

        script.Breakpoints.ShouldBeEmpty();
        script.IsDebugging.ShouldBeFalse();

        // Typing "-" in a comment or a string does not ask for completions.
        u.Press(PhysicalKey.ArrowUp);
        u.Press(PhysicalKey.End);
        u.Type(" a-b");
        u.Press(PhysicalKey.End, RawInputModifiers.Control);
        u.Type("'a-");
        view.Completion.ShouldBeNull();
        foreach (var typed in new[] { "'\n$", "a.", "b:", "c -", " = 1 / (2) % [3] {!} ~ ^ @ ? |;" })
        {
            u.Type(typed);
        }

        view.Completion.ShouldBeNull("no language server here");

        // A gutter click below the last line sets nothing.
        var gutter = view.Gutter();
        u.ClickAt(gutter, new Point(gutter.Bounds.Width / 2, gutter.Bounds.Height - 2));
        script.Breakpoints.ShouldBeEmpty();

        // An editor without a script ignores keys, caret moves, clicks and drawing.
        view.DataContext = null;
        Harness.Pump();
        u.Click(view.Editor);
        u.Press(PhysicalKey.F9);
        u.Press(PhysicalKey.Home, RawInputModifiers.Control);
        u.ClickGutter(view, 1);
        view.Editor.TextArea.TextView.InvalidateLayer(AvaloniaEdit.Rendering.KnownLayer.Background);
        view.Gutter().InvalidateVisual();
        h.Screenshot("197-powershell-detached");
        script.Breakpoints.ShouldBeEmpty();

        // A text file's tab closes like any other.
        var notes = Path.Combine(h.Root, "notes.txt");
        File.WriteAllText(notes, "plain");
        h.ViewModel.OpenFiles([notes]);
        Harness.Pump();
        var plain = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        plain.PowerShell.ShouldBeNull();
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(plain);
    }

    [AvaloniaFact]
    [Feature("EDIT-0014")]
    public void The_settings_search_finds_the_powershell_paths()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Terminal"));
        u.Fill(T("Settings.Filter"), "Editor Services");
        u.Find<Avalonia.Controls.ListBox>(T("Settings.Tab")).Items.Cast<SettingsPage>().Select(p => p.Id).ShouldContain("terminal");
        u.Press(PhysicalKey.W, RawInputModifiers.Control);
        h.ViewModel.Factory.OpenDocuments.OfType<SettingsDocumentViewModel>().ShouldBeEmpty();
    }
}
