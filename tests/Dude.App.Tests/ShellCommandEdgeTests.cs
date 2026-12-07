using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Connections;
using Dude.Sdk.Editing;

namespace Dude.App.Tests;

/// <summary>
/// When the window's commands can run and what they run on: the explorer's data source or the active tab's, a console
/// or a data editor, a file tab of each kind, a grid or its detail grid with the keyboard, or a model not being typed in.
/// </summary>
public class ShellCommandEdgeTests
{
    private static bool Can(Harness h, string id) => h.Services.Commands.Find(id)!.CanExecute();

    private static DataSource Unreachable(Harness h, string name = "Here") =>
        h.Services.DataSources.Save(new DataSource { Name = name, Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void A_new_console_and_submitting_changes_follow_the_selection_or_the_active_tab()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        var source = Unreachable(h);

        // Nothing selected and a tab without a data source: no console to open.
        explorer.Selected = null;
        h.ViewModel.OpenSettings();
        Can(h, CommandIds.NewConsole).ShouldBeFalse();

        // The active tab's data source, then the explorer's selection.
        var console = h.ViewModel.OpenConsole(source);
        Can(h, CommandIds.NewConsole).ShouldBeTrue();
        explorer.Selected = new DataSourceNode(explorer, source);
        Can(h, CommandIds.NewConsole).ShouldBeTrue();
        h.Services.Commands.TryExecute(CommandIds.NewConsole).ShouldBeTrue();
        h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Count().ShouldBe(2);
        explorer.Selected = null;

        // Submitting goes to the console's result, or to the data editor's changes.
        h.ViewModel.Factory.Show(console);
        h.Services.Commands.TryExecute(CommandIds.SubmitChanges).ShouldBeTrue();
        var table = h.ViewModel.OpenTable(source, new TableRef("public", "t"));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(table);
        h.Services.Commands.TryExecute(CommandIds.SubmitChanges).ShouldBeTrue();
        table.HasChanges.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EDIT-0125")]
    public async Task File_commands_need_a_file_tab_of_their_kind()
    {
        using var h = new Harness();
        var markdown = Path.Combine(h.Root, "notes.md");
        var sql = Path.Combine(h.Root, "script.sql");
        await File.WriteAllTextAsync(markdown, "# notes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(sql, "SELECT 1;", TestContext.Current.CancellationToken);

        // No file tab.
        h.ViewModel.OpenSettings();
        h.ViewModel.IsLightEdit.ShouldBeFalse();
        foreach (var id in new[] { CommandIds.Highlight, CommandIds.LightEdit, CommandIds.RevertFile, CommandIds.RenameFile })
        {
            Can(h, id).ShouldBeFalse(id);
        }

        // Light edit stays offered while it is on, even on another tab.
        h.ViewModel.IsLightEdit = true;
        Can(h, CommandIds.LightEdit).ShouldBeTrue();
        h.ViewModel.IsLightEdit = false;

        // A SQL file: no highlight; revert once changed; rename as it has a path.
        h.ViewModel.OpenFiles([sql]);
        var script = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(f => f.Path == sql);
        Can(h, CommandIds.Highlight).ShouldBeFalse();
        Can(h, CommandIds.LightEdit).ShouldBeTrue();
        Can(h, CommandIds.RevertFile).ShouldBeFalse();
        Can(h, CommandIds.RenameFile).ShouldBeTrue();
        script.Text = "SELECT 2;";
        Can(h, CommandIds.RevertFile).ShouldBeTrue();

        // A new file has no path: nothing to revert to or rename.
        var untitled = (FileDocumentViewModel)h.ViewModel.Factory.OpenDocument(new FileDocumentViewModel("untitled", null));
        untitled.Text = "SELECT 3;";
        h.ViewModel.Factory.ActiveDocument.ShouldBe(untitled);
        Can(h, CommandIds.RevertFile).ShouldBeFalse();
        Can(h, CommandIds.RenameFile).ShouldBeFalse();

        // Markdown: highlight while editing, not in reader mode.
        h.ViewModel.OpenFiles([markdown]);
        var notes = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(f => f.Path == markdown);
        notes.IsMarkdown.ShouldBeTrue();
        Can(h, CommandIds.Highlight).ShouldBeTrue();
        notes.ReaderMode = true;
        Can(h, CommandIds.Highlight).ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EDIT-0125")]
    public async Task Revert_and_rename_of_a_file_tab_at_their_edges()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "a.sql");
            await File.WriteAllTextAsync(path, "SELECT 1;", TestContext.Current.CancellationToken);

            // Nothing to revert: a new file, or a file without changes.
            var untitled = new FileDocumentViewModel("u", null) { Text = "x" };
            await untitled.Revert();
            untitled.Text.ShouldBe("x");
            var file = new FileDocumentViewModel("f", path);
            await file.Revert();
            file.Text.ShouldBe("SELECT 1;");

            // Changed: reverted without a question when nobody asks, kept when the question is declined, reverted when accepted.
            file.Text = "changed";
            await file.Revert();
            (file.Text, file.IsModified).ShouldBe(("SELECT 1;", false));
            file.Text = "changed";
            file.Confirm = (_, _) => Task.FromResult(false);
            await file.Revert();
            file.Text.ShouldBe("changed");
            file.Confirm = (_, _) => Task.FromResult(true);
            await file.Revert();
            file.Text.ShouldBe("SELECT 1;");

            // Renamed to its own name: nothing moves; renamed without a listener, then with one.
            file.AskText = (_, _) => Task.FromResult<string?>("a.sql");
            await file.Rename();
            file.Path.ShouldBe(path);
            file.AskText = (_, _) => Task.FromResult<string?>("b.sql");
            await file.Rename();
            file.Path.ShouldBe(Path.Combine(root, "b.sql"));
            var moves = new List<(string, string)>();
            file.Renamed += (_, move) => moves.Add(move);
            file.AskText = (_, _) => Task.FromResult<string?>("c.sql");
            await file.Rename();
            moves.ShouldBe([(Path.Combine(root, "b.sql"), Path.Combine(root, "c.sql"))]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void Undo_goes_to_the_grid_with_the_keyboard_or_its_detail_else_to_a_model_not_being_typed_in()
    {
        using var h = new Harness();
        var source = Unreachable(h);

        // No grid and no model.
        h.ViewModel.OpenSettings();
        Can(h, CommandIds.UndoEdit).ShouldBeFalse();
        Can(h, CommandIds.DuplicateRows).ShouldBeFalse();

        // A data editor whose grid does not have the keyboard, nor a detail grid.
        var table = h.ViewModel.OpenTable(source, new TableRef("public", "orders"));
        Can(h, CommandIds.UndoEdit).ShouldBeFalse();
        Can(h, CommandIds.DuplicateRows).ShouldBeFalse();

        // Its grid with the keyboard.
        table.GridFocus = () => true;
        Can(h, CommandIds.DuplicateRows).ShouldBeTrue();
        h.Services.Commands.TryExecute(CommandIds.UndoEdit).ShouldBeTrue();
        table.GridFocus = () => false;

        // Its detail grid: one without the keyboard, then with it.
        table.DetailLink = new DetailLink(new TableRef("public", "lines"), ["order_id"], ["id"]);
        var detail = table.Detail.ShouldNotBeNull();
        Can(h, CommandIds.DuplicateRows).ShouldBeFalse();
        detail.GridFocus = () => true;
        Can(h, CommandIds.DuplicateRows).ShouldBeTrue();
        h.Services.Commands.TryExecute(CommandIds.UndoEdit).ShouldBeTrue();

        // A model: undo while no box of it is typed in.
        var model = h.ViewModel.OpenModel(Path.Combine(h.Root, "m.dudemodel"));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(model);
        Can(h, CommandIds.UndoEdit).ShouldBeTrue();
        h.Services.Commands.TryExecute(CommandIds.UndoEdit).ShouldBeTrue();
        model.Typing = () => true;
        Can(h, CommandIds.UndoEdit).ShouldBeFalse();
    }
}
