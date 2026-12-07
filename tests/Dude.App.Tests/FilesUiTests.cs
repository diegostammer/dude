using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The Files tool window: workspace, attached folders, scratches, bookmarks, scopes, searching, images; query files of data sources.</summary>
[Collection(PostgresUiCollection.Name)]
public class FilesUiTests(PostgresUi pg)
{
    /// <summary>A 2×2 PNG image.</summary>
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP8z8DAwMDAxMDAwMDAAAANHQEDasKb6QAAAABJRU5ErkJggg==");

    private static FilesToolViewModel Files(Harness h) => h.ViewModel.Factory.Files;

    private static IEnumerable<FileNode> FileNodes(Harness h) => Files(h).Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>();

    private static FileNode Root(Harness h, FileRootKind kind) => Files(h).Roots.Single(r => r.Kind == kind);

    /// <summary>
    /// Lets the tree rebuild that a change on disk sets off (about 300 ms later, from the folder watcher) happen before
    /// the test goes on, so it does not replace the rows under a context menu. Goes on after a few seconds either way:
    /// a slow watcher may report nothing in that time.
    /// </summary>
    private static async Task DiskRebuild(Harness h, FileNode before)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (ReferenceEquals(Files(h).Roots[0], before) && DateTime.UtcNow < end)
        {
            Harness.Pump();
            await Task.Delay(25);
        }

        Harness.Pump();
    }

    private static void FilesOption(User u, string item)
    {
        u.Click(u.Find<MenuItem>(T("Files.Options")));
        Harness.Pump();
        u.Click(u.Find<MenuItem>(item));
        Harness.Pump();
    }

    /// <summary>Shows the Files tool window from its stripe button.</summary>
    private static void ShowFiles(User u, Harness h)
    {
        u.Click(u.Find<ToggleButton>(T("Files.Title")));
        h.ViewModel.Factory.IsToolVisible(Files(h)).ShouldBeTrue();
    }

    private static string Folder(Harness h, string name) => Directory.CreateDirectory(Path.Combine(h.Root, "files", name)).FullName;

    [AvaloniaFact]
    [Feature("EXPL-0017", "EXPL-0082", "EXPL-0083", "EXPL-0085", "EXPL-0086", "EXPL-0126", "EXPL-0127")]
    public async Task The_files_tool_window_shows_the_workspace_attached_folders_scratches_and_bookmarks()
    {
        using var h = new Harness();
        var u = new User(h);
        var files = Files(h);
        var launched = new List<string>();
        files.Launch = path =>
        {
            launched.Add(path);
            return true;
        };
        h.ViewModel.Factory.IsToolVisible(files).ShouldBeFalse("hidden until asked for");
        ShowFiles(u, h);
        Root(h, FileRootKind.Scratches).ShouldNotBeNull();
        Root(h, FileRootKind.Bookmarks).ShouldNotBeNull();
        Root(h, FileRootKind.Monitors).ShouldNotBeNull();
        Root(h, FileRootKind.Home).FullPath.ShouldBe(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        // A new workspace becomes the first row; folders and files are made in it.
        var workspace = Path.Combine(h.Root, "files", "ws");
        FilesOption(u, T("Files.NewWorkspace"));
        u.Answer(workspace);
        await Until(() => h.Services.Workspaces.Current?.Directory == workspace && files.Roots[0].Kind == FileRootKind.Workspace, "the workspace");
        u.ChooseFromMenu(u.TreeRow("ws"), T("Files.NewFolder"));
        u.Answer("sql");
        u.TreeRow("sql").ShouldNotBeNull();
        u.ChooseFromMenu(u.TreeRow("sql"), T("Files.NewFile"));
        u.Answer("first.sql");
        await Until(() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: { } p } && p.EndsWith("first.sql", StringComparison.Ordinal), "the new file's tab");
        File.Exists(Path.Combine(workspace, "sql", "first.sql")).ShouldBeTrue();

        FilesOption(u, T("Files.ShowDetails"));
        h.Services.Settings.Current.Files.ShowDetails.ShouldBeTrue();
        FileNodes(h).Single(n => n.Label == "first.sql").Detail.ShouldNotBeNull().ShouldStartWith("0 B · ");
        FilesOption(u, T("Files.ShowDetails"));

        // An attached folder (kept with this workspace), with an excluded sub-folder, a bookmark and an image.
        var reports = Folder(h, "reports");
        await File.WriteAllTextAsync(Path.Combine(reports, "monthly.sql"), "select 1;", TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Path.Combine(reports, "tmp"));
        await File.WriteAllTextAsync(Path.Combine(reports, "tmp", "junk.sql"), "--", TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(reports, "chart.png"), Png, TestContext.Current.CancellationToken);
        u.Click(u.Find<Button>(T("Files.Attach")));
        u.Answer(reports);
        h.Services.Settings.Current.Files.Mounts.Single().Workspace.ShouldBe(workspace);
        u.Open("reports");
        u.TreeRow("monthly.sql").ShouldNotBeNull();
        u.ChooseFromMenu(u.TreeRow("tmp"), T("Files.Exclude"));
        FileNodes(h).Any(n => n.Label == "tmp").ShouldBeFalse();
        FilesOption(u, T("Files.ShowExcluded"));
        FileNodes(h).Single(n => n.Label == "tmp").IsExcluded.ShouldBeTrue();
        u.ChooseFromMenu(u.TreeRow("tmp"), T("Files.Include"));
        h.Services.Settings.Current.Files.Excluded.ShouldBeEmpty();
        FilesOption(u, T("Files.ShowExcluded"));

        u.ChooseFromMenu(u.TreeRow("monthly.sql"), T("Files.Bookmark"));
        Root(h, FileRootKind.Bookmarks).Children.OfType<FileNode>().Select(n => n.Label).ShouldBe(["monthly.sql"]);
        u.Open(T("Files.Bookmarks"));
        u.ChooseFromMenu(u.TreeRow("monthly.sql"), T("Files.Unbookmark"));
        Root(h, FileRootKind.Bookmarks).Children.ShouldBeEmpty();

        // The quick filter lists only the files whose names match.
        u.TypeInto(u.Find<TextBox>(T("Files.Filter")), "month");
        u.Open("reports");
        FileNodes(h).Where(n => n.FullPath.StartsWith(reports, StringComparison.Ordinal) && !n.IsDirectory).Select(n => n.Label).ShouldBe(["monthly.sql"]);
        u.TypeInto(u.Find<TextBox>(T("Files.Filter")), string.Empty);
        u.Open("reports");

        // Images open in the viewer, which can hand them to the system's program.
        u.DoubleClick(u.TreeRow("chart.png"));
        var image = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImageDocumentViewModel>();
        image.Path.ShouldEndWith("chart.png");
        u.Find<TextBlock>("2 × 2").ShouldNotBeNull();
        h.Screenshot("files-image-viewer");
        u.Click(u.Find<Button>(T("Files.OpenExternally")));
        launched.ShouldBe([image.Path]);
        u.ChooseFromMenu(u.TreeRow("monthly.sql"), T("Files.OpenExternally"));
        u.ChooseFromMenu(u.TreeRow("monthly.sql"), T("Files.Reveal"));
        launched.Skip(1).ShouldBe([Path.Combine(reports, "monthly.sql"), reports]);
        u.ChooseFromMenu(u.TreeRow("monthly.sql"), T("Files.Open"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(Path.Combine(reports, "monthly.sql"));

        // Renaming (a folder left out stays left out) and deleting.
        u.ChooseFromMenu(u.TreeRow("tmp"), T("Files.Exclude"));
        u.ChooseFromMenu(u.TreeRow("monthly.sql"), T("Files.Rename"));
        u.Answer("yearly.sql");
        File.Exists(Path.Combine(reports, "yearly.sql")).ShouldBeTrue();
        await DiskRebuild(h, Files(h).Roots[0]);
        h.Services.Settings.Current.Files.Excluded.ShouldBe([Path.Combine(reports, "tmp")]);
        FilesOption(u, T("Files.ShowExcluded"));
        u.ChooseFromMenu(u.TreeRow("tmp"), T("Files.Include"));
        FilesOption(u, T("Files.ShowExcluded"));
        u.ChooseFromMenu(u.TreeRow("yearly.sql"), T("Files.Delete"));
        u.Click(u.Find<Button>("ConfirmYes"));
        File.Exists(Path.Combine(reports, "yearly.sql")).ShouldBeFalse();
        h.Screenshot("files-tool-window");

        // Scratch files, kept whatever the workspace.
        u.Click(u.Find<Button>(T("Files.NewScratch")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(Path.Combine(h.Services.Paths.Data, "scratches", "scratch_1.sql"));
        Root(h, FileRootKind.Scratches).Children.Select(c => c.Label).ShouldContain("scratch_1.sql");

        // The pre-mounted folders can be hidden.
        foreach (var (option, kind) in new[] { ("Files.ShowScratches", FileRootKind.Scratches), ("Files.ShowBookmarks", FileRootKind.Bookmarks), ("Files.ShowMonitors", FileRootKind.Monitors), ("Files.ShowHome", FileRootKind.Home) })
        {
            FilesOption(u, T(option));
            files.Roots.ShouldNotContain(r => r.Kind == kind);
            FilesOption(u, T(option));
            files.Roots.ShouldContain(r => r.Kind == kind);
        }

        u.Click(u.Find<Button>(T("Files.Refresh")));
        u.ChooseFromMenu(u.TreeRow("reports"), T("Files.Detach"));
        files.Roots.ShouldNotContain(r => r.Kind == FileRootKind.Attached);

        // The workspace moves; another window works on it too.
        var moved = Path.Combine(h.Root, "files", "moved");
        FilesOption(u, T("Files.MoveWorkspace"));
        u.Answer(moved);
        await Until(() => h.Services.Workspaces.Current?.Directory == moved, "the moved workspace");
        File.Exists(Path.Combine(moved, "sql", "first.sql")).ShouldBeTrue();
        files.Roots[0].FullPath.ShouldBe(moved);
        h.Services.Workspaces.TrustOf(moved).ShouldBe(Core.Workspaces.TrustDecision.Trusted);
        var windows = 0;
        files.NewWindowRequested += (_, _) => windows++;
        FilesOption(u, T("Files.NewWindow"));
        windows.ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("EXPL-0110", "EXPL-0084")]
    public async Task Workspace_files_are_searched_and_coloured_by_scope()
    {
        using var h = new Harness();
        var u = new User(h);
        var workspace = Folder(h, "search");
        Directory.CreateDirectory(Path.Combine(workspace, "reports"));
        await File.WriteAllTextAsync(Path.Combine(workspace, "a.sql"), "SELECT * FROM orders;\nselect 2;", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(workspace, "reports", "b.sql"), "-- Orders by month\nSELECT 3;", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(workspace, "notes.txt"), "orders are kept here", TestContext.Current.CancellationToken);
        h.ViewModel.OpenWorkspaceFolder(workspace, create: true);
        ShowFiles(u, h);

        u.Click(u.Find<Button>(T("Files.Find")));
        var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInFilesViewModel>();
        u.TypeInto(u.Find<TextBox>(T("Files.FindText")), "orders");
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 3, "three matches");
        u.Check(T("Files.MatchCase"));
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 2, "the lower-case matches");
        u.TypeInto(u.Find<TextBox>(T("Files.Mask")), "*.sql");
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 1, "the SQL match");
        find.Results.Single().Location.ShouldBe("a.sql:1");
        u.Check(T("Files.MatchCase"), false);
        u.Check(T("Files.Regex"));
        u.TypeInto(u.Find<TextBox>(T("Files.FindText")), @"^select \d");
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 2, "the regular expression matches");
        find.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Files.Found", 2, 2));
        h.Screenshot("files-find");
        u.Click(u.Find<TextBlock>("b.sql:2"));
        u.Click(u.Find<Button>(T("Files.Open")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(Path.Combine(workspace, "reports", "b.sql"));
        u.Click(u.Find<TextBlock>(find.Title));
        u.TypeInto(u.Find<TextBox>(T("Files.FindText")), "([");
        u.Click(u.Find<Button>(T("Files.Search")));
        find.Results.ShouldBeEmpty();
        find.Status.ShouldNotBeNull();

        // A scope colours the files it holds.
        FilesOption(u, T("Files.Scopes"));
        var scopes = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileScopesViewModel>();
        u.TypeInto(u.Find<TextBox>(T("Files.ScopeName")), "Reports");
        u.TypeInto(u.Find<TextBox>(T("Files.ScopePattern")), "reports/**, !*.txt");
        u.Pick(T("Files.ScopeColor"), "#3FB950");
        u.Click(u.Find<Button>(T("Files.AddScope")));
        scopes.Scopes.Single().Color.ShouldBe("#3FB950");
        u.Open("search");
        u.Open("reports");
        FileNodes(h).Single(n => n.Label == "b.sql").Color.ShouldBe("#3FB950");
        FileNodes(h).Single(n => n.Label == "a.sql").HasColor.ShouldBeFalse();
        h.Screenshot("files-scopes");
        u.Click(u.Find<TextBlock>("Reports"));
        u.Click(u.Find<Button>(T("Files.RemoveScope")));
        h.Services.Settings.Current.Files.Scopes.ShouldBeEmpty();
        FileNodes(h).Single(n => n.Label == "b.sql").HasColor.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EXPL-0053", "EXPL-0144")]
    public async Task Data_sources_have_query_files_and_file_databases_show_in_the_file_manager()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        var source = await u.ExpandSource(h, "Shop");
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Files.NewQueryFile"));
        u.Answer("report.sql");
        var folder = Files(h).QueryFolderOf(source.Source);
        await Until(() => h.ViewModel.Factory.ActiveDocument is FileDocumentViewModel { Path: { } p } && p == Path.Combine(folder, "report.sql"), "the query file's tab");
        h.ViewModel.Factory.CloseDockable(h.ViewModel.Factory.ActiveDocument!);
        u.Open(T("Files.QueryFiles"));
        u.DoubleClick(u.TreeRow("report.sql"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(Path.Combine(folder, "report.sql"));
        u.ChooseFromMenu(u.TreeRow("report.sql"), T("Files.Open"));
        h.Screenshot("explorer-query-files");

        // A data source whose database is a local file shows it in the file manager.
        var file = Path.Combine(Folder(h, "db"), "local.db");
        await File.WriteAllTextAsync(file, string.Empty, TestContext.Current.CancellationToken);
        h.Services.DataSources.Save(new DataSource { Name = "Local file", DriverId = "postgresql", Database = file });
        var launched = new List<string>();
        Files(h).Launch = path =>
        {
            launched.Add(path);
            return true;
        };
        u.ChooseFromSubmenu(u.TreeRow("Local file"), T("Explorer.More"), T("Files.RevealDatabase"));
        launched.ShouldBe([Path.GetDirectoryName(file)!]);

        // The same folder in the Files tool window; the explorer can leave it out.
        ShowFiles(u, h);
        Root(h, FileRootKind.QueryFiles).Children.OfType<FileNode>().Single(n => n.Label == "Shop").FullPath.ShouldBe(folder);
        FilesOption(u, T("Files.InExplorer"));
        h.Nodes().OfType<FileNode>().ShouldBeEmpty();
        FilesOption(u, T("Files.InExplorer"));
        h.Nodes().OfType<FileNode>().ShouldNotBeEmpty();
    }
}
