using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Finding things on SQL Server as a user does: objects by name, and values in the data by every match mode (LIKE with
/// escapes under a case-sensitive or case-insensitive collation, REGEXP_LIKE from SQL Server 2025), in number columns or
/// every column, a match opened as a filtered table.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerSearchUiTests(SqlServerUi ms)
{
    private static TextBlock Cell(Harness h, string grid, string text) =>
        h.Window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == grid && g.IsEffectivelyVisible)
            .GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text && t.IsEffectivelyVisible);

    private static async Task Find(User u, FindInDataViewModel find, string what)
    {
        u.Click(u.Find<Button>(T("Search.FindData")));
        await Until(() => !find.IsBusy, what);
        find.StatusIsError.ShouldBeFalse(find.Status);
    }

    [AvaloniaFact]
    [Feature("EXPL-0109")]
    public async Task Objects_are_found_by_name_in_the_sql_server_database()
    {
        var db = await ms.NewDatabaseAsync("fobj", "CREATE TABLE dbo.customer_orders (id int PRIMARY KEY, order_total decimal(8, 2));");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Click(u.Find<Button>(T("Search.Objects")));
            var search = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindObjectsViewModel>();
            u.TypeInto(T("Search.Text"), "order_total");
            u.Click(u.Find<Button>(T("Search.Find")));
            await Until(() => search.Results.Count > 0, "the results");
            search.Results.ShouldContain(r => r.Name == "order_total" && r.Kind == "Column" && r.Location.EndsWith("dbo.customer_orders", StringComparison.Ordinal));
            u.Pick(T("Search.Mode"), "Regex");
            u.TypeInto(T("Search.Text"), "^customer_.*s$");
            u.Press(PhysicalKey.Enter);
            search.Results.Select(r => r.Name).ShouldContain("customer_orders");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0069", "EXPL-0070", "EXPL-0071", "EXPL-0072", "EXPL-0170", "EXPL-0171")]
    public async Task Values_are_found_in_sql_server_data_by_every_match_mode()
    {
        var db = await ms.NewDatabaseAsync("fdata", """
            CREATE TABLE dbo.notes (id int PRIMARY KEY, body nvarchar(max), code varchar(10) COLLATE Latin1_General_100_BIN2, amount int, extra xml);
            INSERT dbo.notes VALUES (1, N'find the needle here', 'NEEDLE', 42, N'<tag>needle</tag>'), (2, N'nothing', 'hay', 7, NULL),
              (3, N'needle', 'x_1', 42, N'<n>1</n>'), (4, N'50% [off]', 'y1', 1, NULL);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("notes"), T("Search.FindData"));
            var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            find.Target.ShouldBe("dbo.notes");

            // Contains: case-insensitive whatever the column's collation, with TOP instead of LIMIT; xml is text.
            u.TypeInto(T("Search.Value"), "needle");
            u.Click(u.Find<Expander>(T("Search.Preview")));
            find.Preview.ShouldContain("SELECT TOP (100) 1 AS hit FROM dbo.notes WHERE CAST(body AS nvarchar(max)) COLLATE Latin1_General_100_CI_AS LIKE N'%needle%' ESCAPE '\\'");
            await Find(u, find, "the search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 2L), ("code", 1L), ("extra", 1L)]);
            h.Screenshot("mssql-search-data");
            u.Check(T("Search.CaseSensitive"));
            await Find(u, find, "the case-sensitive search");
            find.Results.Select(r => r.Column).ShouldBe(["body", "extra"]);
            u.Check(T("Search.CaseSensitive"), false);
            u.Pick(T("Search.Mode"), "Exact");
            await Find(u, find, "the exact search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 1L), ("code", 1L)]);
            u.Pick(T("Search.Mode"), "StartsWith");
            await Find(u, find, "the starts-with search");
            find.Results.Select(r => r.Column).ShouldBe(["body", "code"]);
            u.Pick(T("Search.Mode"), "EndsWith");
            await Find(u, find, "the ends-with search");
            find.Results.Select(r => r.Column).ShouldBe(["body", "code"]);

            // %, _ and [ are found as themselves; a pattern keeps them as wildcards.
            u.Pick(T("Search.Mode"), "Contains");
            u.TypeInto(T("Search.Value"), "% [");
            await Find(u, find, "the search for wildcard characters");
            find.Results.Select(r => r.Column).ShouldBe(["body"]);
            u.Pick(T("Search.Mode"), "Pattern");
            u.TypeInto(T("Search.Value"), "x[_]%");
            await Find(u, find, "the pattern search");
            find.Results.Select(r => r.Column).ShouldBe(["code"]);

            // REGEXP_LIKE (SQL Server 2025), case-insensitive and then case-sensitive.
            if (ms.Major >= 17)
            {
                u.Pick(T("Search.Mode"), "Regex");
                u.TypeInto(T("Search.Value"), "^nee+dle$");
                await Find(u, find, "the regular expression search");
                find.Results.Select(r => r.Column).ShouldBe(["body", "code"]);
                u.Check(T("Search.CaseSensitive"));
                await Find(u, find, "the case-sensitive regular expression search");
                find.Results.Select(r => r.Column).ShouldBe(["body"]);
                u.Check(T("Search.CaseSensitive"), false);
            }

            // Number columns, then every column (xml and numbers cast to text).
            u.Pick(T("Search.Mode"), "Contains");
            u.TypeInto(T("Search.Value"), "42");
            u.Pick(T("Search.Columns"), T("Search.NumberColumns"));
            find.Preview.ShouldContain("amount = 42");
            await Find(u, find, "the number search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("amount", 2L)]);
            u.Pick(T("Search.Columns"), T("Search.AllColumns"));
            u.TypeInto(T("Search.Value"), "<tag>");
            find.Preview.ShouldContain("CAST(amount AS nvarchar(max))");
            await Find(u, find, "the all-columns search");
            find.Results.Select(r => r.Column).ShouldBe(["extra"]);

            // Double-clicking a match opens the table filtered to it.
            u.DoubleClick(Cell(h, "MatchesGrid", "extra"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is TableEditorViewModel { IsBusy: false, Buffer: not null }, "the filtered table");
            var editor = (TableEditorViewModel)h.ViewModel.Factory.ActiveDocument!;
            editor.Where.ShouldBe("CAST(extra AS nvarchar(max)) COLLATE Latin1_General_100_CI_AS LIKE N'%<tag>%' ESCAPE '\\'");
            editor.Rows.Count.ShouldBe(1);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
