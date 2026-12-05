using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlResultsUiTests(MySqlServerUi my) : MySqlResultsUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbResultsUiTests(MySqlServerUi my) : MySqlResultsUiTestsBase(my, mariaDb: true);

/// <summary>
/// MySQL and MariaDB rows in the grid's other views: related rows through foreign keys, the detail grid, the transposed
/// view, comparing two tables, shapes on the map and JSON as a tree.
/// </summary>
public abstract class MySqlResultsUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    [AvaloniaFact]
    [Feature("GRID-0054", "GRID-0167", "GRID-0128", "GRID-0039", "GRID-0075")]
    public async Task Related_rows_the_detail_grid_the_transposed_view_and_a_comparison()
    {
        var db = await My.NewDatabaseAsync("rel", """
            CREATE TABLE owners (id INT PRIMARY KEY, name VARCHAR(20)) ENGINE=InnoDB;
            CREATE TABLE pets (id INT PRIMARY KEY, owner_id INT, name VARCHAR(20), FOREIGN KEY (owner_id) REFERENCES owners (id)) ENGINE=InnoDB;
            INSERT INTO owners VALUES (1, 'Ada'), (2, 'Grace'), (3, 'Linus');
            INSERT INTO pets VALUES (10, 1, 'Rex'), (11, 1, 'Tom'), (12, 2, 'Kit');
            CREATE TABLE owners_copy (id INT PRIMARY KEY, name VARCHAR(20));
            INSERT INTO owners_copy VALUES (1, 'Ada'), (2, 'Grace Hopper'), (4, 'Barbara');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);

            // The parent row through the foreign key, then back to the children.
            var pets = await u.OpenTable(h, db, "pets");
            u.ClickCell(h.Grid(), 0, "owner_id");
            u.Toggle(T("Table.References"));
            var parent = pets.References.ShouldHaveSingleItem();
            parent.IsParent.ShouldBeTrue();
            u.Button(parent.Label);
            var owners = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
            await owners.Loaded();
            owners.Table.ShouldBe(new Sdk.Editing.TableRef(db, "owners"));
            owners.Where.ShouldBe("id = 1");
            u.ClickCell(h.Grid(), 0, "name");
            u.Toggle(T("Table.References"));
            u.Button(owners.References.ShouldHaveSingleItem().Label);
            await Until(() => pets.Where == "owner_id = 1" && !pets.IsBusy && pets.Rows.Count == 2, "the children");

            // The detail grid follows the selected owner.
            u.Button(T("Table.ClearFilter"));
            h.ViewModel.Factory.Show(owners);
            Harness.Pump();
            u.Button(T("Table.ClearFilter"));
            await owners.Loaded();
            u.ClickCell(h.Grid(), 1, "name");
            u.Toggle(T("Table.Detail"));
            u.Pick(T("Table.DetailTable"), owners.DetailLinks[0].Label);
            var detail = owners.Detail.ShouldNotBeNull();
            await Until(() => detail.Buffer is not null && !detail.IsBusy && detail.Rows.Count == 1 && detail.Rows[0][2] as string == "Kit", "Grace's pets");
            u.ClickCell(h.Grid(), 0, "name");
            await Until(() => !detail.IsBusy && detail.Rows.Count == 2, "Ada's pets");
            h.Screenshot(MariaDb ? "mariadb-master-detail" : "mysql-master-detail");
            u.Toggle(T("Table.Detail"));

            // Columns as rows.
            u.Toggle(T("Table.Transpose"));
            owners.TransposedRows.Select(r => r.Column).ShouldBe(["id", "name"]);
            var transposed = h.EditorView().FindControl<DataGrid>("TransposedGrid")!;
            u.Click(transposed.GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible));
            transposed.SelectedItem.ShouldBe(owners.TransposedRows[0]);
            u.Toggle(T("Table.Transpose"));

            // Compared with another table, matched by the primary key.
            u.Button(T("Table.Compare"));
            await u.AnswerPrompt(h, $"{db}.owners_copy");
            var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CompareDataViewModel>();
            u.Button(T("Compare.Run"));
            await Until(() => !compare.IsBusy && compare.Differences.Count == 3, "the comparison");
            compare.SummaryIsError.ShouldBeFalse(compare.Summary);
            compare.Differences.Select(d => (d.Kind, d.Key)).ShouldBe([(T("Compare.Changed"), "2"), (T("Compare.Removed"), "3"), (T("Compare.Added"), "4")]);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0250", "GRID-0235", "GRID-0080", "GRID-0185")]
    public async Task Spatial_values_go_on_the_map_and_json_opens_as_a_tree()
    {
        var db = await My.NewDatabaseAsync("geo", """
            CREATE TABLE places (id INT PRIMARY KEY, shape GEOMETRY, spot POINT, doc JSON);
            INSERT INTO places VALUES
              (1, ST_GeomFromText('POLYGON((0 0, 10 0, 10 10, 0 10, 0 0))'), ST_GeomFromText('POINT(5 6)'), '{"a": [1, 2], "b": {"c": "x"}}'),
              (2, ST_GeomFromText('LINESTRING(1 1, 9 9)'), NULL, NULL),
              (3, ST_GeomFromText('POINT(2 3)', 4326), NULL, '[]');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var editor = await u.OpenTable(h, db, "places");
            var grid = h.Grid();
            u.ClickCell(grid, 0, "shape");
            u.Toggle(T("Table.Map"));
            editor.MapShapes.Count.ShouldBe(3);
            editor.MapText.ShouldBe(string.Format(T("Table.MapCount"), "shape", 3));
            h.Screenshot(MariaDb ? "mariadb-map" : "mysql-map");
            u.ClickCell(grid, 0, "spot");
            editor.MapShapes.ShouldHaveSingleItem();
            u.Toggle(T("Table.Map"));

            // A spatial column shown as WKT.
            u.Toggle(T("Table.Columns"));
            u.Pick(string.Format(T("Table.FormatColumn"), "spot"), "WKT");
            editor.Rows[0].Display[2].ShouldBe("POINT (5 6)");
            u.Button(T("Table.ClosePanel"));

            // JSON as a tree in the value panel.
            u.ClickCell(grid, 0, "doc");
            u.Toggle(T("Table.ValuePanel"));
            u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Tree"));
            editor.Value.Tree.ShouldHaveSingleItem().Label.ShouldBe("$ {2}");
            u.ToggleExpanded("$ {2}");
            u.ToggleExpanded("a [2]");
            u.TreeRow("1: 2").IsEffectivelyVisible.ShouldBeTrue();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
