using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Introspection levels, incremental refresh, filters, labels, virtual folders and objects, end to end on a real server.</summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerOrganiseUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static string Artifacts => Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "explorer")).FullName;

    private static ExplorerSettings Options(Harness h) => h.Services.Settings.Current.Explorer;

    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            Harness.Pump();
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    private static ObjectNode Node(Harness h, string label, ObjectKind? kind = null) =>
        h.Nodes().OfType<ObjectNode>().First(n => n.Label == label && (kind is null || n.Model.Kind == kind));

    private static async Task<DataSourceNode> OpenSchema(User u, Harness h, PostgresUi pg, string schema)
    {
        pg.Add(h);
        var node = await u.ExpandSource(h, "Shop");
        u.Open(schema);
        u.Open(T("Explorer.Tables"));
        return node;
    }

    [AvaloniaFact]
    [Feature("EXPL-0026", "EXPL-0027", "EXPL-0028")]
    public async Task Levels_are_picked_by_size_shown_and_set_per_schema_and_refresh_reloads_only_changes()
    {
        var schema = Unique("lvl");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.kept (id int);
            CREATE TABLE {schema}.altered (id int);
            CREATE TABLE {schema}.dropped (id int);
            CREATE VIEW {schema}.shown AS SELECT 1 AS one;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = await OpenSchema(u, h, pg, schema);
            var explorer = h.ViewModel.Factory.Explorer;

            // Picked by size: a small schema loads in full (view queries included).
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.AutoLevels"));
            Options(h).AutoLevel.ShouldBeTrue();
            await Until(() => source is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == schema), "the reload");
            source.Model!.Find(ObjectKind.Schema, schema)!.Level.ShouldBe(IntrospectionLevel.Full);
            source.Model.Find(ObjectKind.Schema, schema)!.Find(ObjectKind.View, "shown")!.Source.ShouldNotBeNull();

            // The level pill next to each schema; a dot when set on the schema itself.
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.ShowLevels"));
            Options(h).ShowLevels.ShouldBeTrue();
            Node(h, schema, ObjectKind.Schema).LevelPill.ShouldBe("F");
            u.TreeRow("F").ShouldNotBeNull();
            h.Screenshot("explorer-level-pills");

            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.Level"), T("Explorer.LevelNames"));
            await Until(() => source is { IsLoading: false } && h.Nodes().OfType<ObjectNode>().Any(n => n.Label == schema && n.LevelPill == "N•"), "the names-only reload");
            Options(h).SchemaLevels.ShouldContain(l => l.Schema == schema && l.Level == ExplorerLevel.NamesOnly);
            source.Model!.Find(ObjectKind.Schema, schema)!.Level.ShouldBe(IntrospectionLevel.NamesOnly);
            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.Level"), T("Explorer.LevelNoSources"));
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == schema && n.LevelPill == "S•"), "the no-sources reload");
            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.Level"), T("Explorer.LevelFull"));
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == schema && n.LevelPill == "F•"), "the full reload");
            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.Level"), T("Explorer.LevelInherit"));
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == schema && n.LevelPill == "F"), "the inherited level");
            Options(h).SchemaLevels.ShouldBeEmpty();
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.ShowLevels"));
            Node(h, schema, ObjectKind.Schema).HasLevelPill.ShouldBeFalse();
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.AutoLevels"));
            await Until(() => source is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == schema), "the reload");

            // Refresh reloads only what changed: the unchanged table keeps its metadata object.
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            var kept = source.Model!.Find(ObjectKind.Schema, schema)!.Find(ObjectKind.Table, "kept");
            await ExplorerUiTests.Sql(pg, $"""
                ALTER TABLE {schema}.altered ADD COLUMN note text;
                DROP TABLE {schema}.dropped;
                CREATE TABLE {schema}.added (id int);
                """);
            var model = source.Model;
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Refresh")));
            await Until(() => source.Model != model && h.Nodes().Any(n => n.Label == "added"), "the incremental refresh");
            var now = source.Model!.Find(ObjectKind.Schema, schema)!;
            now.Find(ObjectKind.Table, "kept").ShouldBeSameAs(kept);
            now.Find(ObjectKind.Table, "altered")!.Find(ObjectKind.Column, "note").ShouldNotBeNull();
            now.Find(ObjectKind.Table, "dropped").ShouldBeNull();
            h.Nodes().Any(n => n.Label == "dropped").ShouldBeFalse();

            // The expert option reloads everything.
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.FullReloads"));
            Options(h).FullReloads.ShouldBeTrue();
            model = source.Model;
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Refresh")));
            await Until(() => source is { IsLoading: false, Model: not null } && source.Model != model, "the full reload");
            source.Model!.Find(ObjectKind.Schema, schema)!.Find(ObjectKind.Table, "kept").ShouldNotBeSameAs(kept);
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.FullReloads"));
            explorer.FullReloads.ShouldBeFalse();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0034")]
    public async Task Showing_an_outdated_DDL_warns_and_the_DDL_tab_reloads()
    {
        var schema = Unique("old");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE VIEW {schema}.changing AS SELECT 1 AS version;");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            var source = await u.ExpandSource(h, "Shop");
            ViewOption(u, T("Explorer.LoadSources"));
            await Until(() => source is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == schema), "the reload with sources");
            u.Open(schema);
            u.Open(T("Explorer.Views"));
            await ExplorerUiTests.Sql(pg, $"CREATE OR REPLACE VIEW {schema}.changing AS SELECT 2 AS version;");

            u.ChooseFromMenu(u.TreeRow("changing"), T("Explorer.ShowDdl"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel, "the DDL tab");
            h.Services.Notifications.History.ShouldContain(n => n.Message == Dude.App.Localization.Loc.Instance.Format("Explorer.OutdatedDdl", "changing"));
            var ddl = (DefinitionDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            ddl.Text.ShouldContain("2");
            source.Model!.Find(ObjectKind.Schema, schema)!.Find(ObjectKind.View, "changing")!.Source!.ShouldContain("2");

            // The tab's Reload says whether the server's DDL is still the one shown.
            u.Click(u.Find<Button>(T("Ddl.Reload")));
            await Until(() => ddl.Status == T("Ddl.Unchanged"), "the unchanged reload");
            await ExplorerUiTests.Sql(pg, $"CREATE OR REPLACE VIEW {schema}.changing AS SELECT 3 AS version;");
            u.Click(u.Find<Button>(T("Ddl.Reload")));
            await Until(() => ddl.Status == T("Ddl.Changed"), "the changed reload");
            ddl.Text.ShouldContain("3");
            h.Screenshot("explorer-ddl-reload");
            ViewOption(u, T("Explorer.LoadSources"));
            await Until(() => source is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == schema), "the reload without sources");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0107", "EXPL-0120")]
    public async Task Filter_sets_keep_and_hide_objects_by_masks_and_can_be_switched()
    {
        var schema = Unique("flt");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.keep_one (id int);
            CREATE TABLE {schema}.keep_two (id int);
            CREATE TABLE {schema}.drop_me (id int);
            CREATE TABLE {schema}.a_x (id int);
            CREATE TABLE {schema}.a_y (id int);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            await OpenSchema(u, h, pg, schema);

            // The filter manager: a set, a filter on tables keeping keep_% but not %_two.
            u.Click(u.Find<Button>(T("Filters.Manage")));
            var manager = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FilterSetsViewModel>();
            u.Click(u.Find<Button>(T("Filters.NewSet")));
            u.Answer("work");
            manager.SelectedSet.ShouldBe("work");
            u.Pick(T("Filters.Kind"), "Table");
            u.TypeInto(T("Filters.Include"), "keep%");
            u.TypeInto(T("Filters.Exclude"), "%_two");
            u.Pick(T("Filters.Scope"), "Shop");
            u.Click(u.Find<Button>(T("Filters.Add")));
            manager.Filters.Single().Include.ShouldBe("keep%");
            manager.Filters.Single().Scope.ShouldBe("Shop", "no container: the whole data source");
            u.Click(u.Find<Button>(T("Filters.Use")));
            Options(h).ActiveFilterSet.ShouldBe("work");
            manager.Active.ShouldBe("work");
            h.Screenshot("explorer-filter-sets");

            h.ViewModel.Factory.Explorer.Roots.ShouldNotBeEmpty();
            await Until(() => h.Nodes().Any(n => n.Label == "keep_one"), "the filtered tree");
            h.Nodes().Select(n => n.Label).ShouldNotContain("keep_two");
            h.Nodes().Select(n => n.Label).ShouldNotContain("drop_me");

            // Switching sets from the view options: none shows everything again.
            ViewOption(u, T("Filters.Sets"), T("Filters.None"));
            Options(h).ActiveFilterSet.ShouldBeNull();
            h.Nodes().Select(n => n.Label).ShouldContain("drop_me");
            ViewOption(u, T("Filters.Sets"), "work");
            Options(h).ActiveFilterSet.ShouldBe("work");

            // Filtering in one schema from the tree adds to the active set.
            u.Click(u.Find<Button>(T("Filters.None")));
            u.ChooseFromMenu(u.TreeRow(schema), T("Filters.Here"));
            u.Answer("a_%");
            u.Answer("a_y");
            Options(h).ActiveFilterSet.ShouldBe(T("Filters.DefaultSet"));
            Options(h).FilterSets.Single(s => s.Name == T("Filters.DefaultSet")).Filters.Single().Container.ShouldBe($"shop.{schema}");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Parent?.Name == schema).Select(n => n.Label).ShouldBe(["a_x"]);

            // Removing filters and sets in the manager.
            u.Click(u.Find<TextBlock>("work"));
            manager.SelectedSet.ShouldBe("work");
            u.Click(u.Find<TextBlock>("keep%"));
            u.Click(u.Find<Button>(T("Filters.Remove")));
            manager.Filters.ShouldBeEmpty();
            u.Click(u.Find<Button>(T("Filters.DeleteSet")));
            Options(h).FilterSets.Select(s => s.Name).ShouldBe([T("Filters.DefaultSet")]);
            u.Click(u.Find<Button>(T("Filters.DeleteSet")));
            Options(h).FilterSets.ShouldBeEmpty();
            Options(h).ActiveFilterSet.ShouldBeNull();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0121", "EXPL-0138", "EXPL-0172", "EXPL-0219")]
    public async Task Labels_and_virtual_folders_organise_the_tree_without_changing_the_database()
    {
        var schema = Unique("org");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.vf_orders (id int);
            CREATE TABLE {schema}.vf_invoices (id int);
            CREATE TABLE {schema}.loose (id int);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            await OpenSchema(u, h, pg, schema);

            // A label of one's own instead of the name.
            u.ChooseFromSubmenu(u.TreeRow("vf_orders"), T("Explorer.PinMenu"), T("Explorer.SetLabel"));
            u.Answer("Customer orders");
            u.TreeRow("Customer orders").ShouldNotBeNull();
            Options(h).Labels.Single().Label.ShouldBe("Customer orders");
            u.ChooseFromSubmenu(u.TreeRow("Customer orders"), T("Explorer.PinMenu"), T("Explorer.RemoveLabel"));
            u.TreeRow("vf_orders").ShouldNotBeNull();
            Options(h).Labels.ShouldBeEmpty();

            // Nested virtual folders.
            u.ChooseFromMenu(u.TreeRow("vf_orders"), T("Explorer.VirtualFolder"));
            u.Answer("grp/billing");
            u.Open("grp");
            u.Open("billing");
            var billing = h.Nodes().OfType<VirtualFolderNode>().Single(f => f.Label == "billing");
            billing.Path.ShouldBe("grp/billing");
            billing.Children.Select(c => c.Label).ShouldBe(["vf_orders"]);
            u.ChooseFromMenu(u.TreeRow("vf_invoices"), T("Explorer.VirtualFolder"));
            u.Answer("grp/billing");
            u.Open("grp");
            u.Open("billing");
            h.Nodes().OfType<VirtualFolderNode>().Single(f => f.Label == "billing").Children.Select(c => c.Label).ShouldBe(["vf_invoices", "vf_orders"]);
            h.Screenshot("explorer-virtual-folders");

            u.ChooseFromMenu(u.TreeRow("grp"), T("Explorer.RenameVirtualFolder"));
            u.Answer("money");
            Options(h).VirtualFolders.Select(f => f.Name).ShouldBe(["money/billing"]);

            ViewOption(u, T("Explorer.Advanced"), T("Explorer.FlattenVirtual"));
            h.Nodes().OfType<VirtualFolderNode>().ShouldBeEmpty();
            h.Nodes().Select(n => n.Label).ShouldContain("vf_orders");
            ViewOption(u, T("Explorer.Advanced"), T("Explorer.FlattenVirtual"));

            u.ChooseFromMenu(u.TreeRow("money"), T("Explorer.HideVirtualFolder"));
            h.Nodes().Select(n => n.Label).ShouldNotContain("money");
            h.Nodes().Select(n => n.Label).ShouldNotContain("vf_orders");
            ViewOption(u, T("Explorer.ShowHidden"));
            u.ChooseFromMenu(u.TreeRow("money"), T("Explorer.HideVirtualFolder"));
            Options(h).VirtualFolders.ShouldAllBe(f => !f.Hidden);
            ViewOption(u, T("Explorer.ShowHidden"));

            // Taking one out (an empty answer), then removing the folder.
            u.Open("money");
            u.Open("billing");
            u.ChooseFromMenu(u.TreeRow("vf_invoices"), T("Explorer.VirtualFolder"));
            u.Answer(string.Empty);
            Options(h).VirtualFolders.Single().Members.ShouldBe(["vf_orders"]);
            u.ChooseFromMenu(u.TreeRow("money"), T("Explorer.RemoveVirtualFolder"));
            Options(h).VirtualFolders.ShouldBeEmpty();
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.TreeRow("vf_orders").ShouldNotBeNull();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0221", "EXPL-0151")]
    public async Task Tables_are_counted_duplicated_and_changed_from_the_tree_and_object_lists_print()
    {
        var schema = Unique("ed");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.items (id int PRIMARY KEY, name text DEFAULT 'x');
            INSERT INTO {schema}.items SELECT g FROM generate_series(1, 7) g;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = await OpenSchema(u, h, pg, schema);

            u.ChooseFromMenu(u.TreeRow("items"), T("Explorer.CountRows"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == Dude.App.Localization.Loc.Instance.Format("Explorer.RowCount", "items", 7L)), "the count");

            u.ChooseFromSubmenu(u.TreeRow("items"), T("Explorer.ChangeMenu"), T("Explorer.AddColumn"));
            u.Answer("note text");
            await Until(() => source is { IsLoading: false } && source.Model?.Find(ObjectKind.Schema, schema)?.Find(ObjectKind.Table, "items")?.Find(ObjectKind.Column, "note") is not null
                && h.Nodes().Any(n => n.Label == "items"), "the new column");

            u.ChooseFromSubmenu(u.TreeRow("items"), T("Explorer.ChangeMenu"), T("Explorer.DuplicateTable"));
            u.Answer("items_copy");
            h.ViewModel.Confirm.Message.ShouldBe(T("Explorer.CopyRowsToo"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => h.Nodes().Any(n => n.Label == "items_copy"), "the copy");
            u.ChooseFromSubmenu(u.TreeRow("items"), T("Explorer.ChangeMenu"), T("Explorer.DuplicateTable"));
            u.Answer("items_empty");
            u.Click(u.Find<Button>("ConfirmNo"));
            await Until(() => h.Nodes().Any(n => n.Label == "items_empty"), "the empty copy");
            var copy = source.Model!.Find(ObjectKind.Schema, schema)!.Find(ObjectKind.Table, "items_copy")!;
            copy.ChildrenOf(ObjectKind.Column).Select(c => c.Name).ShouldBe(["id", "name", "note"]);
            copy.ChildrenOf(ObjectKind.PrimaryKey).ShouldHaveSingleItem();
            u.ChooseFromMenu(u.TreeRow("items_copy"), T("Explorer.CountRows"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == Dude.App.Localization.Loc.Instance.Format("Explorer.RowCount", "items_copy", 7L)), "the copied rows");
            u.ChooseFromMenu(u.TreeRow("items_empty"), T("Explorer.CountRows"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == Dude.App.Localization.Loc.Instance.Format("Explorer.RowCount", "items_empty", 0L)), "no rows copied");

            // The object list as HTML: written to a file, or opened to print.
            u.ChooseFromMenu(u.TreeRow(schema), T("Explorer.ListObjects"));
            var list = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ObjectListViewModel>();
            await Until(() => list.Items.Count == 3, "the list");
            var file = Path.Combine(Artifacts, $"{schema}.html");
            list.PickFile = _ => Task.FromResult<string?>(file);
            u.Check(T("Properties.Owner"));
            u.Click(u.Find<Button>(T("Objects.Export")));
            await Until(() => File.Exists(file), "the HTML file");
            var html = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            html.ShouldContain("<td>items_copy</td>");
            html.ShouldContain($"<th>{T("Properties.Owner")}</th>");
            string? printed = null;
            list.Launch = path => (printed = path) is not null;
            u.Click(u.Find<Button>(T("Objects.Print")));
            printed.ShouldNotBeNull();
            (await File.ReadAllTextAsync(printed, TestContext.Current.CancellationToken)).ShouldContain("<td>items_empty</td>");
            File.Delete(printed);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0074", "EXPL-0075", "EXPL-0076", "EXPL-0077", "EXPL-0078", "MONI-0018")]
    public async Task Virtual_keys_columns_and_views_are_kept_per_data_source_and_used_by_the_tree()
    {
        var schema = Unique("virt");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.customers (id int PRIMARY KEY, name text);
            CREATE TABLE {schema}.orders (id int PRIMARY KEY, customer_id int, total numeric);
            CREATE TABLE {schema}.notes (id int, order_id int);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = await OpenSchema(u, h, pg, schema);
            var explorer = h.ViewModel.Factory.Explorer;

            // A virtual foreign key, and going to the table it refers to.
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.AddKey"));
            u.Answer("nonsense");
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Virtual.KeyFormat")), "the format warning");
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.AddKey"));
            u.Answer($"customer_id -> {schema}.customers(id)");
            u.Open("orders");
            u.Open(T("Explorer.ForeignKeys"));
            var key = Node(h, "orders_customer_id_vfk");
            key.IsVirtual.ShouldBeTrue();
            key.ToolTip.ShouldStartWith(T("Virtual.Prefix"));
            File.Exists(explorer.VirtualFileOf(source.Source)).ShouldBeTrue();
            u.Click(u.TreeRow("orders_customer_id_vfk"));
            explorer.IsVirtualSelected.ShouldBeTrue();
            explorer.CanDropObject.ShouldBeFalse("a virtual key is not the database's to drop");
            u.ChooseFromMenu(u.TreeRow("orders_customer_id_vfk"), T("Virtual.GoToReferenced"));
            explorer.Selected.ShouldBeOfType<ObjectNode>().Model.Name.ShouldBe("customers");

            // A virtual column, queried in a console.
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.AddColumn"));
            u.Answer("doubled");
            u.Answer("total * 2");
            u.Open("orders");
            u.Open(T("Explorer.Columns"));
            Node(h, "doubled").IsVirtual.ShouldBeTrue();
            h.Screenshot("explorer-virtual-objects");
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.Query"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel, "the console");
            ((QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!).Text.ShouldContain("(total * 2) AS doubled");

            // A virtual view of a monitoring query, at the data source level; opening it runs the query.
            u.Click(u.TreeRow("Shop"));
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Virtual.AddView"));
            u.Answer("processes");
            u.Answer("SELECT pid, state FROM pg_stat_activity");
            u.Open(T("Explorer.Views"));
            var view = Node(h, "processes");
            view.IsVirtual.ShouldBeTrue();
            u.ChooseFromMenu(u.TreeRow("processes"), T("Explorer.Open"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { Text: "SELECT pid, state FROM pg_stat_activity" }, "the view's console");

            // Rules make keys from column names; the debugger shows what each rule found.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Virtual.Rules"));
            var rules = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<VirtualRulesViewModel>();
            u.TypeInto(T("Virtual.Pattern"), @"^(\w+)_id$");
            u.TypeInto(T("Virtual.Target"), "$1s.id");
            u.Click(u.Find<Button>(T("Virtual.AddRule")));
            rules.Matches.ShouldContain(m => m.Column == "customer_id" && m.Target == $"{schema}.customers.id" && m.Found);
            rules.Matches.ShouldContain(m => m.Column == "order_id" && m.Found);
            u.Click(u.Find<TextBlock>("order_id"));
            u.TypeInto(T("Virtual.Pattern"), "([");
            u.Click(u.Find<Button>(T("Virtual.AddRule")));
            rules.Rules.Count.ShouldBe(2);
            h.Screenshot("explorer-virtual-rules");
            source.Model!.Find(ObjectKind.Schema, schema)!.Find(ObjectKind.Table, "notes")!.ChildrenOf(ObjectKind.ForeignKey).ShouldContain(k => k.Name == "notes_order_id_vfk");
            u.Click(u.Find<TextBlock>("(["));
            u.Click(u.Find<Button>(T("Virtual.RemoveRule")));
            rules.Rules.Count.ShouldBe(1);

            // Kept in a file of the data source's own, which can move.
            var moved = Path.Combine(Artifacts, $"{schema}.xml");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Virtual.File"));
            u.Answer(moved);
            File.ReadAllText(moved).ShouldContain("processes");
            explorer.VirtualFileOf(source.Source).ShouldBe(moved);

            // Removing a virtual object.
            u.ChooseFromSubmenu(u.TreeRow("processes"), T("Virtual.Menu"), T("Virtual.Remove"));
            h.Nodes().Any(n => n.Label == "processes").ShouldBeFalse();
            File.ReadAllText(moved).ShouldNotContain("processes");
            File.Delete(moved);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }
}
