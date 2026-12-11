using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.Tools.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Vector columns of SQL Server 2025 in the data editor: shown as arrays of numbers, edited, added in new rows and
/// saved; a vector of the wrong size is refused by the server and the edit stays to be put right.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerVectorUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("DATA-0081")]
    public async Task Vector_cells_are_shown_edited_and_saved()
    {
        if (ms.Major < 17)
        {
            return; // the vector type came with SQL Server 2025
        }

        var db = await ms.NewDatabaseAsync("vec", "CREATE TABLE dbo.items (id int PRIMARY KEY, name nvarchar(20), embedding vector(3)); INSERT INTO dbo.items VALUES (1, N'a', '[1, 2.5, -3]'), (2, N'b', NULL);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "items");
            editor.Rows[0][2].ShouldBe("[1,2.5,-3]");
            editor.Rows[0].Display[2].ShouldBe("[1,2.5,-3]");
            editor.Columns[2].TypeName.ShouldBe("vector");
            h.Screenshot("mssql-vector");

            // An edited vector and a new row with one.
            var grid = h.Grid();
            u.EditCell(grid, 0, "embedding", "[0.5, 0, 7]");
            u.EditCell(grid, 1, "embedding", "[4,5,6]");
            u.ClickCell(grid, 1, "name");
            u.Button(T("Table.AddRow"));
            var added = editor.Rows.ToList().FindIndex(r => r.State == RowState.Inserted);
            u.EditCell(grid, added, "embedding", "[-1,-2,-3]");
            u.ClickCell(grid, added, "id");
            u.Press(PhysicalKey.F2);
            u.TypeInto(u.Find<NumericUpDown>("id").GetVisualDescendants().OfType<TextBox>().First(), "3");
            u.Press(PhysicalKey.Enter);
            u.Button(T("Table.Submit"));
            await Until(() => editor.Buffer?.HasChanges == false || editor.StatusIsError, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            (await ms.ScalarAsync("SELECT STRING_AGG(CAST(VECTOR_NORM(embedding, 'norm1') AS nvarchar(20)), N',') WITHIN GROUP (ORDER BY id) FROM dbo.items", db)).ShouldBe("7.5,15,6");

            // Three numbers or nothing: a vector of two is refused, and the edit stays.
            u.EditCell(grid, 0, "embedding", "[1,2]");
            u.Button(T("Table.Submit"));
            await Until(() => editor.StatusIsError, "the refusal");
            editor.Buffer!.HasChanges.ShouldBeTrue();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
