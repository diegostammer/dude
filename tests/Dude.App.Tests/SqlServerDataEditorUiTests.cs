using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Tools.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The data editor on SQL Server tables, as a user drives it: paging with OFFSET … FETCH (which needs an ORDER BY),
/// sorting and filtering on the server; staged edits with their preview, identity keys, computed and rowversion columns
/// left to the server; transactions; SQL Server's types (uniqueidentifier, datetimeoffset, money, xml, json, hierarchyid,
/// sparse columns, geography on the map); tables without keys (TOP (1)); rows related through foreign keys.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDataEditorUiTests(SqlServerUi ms)
{
    private const string Parts = """
        CREATE TABLE dbo.parts (id int IDENTITY PRIMARY KEY, name nvarchar(20) NOT NULL, price decimal(8, 2), qty int,
          note nvarchar(40) CONSTRAINT df_parts_note DEFAULT N'none', twice AS price * 2, rv rowversion);
        WITH n AS (SELECT TOP (120) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i FROM sys.all_columns)
        INSERT INTO dbo.parts (name, price, qty, note) SELECT CONCAT(N'part ', RIGHT(CONCAT('00', i), 3)), i * 2, i % 7, NULL FROM n;
        """;

    private static int Int(object? value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    [AvaloniaFact]
    [Feature("GRID-0117", "GRID-0031", "GRID-0097", "GRID-0175", "GRID-0022")]
    public async Task Rows_page_sort_and_filter_on_the_server()
    {
        var db = await ms.NewDatabaseAsync("page", Parts);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "parts");
            editor.Rows.Count.ShouldBe(120);

            // Rows per page and the paging buttons: OFFSET … FETCH, with an ORDER BY even when nothing is sorted.
            u.Pick(T("Table.PageSize"), "100");
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(100);
            u.Button(T("Table.NextPage"));
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(20);
            u.Button(T("Table.FirstPage"));
            await Until(() => editor.Offset == 0 && !editor.IsBusy, "the first page");
            u.Button(T("Table.Count"));
            await Until(() => editor.TotalRows == 120, "the count");

            // Header clicks sort on the server; WHERE and ORDER BY in T-SQL.
            var grid = h.Grid();
            u.ClickHeader(grid, "price");
            await editor.Loaded();
            u.ClickHeader(grid, "price");
            await editor.Loaded();
            editor.Rows[0][1].ShouldBe("part 120");
            u.TypeInto(T("Table.Where"), "qty = 3 AND name LIKE N'part%'");
            u.Press(PhysicalKey.Enter);
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(17);
            u.TypeInto(T("Table.OrderBy"), "[id] DESC");
            u.Press(PhysicalKey.Enter);
            await editor.Loaded();
            Int(editor.Rows[0][0]).ShouldBe(115);
            u.Button(T("Table.ClearFilter"));
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(100);
            h.Screenshot("mssql-table-editor");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DATA-0001", "DATA-0039", "DATA-0002", "DATA-0004", "DATA-0054", "DATA-0055", "DATA-0056", "DATA-0057")]
    public async Task Cells_are_edited_rows_added_and_deleted_and_submitted_after_a_preview()
    {
        var db = await ms.NewDatabaseAsync("edit", Parts);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "parts");
            var grid = h.Grid();

            // Typed edits, NULL, DEFAULT and a SQL expression.
            u.EditCell(grid, 0, "note", "hello");
            await Until(() => editor.Rows[0][4] as string == "hello", "the edit");
            u.ClickCell(grid, 1, "price");
            u.Press(PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Alt);
            editor.Rows[1][2].ShouldBeNull();
            u.ChooseFromCellMenu(grid, 2, "note", T("Table.SetDefault"));
            editor.Rows[2].Pending[4].ShouldBe("DEFAULT");
            u.ChooseFromCellMenu(grid, 3, "note", T("Table.SetExpression"));
            await u.AnswerPrompt(h, "CONCAT(N'x', LEN(name))");

            // New rows (the key from IDENTITY, the computed and rowversion columns from the server), a duplicate, a deleted row.
            u.ClickCell(grid, 5, "name");
            u.Button(T("Table.AddRow"));
            var added = editor.Rows.ToList().FindIndex(r => r.State == RowState.Inserted);
            u.EditCell(grid, added, "name", "brand new");
            u.ClickCell(grid, added, "price");
            u.Press(PhysicalKey.F2);
            u.TypeInto(u.Find<NumericUpDown>("price").GetVisualDescendants().OfType<TextBox>().First(), "4.5");
            u.Press(PhysicalKey.Enter);
            u.ClickCell(grid, 10, "name");
            u.Button(T("Table.Duplicate"));
            var gone = editor.Rows[20][0];
            u.ClickCell(grid, 20, "name");
            u.Press(PhysicalKey.Delete);
            editor.Rows.Count(r => r.State == RowState.Inserted).ShouldBe(2);

            // Then look at the preview and submit.
            var preview = u.Find<Expander>(T("Table.Preview"));
            u.Click(preview.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            var sql = editor.PreviewText.ShouldNotBeNull();
            sql.ShouldContain($"DELETE FROM dbo.parts WHERE id = {gone}");
            sql.ShouldContain("UPDATE dbo.parts SET note = CONCAT(N'x', LEN(name)) WHERE id = 4");
            sql.ShouldContain("INSERT INTO dbo.parts (name, price) VALUES (N'brand new', N'4.5');", customMessage: sql);
            sql.ShouldNotContain("twice =");
            sql.ShouldNotContain("rv");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.IsBusy, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            editor.HasChanges.ShouldBeFalse();
            (await ms.ScalarAsync("SELECT CONCAT_WS('|', (SELECT note FROM dbo.parts WHERE id = 1), (SELECT COALESCE(CAST(price AS varchar(10)), 'null') FROM dbo.parts WHERE id = 2), " +
                "(SELECT note FROM dbo.parts WHERE id = 3), (SELECT note FROM dbo.parts WHERE id = 4), (SELECT COUNT(*) FROM dbo.parts), (SELECT COUNT(*) FROM dbo.parts WHERE id > 120), " +
                "(SELECT twice FROM dbo.parts WHERE name = N'brand new'))", db))
                .ShouldBe("hello|null|none|x8|121|2|9.00", "the new rows got keys after the existing ones");

            // After the reload the new row shows its key, its computed value and its row version.
            await editor.Loaded();
            var fresh = editor.Rows.Single(r => r[1] as string == "brand new");
            Int(fresh[0]).ShouldBeGreaterThan(120);
            fresh[6].ShouldBeOfType<byte[]>().Length.ShouldBe(8);

            // Ctrl+Enter submits; the statements are in the query history.
            u.EditCell(grid, 0, "note", "by key");
            u.ClickCell(grid, 0, "id");
            u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the Ctrl+Enter submit");
            (await ms.ScalarAsync("SELECT note FROM dbo.parts WHERE id = 1", db)).ShouldBe("by key");
            h.Services.History.Search(new Core.History.HistoryQuery { Text = "dbo.parts" }).Select(e => e.Origin).ShouldContain("data editor");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DATA-0016", "DATA-0055")]
    public async Task Manual_transactions_are_committed_or_rolled_back()
    {
        var db = await ms.NewDatabaseAsync("tx", Parts);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = ms.Add(h, database: db);
            h.Services.DataSources.Save(source with { TransactionMode = Sdk.Sessions.TransactionMode.Manual });
            var editor = await u.OpenTable(h, "dbo", "parts");
            var grid = h.Grid();
            u.EditCell(grid, 0, "note", "one");
            u.Button(T("Table.Submit"));
            await Until(() => editor.InTransaction && !editor.IsBusy, "the open transaction");
            (await ms.ScalarAsync("SELECT note FROM dbo.parts WITH (READPAST) WHERE id = 1", db)).ShouldBeNull("not committed yet: the row is locked");
            u.Button(T("Console.Commit"));
            await Until(() => !editor.InTransaction, "the commit");
            (await ms.ScalarAsync("SELECT note FROM dbo.parts WHERE id = 1", db)).ShouldBe("one");
            u.EditCell(grid, 1, "note", "two");
            u.Button(T("Table.Submit"));
            await Until(() => editor.InTransaction && !editor.IsBusy, "the second transaction");
            u.Button(T("Console.Rollback"));
            await Until(() => !editor.InTransaction && !editor.IsBusy, "the rollback");
            editor.Rows[1][4].ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0185", "GRID-0189", "GRID-0250", "GRID-0230", "GRID-0080", "GRID-0229")]
    public async Task Sql_server_types_are_shown_edited_and_drawn_on_the_map()
    {
        var db = await ms.NewDatabaseAsync("types", """
            CREATE TABLE dbo.typed (id int PRIMARY KEY, uid uniqueidentifier, seen datetimeoffset(3), cost money, doc xml,
              data nvarchar(max) CHECK (ISJSON(data) = 1), node hierarchyid, extra nvarchar(20) SPARSE NULL);
            INSERT dbo.typed VALUES (1, '6F9619FF-8B86-D011-B42D-00C04FC964FF', '2026-01-02T03:04:05.678+02:00', 12.3456, N'<a><b>1</b></a>', N'{"a": [1, 2]}', '/1/2/', NULL),
              (2, NULL, NULL, NULL, NULL, NULL, '/1/', N'sparse');
            CREATE TABLE dbo.shapes (id int PRIMARY KEY, place geography, shape geometry, raw varbinary(8));
            INSERT dbo.shapes VALUES (1, geography::Point(47.6, -122.3, 4326), geometry::STGeomFromText('POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0))', 0), 0x0102),
              (2, geography::STGeomFromText('LINESTRING (-122.36 47.65, -122.34 47.66)', 4326), NULL, NULL);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);

            // geography and geometry as WKT, on the map, and edited as WKT.
            var shapes = await u.OpenTable(h, "dbo", "shapes");
            var grid = h.Grid();
            shapes.Rows[0].Display[1].ShouldBe("POINT (-122.3 47.6)");
            u.ClickCell(grid, 0, "place");
            u.Toggle(T("Table.Map"));
            shapes.MapShapes.Count.ShouldBe(2);
            shapes.MapText.ShouldBe(string.Format(T("Table.MapCount"), "place", 2));
            u.ClickCell(grid, 0, "shape");
            shapes.MapShapes.ShouldHaveSingleItem();
            h.Screenshot("mssql-map");
            u.Toggle(T("Table.Map"));
            u.EditCell(grid, 0, "place", "POINT (2 1)");

            // NULL into a binary column goes as a binary NULL (SQL Server does not convert an untyped one).
            u.ClickCell(grid, 0, "raw");
            u.Press(PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Alt);
            u.Button(T("Table.Submit"));
            await Until(() => !shapes.HasChanges && !shapes.IsBusy, "the shape submit");
            shapes.StatusIsError.ShouldBeFalse(shapes.Status);
            (await ms.ScalarAsync("SELECT CONCAT(place.Long, ' ', place.Lat, ' ', COALESCE(CONVERT(varchar(10), raw, 2), 'null')) FROM dbo.shapes WHERE id = 1", db)).ShouldBe("2 1 null");

            // What SQL Server holds, shown as text: the GUID, the offset, money, the hierarchy path, a sparse column.
            var editor = await u.OpenTable(h, "dbo", "typed");
            grid = h.Grid();
            var row = editor.Rows[0];
            row.Display[1].ShouldBe("6f9619ff-8b86-d011-b42d-00c04fc964ff", StringCompareShould.IgnoreCase);
            var seen = row[2].ShouldBeOfType<DateTimeOffset>();
            (seen.Offset, seen.Millisecond).ShouldBe((TimeSpan.FromHours(2), 678));
            row.Display[3].ShouldContain("12.3456");
            row.Display[6].ShouldBe("/1/2/");
            editor.Rows[1].Display[7].ShouldBe("sparse");
            h.Screenshot("mssql-typed-values");

            // JSON as a tree, xml as text in the value panel.
            u.ClickCell(grid, 0, "data");
            u.Toggle(T("Table.ValuePanel"));
            u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Tree"));
            editor.Value.Tree.ShouldHaveSingleItem().Label.ShouldBe("$ {1}");
            u.ClickCell(grid, 0, "doc");
            editor.Value.Text.ShouldContain("<b>1</b>");
            u.Toggle(T("Table.ValuePanel"));

            // Edits go back as text, which SQL Server converts: a GUID, an offset, money, xml, json, a path, a sparse value.
            u.EditCell(grid, 0, "uid", "11111111-2222-3333-4444-555555555555");
            u.EditCell(grid, 0, "seen", "2026-05-06 07:08:09.123 -03:00");
            u.EditCell(grid, 0, "doc", "<a><b>2</b></a>");
            u.EditCell(grid, 0, "data", """{"a": [3]}""");
            u.EditCell(grid, 0, "node", "/1/3/");
            u.EditCell(grid, 0, "extra", "now set");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            (await ms.ScalarAsync("""
                SELECT CONCAT_WS(' ', uid, CAST(seen AS varchar(40)), CAST(doc AS nvarchar(max)), JSON_VALUE(data, '$.a[0]'), node.ToString(), extra)
                FROM dbo.typed WHERE id = 1
                """, db)).ShouldBe("11111111-2222-3333-4444-555555555555 2026-05-06 07:08:09.123 -03:00 <a><b>2</b></a> 3 /1/3/ now set");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0190", "DATA-0087", "GRID-0101")]
    public async Task A_table_without_a_key_is_edited_one_row_at_a_time()
    {
        var db = await ms.NewDatabaseAsync("nokey", "CREATE TABLE dbo.logbook (at date, line nvarchar(20)); INSERT dbo.logbook VALUES ('2026-01-01', N'same'), ('2026-01-01', N'same'), ('2026-01-02', N'other');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "logbook");
            editor.KeyText.ShouldBe(T("Table.NoKey"), "the toolbar says rows are found by all their values");
            var grid = h.Grid();
            u.EditCell(grid, 0, "line", "changed");
            u.ClickCell(grid, 2, "line");
            u.Press(PhysicalKey.Delete);
            var preview = u.Find<Expander>(T("Table.Preview"));
            u.Click(preview.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            editor.PreviewText.ShouldNotBeNull().ShouldContain("UPDATE TOP (1) dbo.logbook SET");
            editor.PreviewText.ShouldContain("DELETE TOP (1) FROM dbo.logbook WHERE");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            (await ms.ScalarAsync("SELECT CONCAT(SUM(IIF(line = N'same', 1, 0)), '/', COUNT(*)) FROM dbo.logbook", db)).ShouldBe("1/2", "only one of the two equal rows changed");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0025", "GRID-0054", "GRID-0129")]
    public async Task Related_rows_open_through_the_foreign_keys()
    {
        var db = await ms.NewDatabaseAsync("fk", """
            CREATE TABLE dbo.owners (id int PRIMARY KEY, name nvarchar(20));
            CREATE TABLE dbo.pets (id int PRIMARY KEY, name nvarchar(20), owner_id int CONSTRAINT fk_pets_owner REFERENCES dbo.owners (id));
            INSERT dbo.owners VALUES (1, N'ada'), (2, N'alan');
            INSERT dbo.pets VALUES (1, N'rex', 1), (2, N'tom', 1), (3, N'kit', 2);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var pets = await u.OpenTable(h, "dbo", "pets");
            u.ClickCell(h.Grid(), 0, "owner_id");
            u.Toggle(T("Table.References"));
            var parent = pets.References.ShouldHaveSingleItem();
            parent.IsParent.ShouldBeTrue();
            u.Button(parent.Label);
            var owners = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
            owners.Table.Name.ShouldBe("owners");
            await owners.Loaded();
            owners.Where.ShouldBe("id = 1");
            owners.Rows.ShouldHaveSingleItem();
            u.ClickCell(h.Grid(), 0, "name");
            u.Toggle(T("Table.References"));
            var children = owners.References.ShouldHaveSingleItem();
            children.IsParent.ShouldBeFalse();
            u.Button(children.Label);
            await Until(() => pets.Where == "owner_id = 1" && !pets.IsBusy && pets.Rows.Count == 2, "the children in the open pets tab");

            // The record form opens the row a foreign key refers to.
            u.ClickCell(h.Grid(), 0, "name");
            u.Toggle(T("Table.Record"));
            var expand = string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Table.RecordExpand"), "owner_id");
            u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(expand));
            var field = pets.Value.Fields.Single(f => f.Name == "owner_id");
            await Until(() => field.Referenced.Count == 2, "the referenced row");
            field.Referenced.Select(f => $"{f.Name}={f.Text}").ShouldBe(["id=1", "name=ada"]);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
