using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.History;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The Files tool window's actions at their edges: questions cancelled or not asked, folders renamed and deleted,
/// failures from the disk, workspaces moved, and requests nobody listens to.
/// </summary>
public class FilesEdgeTests
{
    private static string Folder(Harness h, string name) => Directory.CreateDirectory(Path.Combine(h.Root, "edge", name)).FullName;

    /// <summary>A Files tool of its own (no window listens to it) whose questions get the queued answers.</summary>
    private static (FilesToolViewModel Files, Queue<string?> Answers) Tool(Harness h)
    {
        var files = new FilesToolViewModel(h.Services);
        var answers = new Queue<string?>();
        files.AskText = (_, _) => Task.FromResult(answers.Dequeue());
        return (files, answers);
    }

    private static FileNode Attached(FilesToolViewModel files, string path)
    {
        var root = files.Roots.Single(r => r.Kind == FileRootKind.Attached && r.FullPath == path);
        root.IsExpanded = true;
        return root;
    }

    private static async Task<FileNode> Child(FileNode folder, string name)
    {
        await folder.LoadAsync();
        return folder.Children.OfType<FileNode>().Single(c => c.Label == name);
    }

    [AvaloniaFact]
    public async Task Questions_nobody_asks_or_answers_change_nothing()
    {
        using var h = new Harness();
        var files = new FilesToolViewModel(h.Services); // no one to ask
        files.Selected = new FileNode(files, Path.Combine(h.Root, "x.sql"), false, h.Root);
        await files.RenameCommand.ExecuteAsync(null);
        await files.AttachCommand.ExecuteAsync(null);
        await files.NewWorkspaceCommand.ExecuteAsync(null);
        await files.MoveWorkspaceCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Files.Mounts.ShouldBeEmpty();

        // Answered with nothing: nothing happens either; a new workspace and a search tab go to nobody.
        var (tool, answers) = Tool(h);
        tool.Selected = files.Selected;
        answers.Enqueue(string.Empty);
        await tool.RenameCommand.ExecuteAsync(null);
        answers.Enqueue(string.Empty);
        await tool.AttachCommand.ExecuteAsync(null);
        answers.Enqueue(Path.Combine(h.Root, "ws"));
        await tool.NewWorkspaceCommand.ExecuteAsync(null);
        tool.FindInFiles();
        answers.ShouldBeEmpty();

        // A search for nothing finds nothing.
        var find = new FindInFilesViewModel(tool);
        await find.SearchCommand.ExecuteAsync(null);
        find.Results.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Folders_attach_from_the_home_folder_and_a_missing_one_is_reported()
    {
        using var h = new Harness();
        var (files, answers) = Tool(h);
        answers.Enqueue("~/no-such-folder-" + Guid.NewGuid().ToString("N"));
        await files.AttachCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Files.Mounts.ShouldBeEmpty();
        h.Services.Notifications.History.ShouldContain(n => n.Message.Contains("no-such-folder", StringComparison.Ordinal));

        var folder = Folder(h, "plain");
        answers.Enqueue(folder);
        await files.AttachCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Files.Mounts.Single().Workspace.ShouldBeNull("no workspace is open");
    }

    [AvaloniaFact]
    public async Task Folders_rename_and_delete_and_the_disk_refusing_is_reported()
    {
        using var h = new Harness();
        var (files, answers) = Tool(h);
        var folder = Folder(h, "tree");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        await File.WriteAllTextAsync(Path.Combine(folder, "sub", "inner.sql"), "--", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "taken.sql"), "--", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "a.sql"), "--", TestContext.Current.CancellationToken);
        answers.Enqueue(folder);
        await files.AttachCommand.ExecuteAsync(null);
        var root = Attached(files, folder);

        // A folder renamed: the bookmark of a file inside follows it, another bookmark stays.
        var outside = Path.Combine(folder, "a.sql");
        h.Services.Settings.Current.Files.Bookmarks.AddRange([Path.Combine(folder, "sub", "inner.sql"), outside]);
        files.Selected = await Child(root, "sub");
        answers.Enqueue("renamed");
        await files.RenameCommand.ExecuteAsync(null);
        Directory.Exists(Path.Combine(folder, "renamed")).ShouldBeTrue();
        h.Services.Settings.Current.Files.Bookmarks.ShouldBe([Path.Combine(folder, "renamed", "inner.sql"), outside]);

        // A name that is taken: the disk refuses and says why.
        files.Selected = await Child(root, "a.sql");
        answers.Enqueue("taken.sql");
        await files.RenameCommand.ExecuteAsync(null);
        File.Exists(outside).ShouldBeTrue();
        h.Services.Notifications.History.ShouldContain(n => n.Severity == Core.Notifications.NotificationSeverity.Error);

        // A bookmarked file renamed: its bookmark follows it.
        h.Services.Settings.Current.Files.Bookmarks.Add(Path.Combine(folder, "taken.sql"));
        files.Selected = await Child(root, "taken.sql");
        answers.Enqueue("kept.sql");
        await files.RenameCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Files.Bookmarks.ShouldContain(Path.Combine(folder, "kept.sql"));
        h.Services.Settings.Current.Files.Bookmarks.ShouldNotContain(Path.Combine(folder, "taken.sql"));

        // The attached folder itself, or nothing selected: nothing is renamed or deleted, nothing asked.
        foreach (var selected in new[] { root, null })
        {
            files.Selected = selected;
            await files.RenameCommand.ExecuteAsync(null);
            await files.DeleteCommand.ExecuteAsync(null);
        }

        Directory.Exists(folder).ShouldBeTrue();
        answers.ShouldBeEmpty();

        // Deleting declined: the folder stays.
        files.Selected = await Child(root, "renamed");
        files.Confirm = (_, _) => Task.FromResult(false);
        await files.DeleteCommand.ExecuteAsync(null);
        Directory.Exists(Path.Combine(folder, "renamed")).ShouldBeTrue();
        files.Confirm = null;

        // Deleting confirmed.
        Directory.CreateDirectory(Path.Combine(folder, "extra"));
        files.Confirm = (_, _) => Task.FromResult(true);
        files.Selected = await Child(root, "extra");
        await files.DeleteCommand.ExecuteAsync(null);
        Directory.Exists(Path.Combine(folder, "extra")).ShouldBeFalse();
        files.Confirm = null;

        // A bookmark deleted from the Bookmarks row: the tree is laid out again.
        files.Rebuild();
        var bookmarks = files.Roots.Single(r => r.Kind == FileRootKind.Bookmarks);
        files.Selected = bookmarks.Children.OfType<FileNode>().Single(c => c.FullPath == outside);
        await files.DeleteCommand.ExecuteAsync(null);
        File.Exists(outside).ShouldBeFalse();
        h.Services.Settings.Current.Files.Bookmarks.ShouldNotContain(outside);

        // A folder deleted without being asked (nobody asks); one gone already is reported.
        root = Attached(files, folder);
        files.Selected = await Child(root, "renamed");
        await files.DeleteCommand.ExecuteAsync(null);
        Directory.Exists(Path.Combine(folder, "renamed")).ShouldBeFalse();
        var errors = h.Services.Notifications.History.Count;
        files.Selected = new FileNode(files, Path.Combine(folder, "vanished"), true, folder);
        await files.DeleteCommand.ExecuteAsync(null);
        h.Services.Notifications.History.Count.ShouldBe(errors + 1);
    }

    [AvaloniaFact]
    public async Task Imports_need_a_data_source_a_picker_and_files_and_scopes_open_for_nobody()
    {
        using var h = new Harness();
        var files = new FilesToolViewModel(h.Services);
        files.ManageScopes();
        await files.ImportSqlFilesCommand.ExecuteAsync(null); // nothing selected

        var source = h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Q" });
        files.Selected = new FileNode(files, Path.Combine(h.Root, "q"), true, h.Root, FileRootKind.DataSourceQueries, source: source);
        await files.ImportSqlFolderCommand.ExecuteAsync(null); // no picker
        var picked = new Queue<IReadOnlyList<string>>([[], ["a.sql"], ["b.sql"]]);
        files.PickImport = _ => Task.FromResult(picked.Dequeue());
        await files.ImportSqlFilesCommand.ExecuteAsync(null); // cancelled
        await files.ImportSqlFilesCommand.ExecuteAsync(null); // nobody imports
        var imported = new List<string>();
        files.Import = (s, paths) => imported.AddRange(paths.Select(p => s.Name + ":" + p));
        await files.ImportSqlFolderCommand.ExecuteAsync(null);
        imported.ShouldBe(["Q:b.sql"]);
    }

    [AvaloniaFact]
    public async Task Scratches_take_the_next_free_number()
    {
        using var h = new Harness();
        var files = new FilesToolViewModel(h.Services);
        var scratches = Directory.CreateDirectory(Path.Combine(h.Services.Paths.Data, "scratches")).FullName;
        await File.WriteAllTextAsync(Path.Combine(scratches, "scratch_1.sql"), "--", TestContext.Current.CancellationToken);
        await files.NewScratchCommand.ExecuteAsync(null);
        File.Exists(Path.Combine(scratches, "scratch_2.sql")).ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_workspace_moves_with_its_attached_folders_and_a_move_the_disk_refuses_is_reported()
    {
        using var h = new Harness();
        var (files, answers) = Tool(h);
        var workspace = Folder(h, "ws");
        h.Services.Workspaces.Create(workspace, "ws"); // and opened
        var attached = Folder(h, "kept");
        answers.Enqueue(attached);
        await files.AttachCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Files.Mounts.Single().Workspace.ShouldBe(workspace);

        // Onto a folder that is there already: refused.
        var taken = Folder(h, "taken");
        await File.WriteAllTextAsync(Path.Combine(taken, "x"), "x", TestContext.Current.CancellationToken);
        answers.Enqueue(taken);
        await files.MoveWorkspaceCommand.ExecuteAsync(null);
        Directory.Exists(workspace).ShouldBeTrue();

        // Elsewhere: the attached folder goes with it; nobody listens for the moved workspace.
        var moved = Path.Combine(h.Root, "edge", "moved");
        answers.Enqueue(moved);
        await files.MoveWorkspaceCommand.ExecuteAsync(null);
        Directory.Exists(moved).ShouldBeTrue();
        h.Services.Settings.Current.Files.Mounts.Single().Workspace.ShouldBe(moved);
    }

    [AvaloniaFact]
    [Feature("EDIT-0079", "EDIT-0126")]
    public async Task New_query_files_bookmarks_quick_load_and_a_file_s_dialect_at_their_edges()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        var vm = h.ViewModel;
        vm.Factory.Explorer.Selected = vm.Factory.Explorer.Roots.OfType<DataSourceNode>().Single();

        // A new query file: named without ".sql", then the same name again (it exists).
        async Task NewFile(string answer)
        {
            var asking = vm.NewQueryFileAsync();
            await Until(() => vm.Prompt.IsOpen, "the file name question");
            vm.Prompt.Text = answer;
            vm.Prompt.Accept();
            await asking;
        }

        var name = Path.Combine(h.Root, "edge-new", "first");
        await NewFile(name);
        File.Exists(name + ".sql").ShouldBeTrue();
        var count = vm.Factory.OpenDocuments.Count;
        await NewFile(name + ".sql");
        vm.Factory.OpenDocuments.Count.ShouldBe(count, "it exists: nothing new opens");

        // A file's dialect: offline until attached, the data source's while attached, offline once it is gone.
        var file = vm.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Last();
        file.Target.Selected = null;
        file.Dialect!().ShouldBe(h.Services.OfflineDialect);
        file.Target.Refresh();
        file.Target.Select(source.Id);
        file.Dialect!().ShouldBe(driver.Dialect);

        // A SQL bookmark: not from a file tab, not from an empty console, not without a name; then kept.
        vm.Factory.Show(file);
        await vm.BookmarkSqlAsync();
        var console = vm.OpenConsole(source);
        await vm.BookmarkSqlAsync();
        console.Text = "SELECT 1";
        var asking = vm.BookmarkSqlAsync();
        await Until(() => vm.Prompt.IsOpen, "the bookmark name");
        vm.Prompt.Text = string.Empty;
        vm.Prompt.Accept();
        await asking;
        Directory.Exists(h.Services.SqlBookmarksFolder).ShouldBeFalse();
        asking = vm.BookmarkSqlAsync();
        await Until(() => vm.Prompt.IsOpen, "the bookmark name");
        vm.Prompt.Text = "kept";
        vm.Prompt.Accept();
        await asking;
        File.Exists(Path.Combine(h.Services.SqlBookmarksFolder, "kept.sql")).ShouldBeTrue();

        // Quick load lists history with and without the data source's name.
        h.Services.History.Add(new HistoryEntry { Sql = "SELECT 'named'", DataSourceName = "Plain" });
        h.Services.History.Add(new HistoryEntry { Sql = "SELECT 'unnamed'" });
        vm.QuickLoad();
        vm.Palette.Results.ShouldContain(r => r.Title.EndsWith("SELECT 'unnamed'", StringComparison.Ordinal));

        h.Services.DataSources.Remove(source.Id);
        file.Dialect!().ShouldBe(h.Services.OfflineDialect);
    }
}
