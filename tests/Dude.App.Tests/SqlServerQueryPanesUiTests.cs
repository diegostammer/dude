using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server data editor's SQL and criteria panes as a user filters the rows being edited: a condition and a sort
/// per column, the SELECT edited and applied, a statement the grid cannot edit refused; the edited rows still save.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerQueryPanesUiTests(SqlServerUi ms)
{
    private const string Words = """
        CREATE TABLE dbo.words (id int PRIMARY KEY, name nvarchar(40) NOT NULL, qty int);
        INSERT INTO dbo.words VALUES (1, N'apple pie', 10), (2, N'Apple tart', 30), (3, N'pineapple', 20), (4, N'banana', 40);
        """;

    private static string Names(TableEditorViewModel editor) => string.Join(",", editor.Rows.Select(r => r.Row.Values[1]));

    [AvaloniaFact]
    [Feature("DATA-0080")]
    public async Task The_rows_being_edited_are_chosen_with_sql_and_criteria()
    {
        var db = await ms.NewDatabaseAsync("panes", Words);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "words");
            u.Toggle(T("Table.QueryPanes"));
            editor.QueryText.ShouldBe("SELECT * FROM dbo.words");
            editor.Criteria.Select(c => c.Column).ShouldBe(["id", "name", "qty"]);

            // Criteria: a condition on a column and a sort; a sort chosen and dropped again.
            u.TypeInto(string.Format(T("Table.CriteriaFilterOf"), "name"), "LIKE '%apple%'");
            u.Pick(string.Format(T("Table.CriteriaSortOf"), "id"), T("Enum.CriterionSort.Ascending"));
            u.Pick(string.Format(T("Table.CriteriaSortOf"), "qty"), T("Enum.CriterionSort.Descending"));
            u.Pick(string.Format(T("Table.CriteriaSortOf"), "id"), T("Enum.CriterionSort.None"));
            editor.Criteria[2].SortOrder.ShouldBe(2);
            u.Button(T("Table.ApplyCriteria"));
            await Until(() => Names(editor) == "Apple tart,pineapple,apple pie", "the rows of the criteria");
            editor.Where.ShouldBe("(name LIKE '%apple%')");
            editor.OrderBy.ShouldBe("qty DESC");
            editor.QueryText.ShouldBe("SELECT * FROM dbo.words WHERE (name LIKE '%apple%') ORDER BY qty DESC");
            h.Screenshot("mssql-query-panes");

            // The SQL edited and applied.
            u.TypeInto(T("Table.QuerySql"), "SELECT * FROM dbo.words WHERE id >= 3 ORDER BY id DESC");
            u.Button(T("Table.ApplyQuery"));
            await Until(() => Names(editor) == "banana,pineapple", "the rows of the SQL");
            editor.Where.ShouldBe("id >= 3");
            editor.QueryError.ShouldBeNull();

            // A statement the grid cannot edit is refused; the rows stay.
            u.TypeInto(T("Table.QuerySql"), "SELECT id FROM dbo.words");
            u.Button(T("Table.ApplyQuery"));
            editor.QueryError.ShouldBe(T("Table.QueryNotEditable"));
            Names(editor).ShouldBe("banana,pineapple");

            // Hidden and shown again: the SQL of the rows now.
            u.Toggle(T("Table.QueryPanes"));
            u.Toggle(T("Table.QueryPanes"));
            editor.QueryText.ShouldBe("SELECT * FROM dbo.words WHERE id >= 3 ORDER BY id DESC");
            editor.QueryError.ShouldBeNull();

            // With the panes closed, the rows they chose are edited as usual.
            u.Toggle(T("Table.QueryPanes"));
            u.EditCell(h.Grid(), 0, "name", "banana split");
            await Until(() => editor.Buffer?.HasChanges == true, "the edit");
            u.Button(T("Table.Submit"));
            await Until(() => editor.Buffer?.HasChanges == false, "the submit");
            (await ms.ScalarAsync("SELECT name FROM dbo.words WHERE id = 4", db)).ShouldBe("banana split");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
