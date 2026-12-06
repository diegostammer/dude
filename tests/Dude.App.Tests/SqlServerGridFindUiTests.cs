using System.IO.Compression;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The data grid of a SQL Server table as a user searches it: the find bar's case, whole-word, regular-expression and
/// selection options, rows filtered to the matches, earlier searches, and replacing values before Submit; then the rows
/// saved to Excel with a number format and a warning where a value is longer than an Excel cell holds.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerGridFindUiTests(SqlServerUi ms)
{
    private const string Words = """
        CREATE TABLE dbo.words (id int PRIMARY KEY, name nvarchar(40) NOT NULL, note nvarchar(40), qty decimal(10, 2));
        INSERT INTO dbo.words VALUES (1, N'apple pie', N'red', 1234.5), (2, N'Apple tart', N'green', 2), (3, N'pineapple', N'yellow', 3), (4, N'banana', N'brown', 4);
        CREATE TABLE dbo.big (id int PRIMARY KEY, body nvarchar(max));
        INSERT INTO dbo.big VALUES (1, REPLICATE(CAST(N'x' AS nvarchar(max)), 33000));
        """;

    private static async Task Shown(TableEditorViewModel editor, int rows) => await Until(() => editor.Rows.Count == rows, $"{rows} rows shown");

    [AvaloniaFact]
    [Feature("GRID-0001", "GRID-0004")]
    public async Task The_find_bar_filters_and_replaces_values_and_excel_files_take_a_number_format()
    {
        var db = await ms.NewDatabaseAsync("find", Words);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "words");
            u.Button(T("Table.Find"));
            editor.IsFindOpen.ShouldBeTrue();

            // Only rows with a match: plain text, then case, whole words and a regular expression.
            u.TypeInto(T("Table.FindText"), "apple");
            u.Toggle(T("Table.FindFilterRows"));
            await Shown(editor, 3);
            u.Toggle(T("Files.MatchCase"));
            u.TypeInto(T("Table.FindText"), "Apple");
            await Shown(editor, 1);
            u.Toggle(T("Files.MatchCase"));
            u.TypeInto(T("Table.FindText"), "apple");
            u.Toggle(T("Table.FindWholeWord"));
            await Shown(editor, 2);
            u.Toggle(T("Table.FindWholeWord"));
            u.Toggle(T("Files.Regex"));
            u.TypeInto(T("Table.FindText"), "^pine");
            await Shown(editor, 1);
            u.Button(T("Table.AddRow"));
            u.TypeInto(T("Table.FindText"), "^pin");
            await Shown(editor, 2); // a row being added stays in sight
            u.Button(T("Table.RevertAll"));
            u.TypeInto(T("Table.FindText"), "^pine");
            await Shown(editor, 1);
            u.TypeInto(T("Table.QuickFilter"), "banana");
            await Shown(editor, 0); // the quick filter and the find's filter both apply
            u.TypeInto(T("Table.QuickFilter"), string.Empty);
            await Shown(editor, 1);
            h.Screenshot("mssql-grid-find");
            u.Button(T("Table.FindNext"));
            editor.FindStatus.ShouldBeNull();
            u.TypeInto(T("Table.FindText"), "(");
            u.Button(T("Table.FindNext"));
            editor.FindStatus.ShouldBe(T("Table.BadPattern"));
            u.Toggle(T("Files.Regex"));
            u.Toggle(T("Table.FindFilterRows"));
            await Shown(editor, 4);

            // Earlier searches come back from the list.
            editor.FindHistory.ShouldContain("^pine");
            u.Pick(T("Table.FindHistory"), "^pine");
            editor.FindText.ShouldBe("^pine");

            // Replace in the current cell, then everywhere in the selected cells.
            u.TypeInto(T("Table.FindText"), "apple");
            u.TypeInto(T("Files.ReplaceWith"), "plum");
            var grid = h.Grid();
            u.ClickCell(grid, 0, "name");
            u.Button(T("Files.Replace"));
            editor.Rows[0][1].ShouldBe("plum pie");
            u.ClickCell(grid, 1, "name");
            u.ClickCell(grid, 2, "name", RawInputModifiers.Shift);
            u.Toggle(T("Table.FindInSelection"));
            u.Button(T("Table.FindNext"));
            editor.FindStatus.ShouldBeNull("a match inside the selection");
            u.Button(T("Files.ReplaceAll"));
            editor.FindStatus.ShouldBe(string.Format(T("Table.Replaced"), 2));
            u.Toggle(T("Table.FindInSelection"));
            u.Button(T("Table.Submit"));
            await Until(() => editor.Buffer?.HasChanges == false, "the submit");
            (await ms.ScalarAsync("SELECT STRING_AGG(name, N',') WITHIN GROUP (ORDER BY id) FROM dbo.words", db)).ShouldBe("plum pie,plum tart,pineplum,banana");

            // A broken pattern or nothing to find replaces nothing.
            u.Toggle(T("Files.Regex"));
            u.TypeInto(T("Table.FindText"), "(");
            u.Button(T("Files.ReplaceAll"));
            editor.FindStatus.ShouldBe(T("Table.BadPattern"));
            u.Button(T("Files.Replace"));
            editor.FindStatus.ShouldBe(T("Table.BadPattern"));
            u.Toggle(T("Files.Regex"));
            u.TypeInto(T("Table.FindText"), string.Empty);
            u.Button(T("Files.ReplaceAll"));
            u.Button(T("Files.Replace"));
            editor.HasChanges.ShouldBeFalse();

            // Excel: numbers in the chosen format.
            u.ChooseFromCellMenu(grid, 0, "name", T("Table.Export"));
            var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
            var folder = Directory.CreateDirectory(Path.Combine(h.Root, "xlsx")).FullName;
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "words.xlsx"));
            u.Button(T("Prompt.Browse"));
            u.Check(T("Export.Selection"), false);
            u.Pick(T("Export.Format"), "Excel (XLSX)");
            u.TypeInto(u.Find<Avalonia.Controls.TextBox>(T("Export.NumberFormat")), "#,##0.00");
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the export");
            export.StatusIsError.ShouldBeFalse(export.Status);
            var styles = Part(export.FilePath, "xl/styles.xml");
            styles.Contains("formatCode=\"#,##0.00\"", StringComparison.Ordinal).ShouldBeTrue(styles);
            Part(export.FilePath, "xl/worksheets/sheet1.xml").ShouldContain("s=\"3\"");

            // A value longer than a cell holds is cut, and the result says so.
            var big = await u.OpenTable(h, "dbo", "big");
            u.ChooseFromCellMenu(h.Grid(), 0, "id", T("Table.Export"));
            export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "big.xlsx"));
            u.Button(T("Prompt.Browse"));
            u.Pick(T("Export.Format"), "Excel (XLSX)");
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the export");
            export.Status.ShouldNotBeNull().ShouldContain(T("Export.ExcelLimit.CellText"));
            Part(export.FilePath, "xl/worksheets/sheet1.xml").ShouldContain(new string('x', 32767) + "<");
            big.Rows.Count.ShouldBe(1);

            // A read-only data source's values are not replaced.
            h.ViewModel.Factory.CloseAllTabs();
            h.Services.DataSources.Save(h.Services.DataSources.FindByName("Shop")! with { ReadOnly = true });
            var locked = await u.OpenTable(h, "dbo", "words");
            locked.CanEdit.ShouldBeFalse();
            u.Button(T("Table.Find"));
            u.TypeInto(T("Table.FindText"), "plum");
            Should.Throw<InvalidOperationException>(() => u.Find<Avalonia.Controls.TextBox>(T("Files.ReplaceWith")), "no replacing offered");
            u.ClickCell(h.Grid(), 0, "name");
            locked.ReplaceCommand.Execute(null); // the commands refuse too
            locked.Status.ShouldBe(T("Table.ReadOnlySource"));
            locked.ReplaceAllCommand.Execute(null);
            locked.HasChanges.ShouldBeFalse();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    private static string Part(string file, string name)
    {
        using var zip = ZipFile.OpenRead(file);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}
