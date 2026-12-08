using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>SQL and text files as a user works with them: changes on disk, autosave, EditorConfig, front matter, query files, Quick Load, Markdown, the terminal and LightEdit.</summary>
public class SqlFilesUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static string Folder(Harness h, string name) => Directory.CreateDirectory(Path.Combine(h.Root, "sqlfiles", name)).FullName;

    /// <summary>Opens a file (as from the Open File dialog) and returns its tab.</summary>
    private static FileDocumentViewModel Open(Harness h, string path)
    {
        h.ViewModel.OpenFiles([path]);
        Harness.Pump();
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
    }

    private static TextBox Editor(User u, FileDocumentViewModel file) => u.Find<TextBox>(file.Title!);

    /// <summary>Clicks at the end of the file's text and types there.</summary>
    private static void TypeAtEnd(User u, FileDocumentViewModel file, string text)
    {
        var editor = Editor(u, file);
        u.Click(editor);
        u.Press(PhysicalKey.End, Ctrl);
        u.Type(text);
    }

    [AvaloniaFact]
    [Feature("EDIT-0124", "EDIT-0099", "EDIT-0096", "EDIT-0063")]
    public async Task A_file_changed_by_another_program_reloads_or_asks_and_tabs_revert_rename_and_autosave()
    {
        using var h = new Harness();
        var u = new User(h);
        var path = Path.Combine(Folder(h, "disk"), "report.sql");
        File.WriteAllText(path, "select 1;");
        var file = Open(h, path);

        // Changed elsewhere while unchanged here: it reloads with a note.
        File.WriteAllText(path, "select 2;");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        await Until(() => file.Text == "select 2;", "the reload");
        u.Find<TextBlock>("FileNotice").Text.ShouldBe(T("File.Reloaded"));

        // Changed elsewhere while changed here: the user chooses.
        TypeAtEnd(u, file, " -- mine");
        file.IsModified.ShouldBeTrue();
        File.WriteAllText(path, "select 3;");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));
        await Until(() => file.DiskChanged, "the question about the change on disk");
        h.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "DiskChangedBanner").IsVisible.ShouldBeTrue();
        h.Screenshot("96-file-changed-on-disk");
        u.Click(T("File.KeepMine"));
        file.DiskChanged.ShouldBeFalse();
        file.Text.ShouldEndWith("-- mine");
        File.WriteAllText(path, "select 4;");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(15));
        await Until(() => file.DiskChanged, "the second question");
        u.Click(T("File.ReloadFromDisk"));
        file.Text.ShouldBe("select 4;");

        // Revert drops typed changes after asking.
        TypeAtEnd(u, file, " -- oops");
        u.Click(T("File.Revert"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the revert question");
        u.Click(u.Find<Button>(T("Common.No")));
        file.Text.ShouldEndWith("-- oops");
        u.RunFromPalette(T("File.Revert"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the revert question again");
        u.Click(u.Find<Button>(T("Common.Yes")));
        await Until(() => file.Text == "select 4;", "the reverted text");

        // Rename moves the file on disk; a name in use is refused.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "taken.sql"), string.Empty);
        u.Click(T("File.Rename"));
        u.Answer("taken.sql");
        await Until(() => file.Error == Loc.Instance.Format("File.Exists", "taken.sql"), "the refused name");
        u.RunFromPalette(T("File.Rename"));
        u.Answer("monthly.sql");
        await Until(() => file.Path!.EndsWith("monthly.sql", StringComparison.Ordinal), "the renamed file");
        File.Exists(path).ShouldBeFalse();

        // Autosave after a pause.
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.SetNumber(T("Settings.AutoSave"), 1);
        h.Services.Settings.Current.Text.AutoSaveSeconds.ShouldBe(1);
        h.ViewModel.Factory.Show(file);
        TypeAtEnd(u, file, " -- saved by itself");
        await Until(() => !file.IsModified && File.ReadAllText(file.Path!).EndsWith("-- saved by itself", StringComparison.Ordinal), "the autosave");

        // Deleted elsewhere: saving writes it again.
        File.Delete(file.Path!);
        await Until(() => file.DiskChanged && file.DiskMessage == T("File.DeletedOnDisk"), "the deleted file");
        u.Click(T("File.KeepMine"));
    }

    [AvaloniaFact]
    [Feature("EDIT-0044", "EDIT-0106", "EDIT-0015", "EDIT-0063")]
    public async Task Editorconfig_front_matter_and_the_offline_dialect_shape_a_file()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder(h, "styled");
        File.WriteAllText(Path.Combine(folder, ".editorconfig"), "root = true\n[*.sql]\nindent_style = space\nindent_size = 2\ntrim_trailing_whitespace = true\ninsert_final_newline = true\n");
        var path = Path.Combine(folder, "orders.sql");
        File.WriteAllText(path, "/*---\ntitle: Monthly orders\ndescription: Orders per month, for the board.\n---*/\nselect a from t where b ilike 'x'");
        var file = Open(h, path);
        file.Title.ShouldBe("Monthly orders");
        u.Find<TextBlock>("FileDescription").Text.ShouldBe("Orders per month, for the board.");
        u.Find<TextBlock>("EditorConfigSummary").Text.ShouldBe("2 spaces");
        h.Screenshot("97-front-matter-editorconfig");

        // Saving follows .editorconfig: no trailing spaces, a final new line.
        TypeAtEnd(u, file, ";   ");
        u.Press(PhysicalKey.S, Ctrl);
        File.ReadAllText(path).ShouldEndWith("ilike 'x';\n");

        // Without a data source, Format uses the dialect chosen in Settings.
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.Pick(T("Settings.OfflineDialect"), T("Settings.StandardSql"));
        h.ViewModel.Factory.Show(file);
        u.Click(T("File.Format"));
        file.Text.ShouldContain("ilike"); // not a standard SQL keyword
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.Pick(T("Settings.OfflineDialect"), "PostgreSQL");
        u.Check(T("Settings.FormatSqlOnSave"));
        u.Check(T("Settings.UseEditorConfig"), false);
        u.Check(T("Settings.UseEditorConfig"));
        h.ViewModel.Factory.Show(file);
        TypeAtEnd(u, file, " ");
        u.Press(PhysicalKey.S, Ctrl);
        await Until(() => File.ReadAllText(path).Contains("ILIKE", StringComparison.Ordinal), "the file formatted on save");

        // A header that names a data source attaches the file; "run: true" runs it when it opens.
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Board", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var runs = Path.Combine(folder, "runs.sql");
        File.WriteAllText(runs, "-- ---\n-- datasource: Board\n-- run: true\n-- ---\nselect 1;");
        h.ViewModel.OpenFiles([runs]);
        await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { Source.Name: "Board" } console && console.Text.Contains("select 1;", StringComparison.Ordinal), "the console it ran in");
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(f => f.Path == runs).Target.Selected!.Value.ShouldBe(shop.Id);
    }

    [AvaloniaFact]
    [Feature("EXEC-0032")]
    public void A_big_file_opens_only_its_beginning_but_runs_whole()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "Big", Host = "127.0.0.1", Port = 1 });
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.SetNumber(T("Settings.LargeFiles"), 1);
        var path = Path.Combine(Folder(h, "big"), "load.sql");
        var line = "insert into t values (1, 'a fairly long line of data to fill the file');\n";
        File.WriteAllText(path, string.Concat(Enumerable.Repeat(line, (1024 * 1024 / line.Length) + 100)));
        var file = Open(h, path);
        file.IsTruncated.ShouldBeTrue();
        file.Text.Length.ShouldBeLessThanOrEqualTo(FileDocumentViewModel.PreviewBytes);
        u.Find<TextBlock>("TruncatedNotice").IsVisible.ShouldBeTrue();
        Editor(u, file).IsReadOnly.ShouldBeTrue();
        u.Press(PhysicalKey.S, Ctrl);
        file.Error.ShouldBe(T("File.TruncatedReadOnly"));
        h.Screenshot("98-large-file");

        // Run and Open in console take the whole file.
        u.Pick(T("File.DataSource"), "Big");
        file.Target.IsAttached.ShouldBeTrue();
        file.FullText.Length.ShouldBe((int)new FileInfo(path).Length);
    }

    [AvaloniaFact]
    [Feature("EDIT-0079", "EDIT-0081", "EDIT-0024", "EDIT-0028", "EDIT-0107", "EDIT-0021")]
    public async Task Query_files_belong_to_their_data_source_and_keep_it()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Shop", Database = "shop", Color = "#3FB950", Icon = "ShoppingCart" });
        var other = h.Services.DataSources.Save(new DataSource { Name = "Warehouse", Database = "stock" });
        h.ViewModel.Factory.Explorer.Rebuild();

        // Without a data source, the command says what to do.
        u.Press(PhysicalKey.N, Ctrl | Alt | Shift);
        h.Services.Notifications.History[0].Message.ShouldBe(T("Files.ChooseDataSource"));

        // A new query file for the selected data source: named, created in its files folder, attached.
        u.Click(u.TreeRow("Shop"));
        u.Press(PhysicalKey.N, Ctrl | Alt | Shift);
        await Until(() => h.ViewModel.Prompt.IsOpen, "the name and folder question");
        h.ViewModel.Prompt.Title.ShouldBe(Loc.Instance.Format("Files.NewQueryFor", "Shop"));
        u.Answer(Path.Combine(h.Services.FilesFolderOf(shop), "sales"));
        var file = await Wait(h, "sales.sql");
        file.Target.Selected!.Value.ShouldBe(shop.Id);
        h.ViewModel.Factory.CloseDockable(file);

        // Reopened later from the Files tool window, it is still attached; the data source's row shows its colour and icon.
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.Open(T("Files.QueryFiles"));
        var row = h.ViewModel.Factory.Files.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>().Single(n => n.Kind == FileRootKind.DataSourceQueries && n.Label == "Shop");
        row.Color.ShouldBe("#3FB950");
        row.Icon.ShouldBe("ShoppingCart");
        u.Open("Shop");
        u.DoubleClick(u.TreeRow("sales.sql"));
        file = await Wait(h, "sales.sql");
        file.Target.Selected!.Value.ShouldBe(shop.Id);

        // Attached to another data source, it remembers that one.
        u.Pick(T("File.DataSource"), "Warehouse");
        h.Services.ScriptAttachments.Get(file.Path!).ShouldBe(other.Id);

        // The filter finds a data source's scripts by its name or database.
        u.TypeInto(u.Find<TextBox>(T("Files.Filter")), "stock");
        h.ViewModel.Factory.Files.Roots.Single(r => r.Kind == FileRootKind.QueryFiles).Children.OfType<FileNode>().Select(n => n.Label).ShouldBe(["Warehouse"]);
        u.TypeInto(u.Find<TextBox>(T("Files.Filter")), "shop");
        h.ViewModel.Factory.Files.Roots.Single(r => r.Kind == FileRootKind.QueryFiles).Children.OfType<FileNode>().Select(n => n.Label).ShouldBe(["Shop"]);
        u.TypeInto(u.Find<TextBox>(T("Files.Filter")), string.Empty);

        // SQL files and folders are imported into a data source's files.
        var outside = Folder(h, "import");
        File.WriteAllText(Path.Combine(outside, "one.sql"), "select 1;");
        Directory.CreateDirectory(Path.Combine(outside, "nested", "deep"));
        File.WriteAllText(Path.Combine(outside, "nested", "deep", "two.sql"), "select 2;");
        File.WriteAllText(Path.Combine(outside, "nested", "notes.txt"), "not sql");
        dialogs.Files.Enqueue([Path.Combine(outside, "one.sql"), Path.Combine(outside, "missing.sql")]);
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Files.ImportFiles"));
        await Until(() => File.Exists(Path.Combine(h.Services.FilesFolderOf(shop), "one.sql")), "the imported file");
        dialogs.Folders.Enqueue(Path.Combine(outside, "nested"));
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Files.ImportFolder"));
        await Until(() => File.Exists(Path.Combine(h.Services.FilesFolderOf(shop), "nested", "deep", "two.sql")), "the imported folder");
        File.Exists(Path.Combine(h.Services.FilesFolderOf(shop), "nested", "notes.txt")).ShouldBeFalse();
        h.Services.Notifications.History[0].Message.ShouldBe(Loc.Instance.Format("Files.Imported", 1, "Shop"));
        dialogs.Folders.Enqueue(null);
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Files.ImportFolder")); // cancelled
        h.Screenshot("99-query-files");
    }

    private static async Task<FileDocumentViewModel> Wait(Harness h, string name)
    {
        await Until(() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: { } p } && p.EndsWith(name, StringComparison.Ordinal), "the file " + name);
        return (FileDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    [AvaloniaFact]
    [Feature("EDIT-0020", "EDIT-0126", "EDIT-0127")]
    public async Task Linked_folders_follow_disk_and_git_while_bookmarks_and_quick_load_bring_sql_back()
    {
        using var h = new Harness();
        var u = new User(h);
        var repo = Folder(h, "repo");
        Git(repo, "init", "-q");
        File.WriteAllText(Path.Combine(repo, "tracked.sql"), "select 1;");
        Git(repo, "add", "tracked.sql");
        Git(repo, "-c", "user.email=t@example.com", "-c", "user.name=t", "commit", "-q", "-m", "first");
        File.WriteAllText(Path.Combine(repo, "tracked.sql"), "select 2;");
        File.WriteAllText(Path.Combine(repo, "new.sql"), "select 3;");

        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.Click(u.Find<Button>(T("Files.Attach")));
        u.Answer(repo);
        u.Open("repo");
        Mark(h, "tracked.sql").ShouldBe("M");
        Mark(h, "new.sql").ShouldBe("?");

        // A file another program adds shows up by itself.
        File.WriteAllText(Path.Combine(repo, "later.sql"), "select 4;");
        await Until(() => h.ViewModel.Factory.Files.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>().Any(n => n.Label == "later.sql"), "the new file in the tree");

        // Git's own data changing (reading the Git states rewrites its index) leaves the tree as it is: no rebuild after
        // the debounce of a change on disk.
        var tree = h.ViewModel.Factory.Files.Roots.Single(r => r.FullPath == repo);
        File.WriteAllText(Path.Combine(repo, ".git", "dude-note"), "x");
        for (var end = DateTime.UtcNow.AddSeconds(1); DateTime.UtcNow < end;)
        {
            Harness.Pump();
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        h.ViewModel.Factory.Files.Roots.Single(r => r.FullPath == repo).ShouldBeSameAs(tree);

        // A console's SQL kept as a bookmark with its data source, database and schema.
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Shop", Database = "shop", DefaultSchema = "sales", Host = "127.0.0.1", Port = 1 });
        h.ViewModel.Factory.Explorer.Rebuild();
        u.Click(u.Find<ToggleButton>(h.ViewModel.Factory.Explorer.Title!)); // back to the explorer
        u.Click(u.TreeRow("Shop"));
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.Click(h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.DataContext == console));
        u.SelectAllAndType("select count(*) from orders");
        u.RunFromPalette(T("Cmd.BookmarkSql"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the bookmark name");
        u.Answer("Order count");
        var bookmark = Path.Combine(h.Services.SqlBookmarksFolder, "Order count.sql");
        await Until(() => File.Exists(bookmark), "the bookmark file");
        var header = Dude.Core.Files.FrontMatter.Parse(File.ReadAllText(bookmark));
        (header.DataSource, header.Database, header.Schema).ShouldBe(("Shop", "shop", "sales"));
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.TreeRow(T("Files.SqlBookmarks")).ShouldNotBeNull();
        u.Open(T("Files.SqlBookmarks"));
        u.DoubleClick(u.TreeRow("Order count.sql"));
        (await Wait(h, "Order count.sql")).Target.Selected!.Value.ShouldBe(shop.Id);

        // Quick Load puts a bookmark, another tab's text or a history entry into the active editor.
        var target = h.ViewModel.NewFile();
        u.Press(PhysicalKey.O, Ctrl | Alt);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        h.ViewModel.Palette.QuickListName.ShouldBe(T("Cmd.QuickLoad"));
        u.Type("Order count");
        u.Press(PhysicalKey.Enter);
        target.Text.ShouldContain("select count(*) from orders");
        u.Press(PhysicalKey.O, Ctrl | Alt);
        u.Type("tracked");
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Factory.Show(console);
        u.Press(PhysicalKey.O, Ctrl | Alt);
        u.Type("Order count");
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldContain("select count(*) from orders" + Environment.NewLine);
    }

    private static string? Mark(Harness h, string name) =>
        h.ViewModel.Factory.Files.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>().Single(n => n.Label == name).GitMark;

    private static void Git(string folder, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        process.WaitForExit();
        process.ExitCode.ShouldBe(0, process.StandardError.ReadToEnd());
    }

    [AvaloniaFact]
    [Feature("EDIT-0134")]
    public async Task Search_results_are_edited_in_place_and_saved_unless_changed_meanwhile()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder(h, "search");
        var path = Path.Combine(folder, "needle.sql");
        File.WriteAllText(path, "select 'needle';\n");
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        u.Click(u.Find<Button>(T("Files.Attach")));
        u.Answer(folder);
        u.Click(u.Find<Button>(T("Files.Find")));
        var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInFilesViewModel>();
        u.TypeInto(u.Find<TextBox>(T("Files.FindText")), "needle");
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 1, "the match");
        u.Click(u.Find<TextBlock>("needle.sql:1"));
        find.HasPreview.ShouldBeTrue();
        u.TypeInto(u.Find<TextBox>(T("Files.Preview")), "select 'thread';");
        u.Click(T("Files.SavePreview"));
        File.ReadAllText(path).ShouldBe("select 'thread';");

        // Another program changed it meanwhile: the save is refused until it is reloaded.
        u.TypeInto(u.Find<TextBox>(T("Files.Preview")), "select 'mine';");
        File.WriteAllText(path, "select 'theirs';");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        u.Click(T("Files.SavePreview"));
        find.Status.ShouldBe(Loc.Instance.Format("Files.ChangedSince", "needle.sql"));
        File.ReadAllText(path).ShouldBe("select 'theirs';");
        u.Click(T("Files.ReloadPreview"));
        find.PreviewText.ShouldBe("select 'theirs';");
        find.PreviewModified.ShouldBeFalse();
        h.Screenshot("100-find-edit-in-place");
    }

    [AvaloniaFact]
    [Feature("EDIT-0073", "EDIT-0074", "EDIT-0016")]
    public void Markdown_files_show_a_live_preview_a_reader_mode_and_highlights()
    {
        using var h = new Harness();
        var u = new User(h);
        var path = Path.Combine(Folder(h, "md"), "notes.md");
        File.WriteAllText(path, "# Release notes\n\nSome **bold** words.");
        var file = Open(h, path);
        var preview = h.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "MarkdownPreview");
        preview.IsVisible.ShouldBeTrue();
        string.Concat(preview.GetVisualDescendants().OfType<SelectableTextBlock>().First().Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)).ShouldBe("Release notes");

        // The highlight shortcut marks the selection.
        var editor = Editor(u, file);
        u.Click(editor);
        editor.SelectionStart = file.Text.IndexOf("Some", StringComparison.Ordinal);
        editor.SelectionEnd = editor.SelectionStart + 4;
        u.Press(PhysicalKey.K, Ctrl | Alt);
        file.Text.ShouldContain("==Some==");
        u.Press(PhysicalKey.K, Ctrl | Alt);
        file.Text.ShouldContain("\nSome **bold**");
        h.Screenshot("101-markdown-preview");

        u.Click(u.Find<ToggleButton>(T("File.Preview")));
        preview.IsVisible.ShouldBeFalse();
        u.Click(u.Find<ToggleButton>(T("File.Preview")));

        // Reader mode shows the rendered text alone.
        u.Click(T("File.ReaderMode"));
        h.Window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "Reader").IsEffectivelyVisible.ShouldBeTrue();
        editor.IsEffectivelyVisible.ShouldBeFalse();
        h.Screenshot("102-reader-mode");
        u.Click(T("File.LeaveReaderMode"));
        editor.IsEffectivelyVisible.ShouldBeTrue();

        // A SQL file in reader mode is wrapped text.
        var sql = Path.Combine(Path.GetDirectoryName(path)!, "q.sql");
        File.WriteAllText(sql, "select 1;");
        Open(h, sql);
        u.RunFromPalette(T("File.ReaderMode"));
        h.Window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Name == "ReaderText" && t.IsEffectivelyVisible).Text.ShouldBe("select 1;");
    }

    [AvaloniaFact]
    [Feature("EDIT-0012", "EDIT-0014")]
    public async Task The_terminal_runs_commands_in_a_shell_the_user_chooses()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The test drives a POSIX shell.");
        using var h = new Harness();
        var u = new User(h);
        var terminal = h.ViewModel.Factory.Terminal;
        u.Press(PhysicalKey.F12, Alt);
        h.ViewModel.Factory.IsToolVisible(terminal).ShouldBeTrue();
        u.Pick(T("Terminal.Shell"), "sh");
        u.TypeInto(u.Find<TextBox>(T("Terminal.Input")), "echo hello-terminal");
        u.Press(PhysicalKey.Enter);
        await Until(() => terminal.Output.Contains("hello-terminal" + Environment.NewLine, StringComparison.Ordinal) && terminal.IsRunning, "the command's output");
        u.TypeInto(u.Find<TextBox>(T("Terminal.Input")), "cd / && pwd");
        u.Press(PhysicalKey.Enter);
        await Until(() => terminal.Output.Contains(Environment.NewLine + "/" + Environment.NewLine, StringComparison.Ordinal), "the folder the shell stays in");
        h.Screenshot("103-terminal");
        u.Click(u.Find<TextBox>(T("Terminal.Output"))); // the output can be selected and copied
        u.Click(T("Terminal.Clear"));
        terminal.Output.ShouldBeEmpty();
        u.Click(T("Terminal.Stop"));
        terminal.IsRunning.ShouldBeFalse();
        u.Click(T("Terminal.Restart"));
        terminal.IsRunning.ShouldBeTrue();
        u.TypeInto(u.Find<TextBox>(T("Terminal.Input")), "exit");
        u.Press(PhysicalKey.Enter);
        await Until(() => !terminal.IsRunning && terminal.Output.Contains(T("Terminal.Exited"), StringComparison.Ordinal), "the shell's end");

        // The user's own shells (a PowerShell or any other) and the one the terminal starts with.
        u.OpenSettingsPage(T("Settings.Page.Terminal"));
        u.Fill(T("Settings.TerminalProfiles"), "mine = /bin/sh -s\nbroken = /no/such/shell\nnot a profile");
        h.Services.Settings.Current.Terminal.Profiles.Select(p => p.Name).ShouldBe(["mine", "broken"]);
        u.Pick(T("Settings.TerminalDefault"), "mine");
        h.Services.Settings.Current.Terminal.DefaultProfile.ShouldBe("mine");
        u.Press(PhysicalKey.F12, Alt);
        u.Pick(T("Terminal.Shell"), "broken");
        u.TypeInto(u.Find<TextBox>(T("Terminal.Input")), "echo x");
        u.Press(PhysicalKey.Enter);
        terminal.Output.ShouldContain(Loc.Instance.Format("Terminal.Failed", "broken", string.Empty).TrimEnd());
        u.Pick(T("Terminal.Shell"), "mine");
        u.TypeInto(u.Find<TextBox>(T("Terminal.Input")), "echo from-mine");
        u.Press(PhysicalKey.Enter);
        await Until(() => terminal.Output.Contains("from-mine" + Environment.NewLine, StringComparison.Ordinal), "the custom shell's output");

        // With a workspace open, a new shell starts in its folder.
        var workspace = Folder(h, "terminal-workspace");
        h.Services.Workspaces.Create(workspace, "ws");
        u.Click(T("Terminal.Restart"));
        u.TypeInto(u.Find<TextBox>(T("Terminal.Input")), "pwd");
        u.Press(PhysicalKey.Enter);
        await Until(() => terminal.Output.Contains(workspace + Environment.NewLine, StringComparison.Ordinal), "the workspace folder");
    }

    [AvaloniaFact]
    [Feature("EDIT-0066")]
    public void Lightedit_shows_one_file_alone_until_the_user_opens_the_full_window()
    {
        using var h = new Harness();
        var u = new User(h);
        var path = Path.Combine(Folder(h, "light"), "quick.sql");
        File.WriteAllText(path, "select 1;");
        Open(h, path);
        u.RunFromPalette(T("Cmd.LightEdit"));
        h.ViewModel.IsLightEdit.ShouldBeTrue();
        h.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "LightEditBar").IsVisible.ShouldBeTrue();
        h.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Header").IsVisible.ShouldBeFalse();
        h.ViewModel.LightEditFile.ShouldBe(path);
        h.Screenshot("104-lightedit");
        u.Click(T("LightEdit.Leave"));
        h.ViewModel.IsLightEdit.ShouldBeFalse();
        h.Window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Header").IsVisible.ShouldBeTrue();

        // "dude --light-edit file" starts in it.
        h.ViewModel.OpenLightEdit(path);
        h.ViewModel.IsLightEdit.ShouldBeTrue();
        u.RunFromPalette(T("Cmd.LightEdit"));
        h.ViewModel.IsLightEdit.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("UIUX-0032")]
    public void A_quick_list_shortcut_that_collides_with_a_binding_is_flagged()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        u.Click(T("Settings.QuickListAdd"));
        u.TypeInto(u.Find<TextBox>(T("Settings.QuickListCommands")), "view.log");
        u.TypeInto(u.Find<TextBox>(T("Settings.QuickListShortcut")), "Ctrl+Alt+Z");
        var row = h.ViewModel.Settings.QuickLists.Single();
        row.Conflict.ShouldBe(Loc.Instance.Format("Settings.QuickListConflict", T("Cmd.ZenMode")));
        u.Find<TextBlock>("QuickListConflict").IsVisible.ShouldBeTrue();
        h.Screenshot("105-quick-list-conflict");
        u.TypeInto(u.Find<TextBox>(T("Settings.QuickListShortcut")), "Ctrl+Alt+Shift+F11");
        row.HasConflict.ShouldBeFalse();
        u.Click(T("Settings.QuickListAdd"));
        var second = h.ViewModel.Settings.QuickLists[1];
        u.TypeInto(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.DataContext == second && Avalonia.Automation.AutomationProperties.GetName(t) == T("Settings.QuickListShortcut")), "Ctrl+Alt+Shift+F11");
        second.Conflict.ShouldBe(Loc.Instance.Format("Settings.QuickListConflict", row.Name), $"first: '{row.Shortcut}', second: '{second.Shortcut}'");
        u.TypeInto(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.DataContext == second && Avalonia.Automation.AutomationProperties.GetName(t) == T("Settings.QuickListShortcut")), "Ctrl+Alt+Shift+F10");
        u.Click(T("Settings.SaveQuickLists"));
        row.HasConflict.ShouldBeFalse();
        u.TypeInto(u.Find<TextBox>(T("Settings.QuickListShortcut")), string.Empty);
        row.Conflict.ShouldBeNull();
    }
}
