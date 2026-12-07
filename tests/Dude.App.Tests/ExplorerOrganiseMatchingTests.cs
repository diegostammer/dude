using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// Filters, labels and virtual folders among others like them: each change touches only the entries of its own data
/// source, database, container, kind and path, and leaves the rest as they were.
/// </summary>
public class ExplorerOrganiseMatchingTests
{
    private static (ExplorerToolViewModel Explorer, DataSourceNode Source, DbObject Schema, DbObject Table, Queue<string?> Answers) Explorer(Harness h)
    {
        var explorer = new ExplorerToolViewModel(h.Services);
        var answers = new Queue<string?>();
        explorer.AskText = (_, _, _) => Task.FromResult(answers.Dequeue());
        var source = new DataSourceNode(explorer, h.Services.DataSources.Save(new DataSource { Name = "S", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None }));
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        source.Adopt(db);
        return (explorer, source, schema, table, answers);
    }

    [AvaloniaFact]
    [Feature("EXPL-0107", "EXPL-0040")]
    public void A_filter_applies_only_to_its_kind_data_source_and_container()
    {
        using var h = new Harness();
        var (explorer, source, schema, table, _) = Explorer(h);
        var other = Guid.NewGuid();
        ExplorerSettings Options() => h.Services.Settings.Current.Explorer; // saving composes the settings anew
        var options = Options();
        options.FilterSets.Add(new FilterSet("set",
        [
            new ObjectFilter(null, null, "zzz"), // everything everywhere, excluding none of these
            new ObjectFilter("View", null, "t"), // another kind
            new ObjectFilter("Table", null, "t") { DataSourceId = other }, // another data source
            new ObjectFilter(null, null, "t") { DataSourceId = source.Source.Id, Container = "elsewhere" }, // another container
            new ObjectFilter(null, "t%", null) { Container = "db" }, // a container above
            new ObjectFilter("Table", "t", null) { DataSourceId = source.Source.Id, Container = "db.s" }, // this container
        ]));
        options.ActiveFilterSet = "set";
        explorer.FiltersPass(source, table).ShouldBeTrue();
        explorer.FiltersPass(source, new DbObject(ObjectKind.Table, "loose")).ShouldBeTrue("no container: only filters for any container apply");
        schema.Add(new DbObject(ObjectKind.Table, "u"));
        explorer.FiltersPass(source, schema.Find(ObjectKind.Table, "u")!).ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("EXPL-0068", "EXPL-0149")]
    public async Task Labels_are_set_and_removed_for_their_own_object_only()
    {
        using var h = new Harness();
        var (explorer, source, schema, table, answers) = Explorer(h);
        ExplorerSettings Options() => h.Services.Settings.Current.Explorer; // saving composes the settings anew
        var options = Options();
        var id = source.Source.Id;
        ObjectLabel[] others =
        [
            new(Guid.NewGuid(), null, ["db", "s", "t"], "Table", "other source"),
            new(id, "otherdb", ["db", "s", "t"], "Table", "other database"),
            new(id, null, ["db", "s", "t"], "View", "other kind"),
            new(id, null, ["db", "s", "u"], "Table", "other path"),
        ];
        options.Labels.AddRange(others);
        options.Labels.Add(new ObjectLabel(id, null, ["db", "s", "t"], "Table", "old"));

        // A filter asked for on a table: there is nowhere to put it.
        explorer.Selected = new ObjectNode(source, null, table);
        await explorer.FilterHereCommand.ExecuteAsync(null);

        answers.Enqueue("new");
        await explorer.SetLabelCommand.ExecuteAsync(null);
        Options().Labels.Select(l => l.Label).ShouldBe([.. others.Select(o => o.Label), "new"]);
        explorer.RemoveLabel();
        Options().Labels.Select(l => l.Label).ShouldBe(["other source", "other database", "other path"], "a label of the same path goes whatever its kind");
        explorer.Selected = new ObjectNode(source, null, schema);
        explorer.RemoveLabel();
        Options().Labels.Count.ShouldBe(3);
    }

    [AvaloniaFact]
    [Feature("EXPL-0005", "EXPL-0149")]
    public async Task Virtual_folders_move_members_rename_nested_folders_and_change_only_their_own()
    {
        using var h = new Harness();
        var (explorer, source, _, table, answers) = Explorer(h);
        ExplorerSettings Options() => h.Services.Settings.Current.Explorer; // saving composes the settings anew
        var id = source.Source.Id;
        var other = Guid.NewGuid();
        Options().VirtualFolders.AddRange(
        [
            new VirtualFolder(other, "db.s", "a", ["t"]),
            new VirtualFolder(id, "db.x", "a", ["t"]),
            new VirtualFolder(id, "db.s", "keep", ["u"]),
            new VirtualFolder(id, "db.s", "a", ["t", "v"]),
            new VirtualFolder(id, "db.s", "b", ["w"]),
        ]);

        // The table moves from folder a to folder b; the folders of other data sources and containers keep it.
        explorer.Selected = new ObjectNode(source, null, table);
        answers.Enqueue("b");
        await explorer.MoveToVirtualFolderCommand.ExecuteAsync(null);
        Options().VirtualFolders.Single(f => f.DataSourceId == id && f.Container == "db.s" && f.Name == "a").Members.ShouldBe(["v"]);
        Options().VirtualFolders.Single(f => f.DataSourceId == id && f.Container == "db.s" && f.Name == "b").Members.ShouldBe(["w", "t"]);
        Options().VirtualFolders.Count(f => f.Members.Contains("t")).ShouldBe(3);

        // A nested folder is renamed in its parent; folders below it follow, others stay.
        Options().VirtualFolders.Add(new VirtualFolder(id, "db.s", "b/inner", ["x"]));
        Options().VirtualFolders.Add(new VirtualFolder(id, "db.s", "b/inner/deep", ["y"]));
        Options().VirtualFolders.Add(new VirtualFolder(id, "db.s", "b/innermost", ["z"]));
        explorer.Selected = new VirtualFolderNode(source, "db.s", "b/inner", false);
        answers.Enqueue("renamed");
        await explorer.RenameVirtualFolderCommand.ExecuteAsync(null);
        Options().VirtualFolders.Select(f => f.Name).ShouldContain("b/renamed");
        Options().VirtualFolders.Select(f => f.Name).ShouldContain("b/renamed/deep");
        Options().VirtualFolders.Select(f => f.Name).ShouldContain("b/innermost");

        // A top-level folder renamed keeps no parent.
        explorer.Selected = new VirtualFolderNode(source, "db.s", "keep", false);
        answers.Enqueue("kept");
        await explorer.RenameVirtualFolderCommand.ExecuteAsync(null);
        Options().VirtualFolders.Select(f => f.Name).ShouldContain("kept");

        // Rows of a container are grouped only by the folders of their data source and container.
        var rows = explorer.VirtualFolders(source, "db.s", [new ObjectNode(source, null, table)]);
        rows.OfType<VirtualFolderNode>().Select(f => f.Path).ShouldBe(["b"]);
    }

    [AvaloniaFact]
    [Feature("EXPL-0133", "EXPL-0218")]
    public async Task Tags_are_set_found_and_coloured_for_their_own_object_only()
    {
        using var h = new Harness();
        var (explorer, source, schema, table, answers) = Explorer(h);
        ExplorerSettings Options() => h.Services.Settings.Current.Explorer; // saving composes the settings anew
        var id = source.Source.Id;
        ObjectTags[] others =
        [
            new(Guid.NewGuid(), null, ["db", "s", "t"], "Table", ["other source"]),
            new(id, "otherdb", ["db", "s", "t"], "Table", ["other database"]),
            new(id, null, ["db", "s", "t"], "View", ["other kind"]),
            new(id, null, ["db", "s", "u"], "Table", ["other path"]),
        ];
        Options().ObjectTags.AddRange(others);
        Options().ObjectTags.Add(new ObjectTags(id, null, ["db", "s", "t"], "Table", ["old"]));

        // The filter asks for a tag only after "#" and a name.
        foreach (var (filter, tag) in new[] { ("#", (string?)null), ("ab", null), ("# hot ", "hot") })
        {
            explorer.Filter = filter;
            explorer.TagFilter.ShouldBe(tag);
        }

        explorer.Filter = string.Empty;

        // A data source carries a tag itself or through one of its own objects.
        explorer.HasTag(source.Source with { Tags = ["Mine"] }, "mine").ShouldBeTrue();
        explorer.HasTag(source.Source, "old").ShouldBeTrue();
        explorer.HasTag(source.Source, "other source").ShouldBeFalse();
        explorer.HasTag(source.Source, "nothing").ShouldBeFalse();

        // Nothing taggable selected: nothing asked.
        explorer.Selected = new FolderNode("f");
        await explorer.EditTagsCommand.ExecuteAsync(null);
        await explorer.ChooseTagColorCommand.ExecuteAsync(null);

        // The table's tags replaced: the others stay.
        explorer.Selected = new ObjectNode(source, null, table);
        answers.Enqueue("#new, new, , fresh");
        await explorer.EditTagsCommand.ExecuteAsync(null);
        static string Key(ObjectTags t) => $"{t.DataSourceId}|{t.Database}|{t.Kind}|{string.Join('.', t.Path)}|{string.Join(',', t.Tags)}";
        Options().ObjectTags.Select(Key).ShouldBe([.. others.Select(Key), Key(new ObjectTags(id, null, ["db", "s", "t"], "Table", ["new", "fresh"]))], ignoreOrder: true);

        // Colours: asked which tag of several, then the colour; one tag needs no question.
        var chosen = new Queue<int>([1]);
        explorer.Choose = (_, _, _) => Task.FromResult(chosen.Dequeue());
        explorer.AskAppearance = (_, _, _, _) => Task.FromResult<Appearance?>(new Appearance("#123456", null));
        await explorer.ChooseTagColorCommand.ExecuteAsync(null);
        explorer.TagColor("fresh").ShouldBe("#123456");
        explorer.Selected = source;
        h.Services.DataSources.Save(source.Source with { Tags = ["solo"] });
        explorer.Selected = explorer.Roots.SelectMany(r => r.SelfAndDescendants()).OfType<DataSourceNode>().First(n => n.Source.Id == id);
        await explorer.ChooseTagColorCommand.ExecuteAsync(null);
        explorer.TagColor("solo").ShouldBe("#123456");
        chosen.ShouldBeEmpty();

        // The data source's own tags replaced.
        answers.Enqueue("#solo, duo");
        await explorer.EditTagsCommand.ExecuteAsync(null);
        h.Services.DataSources.Find(id)!.Tags.ShouldBe(["solo", "duo"]);
    }
}
