using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Generating SQL for an object to each destination, and exporting several tables at once, on a real server.</summary>
[Collection(PostgresUiCollection.Name)]
public class GenerateSqlUiTests(PostgresUi pg)
{
    private const string Select = "SELECT id, customer_id, total\nFROM sales.orders;";

    /// <summary>Opens the generator for sales.orders from the explorer's menu.</summary>
    private static async Task<GenerateSqlViewModel> Generate(User u, Harness h, PostgresUi pg, string table = "orders")
    {
        pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.ChooseFromMenu(u.TreeRow(table), T("Generate.Menu"));
        var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
        await Until(() => generator.Sql.Length > 0, "the statement");
        return generator;
    }

    [AvaloniaFact]
    [Feature("EDIT-0114")]
    public async Task Generated_statements_open_in_a_new_console()
    {
        using var h = new Harness();
        var u = new User(h);
        var generator = await Generate(u, h, pg);
        generator.Sql.ShouldBe(Select);
        u.Pick(T("Generate.Kind"), T("Generate.Insert"));
        generator.Sql.ShouldBe("INSERT INTO sales.orders (id, customer_id, total)\nVALUES (:id, :customer_id, :total);");
        u.Pick(T("Generate.Kind"), T("Generate.Update"));
        generator.Sql.ShouldBe("UPDATE sales.orders\nSET customer_id = :customer_id, total = :total\nWHERE id = :id;");
        u.Pick(T("Generate.Kind"), T("Generate.Delete"));
        generator.Sql.ShouldBe("DELETE FROM sales.orders\nWHERE id = :id;");
        u.Pick(T("Generate.Kind"), T("Generate.Ddl"));
        await Until(() => generator.Sql.Contains("CREATE TABLE", StringComparison.Ordinal), "the DDL");
        h.Screenshot("generate-sql");
        u.Click(u.Find<Button>(T("Generate.ToNewConsole")));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Text.ShouldBe(generator.Sql);
        console.Source.Name.ShouldBe("Shop");
    }

    [AvaloniaFact]
    [Feature("EDIT-0114")]
    public async Task Generated_statements_go_into_the_current_console_at_its_caret()
    {
        using var h = new Harness();
        var u = new User(h);
        var generator = await Generate(u, h, pg);
        u.Click(u.Find<Button>(T("Generate.ToCurrentConsole")));
        generator.Status.ShouldBe(T("Generate.NoConsole"));

        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Console"));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Text = "-- before\n-- after";
        console.Caret = "-- before\n".Length;
        u.Click(u.Find<TextBlock>(generator.Title));
        u.Click(u.Find<Button>(T("Generate.ToCurrentConsole")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(console);
        console.Text.ShouldBe("-- before\n" + Select + "-- after");
        console.Caret.ShouldBe("-- before\n".Length + Select.Length);
        generator.Status.ShouldBe(T("Generate.Inserted"));
    }

    [AvaloniaFact]
    [Feature("EDIT-0114")]
    public async Task Generated_statements_are_copied_to_the_clipboard()
    {
        using var h = new Harness();
        var u = new User(h);
        var generator = await Generate(u, h, pg, "customers");
        generator.Sql.ShouldBe("SELECT id, name\nFROM sales.customers;");
        u.Click(u.Find<Button>(T("Generate.ToClipboard")));
        (await h.ClipboardText()).ShouldBe(generator.Sql);
        generator.Status.ShouldBe(T("Generate.Copied"));

        // The statement can be changed before it goes anywhere.
        u.TypeInto(u.Find<TextBox>(T("Generate.Sql")), "SELECT name FROM sales.customers;");
        u.Click(u.Find<Button>(T("Generate.ToClipboard")));
        (await h.ClipboardText()).ShouldBe("SELECT name FROM sales.customers;");
    }

    [AvaloniaFact]
    [Feature("EDIT-0114")]
    public async Task Generated_statements_are_saved_to_a_file()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var generator = await Generate(u, h, pg);
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "generate")).FullName, $"{Guid.NewGuid():N}.sql");
        dialogs.SaveAs.Enqueue(null);
        u.Click(u.Find<Button>(T("Generate.ToFile")));
        File.Exists(file).ShouldBeFalse("cancelled");
        dialogs.SaveAs.Enqueue(file);
        u.Click(u.Find<Button>(T("Generate.ToFile")));
        await Until(() => File.Exists(file), "the file");
        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe(Select + Environment.NewLine);
        File.Delete(file);
    }

    [AvaloniaFact]
    [Feature("IOEX-0015")]
    public async Task Several_tables_selected_together_are_exported_one_file_each()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.Click(u.TreeRow("customers"));
        u.Click(u.TreeRow("orders"), MouseButton.Left, RawInputModifiers.Control);
        h.ViewModel.Factory.Explorer.SelectedObjects.Select(o => o.Label).ShouldBe(["customers", "orders"], ignoreOrder: true);
        u.ChooseFromMenu(u.TreeRow("orders"), T("Explorer.ExportData"));
        var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        export.FilePath.ShouldEndWith("${table}.csv");
        var folder = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "batch-export", Guid.NewGuid().ToString("N"))).FullName;

        // One name for every table would overwrite: the dialog says to use ${table}.
        u.TypeInto(u.Find<TextBox>(T("Export.File")), Path.Combine(folder, "all.csv"));
        u.Click(u.Find<Button>(T("Export.Start")));
        export.Status.ShouldBe(T("Export.NeedsTable"));

        u.TypeInto(u.Find<TextBox>(T("Export.File")), Path.Combine(folder, "${table}.csv"));
        u.Click(u.Find<Button>(T("Export.Start")));
        await Until(() => export is { IsRunning: false, StatusIsError: false } && export.Status?.Contains(folder, StringComparison.Ordinal) == true, "the export");
        h.Screenshot("batch-export");
        (await File.ReadAllTextAsync(Path.Combine(folder, "sales.customers.csv"), TestContext.Current.CancellationToken)).ShouldStartWith("id,name\n1,Ada\n");
        (await File.ReadAllTextAsync(Path.Combine(folder, "sales.orders.csv"), TestContext.Current.CancellationToken)).ShouldStartWith("id,customer_id,total\n");
        export.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Export.DoneMany", 6, 2, folder));

        // One table on its own goes to the one file named, without ${table}.
        u.Click(u.TreeRow("customers"));
        h.ViewModel.Factory.Explorer.SelectedObjects.Select(o => o.Label).ShouldBe(["customers"]);
        u.ChooseFromMenu(u.TreeRow("customers"), T("Explorer.ExportData"));
        var single = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        var one = Path.Combine(folder, "only.csv");
        u.TypeInto(u.Find<TextBox>(T("Export.File")), one);
        u.Click(u.Find<Button>(T("Export.Start")));
        await Until(() => single is { IsRunning: false, StatusIsError: false } && single.Status?.Contains(one, StringComparison.Ordinal) == true, "the single export");
        (await File.ReadAllTextAsync(one, TestContext.Current.CancellationToken)).ShouldStartWith("id,name\n1,Ada\n");
        Directory.Delete(folder, recursive: true);
    }
}

/// <summary>Statements for every kind of object the generator knows.</summary>
public class SqlGeneratorTests
{
    [Fact]
    public void Statements_fit_the_object()
    {
        var d = Dude.Drivers.PostgreSql.PostgresDialect.Instance;
        var schema = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s");
        var bare = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "bare"));
        SqlGenerator.Statement(GeneratedStatement.Select, bare, d).ShouldBe("SELECT *\nFROM s.bare;");
        SqlGenerator.Statement(GeneratedStatement.Update, bare, d).ShouldBe("UPDATE s.bare\nSET x = :x\nWHERE ;");
        var keyed = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "k"));
        keyed.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "Odd Name"));
        var only = keyed.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "id"));
        var mark = keyed.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "v"));
        mark.Properties[VirtualObjects.Marker] = "true";
        SqlGenerator.Statement(GeneratedStatement.Delete, keyed, d).ShouldBe("DELETE FROM s.k\nWHERE \"Odd Name\" = :OddName AND id = :id;");
        var single = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "one"));
        single.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "id"));
        single.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.PrimaryKey, "pk") { Key = new Dude.Sdk.Metadata.KeyDetails(["id"]) });
        SqlGenerator.Statement(GeneratedStatement.Update, single, d).ShouldBe("UPDATE s.one\nSET id = :id\nWHERE id = :id;");
        var keyless = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "nokey"));
        keyless.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "a"));
        keyless.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.PrimaryKey, "pk"));
        SqlGenerator.Statement(GeneratedStatement.Delete, keyless, d).ShouldBe("DELETE FROM s.nokey\nWHERE a = :a;", "a key without columns finds rows by every column");
        var function = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Function, "f") { Routine = new Dude.Sdk.Metadata.RoutineDetails("a integer, b text", "int") });
        SqlGenerator.Statement(GeneratedStatement.Call, function, d).ShouldBe("SELECT * FROM s.f(:a, :b);");
        var procedure = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Procedure, "p"));
        SqlGenerator.Statement(GeneratedStatement.Call, procedure, d).ShouldBe("CALL s.p();");
        SqlGenerator.KindsFor(function).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Call]);
        SqlGenerator.KindsFor(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.View, "v")).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Select]);
        SqlGenerator.KindsFor(schema).ShouldBe([GeneratedStatement.Ddl]);
        Should.Throw<ArgumentOutOfRangeException>(() => SqlGenerator.Statement(GeneratedStatement.Ddl, bare, d));
        Should.Throw<ArgumentNullException>(() => SqlGenerator.KindsFor(null!));
        Should.Throw<ArgumentNullException>(() => SqlGenerator.Statement(GeneratedStatement.Select, null!, d));
        Should.Throw<ArgumentNullException>(() => SqlGenerator.Statement(GeneratedStatement.Select, bare, null!));
        new StatementChoice(GeneratedStatement.Select).ToString().ShouldBe(T("Generate.Select"));
    }
}

/// <summary>The export dialog with several tables: zipped files and folders that are not there.</summary>
public class BatchExportTests
{
    private static async IAsyncEnumerable<object?[]> Rows(int n)
    {
        for (var i = 0; i < n; i++)
        {
            await Task.Yield();
            yield return [i];
        }
    }

    [AvaloniaFact]
    public async Task Several_tables_zip_one_file_each_and_need_an_existing_folder()
    {
        using var h = new Harness();
        var source = new Dude.Core.Connections.DataSource { Name = "S" };
        IReadOnlyList<Dude.Sdk.Sessions.ColumnInfo> columns = [new Dude.Sdk.Sessions.ColumnInfo { Ordinal = 0, Name = "n", TypeName = "int" }];
        var request = new ExportRequest(source, "a", columns, _ => Rows(2)) { More = [new ExportRequest(source, "b", columns, _ => Rows(3))] };
        var export = new ExportViewModel(h.Services, request);
        var folder = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "batch-export", Guid.NewGuid().ToString("N"))).FullName;
        export.FilePath = Path.Combine(folder, "missing", "${table}.csv");
        export.Export();
        export.Status.ShouldBe(T("Export.BadFile"));
        export.FilePath = Path.Combine(folder, "${table}.csv");
        export.Zip = true;
        export.Export();
        await Until(() => !export.IsRunning, "the export");
        export.StatusIsError.ShouldBeFalse(export.Status);
        File.Exists(Path.Combine(folder, "a.csv.zip")).ShouldBeTrue();
        File.Exists(Path.Combine(folder, "b.csv.zip")).ShouldBeTrue();
        export.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Export.DoneMany", 5, 2, folder));

        // Unzipped: one plain file each.
        export.Zip = false;
        export.Export();
        await Until(() => !export.IsRunning, "the plain export");
        export.StatusIsError.ShouldBeFalse(export.Status);
        File.ReadAllLines(Path.Combine(folder, "b.csv")).Length.ShouldBe(4);
        Directory.Delete(folder, recursive: true);
    }
}

/// <summary>The generator and the batch export reached from odd selections.</summary>
public class GenerateSqlEdgeTests
{
    [AvaloniaFact]
    public async Task Odd_selections_and_a_window_without_file_dialogs()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        var node = new DataSourceNode(explorer, new Dude.Core.Connections.DataSource { Name = "S", SingleDatabase = true });
        var db = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "db");
        var table = db.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s")).Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "t"));
        node.Adopt(db);
        explorer.Selected = null;
        explorer.GenerateSql();
        h.ViewModel.Factory.ActiveDocument.ShouldNotBeOfType<GenerateSqlViewModel>();
        explorer.Selected = new ObjectNode(node, "other", table);
        explorer.GenerateSql();
        var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
        generator.Source.Database.ShouldBe("other");
        h.ViewModel.FileDialogs = null;
        await generator.ToFile();
        generator.Status.ShouldBeNull();

        // Export: a table not among the selected objects goes alone; a schema selected with it is left out.
        var schemaNode = new ObjectNode(node, null, db.Find(Dude.Sdk.Metadata.ObjectKind.Schema, "s")!);
        var tableNode = new ObjectNode(node, null, table);
        explorer.Selected = schemaNode;
        explorer.SetSelection([schemaNode, tableNode]);
        h.ViewModel.ExportObject(tableNode);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>().FilePath.ShouldEndWith("s.t.csv");
        h.ViewModel.ExportObject(new ObjectNode(node, null, db.Find(Dude.Sdk.Metadata.ObjectKind.Schema, "s")!.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.View, "lone"))));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>().Title.ShouldContain("lone");

        // A schema alone, or nothing, has no rows to export.
        var exports = h.ViewModel.Factory.OpenDocuments.OfType<ExportViewModel>().Count();
        h.ViewModel.ExportObject(schemaNode);
        h.ViewModel.ExportObject(null);
        h.ViewModel.Factory.OpenDocuments.OfType<ExportViewModel>().Count().ShouldBe(exports);
        explorer.Selected = null;
    }

    [AvaloniaFact]
    public async Task The_generator_without_a_window_does_nothing()
    {
        var model = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s");
        var generator = new GenerateSqlViewModel(new Dude.Core.Connections.DataSource { Name = "x" }, model, Dude.Drivers.PostgreSql.PostgresDialect.Instance, () => Task.FromResult<string?>(null));
        generator.SelectedKind.Kind.ShouldBe(GeneratedStatement.Ddl);
        await Until(() => generator.Sql.Length == 0, "no DDL");
        generator.ToNewConsole();
        generator.ToCurrentConsole();
        generator.Status.ShouldBe(T("Generate.NoConsole"));
        generator.ToClipboard();
        await generator.ToFile();
        Should.Throw<ArgumentNullException>(() => new GenerateSqlViewModel(new Dude.Core.Connections.DataSource(), null!, Dude.Drivers.PostgreSql.PostgresDialect.Instance, () => Task.FromResult<string?>(null)));
    }
}

/// <summary>The last explorer and Files branches: selections that are not objects, a filter naming a database, files dropped on a table.</summary>
public class ExplorerCoverageTests
{
    private static Avalonia.Input.DragEventArgs Drop(Avalonia.Interactivity.Interactive target, Avalonia.Platform.Storage.IStorageItem? file)
    {
        var data = new Avalonia.Input.DataTransfer();
        if (file is not null)
        {
            var item = new Avalonia.Input.DataTransferItem();
            item.Set(Avalonia.Input.DataFormat.File, file);
            data.Add(item);
        }

        return new Avalonia.Input.DragEventArgs(Avalonia.Input.DragDrop.DropEvent, data, target, default, Avalonia.Input.KeyModifiers.None) { Source = target };
    }

    private sealed class FakeGit(string root, string status) : Dude.Core.Secrets.IProcessRunner
    {
        public (int ExitCode, string Output)? Run(string fileName, IReadOnlyList<string> arguments, string? stdin = null) =>
            arguments.Contains("rev-parse") ? (0, root + "\n") : (0, status);
    }

    private static Avalonia.Input.TappedEventArgs DoubleTap(Avalonia.Visual root)
    {
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true);
        var args = new Avalonia.Input.PointerEventArgs(Avalonia.Input.InputElement.PointerPressedEvent, root, pointer, root, default, 0,
            new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PointerUpdateKind.LeftButtonPressed), Avalonia.Input.KeyModifiers.None);
        return new Avalonia.Input.TappedEventArgs(Avalonia.Input.InputElement.DoubleTappedEvent, args);
    }

    [AvaloniaFact]
    public void Selections_filters_and_drops()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, new Dude.Core.Connections.DataSource { Name = "S", SingleDatabase = true });
        explorer.Selected = null;
        explorer.SelectedObjects.ShouldBeEmpty();
        explorer.Selected = node;
        explorer.SelectedObjects.ShouldBeEmpty();
        var table = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "db")
            .Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s"))
            .Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "t"));
        var tableNode = new ObjectNode(node, null, table);
        explorer.Selected = tableNode;
        explorer.SelectedObjects.ShouldBe([tableNode]);
        explorer.SetSelection([tableNode, node]);
        explorer.SelectedObjects.ShouldBe([tableNode]);
        explorer.Selected = node;
        explorer.SelectedObjects.ShouldBe([tableNode], "the data source is selected with the table");
        explorer.Selected = tableNode;
        explorer.GenerateSql(); // nobody listens

        // The Files quick filter: a data source whose database the filter names shows; one without a database does not.
        h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Alpha" });
        h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Beta", Database = "salesdb" });
        h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Gamma", Database = "other" });
        h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Sales team" });
        var files = new FilesToolViewModel(h.Services) { Filter = "sales" };
        files.Roots.Single(r => r.Kind == FileRootKind.QueryFiles).Children.OfType<FileNode>().Select(n => n.Label).ShouldBe(["Beta", "Sales team"], ignoreOrder: true);

        // Git marks of a workspace's files: a changed one and one git says nothing of.
        var workspace = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "git-marks", Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(workspace, "a.sql"), "1");
        File.WriteAllText(Path.Combine(workspace, "b.sql"), "2");
        h.Services.Settings.Current.Files.Mounts.Add(new Dude.Core.Settings.MountedFolder(workspace));
        var marks = new FilesToolViewModel(h.Services) { Git = new FakeGit(workspace, "A  a.sql\n") };
        marks.Rebuild();
        var mount = marks.Roots.Single(r => r.Kind == FileRootKind.Attached);
        mount.IsExpanded = true;
        mount.Children.OfType<FileNode>().Select(n => (n.Label, n.GitMark)).ShouldBe([("a.sql", "A"), ("b.sql", (string?)null)]);

        // Files dropped on a table row: none, one that is not local, one outside the main window, one in no window.
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        void OnDrop(ExplorerToolView view, Avalonia.Input.DragEventArgs e) => typeof(ExplorerToolView).GetMethod("OnDrop", flags)!.Invoke(view, [null, e]);
        var csv = Path.Combine(Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "drops")).FullName, "rows.csv");
        File.WriteAllText(csv, "a\n1\n");
        var file = h.Window.StorageProvider.TryGetFileFromPathAsync(csv).GetAwaiter().GetResult().ShouldNotBeNull();
        var detached = new ExplorerToolView();
        var detachedRow = new TreeViewItem { DataContext = tableNode };
        OnDrop(detached, Drop(detachedRow, file));
        var view = new ExplorerToolView();
        var row = new TreeViewItem { DataContext = tableNode };
        var window = new Window { Content = new StackPanel { Children = { view, row } } };
        window.Show();
        Harness.Pump();
        OnDrop(view, Drop(row, null));
        var dropped = Drop(row, file);
        OnDrop(view, dropped);
        dropped.Handled.ShouldBeTrue("a local file on a table is taken, even outside the main window");
        window.Close();
        var main = h.Window.GetVisualDescendants().OfType<ExplorerToolView>().First();
        OnDrop(main, Drop(new TreeViewItem { DataContext = tableNode }, file));

        // Double-clicks: a schema opens and closes; with "expand" a table opens and closes too.
        var tree = new ExplorerToolView { DataContext = explorer };
        var host = new Window { Content = tree };
        host.Show();
        Harness.Pump();
        var schemaNode = new ObjectNode(node, null, table.Parent!);
        explorer.Selected = schemaNode;
        var treeView = tree.GetVisualDescendants().OfType<TreeView>().First();
        treeView.RaiseEvent(DoubleTap(treeView));
        schemaNode.IsExpanded.ShouldBeTrue();
        var leaf = new ObjectNode(node, null, table.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "c") { Column = new Dude.Sdk.Metadata.ColumnDetails("int", true, 1) }));
        explorer.Selected = leaf;
        treeView.RaiseEvent(DoubleTap(treeView)); // a row without children opens (nobody listens here)
        leaf.IsExpanded.ShouldBeFalse();
        h.Services.Settings.Current.Explorer.DoubleClick = Dude.Core.Settings.ExplorerDoubleClick.Expand;
        explorer.Selected = tableNode;
        treeView.RaiseEvent(DoubleTap(treeView));
        tableNode.IsExpanded.ShouldBeTrue();
        host.Close();
    }
}
