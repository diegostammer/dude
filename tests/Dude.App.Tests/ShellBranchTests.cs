using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// Both sides of the main window's choices in one class: administration and tool tabs for every kind of node, files
/// attached by memory, header or folder, Quick Load into each kind of tab, favourites and links, startup windows,
/// host keys and command-line passwords.
/// </summary>
public class ShellBranchTests
{
    private static DataSource Unreachable(Harness h, string name, string driver = "postgresql") =>
        h.Services.DataSources.Save(new DataSource
        {
            Name = name,
            DriverId = driver,
            Host = "127.0.0.1",
            Port = 1,
            Database = "db",
            PasswordSource = PasswordSource.None,
        });

    private static DbObject Database()
    {
        var db = new DbObject(ObjectKind.Database, "db");
        var s = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var t = s.Add(new DbObject(ObjectKind.Table, "t"));
        t.Add(new DbObject(ObjectKind.Column, "id"));
        return db;
    }

    private static DataSourceNode TreeNode(MainWindowViewModel vm, DataSource source)
    {
        vm.Factory.Explorer.Rebuild();
        return vm.Factory.Explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);
    }

    [AvaloniaFact]
    public void Every_administration_tab_opens_for_the_node_it_was_asked_from()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var explorer = vm.Factory.Explorer;
        var pgNode = new DataSourceNode(explorer, Unreachable(h, "Pg"));
        var db = Database();
        pgNode.Adopt(db);
        var schema = new ObjectNode(pgNode, null, db.Find(ObjectKind.Schema, "s")!);
        var table = new ObjectNode(pgNode, null, schema.Model.Find(ObjectKind.Table, "t")!);
        var column = new ObjectNode(pgNode, null, table.Model.Find(ObjectKind.Column, "id")!);
        var database = new DatabaseNode(pgNode, db);
        var myNode = new DataSourceNode(explorer, Unreachable(h, "My", "mysql"));
        var shop = new DbObject(ObjectKind.Database, "def").Add(new DbObject(ObjectKind.Schema, "shop"));
        var orders = shop.Add(new DbObject(ObjectKind.Table, "orders"));
        myNode.Adopt(shop.Parent!);
        var mySchema = new ObjectNode(myNode, null, shop);
        var myTable = new ObjectNode(myNode, null, orders);

        // The data source: the explorer's selection, else the node's own.
        explorer.Selected = null;
        foreach (var node in new ExplorerNode[] { pgNode, database, schema })
        {
            vm.OpenAdmin("roles", node).ShouldBeOfType<RolesViewModel>().Source.Name.ShouldBe("Pg");
        }

        explorer.Selected = myNode;
        vm.OpenAdmin("roles", schema).ShouldBeOfType<RolesViewModel>().Source.Name.ShouldBe("My");
        explorer.Selected = null;

        var opened = new (string Kind, ExplorerNode Node, Type Document)[]
        {
            ("health", pgNode, typeof(HealthViewModel)),
            ("grants", table, typeof(PrivilegesViewModel)),
            ("grants", database, typeof(PrivilegesViewModel)),
            (ServerStatusViewModel.KindName, myNode, typeof(ServerStatusViewModel)),
            (ServerVariablesViewModel.KindName, myNode, typeof(ServerVariablesViewModel)),
            (PerformanceDashboardViewModel.KindName, myNode, typeof(PerformanceDashboardViewModel)),
            (MySqlUsersViewModel.KindName, myNode, typeof(MySqlUsersViewModel)),
            (MySqlReportsViewModel.KindName, myNode, typeof(MySqlReportsViewModel)),
            (MySqlInspectorViewModel.KindName, mySchema, typeof(MySqlInspectorViewModel)),
            (MySqlInspectorViewModel.KindName, myTable, typeof(MySqlInspectorViewModel)),
            (ShapefileImportViewModel.KindName, schema, typeof(ShapefileImportViewModel)),
            (ShapefileImportViewModel.KindName, table, typeof(ShapefileImportViewModel)),
            (MySqlServerControlViewModel.KindName, myNode, typeof(MySqlServerControlViewModel)),
            (MySqlPerformanceSetupViewModel.KindName, myNode, typeof(MySqlPerformanceSetupViewModel)),
            (MySqlMaintenanceViewModel.KindName, new DatabaseNode(myNode, shop.Parent!), typeof(MySqlMaintenanceViewModel)),
            (MySqlMaintenanceViewModel.KindName, myTable, typeof(MySqlMaintenanceViewModel)),
            (MySqlMaintenanceViewModel.KindName, myNode, typeof(MySqlMaintenanceViewModel)),
            ("usages", column, typeof(ColumnUsagesViewModel)),
            ("objects", schema, typeof(ObjectListViewModel)),
            ("objects", pgNode, typeof(ObjectListViewModel)),
        };
        foreach (var (kind, node, document) in opened)
        {
            vm.OpenAdmin(kind, node).ShouldBeOfType(document, kind);
        }

        // A kind it does not know lists the node's objects too, whatever its case.
        vm.OpenAdmin("Roles", schema).ShouldBeOfType<ObjectListViewModel>();
        Should.Throw<ArgumentNullException>(() => vm.OpenAdmin(null!, schema));
        Should.Throw<ArgumentNullException>(() => vm.OpenAdmin("roles", null!));
    }

    [AvaloniaFact]
    public void Tool_tabs_open_for_every_tool_and_preselect_what_was_chosen()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = Unreachable(h, "Tools");
        var node = TreeNode(vm, source);
        var db = Database();
        node.Adopt(db);
        var schema = db.Find(ObjectKind.Schema, "s")!;
        var table = schema.Find(ObjectKind.Table, "t")!;

        // A backup preselects a schema or a table of one; anything else, nothing.
        foreach (var model in new DbObject?[] { schema, table, new DbObject(ObjectKind.Table, "loose"), table.Find(ObjectKind.Column, "id"), null })
        {
            vm.OpenTool(new ToolRequest(ExplorerToolViewModel.BackupTool, source, null, model)).ShouldBeOfType<BackupDocumentViewModel>();
        }

        // For a data source outside the tree, a database of it, and the other tools.
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.BackupTool, new DataSource { Name = "Elsewhere" }, "other", null)).ShouldBeOfType<BackupDocumentViewModel>();
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.RestoreTool, source, null, null)).ShouldBeOfType<RestoreDocumentViewModel>();
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.DiagnoseTool, source, null, null)).ShouldBeOfType<ConnectionDiagnosticsViewModel>();
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.DockerTool, new DataSource(), null, null)).ShouldBeOfType<DockerDatabaseViewModel>();
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.TransferTool, source, null, table)).ShouldBeOfType<TransferDocumentViewModel>();
        vm.OpenTool(new ToolRequest(ExplorerToolViewModel.TransferTool, source, null, null)).ShouldBeNull("a transfer needs a table");
        vm.OpenTool(new ToolRequest("nothing", source, null, null)).ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Files_attach_by_memory_header_or_folder_and_new_query_files_ask_where()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var shop = Unreachable(h, "Shop");
        var other = Unreachable(h, "Other");
        vm.Factory.Explorer.Rebuild();
        string Write(string name, string text)
        {
            var path = Path.Combine(h.Root, name);
            File.WriteAllText(path, text);
            return path;
        }

        FileDocumentViewModel Open(string path)
        {
            vm.OpenFiles([path]);
            return vm.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(f => f.Path == Path.GetFullPath(path));
        }

        // Remembered, named in the header, unknown in the header, inside a data source's folder, or nowhere.
        var remembered = Write("remembered.sql", "select 1;");
        h.Services.ScriptAttachments.Set(remembered, other.Id);
        Open(remembered).Target.Selected!.Value.ShouldBe(other.Id);
        Open(Write("header.sql", "-- ---\n-- datasource: Shop\n-- ---\nselect 1;")).Target.Selected!.Value.ShouldBe(shop.Id);
        Open(Write("nobody.sql", "-- ---\n-- datasource: Nobody\n-- ---\nselect 1;")).Target.IsAttached.ShouldBeFalse();
        var folder = Directory.CreateDirectory(h.Services.FilesFolderOf(shop)).FullName;
        Open(Path.Combine(folder, Path.GetFileName(Write(Path.Combine(folder, "inside.sql"), "select 1;")))).Target.Selected!.Value.ShouldBe(shop.Id);
        Open(Write("loose.sql", "select 1;")).Target.IsAttached.ShouldBeFalse();
        vm.NewFile().Target.IsAttached.ShouldBeFalse();

        // A new query file is for the explorer's data source, else the active tab's; without one it says to choose.
        async Task<bool> Asks()
        {
            var before = h.Services.Notifications.History.Count;
            var creating = vm.NewQueryFileAsync();
            var asked = vm.Prompt.IsOpen;
            if (asked)
            {
                vm.Prompt.Cancel();
            }

            await creating;
            (h.Services.Notifications.History.Count > before).ShouldBe(!asked);
            return asked;
        }

        var explorer = vm.Factory.Explorer;
        explorer.Selected = TreeNode(vm, shop);
        (await Asks()).ShouldBeTrue("the explorer's data source");
        explorer.Selected = null;
        vm.OpenConsole(shop);
        (await Asks()).ShouldBeTrue("a console's data source");
        var file = vm.NewFile();
        file.Target.Select(other.Id);
        (await Asks()).ShouldBeTrue("an attached file");
        file.Target.Selected = file.Target.Choices[0];
        (await Asks()).ShouldBeFalse("a file attached to nothing");
        file.Target.Selected = null;
        (await Asks()).ShouldBeFalse("a file without a choice");
        vm.Factory.Show(vm.Settings);
        (await Asks()).ShouldBeFalse("a tab of no data source");
    }

    [AvaloniaFact]
    public void Quick_load_appends_to_consoles_and_files_and_opens_a_file_for_anything_else()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        Directory.CreateDirectory(vm.Factory.Files.MonitorsFolder);
        File.WriteAllText(Path.Combine(vm.Factory.Files.MonitorsFolder, "locks.sql"), "select 'locks';");
        void Load()
        {
            vm.QuickLoad();
            vm.Palette.Results.First(r => r.Title.Contains("locks", StringComparison.Ordinal)).Activate();
        }

        var console = vm.OpenConsole(Unreachable(h, "Shop"));
        Load();
        console.Text.ShouldBe("select 'locks';");
        Load();
        console.Text.ShouldBe("select 'locks';" + Environment.NewLine + "select 'locks';");

        var file = vm.NewFile();
        Load();
        file.Text.ShouldBe("select 'locks';");
        Load();
        file.Text.ShouldBe("select 'locks';" + Environment.NewLine + "select 'locks';");

        // A file too big to edit, or a tab that is no editor: the text goes into a new file tab.
        h.Services.Settings.Current.Text.LargeFileMegabytes = 1;
        var big = Path.Combine(h.Root, "big.sql");
        File.WriteAllText(big, new string('x', 1_200_000));
        vm.OpenFiles([big]);
        var truncated = vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        truncated.CanEdit.ShouldBeFalse();
        Load();
        vm.Factory.ActiveDocument.ShouldNotBe(truncated);
        vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe("select 'locks';");
        vm.Factory.Show(vm.Settings);
        Load();
        vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe("select 'locks';");
    }

    [AvaloniaFact]
    public void Favourites_number_the_first_nine_and_links_come_from_the_explorer_or_the_active_tab()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var first = new FavoriteItem(1, "one", "t1", _ => { });
        var tenth = new FavoriteItem(10, "ten", "t10", _ => { });
        (first.Title, first.Gesture).ShouldBe(("_1. one", "Ctrl+1"));
        (tenth.Title, tenth.Gesture).ShouldBe(("ten", string.Empty));

        var source = h.Services.DataSources.Save(new DataSource { Name = "Edge", Host = "edge", Database = "db" });
        var node = TreeNode(vm, source);
        var db = Database();
        node.Adopt(db);
        var explorer = vm.Factory.Explorer;

        // From the explorer: an object, a data source, or nothing.
        vm.Factory.Show(explorer);
        explorer.Selected = new ObjectNode(node, null, db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!);
        vm.CurrentLink().ShouldNotBeNull().Name.ShouldBe("t");
        explorer.Selected = node;
        vm.CurrentLink().ShouldBe(ObjectLink.For(source));
        explorer.Selected = null;
        vm.CurrentLink().ShouldBeNull();
        vm.AddFavorite();
        h.Services.Settings.Current.Favorites.ShouldBeEmpty("nothing to keep");

        // From the active tab: a table, or another tab of a data source.
        var table = vm.OpenTable(source, new Dude.Sdk.Editing.TableRef("s", "t"));
        vm.Factory.Show(table);
        vm.CurrentLink().ShouldNotBeNull().Name.ShouldBe("t");
        vm.Factory.Show(vm.OpenConsole(source));
        vm.CurrentLink().ShouldBe(ObjectLink.For(source));
        vm.AddFavorite();
        vm.AddFavorite();
        h.Services.Settings.Current.Favorites.Count.ShouldBe(1, "kept once");
    }

    [AvaloniaFact]
    public async Task Host_keys_are_asked_about_from_workers_and_objects_are_revealed_only_when_loaded()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        h.Services.TrustHostKey("db.example", "SHA256:abc").ShouldBeFalse("not on the UI thread");
        var asking = Task.Run(() => h.Services.TrustHostKey("db.example", "SHA256:abc"), TestContext.Current.CancellationToken);
        await ExplorerUserExtensions.Until(() => vm.Confirm.IsOpen, "the host key question");
        vm.Confirm.Yes();
        await ExplorerUserExtensions.Until(() => asking.IsCompleted, "the answer");
        (await asking).ShouldBeTrue();

        var source = Unreachable(h, "Reveal");
        vm.RevealObject(new DataSource { Name = "Elsewhere" }, null, "t").ShouldBeFalse("not in the explorer");
        var node = TreeNode(vm, source);
        vm.RevealObject(source, null, "t").ShouldBeFalse("not loaded");
        node.Adopt(Database());
        vm.RevealObject(source, "s", "t").ShouldBeTrue();
    }

    [AvaloniaFact]
    public void Dropped_files_open_by_kind_and_new_and_startup_windows_open_as_asked()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var csv = Path.Combine(h.Root, "rows.csv");
        File.WriteAllText(csv, "a,b\n1,2\n");
        var sql = Path.Combine(h.Root, "query.sql");
        File.WriteAllText(sql, "select 1;");
        vm.OpenFiles([Path.Combine(h.Root, "gone.csv"), csv, sql]);
        vm.Factory.OpenDocuments.OfType<CsvTableViewModel>().Count().ShouldBe(1);
        vm.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(1);

        var windows = vm.Windows!;

        // A data source opens in a new window with a console; a window model on its own opens none.
        var source = Unreachable(h, "Window");
        vm.OpenInNewWindow(source);
        var second = windows.Windows.Single(w => w != h.Window);
        ((MainWindowViewModel)second.DataContext!).Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(source.Id);
        second.Close();
        new MainWindowViewModel(h.Services).OpenInNewWindow(source);
        windows.Windows.ShouldBe([h.Window]);
        foreach (var (restore, tabs) in new[] { (false, StartupTabs.LastSession), (true, StartupTabs.SavedSet), (true, StartupTabs.LastSession) })
        {
            var startup = h.Services.Settings.Current.Startup; // the settings are read again with each start
            (startup.RestoreLayout, startup.Tabs) = (restore, tabs);
            var opened = windows.OpenStartupWindows();
            opened.ShouldNotBeNull();
            foreach (var extra in windows.Windows.Where(w => w != h.Window).ToList())
            {
                extra.Close();
            }
        }
    }

    [AvaloniaFact]
    public async Task Command_line_passwords_go_to_the_session_or_to_the_saved_secrets()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        await vm.HandleCommandLineAsync(new Dude.Core.Cli.CommandLineOptions { Connect = "host=127.0.0.1|port=1|database=db|user=u|password=once|name=Once" });
        var once = h.Services.DataSources.All.Single(s => s.Name == "Once");
        h.Services.SessionSecrets.Get(once.SecretKey).ShouldBe("once");

        var kept = Unreachable(h, "Kept");
        await vm.HandleCommandLineAsync(new Dude.Core.Cli.CommandLineOptions { DataSource = "Kept", Password = "kept" });
        h.Services.Secrets.Get(kept.SecretKey).ShouldBe("kept");
    }
}
