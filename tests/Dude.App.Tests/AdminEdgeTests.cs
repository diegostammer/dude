using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>Admin tabs on a data source in manual-commit mode, closed while connected, and a column's foreign-key usages read from the model.</summary>
[Collection(PostgresUiCollection.Name)]
public class AdminEdgeTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("ADMN-0014")]
    public async Task A_manual_commit_source_is_administered_in_auto_commit_and_its_connection_closes()
    {
        using var h = new Harness();
        var store = h.Services.DataSources;
        var added = pg.Add(h);
        var source = store.Save(store.Find(added.Id)! with { TransactionMode = TransactionMode.Manual });
        var roles = new RolesViewModel(h.Services, source);
        await roles.RefreshAsync();
        roles.StatusIsError.ShouldBeFalse(roles.Status);
        await roles.CloseConnectionAsync();
        await roles.CloseConnectionAsync(); // closed already
    }

    [AvaloniaFact]
    [Feature("ADMN-0025")]
    public async Task Column_usages_list_the_foreign_keys_from_and_to_the_column()
    {
        using var h = new Harness();
        var db = new DbObject(ObjectKind.Database, "db");
        var s = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var other = db.Add(new DbObject(ObjectKind.Schema, "o"));
        DbObject Key(string name, IReadOnlyList<string> columns, string table, IReadOnlyList<string> referenced, string? schema = null) =>
            new(ObjectKind.ForeignKey, name) { Key = new KeyDetails(columns) { ReferencedTable = table, ReferencedColumns = referenced, ReferencedSchema = schema } };

        var t = s.Add(new DbObject(ObjectKind.Table, "t"));
        t.Add(Key("from_c", ["c"], "parent", ["id"]));
        t.Add(Key("from_d", ["d"], "parent", ["id"]));
        s.Add(new DbObject(ObjectKind.Table, "child")).Add(Key("to_c", ["x"], "t", ["c"]));
        s.Add(new DbObject(ObjectKind.Table, "child2")).Add(Key("to_c_elsewhere", ["x"], "t", ["c"], "o"));
        s.Add(new DbObject(ObjectKind.Table, "child3")).Add(Key("to_d", ["x"], "t", ["d"]));
        other.Add(new DbObject(ObjectKind.Table, "t")).Add(Key("other_t", ["c"], "parent", ["id"], "o"));
        db.Add(new DbObject(ObjectKind.Table, "t")).Add(Key("no_schema", ["c"], "parent", ["id"]));
        db.Add(new DbObject(ObjectKind.Table, "loose")).Add(Key("to_c_loose", ["x"], "t", ["c"]));

        var source = h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var usages = new ColumnUsagesViewModel(h.Services, source, ["db", "s", "t", "c"], db);
        await usages.RefreshAsync();
        usages.Usages.Where(u => u.Kind == Dude.App.Localization.Loc.Instance["Explorer.ForeignKeys"]).Select(u => u.Detail).ShouldBe(["from_c", "to_c", "to_c_loose"], ignoreOrder: true);
    }
}
