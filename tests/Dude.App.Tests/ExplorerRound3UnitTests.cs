using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Edge cases of levels, filters, virtual objects, files and the psql tab that end-to-end tests do not reach.</summary>
public class ExplorerRound3UnitTests
{
    private static string Scratch(string name) =>
        Path.Combine(Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "unit", Guid.NewGuid().ToString("N"))).FullName, name);

    private static DbObject Database()
    {
        var db = new DbObject(ObjectKind.Database, "db");
        var s = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var t = s.Add(new DbObject(ObjectKind.Table, "t"));
        t.Add(new DbObject(ObjectKind.Column, "customer_id"));
        t.Add(new DbObject(ObjectKind.Column, "x_id"));
        t.Add(new DbObject(ObjectKind.Column, "y"));
        s.Add(new DbObject(ObjectKind.Table, "customers")).Add(new DbObject(ObjectKind.Column, "id"));
        s.Add(new DbObject(ObjectKind.View, "v")).Add(new DbObject(ObjectKind.Column, "z_id"));
        return db;
    }

    [Fact]
    public void Virtual_objects_are_saved_read_and_put_in_the_metadata()
    {
        var set = new VirtualObjectSet();
        set.Keys.Add(new VirtualForeignKey("k", "s", "t", ["customer_id"], "s", "customers", ["id"]));
        set.Columns.Add(new VirtualColumn("s", "t", "doubled", "y * 2", "int"));
        set.Columns.Add(new VirtualColumn("s", "v", "on_view", "1", string.Empty));
        set.Columns.Add(new VirtualColumn("nope", "t", "lost", "1", string.Empty));
        set.Columns.Add(new VirtualColumn("s", "nope", "lost", "1", string.Empty));
        set.Keys.Add(new VirtualForeignKey("lost", "s", "nope", ["a"], "s", "t", ["b"]));
        set.Views.Add(new VirtualView(string.Empty, "top", "SELECT 1"));
        set.Views.Add(new VirtualView("s", "inner", "SELECT 2"));
        set.Views.Add(new VirtualView("nope", "lost", "SELECT 3"));
        set.Rules.Add(new ForeignKeyRule(@"^(\w+)_id$", "$1s.id"));
        var file = Scratch("v.xml");
        set.Save(file);
        var back = VirtualObjectSet.Load(file);
        (back.Keys[0].Name, back.Keys[0].RefTable, back.Keys[0].Columns.Single(), back.Keys[0].RefColumns.Single()).ShouldBe(("k", "customers", "customer_id", "id"));
        back.Columns.Select(c => c.Type).ShouldBe(["int", string.Empty, string.Empty, string.Empty]);
        back.Views.Select(v => v.Sql).ShouldBe(["SELECT 1", "SELECT 2", "SELECT 3"]);
        back.Rules.Single().ShouldBe(set.Rules[0]);
        VirtualObjectSet.Load(Scratch("missing.xml")).Keys.ShouldBeEmpty();

        var bare = Scratch("bare.xml");
        File.WriteAllText(bare, "<virtual-objects><foreign-key/><column/><view/><rule/></virtual-objects>");
        var empty = VirtualObjectSet.Load(bare);
        (empty.Keys.Single().Name, empty.Keys.Single().Columns.Count, empty.Columns.Single().Expression, empty.Views.Single().Name, empty.Rules.Single().Target)
            .ShouldBe((string.Empty, 0, string.Empty, string.Empty, string.Empty));

        var db = Database();
        VirtualObjects.Apply(db, back);
        var table = db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!;
        table.Find(ObjectKind.Column, "doubled")!.Column!.DataType.ShouldBe("int");
        db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.View, "v")!.Find(ObjectKind.Column, "on_view")!.Column!.DataType.ShouldBe("virtual");
        table.ChildrenOf(ObjectKind.ForeignKey).Select(k => k.Name).ShouldBe(["k", "t_customer_id_vfk"]);
        db.Find(ObjectKind.View, "top").ShouldNotBeNull();
        db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.View, "inner").ShouldNotBeNull();
        VirtualObjects.Apply(db, new VirtualObjectSet());
        db.Descendants().ShouldNotContain(o => o.Properties.ContainsKey(VirtualObjects.Marker), "applying again takes the earlier ones out");
        Should.Throw<ArgumentNullException>(() => VirtualObjects.Apply(null!, set));
        Should.Throw<ArgumentNullException>(() => VirtualObjects.Apply(db, null!));
    }

    [Fact]
    public void Rules_name_targets_with_or_without_a_schema_and_skip_what_they_cannot_use()
    {
        var db = Database();
        var set = new VirtualObjectSet();
        set.Rules.Add(new ForeignKeyRule(@"^(\w+)_id$", "$1s.id"));
        set.Rules.Add(new ForeignKeyRule("^y$", "nodot"));
        set.Rules.Add(new ForeignKeyRule("^y$", "s.customers.id"));
        set.Rules.Add(new ForeignKeyRule("^y$", "zz.t.c"));
        set.Rules.Add(new ForeignKeyRule("^y$", "s.nope.id"));
        set.Rules.Add(new ForeignKeyRule("^y$", "s.customers.nope"));
        set.Rules.Add(new ForeignKeyRule("([", "x"));
        var marked = db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!.Add(new DbObject(ObjectKind.Column, "w_id"));
        marked.Properties[VirtualObjects.Marker] = "true";
        var matches = set.Evaluate(db);
        matches.Select(m => (m.Column, m.Target, m.Found)).ShouldBe(
        [
            ("customer_id", "s.customers.id", true),
            ("x_id", "s.xs.id", false),
            ("y", "s.nodot", false),
            ("y", "s.customers.id", true),
            ("y", "zz.t.c", false),
            ("y", "s.nope.id", false),
            ("y", "s.customers.nope", false),
        ]);
    }

    [AvaloniaFact]
    public void Psql_is_started_with_the_data_source_s_address_password_and_tls_mode()
    {
        using var h = new Harness();
        var source = new DataSource { Name = "Sock", Transport = Transport.Socket, SocketPath = "/run/pg", Port = 5433, Tls = new TlsSettings { Mode = TlsMode.Allow } };
        h.Services.SessionSecrets.Set(source.SecretKey, "pw");
        var info = new CliConsoleViewModel(h.Services, source).StartInfo();
        info.ArgumentList.ShouldBe(["-X", "-h", "/run/pg", "-p", "5433"]);
        (info.Environment["PGPASSWORD"], info.Environment["PGSSLMODE"]).ShouldBe(("pw", "allow"));
        var noSocket = new CliConsoleViewModel(h.Services, source with { SocketPath = null, Host = "h" }).StartInfo();
        noSocket.ArgumentList[2].ShouldBe("h");
        foreach (var (mode, text) in new[] { (TlsMode.Disable, "disable"), (TlsMode.Prefer, "prefer"), (TlsMode.Require, "require"), (TlsMode.VerifyCa, "verify-ca"), (TlsMode.VerifyFull, "verify-full") })
        {
            var tls = new CliConsoleViewModel(h.Services, new DataSource { Name = "T", Tls = new TlsSettings { Mode = mode } }).StartInfo();
            tls.Environment["PGSSLMODE"].ShouldBe(text);
            tls.ArgumentList.ShouldBe(["-X", "-h", "localhost", "-p", "5432"]);
            tls.Environment.ContainsKey("PGPASSWORD").ShouldBeFalse();
        }

        h.Services.Secrets.Set(source.SecretKey, "saved");
        new CliConsoleViewModel(h.Services, source).StartInfo().Environment["PGPASSWORD"].ShouldBe("saved");

        // The MySQL client takes its own options, not psql's.
        new CliConsoleViewModel(h.Services, new DataSource { Name = "M", DriverId = "mysql", Host = "h", Port = 3306 }, program: CliProgram.MySql).StartInfo()
            .ArgumentList.ShouldNotContain("-X");
    }

    [AvaloniaFact]
    public async Task The_psql_tab_echoes_trims_stops_and_is_disposed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "the stand-in programs are shell scripts");
        using var h = new Harness();
        var cat = Scratch("cat.sh");
        await File.WriteAllTextAsync(cat, "#!/bin/sh\nexec cat\n", TestContext.Current.CancellationToken);
        var stubborn = Scratch("stubborn.sh");
        await File.WriteAllTextAsync(stubborn, "#!/bin/sh\ntrap '' TERM HUP\nwhile true; do sleep 1; done\n", TestContext.Current.CancellationToken);
#pragma warning disable CA1416 // skipped on Windows above
        File.SetUnixFileMode(cat, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.SetUnixFileMode(stubborn, UnixFileMode.UserRead | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        h.Services.Settings.Current.Explorer.PsqlPath = cat;
        var cli = new CliConsoleViewModel(h.Services, new DataSource { Name = "C", User = "u", Database = "d" });
        await cli.SendAsync(); // not running: nothing to send to
        cli.Stop();
        await cli.ChooseProgram(); // no prompt: nothing asked
        cli.Start();
        cli.IsRunning.ShouldBeTrue();
        cli.Start(); // already running
        cli.Input = "hello";
        await cli.SendAsync();
        await Until(() => cli.Output.Split("hello").Length == 3, "the echo");
        cli.Input = new string('x', CliConsoleViewModel.MaxOutput + 10);
        await cli.SendAsync();
        await Until(() => cli.Output.Length == CliConsoleViewModel.MaxOutput, "the trimmed output");
        cli.Stop();
        await Until(() => cli.IsStopped, "the end");

        h.Services.Settings.Current.Explorer.PsqlPath = stubborn;
        cli.Start();
        cli.Stop(); // ignores its input closing: stopped by force
        await Until(() => cli.IsStopped, "the forced end");

        h.Services.Settings.Current.Explorer.PsqlPath = cat;
        cli.Start();
        cli.Clear();
        cli.Dispose(); // the client ends; the tab, closed, no longer tells
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Harness.Pump();
        cli.Output.ShouldNotContain(Dude.App.Localization.Loc.Instance.Format("Cli.Exited", 0));
        cli.Dispose();
    }

    [AvaloniaFact]
    public void Bundled_catalogs_know_only_their_own_schemas()
    {
        BundledCatalogs.Schema("nope").ShouldBeNull();
        var catalog = BundledCatalogs.Schema("pg_catalog")!;
        catalog.ChildrenOf(ObjectKind.Aggregate).ShouldNotBeEmpty();
        catalog.IsSystem.ShouldBeTrue();
    }

    [Fact]
    public void Levels_follow_schema_size_and_relation_kinds_and_snapshots_keep_properties()
    {
        static DbObject Schema(string name, int objects)
        {
            var schema = new DbObject(ObjectKind.Schema, name);
            for (var i = 0; i < objects; i++)
            {
                schema.Add(new DbObject(ObjectKind.Table, $"t{i}"));
            }

            return schema;
        }

        ExplorerToolViewModel.AutoLevel(Schema("a", 10), "public").ShouldBe(IntrospectionLevel.Full);
        ExplorerToolViewModel.AutoLevel(Schema("public", 400), "public").ShouldBe(IntrospectionLevel.Full);
        ExplorerToolViewModel.AutoLevel(Schema("a", 400), "public").ShouldBe(IntrospectionLevel.NoSources);
        ExplorerToolViewModel.AutoLevel(Schema("a", 3001), "public").ShouldBe(IntrospectionLevel.NamesOnly);
        new[] { "r", "p", "v", "m", "f", "S" }.Select(ExplorerToolViewModel.KindOf).ShouldBe(
            [ObjectKind.Table, ObjectKind.Table, ObjectKind.View, ObjectKind.MaterializedView, ObjectKind.ForeignTable, ObjectKind.Sequence]);
        ExplorerToolViewModel.ToSdk(ExplorerLevel.NamesOnly).ShouldBe(IntrospectionLevel.NamesOnly);
        var model = new DbObject(ObjectKind.Database, "db") { Comment = "c" };
        model.Properties["k"] = "v";
        model.Add(new DbObject(ObjectKind.Schema, "s"));
        var snapshot = ExplorerToolViewModel.Snapshot(model);
        (snapshot.Properties["k"], snapshot.Comment, snapshot.Children.Single().Name, model.Children.Count).ShouldBe(("v", "c", "s", 0));
    }

    [AvaloniaFact]
    public async Task Explorer_actions_without_a_window_or_a_fitting_selection_do_nothing()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var files = new FilesToolViewModel(h.Services);
        var source = h.Services.DataSources.Save(new DataSource { Name = "S", SingleDatabase = true, Database = Scratch("db.file") });
        File.WriteAllText(source.Database!, string.Empty);
        var node = new DataSourceNode(explorer, source);
        var db = Database();
        node.Adopt(db);

        // Query files and the database file need the Files tool window.
        explorer.QueryFilesOf(node).ShouldBeNull();
        explorer.Selected = node;
        explorer.HasDatabaseFile.ShouldBeTrue();
        explorer.RevealDatabaseFile();
        explorer.CanOpenCli.ShouldBeTrue();
        explorer.OpenCli();
        explorer.Selected = new FileNode(files, source.Database!, false, Path.GetDirectoryName(source.Database)!);
        explorer.OpenFile();
        explorer.CanOpenCli.ShouldBeFalse();
        explorer.OpenCli();
        explorer.Selected = new FileNode(files, Path.GetDirectoryName(source.Database)!, true, string.Empty);
        explorer.OpenFile();
        await explorer.NewQueryFile();

        // Virtual objects: nothing to remove, query or follow.
        var table = new ObjectNode(node, null, db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!);
        explorer.Selected = table;
        explorer.RemoveVirtualObject();
        explorer.HasVirtualColumns.ShouldBeFalse();
        explorer.QueryWithVirtualColumns();
        explorer.GoToReferenced();
        explorer.EditVirtualRules();
        explorer.CanGroup.ShouldBeTrue();
        explorer.Selected = new ObjectNode(node, null, db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!.Find(ObjectKind.Column, "y")!);
        explorer.CanGroup.ShouldBeFalse();
        explorer.Selected = new ObjectNode(node, null, new DbObject(ObjectKind.Table, "orphan"));
        explorer.CanGroup.ShouldBeFalse();

        // A virtual column queried with nobody listening; a key whose target names no schema.
        explorer.VirtualSetOf(source).Columns.Add(new VirtualColumn("s", "t", "doubled", "y * 2", string.Empty));
        explorer.ApplyVirtual(node);
        explorer.Selected = table;
        explorer.HasVirtualColumns.ShouldBeTrue();
        explorer.QueryWithVirtualColumns();
        var key = new DbObject(ObjectKind.ForeignKey, "loose") { Key = new KeyDetails(["a"]) { ReferencedTable = "customers" } };
        explorer.Selected = new ObjectNode(node, null, key);
        explorer.CanGoToReferenced.ShouldBeTrue();
        explorer.GoToReferenced();
        var column = db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!.Find(ObjectKind.Column, "doubled")!;
        explorer.Selected = new ObjectNode(node, null, column);
        explorer.RemoveVirtualObject();
        explorer.VirtualSetOf(source).Columns.ShouldBeEmpty();

        // Rules of a data source not loaded yet; a rule needs a pattern and a target.
        explorer.Selected = new DataSourceNode(explorer, source);
        explorer.EditVirtualRules();
        var rules = new VirtualRulesViewModel(h.Services, explorer, new DataSourceNode(explorer, source));
        rules.Matches.ShouldBeEmpty();
        rules.ColumnPattern = " ";
        rules.AddRule();
        rules.Target = " ";
        rules.ColumnPattern = "x";
        rules.AddRule();
        rules.Rules.ShouldBeEmpty();
        explorer.Selected = node;
        explorer.EditVirtualRules();

        // Filters: rows without masks, a model without a parent, empty masks, a handler-less manager.
        var row = new FilterRow(new ObjectFilter(null, null, null));
        (row.Include, row.Exclude, row.Scope).ShouldBe((string.Empty, string.Empty, T("Filters.Everywhere")));
        explorer.ManageFilters();
        h.Services.Settings.Current.Explorer.FilterSets.Add(new FilterSet("f", [new ObjectFilter(null, string.Empty, string.Empty), new ObjectFilter(null, null, "t")]));
        h.Services.Settings.Current.Explorer.ActiveFilterSet = "f";
        explorer.FiltersPass(node, db).ShouldBeTrue();
        explorer.FiltersPass(node, db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!).ShouldBeFalse();
    }

    [AvaloniaFact]
    public void The_current_object_is_looked_up_in_the_database_it_came_from()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, new DataSource { Name = "S" });
        var model = new DbObject(ObjectKind.Table, "t");
        ExplorerToolViewModel.Current((node, "other", model), ObjectKind.Table, ["other", "t"]).Model.ShouldBeSameAs(model);
        var other = Database();
        node.LoadedDatabases["other"] = other;
        ExplorerToolViewModel.Current((node, "other", model), ObjectKind.Table, ["db", "s", "t"]).Model.ShouldBeSameAs(other.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t"));
    }

    [AvaloniaFact]
    public async Task The_filter_manager_needs_a_set_and_a_mask()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var manager = new FilterSetsViewModel(explorer);
        manager.AddFilter(); // no set
        await manager.NewSet(); // no prompt
        manager.RemoveFilter();
        h.Services.Settings.Current.Explorer.FilterSets.Add(new FilterSet("s", [new ObjectFilter(null, "a", null) { DataSourceId = Guid.NewGuid() }]));
        manager = new FilterSetsViewModel(explorer) { AskName = (_, _) => Task.FromResult<string?>("s") };
        manager.Filters.Single().Scope.ShouldBe(T("Filters.Everywhere"), "its data source is gone");
        await manager.NewSet(); // a set of that name exists
        manager.RemoveFilter(); // no filter selected
        manager.AddFilter(); // no masks
        manager.FilterKind = "Table";
        manager.Exclude = "x%";
        manager.AddFilter();
        manager.Filters[^1].Filter.ShouldBe(new ObjectFilter("Table", null, "x%"));
        manager.Include = "y";
        manager.AddFilter();
        manager.Filters[^1].Filter.Exclude.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Files_actions_without_a_window_or_a_fitting_selection()
    {
        using var h = new Harness();
        var files = new FilesToolViewModel(h.Services);
        FilesToolViewModel.Size(10).ShouldBe("10 B");
        FilesToolViewModel.Size(2048).ShouldEndWith(" KB");
        FilesToolViewModel.Size(3L * 1024 * 1024).ShouldEndWith(" MB");
        var blank = new DataSource { Name = "  " };
        files.QueryFolderOf(blank).ShouldEndWith(blank.Id.ToString("N"));

        var folder = Directory.CreateDirectory(Path.GetDirectoryName(Scratch("x"))!).FullName;
        var picture = Directory.CreateDirectory(Path.Combine(folder, "pics.png")).FullName;
        var text = Path.Combine(folder, "a.sql");
        File.WriteAllText(text, "select 1;");
        var binary = Path.Combine(folder, "b.sql");
        File.WriteAllText(binary, "select\0");
        var root = new FileNode(files, folder, true, folder, FileRootKind.Attached);
        root.IsExpanded = true;
        await Until(() => root.Children.Count == 3, "the folder's files");
        new FileNode(files, picture, true, folder).IsImage.ShouldBeFalse();

        // Nobody listens: opening and the other tabs go nowhere.
        files.OpenFile(text);
        files.OpenFile(Path.Combine(folder, "x.png"));
        files.FindInFiles();
        files.ManageScopes();
        files.NewWindow();
        files.QueryFilesInExplorer = false;
        files.QueryFilesInExplorer = true;

        // Opening a folder opens or closes it; nothing selected does nothing.
        files.Open();
        files.Selected = root;
        files.IsImageSelected.ShouldBeFalse();
        files.Open();
        root.IsExpanded.ShouldBeFalse();
        files.ToggleExcluded(); // a top-level row is not excluded
        files.Detach(); // not in the settings: nothing to take out

        // The system program failing is said.
        files.Launch = _ => false;
        files.OpenExternally();
        files.Selected = root.Children.OfType<FileNode>().Single(n => n.Label == "a.sql");
        files.OpenExternally();
        files.Reveal();
        files.Selected = root;
        files.Reveal();
        h.Services.Notifications.History.Count(n => n.Message.StartsWith(T("Files.LaunchFailed").Split('{')[0], StringComparison.Ordinal)).ShouldBe(3);
        files.Selected = root.Children.OfType<FileNode>().Single(n => n.Label == "a.sql");

        // A file's folder takes new files; a bookmark's does not.
        files.AskText = (_, _) => Task.FromResult<string?>("new.sql");
        await files.NewFile();
        File.Exists(Path.Combine(folder, "new.sql")).ShouldBeTrue();
        var bookmarks = files.Roots.Single(r => r.Kind == FileRootKind.Bookmarks);
        var bookmark = new FileNode(files, text, false, folder);
        bookmarks.Children.Add(bookmark);
        files.Selected = bookmark;
        await files.NewFile(); // a bookmark's folder is not one to add to
        files.Selected = bookmarks;
        files.OpenExternally();
        files.Reveal();
        await files.NewFolder();
        files.Selected = null;
        await files.NewFile();

        // Search skips binary files.
        var find = new FindInFilesViewModel(files);
        h.Services.Settings.Current.Files.Mounts.Add(new MountedFolder(folder));
        files.Rebuild();
        find.Query = "select";
        find.Mask = string.Empty;
        await find.SearchAsync();
        find.Results.Select(r => r.Name).ShouldBe(["a.sql"]);
        find.OpenMatch();

        // A scope needs a name and a pattern.
        var scopes = new FileScopesViewModel(files) { Name = " " };
        scopes.AddScope();
        scopes.RemoveScope();
        scopes.Scopes.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void An_unreadable_image_says_why()
    {
        using var h = new Harness();
        var broken = Scratch("broken.png");
        File.WriteAllText(broken, "not a picture");
        var view = new ImageDocumentView { DataContext = new ImageDocumentViewModel(h.ViewModel.Factory.Files, broken) };
        var window = new Window { Content = view };
        window.Show();
        Harness.Pump();
        view.FindControl<TextBlock>("ImageSize")!.Text.ShouldNotBeNullOrEmpty();
        window.Close();
    }
}

/// <summary>Edge cases of the explorer's older actions and documents (events nobody listens to, odd selections, empty paths).</summary>
public class ExplorerEdgeUnitTests
{
    private static (ExplorerToolViewModel Explorer, DataSourceNode Node, DbObject Model) Explorer(Harness h, DataSource? source = null)
    {
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, source ?? new DataSource { Name = "S", SingleDatabase = true });
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        schema.Add(new DbObject(ObjectKind.Table, "t")).Add(new DbObject(ObjectKind.Column, "c"));
        node.Adopt(db);
        return (explorer, node, db);
    }

    [AvaloniaFact]
    public void Requests_nobody_listens_to_go_nowhere()
    {
        using var h = new Harness();
        var (explorer, node, db) = Explorer(h);
        var schema = db.Find(ObjectKind.Schema, "s")!;
        var table = schema.Find(ObjectKind.Table, "t")!;
        node.IsConnected = true;
        explorer.Selected = node;
        explorer.ManageRoles();
        explorer.HealthChecks();
        explorer.ListObjects();
        explorer.FindInData();
        explorer.ChooseSchemas();
        explorer.FindObjects();
        explorer.EditPrivileges();
        explorer.Selected = new ObjectNode(node, null, schema);
        explorer.FindInData();
        explorer.Selected = new ObjectNode(node, null, table);
        explorer.FindInData();
        explorer.UseAsDefaultSchema(); // a table is no schema
        explorer.Selected = new ObjectNode(node, null, new DbObject(ObjectKind.Table, "loose"));
        explorer.FindInData();
        explorer.Selected = new ObjectNode(node, null, table.Find(ObjectKind.Column, "c")!);
        explorer.FindUsages();
        explorer.Selected = new ObjectNode(node, "other", table);
        explorer.CanFindInData.ShouldBeFalse("objects of other databases are searched from their own data source");
        var view = new DbObject(ObjectKind.View, "v") { Source = "SELECT 1" };
        view.Properties[VirtualObjects.Marker] = "true";
        explorer.Selected = new ObjectNode(node, null, view);
        explorer.Open();
        explorer.LocateActive();
        explorer.LocateTable(Guid.NewGuid(), null, "t").ShouldBeFalse();

        // "Query in console" on a table outside any schema names the table alone.
        h.ViewModel.QueryObject(new ObjectNode(node, null, new DbObject(ObjectKind.Table, "loose")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe("SELECT * FROM loose;");
    }

    [AvaloniaFact]
    public void Tree_nodes_name_their_database_and_default_schema()
    {
        using var h = new Harness();
        var (explorer, node, db) = Explorer(h, new DataSource { Name = "S", SingleDatabase = true, DefaultSchema = "s" });
        new DatabaseNode(node, new DbObject(ObjectKind.Database, "other")).Database.ShouldBe("other");
        new DatabaseNode(node, new DbObject(ObjectKind.Database, "db"), db, isCurrent: true).Database.ShouldBeNull();
        h.Services.Settings.Current.Explorer.DefaultSchemaOnly = true;
        h.Services.Settings.Current.Explorer.ShowRefreshTime = true;
        ObjectNode.Groups(node, null, db, ObjectLevel.All).OfType<ObjectNode>().Single().Detail.ShouldBeNull("never loaded: no time to show");
        db.Add(new DbObject(ObjectKind.Schema, "public"));
        ObjectNode.Groups(node, null, db, ObjectLevel.All).OfType<ObjectNode>().Select(n => n.Label).ShouldBe(["s"]);
        explorer.Selected = null;
    }

    [AvaloniaFact]
    public void Documents_restore_and_title_themselves_from_little()
    {
        using var h = new Harness();
        var source = new DataSource { Name = "S" };
        foreach (var (kind, first) in new[] { ("Table", "SELECT"), ("View", "SELECT"), ("MaterializedView", "SELECT"), ("ForeignTable", "SELECT"), ("Sequence", "USAGE"), ("Schema", "USAGE"), ("Function", "EXECUTE"), ("Procedure", "EXECUTE"), ("Database", "CONNECT") })
        {
            new PrivilegesViewModel(h.Services, source, kind, ["db", "x"]).Available[0].ShouldBe(first);
        }

        var grants = new PrivilegesViewModel(h.Services, source, "Table", []) { NewGrantee = "a" };
        grants.AddGrantee();
        grants.AddGrantee(); // already there
        grants.Grantees.Count.ShouldBe(1);
        grants.RestoreState(new Dictionary<string, string>());
        grants.Title.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Grants.Title", string.Empty));
        new ColumnUsagesViewModel(h.Services, source, [], null).Title.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Usages.Title", string.Empty));
        new RolesViewModel(h.Services, source).DropRoleAsync().IsCompleted.ShouldBeTrue();
        var dashboard = new ServerDashboardViewModel(h.Services, source);
        var interval = dashboard.Interval;
        dashboard.RestoreState(new Dictionary<string, string> { ["interval"] = "7" });
        dashboard.Interval.ShouldBe(interval, "an interval it does not offer is ignored");
        var properties = new PropertiesToolViewModel();
        properties.Show(new Dock.Model.Mvvm.Controls.Tool());
        properties.Rows.Take(2).Select(r => r.Value).ShouldBe([string.Empty, string.Empty]);
        var routine = new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails(string.Empty, null) };
        ObjectSql.Call(routine, string.Empty, Dude.Drivers.PostgreSql.PostgresDialect.Instance).ShouldBe("SELECT * FROM f();");
        var find = new FindInDataViewModel(h.Services, source, () => null) { Text = "x", Mode = MatchMode.Exact, CaseSensitive = true };
        find.Condition(new DbObject(ObjectKind.Column, "c")).ShouldBe("c::text = 'x'");
        find.Selected = new DataMatch("s", "t", "c", 1);
        find.OpenMatch();
    }

    [AvaloniaFact]
    public void Views_without_their_document_do_nothing()
    {
        using var h = new Harness();
        foreach (var view in new Control[] { new SessionsView(), new ServerDashboardView(), new RolesView(), new PrivilegesView(), new HealthView(), new ColumnUsagesView(), new SchemaScopeView() })
        {
            var window = new Window { Content = view };
            window.Show();
            Harness.Pump();
            window.Close();
        }

        var tree = h.Window.GetVisualDescendants().OfType<TreeView>().First(t => t.Name == "Tree");
        tree.RaiseEvent(new Avalonia.Input.TextInputEventArgs { RoutedEvent = Avalonia.Input.InputElement.TextInputEvent, Text = string.Empty });
        Harness.Pump();
    }

    [AvaloniaFact]
    public void Administration_tabs_open_for_data_sources_outside_the_tree()
    {
        using var h = new Harness();
        var (_, node, db) = Explorer(h);
        h.ViewModel.Factory.Explorer.Selected = null;
        h.ViewModel.OpenAdmin("roles", node).ShouldBeOfType<RolesViewModel>();
        var column = new ObjectNode(node, null, db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!.Find(ObjectKind.Column, "c")!);
        h.ViewModel.OpenAdmin("usages", column).ShouldBeOfType<ColumnUsagesViewModel>();
        h.ViewModel.OpenAdmin("grants", new DatabaseNode(node, new DbObject(ObjectKind.Database, "other"))).ShouldBeOfType<PrivilegesViewModel>();
    }

    private static Avalonia.Input.TappedEventArgs DoubleTap(Avalonia.Visual root)
    {
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true);
        var args = new Avalonia.Input.PointerEventArgs(Avalonia.Input.InputElement.PointerPressedEvent, root, pointer, root, default, 0,
            new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PointerUpdateKind.LeftButtonPressed), Avalonia.Input.KeyModifiers.None);
        return new Avalonia.Input.TappedEventArgs(Avalonia.Input.InputElement.DoubleTappedEvent, args);
    }

    [AvaloniaFact]
    public void Views_ignore_input_without_their_document()
    {
        using var h = new Harness();
        var explorerView = new ExplorerToolView();
        var filesView = new FilesToolView();
        var findObjects = new FindObjectsView();
        var findData = new FindInDataView();
        foreach (var view in new Control[] { explorerView, filesView, findObjects, findData })
        {
            var window = new Window { Content = view };
            window.Show();
            Harness.Pump();
            foreach (var target in view.GetVisualDescendants().OfType<Control>().Where(c => c is TreeView or DataGrid).Prepend(view))
            {
                target.RaiseEvent(DoubleTap(target));
                target.RaiseEvent(new Avalonia.Input.TextInputEventArgs { RoutedEvent = Avalonia.Input.InputElement.TextInputEvent, Text = "a" });
            }

            foreach (var box in view.GetVisualDescendants().OfType<TextBox>())
            {
                box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
                box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.A });
            }

            window.Close();
        }

        // In the window: two letters typed quickly jump together; a double-click on no row does nothing.
        h.Services.DataSources.Save(new DataSource { Name = "Alpha" });
        h.Services.DataSources.Save(new DataSource { Name = "Beta" });
        Harness.Pump();
        var tree = h.Window.GetVisualDescendants().OfType<TreeView>().First(t => t.Name == "Tree");
        h.ViewModel.Factory.Explorer.Selected = null;
        tree.RaiseEvent(DoubleTap(tree));
        tree.RaiseEvent(new Avalonia.Input.TextInputEventArgs { RoutedEvent = Avalonia.Input.InputElement.TextInputEvent, Text = "b" });
        tree.RaiseEvent(new Avalonia.Input.TextInputEventArgs { RoutedEvent = Avalonia.Input.InputElement.TextInputEvent, Text = "e" });
        h.ViewModel.Factory.Explorer.Selected!.Label.ShouldBe("Beta");
        var files = h.ViewModel.Factory.Files;
        h.ViewModel.Factory.Show(files);
        Harness.Pump();
        var fileTree = h.Window.GetVisualDescendants().OfType<TreeView>().First(t => t.Name == "FileTree");
        files.Selected = files.Roots[0];
        fileTree.RaiseEvent(DoubleTap(fileTree));
    }

    [AvaloniaFact]
    public void Selections_that_do_not_fit_and_listeners_that_get_their_arguments()
    {
        using var h = new Harness();
        var (explorer, node, db) = Explorer(h);
        var schema = db.Find(ObjectKind.Schema, "s")!;
        var table = schema.Find(ObjectKind.Table, "t")!;
        var asked = new List<object>();
        explorer.FindInDataRequested += (_, r) => asked.Add(r);
        explorer.AdminRequested += (_, r) => asked.Add(r);
        explorer.RunInConsoleRequested += (_, r) => asked.Add(r);
        explorer.Selected = null;
        explorer.FindInData();
        explorer.UseAsDefaultSchema();
        explorer.RemoveVirtualObject();
        explorer.QueryWithVirtualColumns();
        explorer.OpenFile();
        explorer.RevealDatabaseFile();
        explorer.Selected = new DatabaseNode(node, new DbObject(ObjectKind.Database, "other"));
        explorer.FindInData();
        explorer.Selected = new ObjectNode(node, null, new DbObject(ObjectKind.Table, "loose"));
        explorer.FindInData();
        explorer.EditPrivileges();
        explorer.Selected = new ObjectNode(node, "other", schema);
        explorer.CanAddVirtualView.ShouldBeFalse();
        var key = table.Add(new DbObject(ObjectKind.ForeignKey, "k") { Key = new KeyDetails(["c"]) { ReferencedTable = "t" } });
        explorer.Selected = new ObjectNode(node, null, key);
        explorer.GoToReferenced();
        asked.Count.ShouldBe(2, "the loose table searched and its privileges");

        // Pins: once only; other databases' pins show when their database is loaded and the object is there.
        explorer.Selected = new ObjectNode(node, null, table);
        explorer.Pin();
        explorer.Pin();
        var id = node.Source.Id;
        var options = h.Services.Settings.Current.Explorer;
        options.Bookmarks.Count.ShouldBe(1);
        options.Bookmarks.Add(new ObjectBookmark(Guid.NewGuid(), null, ["db", "s", "t"], "Table"));
        options.Bookmarks.Add(new ObjectBookmark(id, "other", ["db", "s", "t"], "Table"));
        options.Bookmarks.Add(new ObjectBookmark(id, null, ["db", "s", "t"], "View"));
        options.Bookmarks.Add(new ObjectBookmark(id, "loaded", ["x", "nope"], "Table"));
        node.LoadedDatabases["loaded"] = new DbObject(ObjectKind.Database, "x");
        explorer.PinnedNodes(node).Count.ShouldBe(1);
        explorer.Selected = new ObjectNode(node, null, table);
        explorer.Unpin();
        options.Bookmarks.Count.ShouldBe(4, "only the same object is unpinned");
        explorer.Selected = null;
        explorer.Unpin();

        // Files: an image is selected; nothing selected does nothing.
        var files = new FilesToolViewModel(h.Services);
        files.Selected = new FileNode(files, "/x/a.png", false, "/x");
        files.IsImageSelected.ShouldBeTrue();
        files.ToggleExcluded();
        files.Selected = null;
        files.Reveal();
        files.Detach();
        files.ToggleExcluded();

        // The filter manager with every kind; restoring a dashboard with no interval; an unknown TLS mode.
        h.Services.Settings.Current.Explorer.FilterSets.Add(new FilterSet("all", []));
        FilterSetsViewModel manager;
        manager = new FilterSetsViewModel(explorer) { Include = "a%" };
        manager.AddFilter();
        manager.Filters.Single().Filter.ShouldBe(new ObjectFilter(null, "a%", null));
        new ServerDashboardViewModel(h.Services, node.Source).RestoreState(new Dictionary<string, string>());
        new CliConsoleViewModel(h.Services, new DataSource { Name = "x", Tls = new TlsSettings { Mode = (TlsMode)99 } }).StartInfo().Environment["PGSSLMODE"].ShouldBe("prefer");
        var grants = new PrivilegesViewModel(h.Services, node.Source, "Table", []);
        grants.AddGrantee();
        grants.Grantees.ShouldBeEmpty();
        explorer.LocateTable(id, null, "t").ShouldBeFalse();
        var saved = h.Services.DataSources.Save(new DataSource { Name = "R", SingleDatabase = true });
        Harness.Pump();
        var model = new DbObject(ObjectKind.Database, "rdb");
        model.Add(new DbObject(ObjectKind.Table, "t"));
        h.Nodes().OfType<DataSourceNode>().Single(n => n.Source.Id == saved.Id).Adopt(model);
        h.ViewModel.Factory.Explorer.LocateTable(saved.Id, null, "t").ShouldBeFalse("its node is not built yet");
    }

    [AvaloniaFact]
    public void Leftover_selections_and_handlers_without_a_main_window()
    {
        using var h = new Harness();
        var (explorer, node, db) = Explorer(h);
        var table = db.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!;
        explorer.Selected = new ObjectNode(node, null, table);
        explorer.EditPrivileges(); // nobody listens
        explorer.Selected = new ObjectNode(node, null, table.Find(ObjectKind.Column, "c")!);
        explorer.FindInData(); // a column is not searched on its own
        explorer.RefreshObjectCommand.Execute(null); // a column outside a table refreshes itself
        explorer.Selected = null;
        explorer.Pin();
        var files = new FilesToolViewModel(h.Services);
        files.IsImageSelected.ShouldBeFalse();

        // Export, import and drop handlers on a view outside the main window, or without its explorer.
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        void Call(ExplorerToolView view, string name, object args) => typeof(ExplorerToolView).GetMethod(name, flags)!.Invoke(view, [null, args]);
        var loose = new ExplorerToolView { DataContext = explorer };
        Call(loose, "OnExportData", new Avalonia.Interactivity.RoutedEventArgs());
        Call(loose, "OnImportData", new Avalonia.Interactivity.RoutedEventArgs());
        var window = new Window { Content = loose };
        window.Show();
        Harness.Pump();
        Call(loose, "OnExportData", new Avalonia.Interactivity.RoutedEventArgs());
        Call(loose, "OnImportData", new Avalonia.Interactivity.RoutedEventArgs()); // a window that is not the main one
        var drop = new Avalonia.Input.DragEventArgs(Avalonia.Input.DragDrop.DropEvent, new Avalonia.Input.DataTransfer(), loose, default, Avalonia.Input.KeyModifiers.None);
        Call(loose, "OnDrop", drop);
        loose.DataContext = null;
        Call(loose, "OnDrop", drop);
        window.Close();
        var main = h.Window.GetVisualDescendants().OfType<ExplorerToolView>().First();
        var context = main.DataContext;
        main.DataContext = null;
        Call(main, "OnExportData", new Avalonia.Interactivity.RoutedEventArgs());
        Call(main, "OnImportData", new Avalonia.Interactivity.RoutedEventArgs());
        main.DataContext = context;
        h.ViewModel.Factory.Explorer.Selected = null;
        Call(main, "OnImportData", new Avalonia.Interactivity.RoutedEventArgs()); // the main explorer with nothing to import into
        (h.ViewModel.Factory.ActiveDocument is ImportViewModel).ShouldBeFalse();
    }
}
