using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// Introspection at its edges: schema levels set among others, automatic levels with and without a default schema,
/// incremental refreshes that lose objects of schemas that are gone, SQL Server's policy health on refresh, outdated
/// sources of views outside a schema, and locating tables of sources not loaded or in the pinned group.
/// </summary>
public class ExplorerIntrospectionEdgeTests
{
    private static async Task<DataSourceNode> Loaded(ExplorerToolViewModel explorer, DataSource source)
    {
        var node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);
        node.IsExpanded = true;
        await ConnectionUserExtensions.Until(() => node is { IsLoading: false, Model: not null }, "the load");
        return node;
    }

    [AvaloniaFact]
    [Feature("EXPL-0025", "EXPL-0026")]
    public async Task Schema_levels_apply_per_schema_and_automatic_levels_start_from_the_default_schema()
    {
        var driver = new InspectingDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var explorer = new ExplorerToolViewModel(h.Services);
        DataSource Save(string name, string? schema) => h.Services.DataSources.Save(new DataSource { Name = name, DriverId = "inspecting", Host = "x", Port = 1, SingleDatabase = true, DefaultSchema = schema, PasswordSource = PasswordSource.None });
        var plain = Save("Plain", null);
        var blank = Save("Blank", string.Empty);
        var named = Save("Named", "s");
        h.Services.Settings.Current.Explorer.AutoLevel = true;
        foreach (var source in new[] { plain, blank, named })
        {
            (await Loaded(explorer, source)).Model!.Find(ObjectKind.Schema, "s").ShouldNotBeNull();
        }

        // A level set on a schema replaces only that schema's level of that data source; anything but a schema has none.
        var node = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().Single(n => n.Source.Id == plain.Id);
        var other = Guid.NewGuid();
        h.Services.Settings.Current.Explorer.SchemaLevels.AddRange([new SchemaLevel(other, "s", ExplorerLevel.NamesOnly), new SchemaLevel(plain.Id, "x", ExplorerLevel.NamesOnly)]);
        foreach (var selected in new ExplorerNode?[] { null, node, new ObjectNode(node, null, node.Model!.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t")!) })
        {
            explorer.Selected = selected;
            await explorer.SetSchemaLevelCommand.ExecuteAsync(nameof(ExplorerLevel.NoSources));
        }

        explorer.Selected = new ObjectNode(node, null, node.Model!.Find(ObjectKind.Schema, "s")!);
        await explorer.SetSchemaLevelCommand.ExecuteAsync(nameof(ExplorerLevel.NoSources));
        await explorer.SetSchemaLevelCommand.ExecuteAsync(nameof(ExplorerLevel.NamesOnly));
        h.Services.Settings.Current.Explorer.SchemaLevels.Count.ShouldBe(3);
        h.Services.Settings.Current.Explorer.SchemaLevels.ShouldContain(new SchemaLevel(plain.Id, "s", ExplorerLevel.NamesOnly));
    }

    [AvaloniaFact]
    [Feature("EXPL-0028", "EXPL-0034", "EXPL-0035", "EXPL-0208")]
    public async Task Incremental_refreshes_drop_what_is_gone_and_read_policy_health_and_outdated_views_are_warned_about()
    {
        var driver = new InspectingDriver("sqlserver");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var explorer = new ExplorerToolViewModel(h.Services);
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "x", Port = 1, SingleDatabase = true, PasswordSource = PasswordSource.None });
        var node = await Loaded(explorer, source);

        // Objects whose tokens went away: one in a schema that is gone, one already gone, one still loaded.
        node.Tokens = new()
        {
            [("gone_schema", "x", ObjectKind.Table)] = "1",
            [("s", "missing", ObjectKind.Table)] = "1",
            [("s", "t", ObjectKind.Table)] = "1",
        };
        explorer.Selected = node;
        await explorer.RefreshCommand.ExecuteAsync(null);
        node.Model!.Find(ObjectKind.Schema, "s")!.Find(ObjectKind.Table, "t").ShouldBeNull();

        // With policy health shown the refresh reads it again.
        h.Services.Settings.Current.Explorer.ShowPolicyHealth = true;
        node.Tokens = [];
        await explorer.RefreshCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldBeEmpty();

        // A view whose source changed on the server: warned about, in a schema or outside one.
        driver.Inspect = target => new DbObject(target.Kind, target.Name) { Source = "CREATE VIEW v AS SELECT 2" };
        var schema = node.Model!.Find(ObjectKind.Schema, "s")!;
        var inSchema = schema.Add(new DbObject(ObjectKind.View, "v") { Source = "CREATE VIEW v AS SELECT 1" });
        var loose = new DbObject(ObjectKind.View, "w") { Source = "CREATE VIEW w AS SELECT 1" };
        foreach (var view in new[] { inSchema, loose })
        {
            explorer.Selected = new ObjectNode(node, null, view);
            await explorer.CopyDefinitionCommand.ExecuteAsync(null);
        }

        h.Services.Notifications.History.Count(n => n.Message == Loc.Instance.Format("Explorer.OutdatedDdl", "v") || n.Message == Loc.Instance.Format("Explorer.OutdatedDdl", "w")).ShouldBe(2);
        schema.Find(ObjectKind.View, "v")!.Source.ShouldBe("CREATE VIEW v AS SELECT 2");
    }

    [AvaloniaFact]
    [Feature("EXPL-0099", "EXPL-0020")]
    public void Tables_are_located_only_in_loaded_sources_and_outside_the_pinned_group()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var saved = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var node = explorer.Roots.OfType<DataSourceNode>().Single(n => n.Source.Id == saved.Id);
        explorer.LocateTable(saved.Id, "s", "t").ShouldBeFalse("not loaded");

        var db = new DbObject(ObjectKind.Database, "db");
        var table = db.Add(new DbObject(ObjectKind.Schema, "s")).Add(new DbObject(ObjectKind.Table, "t"));
        node.Adopt(db);
        node.Children.Clear();
        node.Children.Add(new GroupNode(Loc.Instance["Explorer.Pinned"], "Pin", [new ObjectNode(node, null, table)]));
        node.Children.Add(new GroupNode("Other", "Folder", [new ObjectNode(node, null, new DbObject(ObjectKind.Table, "elsewhere"))]));
        explorer.LocateTable(saved.Id, "s", "t").ShouldBeFalse("only the pinned copy is shown");
        node.Children.Add(new ObjectNode(node, null, table));
        explorer.LocateTable(saved.Id, "s", "t").ShouldBeTrue();
        explorer.LocateTable(saved.Id, null, "t").ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EXPL-0099")]
    public void Object_lists_show_what_each_object_or_database_has()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None }));
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        schema.Add(new DbObject(ObjectKind.Table, "full") { RowEstimate = 5, SizeBytes = 2048, Owner = "o", Comment = "c" });
        schema.Add(new DbObject(ObjectKind.Table, "unknown") { RowEstimate = -1 });
        schema.Add(new DbObject(ObjectKind.View, "bare"));
        node.Adopt(db);
        var list = ObjectListViewModel.For(new ObjectNode(node, null, schema));
        list.All.Select(o => (o.Rows, o.Owner, o.Comment)).ShouldBe([(5L, "o", "c"), (null, string.Empty, string.Empty), (null, string.Empty, string.Empty)]);
        list.Html().ShouldContain("<td>5</td>");

        node.Children.Add(new DatabaseNode(node, new DbObject(ObjectKind.Database, "described") { Owner = "admin", Comment = "main" }));
        node.Children.Add(new DatabaseNode(node, new DbObject(ObjectKind.Database, "plain")));
        ObjectListViewModel.For(node).All.Select(o => (o.Owner, o.Comment)).ShouldBe([("admin", "main"), (string.Empty, string.Empty)]);
    }

    [Fact]
    [Feature("EXPL-0006")]
    public void Every_relation_kind_a_server_reports_has_its_explorer_kind()
    {
        foreach (var (relkind, kind) in new[]
        {
            ("v", ObjectKind.View), ("V", ObjectKind.View), ("SO", ObjectKind.Sequence), ("m", ObjectKind.MaterializedView),
            ("f", ObjectKind.ForeignTable), ("S", ObjectKind.Sequence), ("r", ObjectKind.Table), ("U", ObjectKind.Table),
        })
        {
            ExplorerToolViewModel.KindOf(relkind).ShouldBe(kind, relkind);
        }
    }
}
