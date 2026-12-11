using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Data pasted from the clipboard (cells copied from a spreadsheet, a Markdown table, JSON) or read from a Markdown file
/// and loaded into new SQL Server tables, after the user changed the inferred names, types, NULLs and primary key.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerImportPasteUiTests(SqlServerUi ms)
{
    private static async Task<ImportViewModel> OpenImport(User u, Harness h)
    {
        u.ChooseFromMenu(u.TreeRow("dbo"), T("Explorer.ImportData"));
        var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
        await Task.CompletedTask;
        return import;
    }

    private static async Task Import(User u, ImportViewModel import)
    {
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning && import.Status is not null && import.Status != T("Import.Running"), "the import");
        import.StatusIsError.ShouldBeFalse(import.Status + string.Join(" | ", import.Errors));
    }

    private async Task<string?> Column(string db, string table, string column, string what) =>
        await ms.ScalarAsync($"SELECT CONCAT(TYPE_NAME(c.user_type_id), '(', c.precision, ',', c.scale, ',', c.max_length, ') ', c.is_nullable, ' ', {what}) FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.{table}') AND c.name = N'{column}'", db) as string;

    [AvaloniaFact]
    [Feature("IOEX-0001", "IOEX-0002", "IOEX-0084")]
    public async Task Pasted_and_markdown_data_go_into_new_tables_with_the_columns_the_user_adjusted()
    {
        var db = await ms.NewDatabaseAsync("paste", "CREATE TABLE dbo.seed (id int)");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");

            // Cells copied from a spreadsheet: tab-separated; an empty cell makes the column allow NULLs.
            await h.SetClipboardText("sku\tname\tprice\nA-1\tApple\t1.5\nB-2\t\t2\n");
            var import = await OpenImport(u, h);
            u.Button(T("Import.Paste"));
            import.IsLoaded.ShouldBeTrue(import.Status);
            import.FileSummary.ShouldBe(string.Format(T("Import.FileSummary"), 2, 3));
            import.Mapping.Select(m => m.AllowNull).ShouldBe([false, true, false]);
            h.Screenshot("mssql-import-paste");

            // The user renames a column, changes a type, lets price take NULLs and makes sku the key.
            u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Import.Table")), "dbo.fruit");
            u.TypeInto(string.Format(T("Import.TargetColumn"), "name"), "title");
            u.TypeInto(string.Format(T("Import.TypeColumn"), "price"), "decimal(9,2)");
            u.Check(string.Format(T("Import.AllowNullColumn"), "price"));
            u.Check(string.Format(T("Import.KeyColumn"), "sku"));
            import.Mapping[0].TypeName.ShouldBe("nvarchar(450)");
            await Import(u, import);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.fruit WHERE title IS NULL", db)).ShouldBe(1);
            (await Column(db, "fruit", "price", "''")).ShouldBe("decimal(9,2,5) 1 ");
            (await Column(db, "fruit", "sku", "(SELECT COUNT(*) FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id WHERE i.is_primary_key = 1 AND ic.object_id = c.object_id AND ic.column_id = c.column_id)"))
                .ShouldBe("nvarchar(0,0,900) 0 1");

            // A Markdown table from the clipboard, escaped pipes kept.
            await h.SetClipboardText("| code | label |\n|------|:-----:|\n| 1 | a \\| b |\n| 2 |  |\n");
            import = await OpenImport(u, h);
            u.Button(T("Import.Paste"));
            import.Mapping.Select(m => m.Source).ShouldBe(["code", "label"]);
            u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Import.Table")), "dbo.marks");
            await Import(u, import);
            (await ms.ScalarAsync("SELECT label FROM dbo.marks WHERE code = 1", db)).ShouldBe("a | b");

            // JSON from the clipboard; a Markdown file read like any other.
            await h.SetClipboardText("[{\"n\": 1, \"s\": \"x\"}, {\"n\": 2}]");
            import = await OpenImport(u, h);
            u.Button(T("Import.Paste"));
            u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Import.Table")), "dbo.objs");
            await Import(u, import);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.objs WHERE s IS NULL", db)).ShouldBe(1);

            var file = Path.Combine(h.Root, "table.md");
            await File.WriteAllTextAsync(file, "| id | city |\n| --- | --- |\n| 7 | Lisbon |\n", TestContext.Current.CancellationToken);
            import = await OpenImport(u, h);
            dialogs.Files.Enqueue([file]);
            u.Button(T("Prompt.Browse"));
            import.Mapping.Select(m => m.Source).ShouldBe(["id", "city"]);
            u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Import.Table")), "dbo.cities");
            await Import(u, import);
            (await ms.ScalarAsync("SELECT city FROM dbo.cities WHERE id = 7", db)).ShouldBe("Lisbon");

            // Nothing to paste; text that is not JSON.
            await h.SetClipboardText(string.Empty);
            u.Button(T("Import.Paste"));
            import.Status.ShouldBe(T("Import.ClipboardEmpty"));
            await h.SetClipboardText("[not json");
            u.Button(T("Import.Paste"));
            import.StatusIsError.ShouldBeTrue();
            import.IsLoaded.ShouldBeFalse();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
