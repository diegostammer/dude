using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// The data editor's references, detail links and lookups from metadata of every shape: keys without details or
/// referenced table, keys on columns the rows do not have or whose values are NULL, keys of other tables and schemas,
/// and referenced tables with or without a label column.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class TableEditorReferenceTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    private static DbObject Key(string name, KeyDetails? key) => new(ObjectKind.ForeignKey, name) { Key = key };

    [AvaloniaFact]
    [Feature("GRID-0102", "GRID-0128", "GRID-0259", "GRID-0127")]
    public async Task References_and_lookups_follow_only_keys_that_lead_somewhere()
    {
        const string schema = "ed_refs";
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS {schema} CASCADE;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.p (pid int PRIMARY KEY, title text);
            CREATE TABLE {schema}.q (qid int PRIMARY KEY, amount int);
            INSERT INTO {schema}.p VALUES (1, 'one'), (2, 'two');
            INSERT INTO {schema}.q VALUES (1, 10), (2, NULL);
            CREATE TABLE {schema}.t (id int PRIMARY KEY, name text, pid int, qid int);
            INSERT INTO {schema}.t VALUES (1, 'a', 1, 1), (2, NULL, 2, NULL);
            """);

        // The metadata the explorer would have, with keys of every shape.
        var db = new DbObject(ObjectKind.Database, "shop");
        db.Add(new DbObject(ObjectKind.Table, "p")); // a table outside any schema is not the one referenced
        var s = db.Add(new DbObject(ObjectKind.Schema, schema));
        var p = s.Add(new DbObject(ObjectKind.Table, "p"));
        p.Add(new DbObject(ObjectKind.Column, "pid") { Column = new ColumnDetails("integer", false, 1) });
        p.Add(new DbObject(ObjectKind.Column, "title") { Column = new ColumnDetails("text", true, 2) });
        s.Add(new DbObject(ObjectKind.Table, "q")).Add(new DbObject(ObjectKind.Column, "qid") { Column = new ColumnDetails("integer", false, 1) });
        var t = s.Add(new DbObject(ObjectKind.Table, "t"));
        t.Add(Key("no_details", null));
        t.Add(Key("no_table", new KeyDetails(["pid"])));
        t.Add(Key("missing_column", new KeyDetails(["gone"]) { ReferencedSchema = schema, ReferencedTable = "p", ReferencedColumns = ["pid"] }));
        t.Add(Key("to_p", new KeyDetails(["pid"]) { ReferencedSchema = schema, ReferencedTable = "p", ReferencedColumns = ["pid"] }));
        t.Add(Key("to_q", new KeyDetails(["qid"]) { ReferencedSchema = schema, ReferencedTable = "q", ReferencedColumns = ["qid"] }));
        t.Add(Key("to_absent", new KeyDetails(["name"]) { ReferencedSchema = schema, ReferencedTable = "absent", ReferencedColumns = ["code"] }));
        var child = s.Add(new DbObject(ObjectKind.Table, "child"));
        child.Add(Key("child_t", new KeyDetails(["tid"]) { ReferencedSchema = schema, ReferencedTable = "t", ReferencedColumns = ["id"] }));
        child.Add(Key("child_by_name", new KeyDetails(["tname"]) { ReferencedSchema = schema, ReferencedTable = "t", ReferencedColumns = ["name"] }));
        child.Add(Key("child_details_unknown", null));
        child.Add(Key("other_schema", new KeyDetails(["x"]) { ReferencedSchema = "elsewhere", ReferencedTable = "t", ReferencedColumns = ["id"] }));
        child.Add(Key("other_table", new KeyDetails(["x"]) { ReferencedSchema = schema, ReferencedTable = "p", ReferencedColumns = ["pid"] }));
        child.Add(new DbObject(ObjectKind.Index, "not_a_key"));

        h.Services.Settings.Current.DataEditor.ShowHints = true; // the referenced rows' labels are read with the rows
        var editor = new TableEditorViewModel(h.Services, source, new TableRef(schema, "t"), () => db);
        await editor.ReloadAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        editor.DetailLinks.Select(l => string.Join(',', l.Columns)).ShouldBe(["tid", "tname"]);

        // A row with every value: parents through the keys that lead to a table, children through both child keys.
        editor.Panel = EditorPanel.References;
        var id = editor.Columns.Single(c => c.Name == "id").Ordinal;
        GridRow Row(int key) => editor.Rows.Single(r => Convert.ToInt32(r.Row.Values[id], System.Globalization.CultureInfo.InvariantCulture) == key);
        editor.SelectedCells = [(Row(1), id)];
        editor.SelectionChanged();
        editor.References.Select(r => (r.Table.Name, r.IsParent)).ShouldBe([("p", true), ("q", true), ("absent", true), ("child", false), ("child", false)]);

        // A row with NULLs: no link through a NULL value.
        editor.SelectedCells = [(Row(2), id)];
        editor.SelectionChanged();
        editor.References.Select(r => r.Table.Name).ShouldBe(["p", "child"]);

        // Lookups: the referenced table's text column labels its keys; a table without one shows the keys alone.
        var pidOrdinal = editor.Columns.Single(c => c.Name == "pid").Ordinal;
        (await editor.LookupAsync(pidOrdinal, string.Empty)).Select(i => i.Label).ShouldBe(["1 · one", "2 · two"]);
        (await editor.LookupAsync(pidOrdinal, "tw")).ShouldHaveSingleItem().Label.ShouldBe("2 · two");
        var qidOrdinal = editor.Columns.Single(c => c.Name == "qid").Ordinal;
        (await editor.LookupAsync(qidOrdinal, string.Empty)).Select(i => i.Label).ShouldBe(["1", "2"]);
        (await editor.LookupAsync(qidOrdinal, "9")).ShouldBeEmpty();
        (await editor.LookupAsync(editor.Columns.Single(c => c.Name == "name").Ordinal, string.Empty)).ShouldBeEmpty("a table the metadata and the server do not have");
        (await editor.LookupAsync(editor.Columns.Single(c => c.Name == "id").Ordinal, string.Empty)).ShouldBeEmpty("no key on the column");
        (await editor.ReferencedRowAsync(qidOrdinal, 1)).Select(f => f.Text).ShouldBe(["1", "10"]);
        (await editor.ReferencedRowAsync(qidOrdinal, 5)).ShouldBeEmpty();
        (await editor.ReferencedRowAsync(qidOrdinal, 2)).Select(f => f.Text).ShouldBe(["2", "NULL"]);
        (await editor.ReferencedRowAsync(id, 1)).ShouldBeEmpty("no key on the column");
    }

    [AvaloniaFact]
    [Feature("GRID-0102")]
    public async Task A_key_that_names_no_table_refers_to_its_own()
    {
        const string schema = "ed_selfref";
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS {schema} CASCADE;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.node (id int PRIMARY KEY, parent int, label text);
            INSERT INTO {schema}.node VALUES (1, NULL, 'root'), (2, 1, 'leaf');
            """);
        var db = new DbObject(ObjectKind.Database, "shop");
        var node = db.Add(new DbObject(ObjectKind.Schema, schema)).Add(new DbObject(ObjectKind.Table, "node"));
        node.Add(Key("up", new KeyDetails(["parent"]) { ReferencedSchema = schema, ReferencedColumns = ["id"] }));
        var editor = new TableEditorViewModel(h.Services, source, new TableRef(schema, "node"), () => db);
        await editor.ReloadAsync();
        var parent = editor.Columns.Single(c => c.Name == "parent").Ordinal;
        editor.SelectedCells = [(editor.Rows[0], parent)];
        await editor.ExpandReferenceAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        var label = editor.Columns.Single(c => c.Name == "parent→label").Ordinal;
        editor.Rows.Select(r => r.Row.Values[label]).ShouldBe([null, "root"], ignoreOrder: true);
    }

    [AvaloniaFact]
    [Feature("GRID-0102", "GRID-0259")]
    public async Task A_table_without_metadata_has_no_references_or_lookups()
    {
        var table = $"ed_plain_{Guid.NewGuid():N}"[..17];
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, $"CREATE TABLE public.{table} (id int PRIMARY KEY); INSERT INTO public.{table} VALUES (1);");
        try
        {
            var editor = new TableEditorViewModel(h.Services, source, new TableRef(null, table));
            await editor.ReloadAsync();
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            editor.Panel = EditorPanel.References;
            editor.SelectedCells = [(editor.Rows[0], 0)];
            editor.SelectionChanged();
            editor.References.ShouldBeEmpty();
            editor.DetailLinks.ShouldBeEmpty();
            (await editor.LookupAsync(0, string.Empty)).ShouldBeEmpty();
        }
        finally
        {
            await h.RunSql(source, $"DROP TABLE public.{table}");
        }
    }
}
