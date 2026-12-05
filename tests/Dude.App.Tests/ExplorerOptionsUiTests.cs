using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The explorer's view options, pinned objects and changes to objects, end to end on a real server.</summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerOptionsUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static ExplorerSettings Options(Harness h) => h.Services.Settings.Current.Explorer;

    /// <summary>Opens "View options" in the explorer toolbar and clicks through its menus.</summary>
    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    private static ObjectNode Schema(Harness h, string name) => h.Nodes().OfType<ObjectNode>().First(n => n.Label == name && n.Model.Kind == Sdk.Metadata.ObjectKind.Schema);

    private static IReadOnlyList<string> Labels(ExplorerNode node) => [.. node.Children.Select(c => c.Label)];

    private static ExplorerNode Group(ExplorerNode node, string key) => node.Children.Single(c => c.Label == T(key));

    [AvaloniaFact]
    [Feature("EXPL-0047", "EXPL-0044", "EXPL-0049", "EXPL-0147", "EXPL-0180", "EXPL-0046", "EXPL-0112", "EXPL-0119", "EXPL-0051", "EXPL-0052", "EXPL-0103", "EXPL-0143", "EXPL-0041", "EXPL-0105", "ADMN-0009")]
    public async Task View_options_lay_the_tree_out_and_are_kept_in_the_settings()
    {
        var schema = Unique("opts");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.order_items (id int PRIMARY KEY, note text);
            CREATE TABLE {schema}.order_lines (id int);
            CREATE TABLE {schema}.t10 (id int);
            CREATE TABLE {schema}.t2 (id int);
            CREATE TABLE {schema}.vacant (id int);
            INSERT INTO {schema}.order_items SELECT g, 'x' FROM generate_series(1, 50) g;
            INSERT INTO {schema}.order_lines VALUES (1);
            INSERT INTO {schema}.t10 VALUES (1);
            INSERT INTO {schema}.t2 VALUES (1);
            CREATE INDEX order_lines_id ON {schema}.order_lines (id);
            CREATE SEQUENCE {schema}.only_counter;
            COMMENT ON TABLE {schema}.order_items IS 'what was ordered';
            ANALYZE {schema}.order_items, {schema}.order_lines, {schema}.t10, {schema}.t2, {schema}.vacant;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            var node = Schema(h, schema);
            Labels(Group(node, "Explorer.Tables")).ShouldBe(["order_items", "order_lines", "t2", "t10", "vacant"], "alphabetical, numbers in numeric order");

            ViewOption(u, T("Explorer.Sort"), T("Explorer.SortNatural"));
            Options(h).SortOrder.ShouldBe(ExplorerSortOrder.Natural);
            Labels(Group(Schema(h, schema), "Explorer.Tables")).ShouldBe(["order_items", "order_lines", "t10", "t2", "vacant"], "as the server lists them");
            ViewOption(u, T("Explorer.Sort"), T("Explorer.SortAlphabetical"));

            ViewOption(u, T("Explorer.GroupByPrefix"));
            Options(h).GroupByPrefix.ShouldBeTrue();
            var tables = Group(Schema(h, schema), "Explorer.Tables");
            Labels(tables).ShouldBe(["order_…", "t2", "t10", "vacant"]);
            Labels(tables.Children[0]).ShouldBe(["order_items", "order_lines"]);
            ViewOption(u, T("Explorer.GroupByPrefix"));

            ViewOption(u, T("Explorer.CompactFolders"));
            Schema(h, schema).Children.ShouldContain(c => c.Label == "only_counter", "a folder of one object shows the object");
            ViewOption(u, T("Explorer.CompactFolders"));

            ViewOption(u, T("Explorer.GroupByKind"));
            Labels(Schema(h, schema)).ShouldBe(["only_counter", "order_items", "order_lines", "t2", "t10", "vacant"]);
            ViewOption(u, T("Explorer.GroupByKind"));

            ViewOption(u, T("Explorer.TableChildren"));
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "order_items").Children.ShouldBeEmpty();
            ViewOption(u, T("Explorer.TableChildren"));

            ViewOption(u, T("Explorer.KeysUnderSchema"));
            Labels(Schema(h, schema)).ShouldContain(T("Explorer.Indexes"));
            Group(Schema(h, schema), "Explorer.Indexes").Children.Select(c => c.Label).ShouldBe(["order_lines_id"]);
            Labels(Group(Schema(h, schema), "Explorer.Keys")).ShouldBe(["order_items_pkey"]);
            ViewOption(u, T("Explorer.KeysUnderSchema"));

            ViewOption(u, T("Explorer.NonEmptyTables"));
            Labels(Group(Schema(h, schema), "Explorer.Tables")).ShouldNotContain("vacant");
            ViewOption(u, T("Explorer.NonEmptyTables"));

            ViewOption(u, T("Explorer.DefaultSchemaOnly"));
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == Sdk.Metadata.ObjectKind.Schema).Select(n => n.Label).ShouldBe(["public"]);
            ViewOption(u, T("Explorer.DefaultSchemaOnly"));

            // Details: the comment alone, sizes, when a schema was loaded.
            ViewOption(u, T("Explorer.ShowComments"));
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "order_items").Detail.ShouldBe("what was ordered");
            ViewOption(u, T("Explorer.ShowComments"));
            ViewOption(u, T("Explorer.ShowSizes"));
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "order_items").Detail.ShouldNotBeNull().ShouldContain("KB");
            ViewOption(u, T("Explorer.ShowSizes"));
            ViewOption(u, T("Explorer.ShowRefreshTime"));
            Schema(h, schema).Detail.ShouldNotBeNull().ShouldContain(T("Explorer.LoadedAt").Split(' ')[0]);
            h.Screenshot("explorer-view-options");
            ViewOption(u, T("Explorer.ShowRefreshTime"));

            // View modes: simple (tables and views only), custom (kinds chosen one by one), advanced.
            ViewOption(u, T("Explorer.Mode"), T("Explorer.ModeSimple"));
            Labels(Schema(h, schema)).ShouldBe([T("Explorer.Tables")]);
            ViewOption(u, T("Explorer.Kinds"), T("Explorer.Sequences"));
            Options(h).ViewMode.ShouldBe(ExplorerViewMode.Custom);
            Labels(Schema(h, schema)).ShouldNotContain(T("Explorer.Sequences"));
            Labels(Schema(h, schema)).ShouldContain(T("Explorer.Tables"));
            ViewOption(u, T("Explorer.Kinds"), T("Explorer.Sequences"));
            Labels(Schema(h, schema)).ShouldContain(T("Explorer.Sequences"));
            ViewOption(u, T("Explorer.Mode"), T("Explorer.ModeCustom"));
            ViewOption(u, T("Explorer.Mode"), T("Explorer.ModeAdvanced"));
            Options(h).ViewMode.ShouldBe(ExplorerViewMode.Advanced);

            // System objects from the menu too (the toolbar has the same switch).
            ViewOption(u, T("Explorer.ShowSystem"));
            await Until(() => h.SourceNode("Shop") is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "pg_catalog"), "system schemas");
            ViewOption(u, T("Explorer.ShowSystem"));
            await Until(() => h.SourceNode("Shop") is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "pg_catalog"), "system schemas to go");

            // Privacy mode hides where data sources connect.
            ViewOption(u, T("Explorer.HideHosts"));
            h.SourceNode("Shop").Detail.ShouldBeNull();
            h.SourceNode("Shop").ToolTip.ShouldNotContain(pg.Host);
            ViewOption(u, T("Explorer.HideHosts"));
            h.SourceNode("Shop").Detail.ShouldNotBeNull().ShouldContain(pg.Host);

            // The options are kept in the settings file.
            ViewOption(u, T("Explorer.Sort"), T("Explorer.SortNatural"));
            var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Directory.GetFiles(h.Root, "settings.json", SearchOption.AllDirectories).Single()))!["explorer"]!;
            saved["sortOrder"]!.GetValue<string>().ShouldBe("Natural");
            ViewOption(u, T("Explorer.Sort"), T("Explorer.SortAlphabetical"));
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0020", "EXPL-0073", "EXPL-0139", "EXPL-0148", "EXPL-0122", "EXPL-0173", "EXPL-0098", "EXPL-0114", "EXPL-0104", "EXPL-0175", "EXPL-0033", "EXPL-0031", "EXPL-0035", "EXPL-0032", "EXPL-0067")]
    public async Task Pins_hidden_data_sources_bold_open_tables_double_click_typing_and_automatic_reloads()
    {
        var schema = Unique("pins");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.alpha (id int);
            CREATE TABLE {schema}.beta (id int);
            CREATE VIEW {schema}.gamma AS SELECT 1 AS one;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var explorer = h.ViewModel.Factory.Explorer;
            pg.Add(h);
            pg.Add(h, "Spare");
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));

            // Pin a table: it shows in a "Pinned" folder of its data source, is kept in the settings, and can be found again.
            u.ChooseFromSubmenu(u.TreeRow("beta"), T("Explorer.PinMenu"), T("Explorer.Pin"));
            Options(h).Bookmarks.ShouldHaveSingleItem().Path[^1].ShouldBe("beta");
            var pinned = h.SourceNode("Shop").Children[0];
            pinned.Label.ShouldBe(T("Explorer.Pinned"));
            Labels(pinned).ShouldBe(["beta"]);
            u.ChooseFromSubmenu(FindPinnedRow(u), T("Explorer.PinMenu"), T("Explorer.Locate"));
            explorer.Selected!.Parent!.Label.ShouldBe(T("Explorer.Tables"));
            explorer.Selected.Label.ShouldBe("beta");

            // Only favourites: starred data sources, and only the pinned objects of a data source that has some.
            u.Click(u.Find<ToggleButton>(T("Explorer.OnlyFavourites")));
            explorer.Roots.Select(r => r.Label).ShouldBe(["Shop"]);
            Labels(h.SourceNode("Shop")).ShouldBe([T("Explorer.Pinned")]);
            u.Click(u.Find<ToggleButton>(T("Explorer.OnlyFavourites")));
            u.ChooseFromSubmenu(u.TreeRow("beta"), T("Explorer.PinMenu"), T("Explorer.Unpin"));
            Options(h).Bookmarks.ShouldBeEmpty();

            // Hidden data sources leave the tree until "Show hidden" is on; the menu shows them again.
            u.ChooseFromSubmenu(u.TreeRow("Spare"), T("Explorer.Organise"), T("Explorer.Hide"));
            explorer.Roots.Select(r => r.Label).ShouldBe(["Shop"]);
            ViewOption(u, T("Explorer.ShowHidden"));
            h.SourceNode("Spare").IsHidden.ShouldBeTrue();
            u.ChooseFromSubmenu(u.TreeRow("Spare"), T("Explorer.Organise"), T("Explorer.Unhide"));
            Options(h).HiddenDataSources.ShouldBeEmpty();
            ViewOption(u, T("Explorer.ShowHidden"));

            // Connected only; collapse all.
            ViewOption(u, T("Explorer.ConnectedOnly"));
            explorer.Roots.Select(r => r.Label).ShouldBe(["Shop"]);
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Disconnect")));
            await Until(() => explorer.Roots.Count == 0, "the disconnected data source to leave the tree");
            ViewOption(u, T("Explorer.ConnectedOnly"));
            await u.ExpandSource(h, "Shop");
            explorer.Roots.Count.ShouldBe(2);
            u.Click(u.Find<Button>(T("Explorer.CollapseAll")));
            h.Nodes().Any(n => n.IsExpanded).ShouldBeFalse();

            // Typing in the tree jumps to the next row starting with what was typed.
            u.Click(u.TreeRow("Shop"));
            u.Type("sp");
            explorer.Selected!.Label.ShouldBe("Spare");

            // Tables open in a tab are bold; double-click can show the DDL or only open and close.
            u.ToggleExpanded("Shop");
            u.Open(T("Explorer.Databases"));
            u.Open(T("Explorer.CurrentDatabase"));
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.DoubleClick(u.TreeRow("alpha"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
            var alpha = h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "alpha");
            alpha.IsOpen.ShouldBeTrue();
            ((TextBlock)u.TreeRow("alpha")).FontWeight.ShouldBe(Avalonia.Media.FontWeight.Bold);
            ViewOption(u, T("Explorer.BoldOpen"));
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "alpha").IsOpen.ShouldBeFalse();
            ViewOption(u, T("Explorer.BoldOpen"));
            h.ViewModel.Factory.CloseDockable(h.ViewModel.Factory.ActiveDocument!);
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "alpha").IsOpen.ShouldBeFalse("closing the tab clears the bold");
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickDdl"));
            u.DoubleClick(u.TreeRow("beta"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel, "the DDL tab");
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickExpand"));
            u.DoubleClick(u.TreeRow("beta"));
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "beta").IsExpanded.ShouldBeTrue();
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickOpen"));

            // View sources load with the tree when asked to.
            ViewOption(u, T("Explorer.LoadSources"));
            var shop = h.SourceNode("Shop");
            await Until(() => shop is { IsLoading: false, Model: not null } && h.Nodes().OfType<ObjectNode>().Any(n => n.Label == "gamma" && n.Model.Source is not null), "view sources");
            ViewOption(u, T("Explorer.LoadSources"));
            await Until(() => shop is { IsLoading: false, Model: not null }, "the reload");

            // A structure change made in a console shows in the tree by itself; with the option off it does not.
            var console = h.ViewModel.OpenConsole(shop.Source, $"CREATE TABLE {schema}.delta (id int);");
            await console.RunScriptAsync();
            await Until(() => h.Nodes().Any(n => n.Label == "delta"), "the table created in a console");
            ViewOption(u, T("Explorer.SyncAfterDdl"));
            console.Text = $"CREATE TABLE {schema}.epsilon (id int);";
            await console.RunScriptAsync();
            Harness.Pump();
            h.Nodes().Any(n => n.Label == "epsilon").ShouldBeFalse();
            ViewOption(u, T("Explorer.SyncAfterDdl"));

            // Reloading every few minutes: the timer runs while the option is on (its tick reloads, like the Refresh button).
            ViewOption(u, T("Explorer.AutoReload"), T("Explorer.Reload1"));
            explorer.IsRefreshTimerRunning.ShouldBeTrue();
            var model = shop.Model;
            explorer.RefreshTick();
            await Until(() => shop is { IsLoading: false } && shop.Model != model && h.Nodes().Any(n => n.Label == "epsilon"), "the periodic reload");
            ViewOption(u, T("Explorer.AutoReload"), T("Explorer.Reload5"));
            ViewOption(u, T("Explorer.AutoReload"), T("Explorer.Reload15"));
            Options(h).RefreshMinutes.ShouldBe(15);
            ViewOption(u, T("Explorer.AutoReload"), T("Explorer.ReloadNever"));
            explorer.IsRefreshTimerRunning.ShouldBeFalse();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    /// <summary>The row of the pinned copy (the first "beta" row in the tree, inside the Pinned folder).</summary>
    private static Control FindPinnedRow(User u) => u.TreeRow("beta");

    [AvaloniaFact]
    [Feature("EXPL-0065", "EXPL-0182", "EXPL-0099", "EXPL-0115", "EXPL-0116", "EXPL-0080", "EXPL-0058", "EXPL-0220")]
    public async Task Objects_are_renamed_commented_emptied_dropped_and_run_from_the_tree()
    {
        var schema = Unique("acts");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.victim (id int, label text);
            INSERT INTO {schema}.victim VALUES (1, 'a'), (2, 'b');
            CREATE TABLE {schema}.spare (id int);
            INSERT INTO {schema}.spare VALUES (1);
            COMMENT ON TABLE {schema}.spare IS 'kept for later';
            CREATE FUNCTION {schema}.plus(a int, b int) RETURNS int LANGUAGE sql AS 'SELECT a + b';
            CREATE PROCEDURE {schema}.touch() LANGUAGE sql AS 'SELECT 1';
            CREATE FUNCTION {schema}.trg() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END';
            CREATE TRIGGER on_spare BEFORE INSERT ON {schema}.spare FOR EACH ROW EXECUTE FUNCTION {schema}.trg();
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            var shop = await u.ExpandSource(h, "Shop");
            async Task Reloaded() => await Until(() => shop is { IsLoading: false, Model: not null }, "the reload");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));

            // Quick documentation: the row's tooltip names the object and shows its comment.
            ToolTip.GetTip((Control)u.TreeRow("spare").Parent!).ShouldBe($"Table shop.{schema}.spare\nkept for later");

            // Rename, comment, rename a column.
            u.ChooseFromSubmenu(u.TreeRow("victim"), T("Explorer.ChangeMenu"), T("Explorer.Rename"));
            u.Answer("target");
            await Until(() => h.Nodes().Any(n => n.Label == "target"), "the renamed table");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("target"), T("Explorer.ChangeMenu"), T("Explorer.EditComment"));
            u.Answer("now with a note");
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == "target" && n.Model.Comment == "now with a note"), "the comment");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Open("target");
            u.Open(T("Explorer.Columns"));
            u.ChooseFromSubmenu(u.TreeRow("label"), T("Explorer.ChangeMenu"), T("Explorer.Rename"));
            u.Answer("title");
            await Until(() => h.Nodes().Any(n => n.Label == "title"), "the renamed column");

            // Truncate and delete all rows ask first, showing the statement.
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("target"), T("Explorer.ChangeMenu"), T("Explorer.Truncate"));
            h.ViewModel.Confirm.Message.ShouldContain($"TRUNCATE TABLE {schema}.target;");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Reloaded();
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("spare"), T("Explorer.ChangeMenu"), T("Explorer.DeleteAllRows"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Reloaded();
            var console = h.ViewModel.OpenConsole(shop.Source, $"SELECT (SELECT count(*) FROM {schema}.target) + (SELECT count(*) FROM {schema}.spare) AS n;");
            await console.RunScriptAsync();
            console.Results.Single().Rows.Single()[0].ShouldBe(0L);

            // A trigger's DDL loads with its table.
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Open("spare");
            u.Open(T("Explorer.Triggers"));
            u.ChooseFromMenu(u.TreeRow("on_spare"), T("Explorer.ShowDdl"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel d && d.Text.Contains("CREATE TRIGGER on_spare", StringComparison.Ordinal), "the trigger DDL");

            // Drop asks; No keeps the table.
            u.ChooseFromSubmenu(u.TreeRow("spare"), T("Explorer.ChangeMenu"), T("Explorer.Drop"));
            h.ViewModel.Confirm.Message.ShouldContain($"DROP TABLE {schema}.spare;");
            u.Click(u.Find<Button>("ConfirmNo"));
            u.ChooseFromSubmenu(u.TreeRow("spare"), T("Explorer.ChangeMenu"), T("Explorer.Drop"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => shop is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "spare"), "the dropped table");

            // A function runs in a console after asking for its arguments; a procedure is called.
            u.Open(schema);
            u.Open(T("Explorer.Functions"));
            u.ChooseFromMenu(u.TreeRow("plus"), T("Explorer.RunRoutine"));
            u.Fill(T("Debugger.ValueOf").Replace("{0}", "a", StringComparison.Ordinal), "2");
            u.Fill(T("Debugger.ValueOf").Replace("{0}", "b", StringComparison.Ordinal), "3");
            u.Click(u.Find<Button>(T("RoutineCall.Run")));
            var run = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            run.Text.ShouldBe($"SELECT * FROM {schema}.plus(2, 3);");
            await Until(() => !run.IsRunning && run.Results.Count == 1, "the function result");
            run.Results[0].Rows.Single()[0].ShouldBe(5);
            u.Open(T("Explorer.Procedures"));
            u.ChooseFromMenu(u.TreeRow("touch"), T("Explorer.RunRoutine"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe($"CALL {schema}.touch();");

            // A schema becomes the data source's default schema, kept with the data source.
            u.ChooseFromMenu(u.TreeRow(schema), T("Explorer.DefaultSchema"));
            h.Services.DataSources.Find(shop.Source.Id)!.DefaultSchema.ShouldBe(schema);

            // Errors from the server are reported, not thrown.
            await ExplorerUiTests.Sql(pg, $"DROP TABLE {schema}.target");
            u.ChooseFromSubmenu(u.TreeRow("target"), T("Explorer.ChangeMenu"), T("Explorer.EditComment"));
            u.Answer("too late");
            await Until(() => h.Services.Notifications.History.Any(n => n.Severity == Core.Notifications.NotificationSeverity.Error), "the error");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0057", "EXPL-0097", "EXPL-0140", "EXPL-0095")]
    public async Task The_tree_follows_the_active_tab_and_the_filter_narrows_loaded_objects()
    {
        var schema = Unique("follow");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.left_one (id int); CREATE TABLE {schema}.right_one (id int);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var explorer = h.ViewModel.Factory.Explorer;
            var source = pg.Add(h);
            await u.ExpandSource(h, "Shop");
            var left = h.ViewModel.OpenTable(source, new Sdk.Editing.TableRef(schema, "left_one"));
            var right = h.ViewModel.OpenTable(source, new Sdk.Editing.TableRef(schema, "right_one"));

            // "Locate the active tab" selects the tab's table, opening the nodes above it.
            u.Click(u.Find<Button>(T("Explorer.LocateTab")));
            explorer.Selected!.Label.ShouldBe("right_one");
            u.TreeRow("right_one").ShouldNotBeNull();

            // Following the active tab selects its table whenever the tab changes.
            ViewOption(u, T("Explorer.FollowTab"));
            h.ViewModel.Factory.Show(left);
            Harness.Pump();
            explorer.Selected!.Label.ShouldBe("left_one");
            ViewOption(u, T("Explorer.FollowTab"));
            h.ViewModel.Factory.Show(right);
            explorer.Selected!.Label.ShouldBe("left_one", "no longer following");

            // The filter narrows the loaded objects to those whose names match, and opens the way to them.
            u.TypeInto(T("Explorer.Filter"), "right_o");
            explorer.Roots.Select(r => r.Label).ShouldBe(["Shop"]);
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == Sdk.Metadata.ObjectKind.Table).Select(n => n.Label).ShouldBe(["right_one"]);
            u.TreeRow("right_one").ShouldNotBeNull();
            h.Screenshot("explorer-object-filter");
            u.TypeInto(T("Explorer.Filter"), string.Empty);
            h.Nodes().Any(n => n.Label == "left_one").ShouldBeTrue();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0096")]
    public async Task Objects_are_hidden_or_shown_alone_and_everything_comes_back()
    {
        var schema = Unique("only");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.keep (id int); CREATE TABLE {schema}.drop_me (id int);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("drop_me"), T("Explorer.PinMenu"), T("Explorer.HideObject"));
            h.Nodes().Any(n => n.Label == "drop_me").ShouldBeFalse();
            Options(h).HiddenObjects.ShouldHaveSingleItem();

            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.PinMenu"), T("Explorer.ShowOnly"));
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == Sdk.Metadata.ObjectKind.Schema).Select(n => n.Label).ShouldBe([schema]);
            h.Nodes().Any(n => n.Label == "keep").ShouldBeTrue();
            h.Screenshot("explorer-show-only");

            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.ShowAllObjects"));
            h.Nodes().Any(n => n.Label == "drop_me").ShouldBeTrue();
            h.Nodes().Any(n => n.Label == "sales").ShouldBeTrue();
            (Options(h).HiddenObjects.Count + Options(h).OnlyObjects.Count).ShouldBe(0);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }
}
