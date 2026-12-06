using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// Virtual foreign keys, columns and views at their edges: nothing fitting selected, a key typed with or without the
/// referenced schema or in no known form, views of a schema or of a data source, and removing one object among others
/// of the same name.
/// </summary>
public class ExplorerVirtualEdgeTests
{
    [AvaloniaFact]
    [Feature("EXPL-0074", "EXPL-0076", "EXPL-0077", "EXPL-0078")]
    public async Task Virtual_objects_are_added_to_what_fits_and_removed_one_at_a_time()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var answers = new Queue<string?>();
        explorer.AskText = (_, _, _) => Task.FromResult(answers.Dequeue());
        var source = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "S", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None }));
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        table.Add(new DbObject(ObjectKind.Column, "a") { Column = new ColumnDetails("int", true, 1) });
        source.Adopt(db);
        var set = explorer.VirtualSetOf(source.Source);

        // Nothing fitting selected: nothing is asked.
        foreach (var selected in new ExplorerNode?[] { null, new FolderNode("f") })
        {
            explorer.Selected = selected;
            await explorer.AddVirtualForeignKeyCommand.ExecuteAsync(null);
            await explorer.AddVirtualColumnCommand.ExecuteAsync(null);
            await explorer.AddVirtualViewCommand.ExecuteAsync(null);
            await explorer.SetVirtualFileCommand.ExecuteAsync(null);
        }

        explorer.Selected = new ObjectNode(source, null, table);
        await explorer.AddVirtualViewCommand.ExecuteAsync(null); // a table holds no views
        answers.ShouldBeEmpty();

        // Keys: a form it does not know is explained; with and without the referenced schema.
        answers.Enqueue("a to b");
        await explorer.AddVirtualForeignKeyCommand.ExecuteAsync(null);
        h.Services.Notifications.History.ShouldHaveSingleItem().Severity.ShouldBe(Dude.Core.Notifications.NotificationSeverity.Warning);
        answers.Enqueue("a -> other.u(id)");
        await explorer.AddVirtualForeignKeyCommand.ExecuteAsync(null);
        answers.Enqueue("a -> u(id)");
        await explorer.AddVirtualForeignKeyCommand.ExecuteAsync(null);
        set.Keys.Select(k => k.RefSchema).ShouldBe(["other", "s"]);

        // Views of a schema and of the data source.
        explorer.Selected = new ObjectNode(source, null, schema);
        answers.Enqueue("v");
        answers.Enqueue("SELECT 1");
        await explorer.AddVirtualViewCommand.ExecuteAsync(null);
        explorer.Selected = source;
        answers.Enqueue("v");
        answers.Enqueue("SELECT 2");
        await explorer.AddVirtualViewCommand.ExecuteAsync(null);
        set.Views.Select(v => v.Schema).ShouldBe(["s", string.Empty]);

        // Removing a key leaves keys of the same name on other tables or schemas; a view leaves the other schema's.
        set.Keys.Add(new VirtualForeignKey("t_a_vfk", "s", "other_table", ["a"], "s", "u", ["id"]));
        set.Keys.Add(new VirtualForeignKey("t_a_vfk", "other_schema", "t", ["a"], "s", "u", ["id"]));
        var key = new DbObject(ObjectKind.ForeignKey, "t_a_vfk") { Properties = { [VirtualObjects.Marker] = "key" } };
        table.Add(key);
        explorer.Selected = new ObjectNode(source, null, key);
        explorer.RemoveVirtualObject();
        set.Keys.Select(k => (k.Schema, k.Table)).ShouldBe([("s", "other_table"), ("other_schema", "t")]);
        var view = new DbObject(ObjectKind.View, "v") { Properties = { [VirtualObjects.Marker] = "view" } };
        schema.Add(view);
        explorer.Selected = new ObjectNode(source, null, view);
        explorer.RemoveVirtualObject();
        set.Views.ShouldHaveSingleItem().Schema.ShouldBe(string.Empty);
    }
}
