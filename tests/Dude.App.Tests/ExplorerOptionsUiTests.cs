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
}
