using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>Filters, labels and virtual folders at their edges: no fitting selection, questions cancelled, databases filtered and grouped, rows of other kinds.</summary>
public class ExplorerOrganiseEdgeTests
{
    private static (ExplorerToolViewModel Explorer, DataSourceNode Source, DbObject Schema, Queue<string?> Answers) Explorer(Harness h)
    {
        var explorer = new ExplorerToolViewModel(h.Services);
        var answers = new Queue<string?>();
        explorer.AskText = (_, _, _) => Task.FromResult(answers.Dequeue());
        var source = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "S", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None }));
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        schema.Add(new DbObject(ObjectKind.Table, "t"));
        source.Adopt(db);
        return (explorer, source, schema, answers);
    }

    [AvaloniaFact]
    [Feature("EXPL-0068")]
    public async Task Filters_are_asked_for_schemas_and_databases_and_added_to_the_active_set()
    {
        using var h = new Harness();
        var (explorer, source, schema, answers) = Explorer(h);
        explorer.Selected = null;
        await explorer.FilterHereCommand.ExecuteAsync(null);

        explorer.Selected = new ObjectNode(source, null, schema);
        answers.Enqueue(null); // cancelled
        await explorer.FilterHereCommand.ExecuteAsync(null);
        answers.Enqueue(string.Empty); // everything kept…
        answers.Enqueue(null); // …nothing hidden
        await explorer.FilterHereCommand.ExecuteAsync(null);

        explorer.Selected = new DatabaseNode(source, new DbObject(ObjectKind.Database, "other"));
        answers.Enqueue("orders*");
        answers.Enqueue("tmp*");
        await explorer.FilterHereCommand.ExecuteAsync(null);
        answers.ShouldBeEmpty();
        var set = h.Services.Settings.Current.Explorer.FilterSets.ShouldHaveSingleItem();
        set.Filters.Count.ShouldBe(2);
        set.Filters[^1].Container.ShouldBe("other");
    }

    [AvaloniaFact]
    [Feature("EXPL-0149")]
    public async Task Labels_and_virtual_folders_need_a_fitting_row_and_an_answer()
    {
        using var h = new Harness();
        var (explorer, source, schema, answers) = Explorer(h);
        explorer.Selected = source;
        await explorer.SetLabelCommand.ExecuteAsync(null);
        await explorer.MoveToVirtualFolderCommand.ExecuteAsync(null);

        // A label equal to the name, or blank, is no label.
        var table = new ObjectNode(source, null, schema.Find(ObjectKind.Table, "t")!);
        explorer.Selected = table;
        answers.Enqueue("t");
        await explorer.SetLabelCommand.ExecuteAsync(null);
        answers.Enqueue("  ");
        await explorer.SetLabelCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Explorer.Labels.ShouldBeEmpty();

        // A virtual folder question cancelled.
        answers.Enqueue(null);
        await explorer.MoveToVirtualFolderCommand.ExecuteAsync(null);
        h.Services.Settings.Current.Explorer.VirtualFolders.ShouldBeEmpty();
        answers.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EXPL-0149")]
    public void Virtual_folders_take_databases_objects_and_other_rows_by_name()
    {
        using var h = new Harness();
        var (explorer, source, schema, _) = Explorer(h);
        h.Services.Settings.Current.Explorer.VirtualFolders.Add(new VirtualFolder(source.Source.Id, "@databases", "kept", ["other", "t", "note"]));
        var rows = explorer.VirtualFolders(source, "@databases",
        [
            new DatabaseNode(source, new DbObject(ObjectKind.Database, "other")),
            new ObjectNode(source, null, schema.Find(ObjectKind.Table, "t")!),
            new MessageNode("note", "Info"),
            new MessageNode("loose", "Info"),
        ]);
        rows.OfType<VirtualFolderNode>().ShouldHaveSingleItem().Children.Count.ShouldBe(3);
        rows.Count.ShouldBe(2);
    }
}
