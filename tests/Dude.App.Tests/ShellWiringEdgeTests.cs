using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>
/// What the main window gives a query console and the to-do window: consoles, file tabs that hold SQL or not and other
/// tabs, files saved with or without the platform's file chooser, and query files imported through it.
/// </summary>
public class ShellWiringEdgeTests
{
    [AvaloniaFact]
    [Feature("EDIT-0062", "EDIT-0125")]
    public async Task Consoles_and_the_todo_window_see_the_sql_tabs_and_files_are_chosen_through_the_chooser_when_there_is_one()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Here", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var sql = Path.Combine(h.Root, "script.sql");
        var text = Path.Combine(h.Root, "notes.txt");
        await File.WriteAllTextAsync(sql, "SELECT 1; -- TODO one", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(text, "TODO two", TestContext.Current.CancellationToken);
        h.ViewModel.OpenFiles([sql, text]);
        var files = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ToList();
        files.Count.ShouldBe(2);
        h.ViewModel.OpenAuditLog(); // a tab that is neither
        var other = h.ViewModel.OpenConsole(source, "SELECT 2; -- TODO three");
        var console = h.ViewModel.OpenConsole(source, "SELECT 3;");

        // Every console and SQL file by its title; a text file and other tabs are not offered.
        var tabs = h.ViewModel.Factory.TodoTool.Tabs!().ToList();
        tabs.Select(t => t.Item2).ShouldContain(other.Title);
        tabs.Select(t => t.Item2).ShouldContain(files.Single(f => f.Path == sql).Title);
        tabs.ShouldNotContain(t => ReferenceEquals(t.Item1, files.Single(f => f.Path == text)), "a text file is not SQL");
        var choices = console.OtherTexts!().ToList();
        choices.Count.ShouldBe(3, "the other console and both files; not the audit log");
        choices.Select(c => c.Title).ShouldContain(other.Title);
        choices.Single(c => c.Title == other.Title).Text().ShouldBe(other.Text);
        choices.Single(c => c.Title == files.Single(f => f.Path == sql).Title).Text().ShouldBe("SELECT 1; -- TODO one");

        // Saving asks the platform's chooser when there is one.
        h.ViewModel.FileDialogs = null;
        (await console.SaveFile!("Save", "a.sql")).ShouldBeNull();
        var dialogs = new FakeFileDialogs();
        dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "saved.sql"));
        h.ViewModel.FileDialogs = dialogs;
        (await console.SaveFile!("Save", "a.sql")).ShouldBe(Path.Combine(h.Root, "saved.sql"));

        // Importing query files: the chooser for a folder (chosen or not) or for files; nothing without a chooser.
        var queryFiles = h.ViewModel.Factory.Files;
        dialogs.Folders.Enqueue(null);
        (await queryFiles.PickImport!(true)).ShouldBeEmpty();
        dialogs.Folders.Enqueue(h.Root);
        (await queryFiles.PickImport!(true)).ShouldBe([h.Root]);
        dialogs.Files.Enqueue([sql]);
        (await queryFiles.PickImport!(false)).ShouldBe([sql]);
        h.ViewModel.FileDialogs = null;
        (await queryFiles.PickImport!(true)).ShouldBeEmpty();
    }
}
