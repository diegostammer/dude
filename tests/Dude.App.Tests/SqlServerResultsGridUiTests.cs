using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server rows in the grid as a user works them: sorted and filtered from the headers, copied with or without the
/// column names, summed when selected (shift-click, or a double-clicked row), the data type on the header, JSON and XML
/// kept in text columns shown formatted (or JSON left as text), long text in full, numbers with a thousands separator,
/// cell borders in a colour of one's own, and rows saved to files in every format and encoding.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerResultsGridUiTests(SqlServerUi ms)
{
    private const string Items = """
        CREATE TABLE dbo.items (id int PRIMARY KEY, name nvarchar(40) NOT NULL, price decimal(12, 2) NOT NULL, qty int NOT NULL,
          doc nvarchar(max) NULL, x varchar(200) NULL, big nvarchar(max) NULL);
        INSERT INTO dbo.items VALUES
          (1, N'alpha', 1234567.50, 3, N'{"a":1,"b":[1,2]}', '<a><b>1</b></a>', REPLICATE(CAST(N'z' AS nvarchar(max)), 70000)),
          (2, N'beta', 20.00, 5, NULL, NULL, N'short'),
          (3, N'gamma', 30.25, 7, N'[1, 2]', '<c/>', NULL);
        """;

    private static string Folder() => Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", "mssql-grid-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    [AvaloniaFact]
    [Feature("GRID-0002", "GRID-0005", "GRID-0006", "GRID-0015", "GRID-0016", "GRID-0226")]
    public async Task Rows_sort_filter_copy_and_sum_from_the_grid()
    {
        var db = await ms.NewDatabaseAsync("grid", Items);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);

            // Double-click set to select the whole row.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.Pick(T("Settings.GridDoubleClick"), T("Enum.GridDoubleClick.SelectRow"));
            h.Services.Settings.Current.DataEditor.DoubleClick.ShouldBe(Core.Settings.GridDoubleClick.SelectRow);

            var editor = await u.OpenTable(h, "dbo", "items");
            var grid = h.Grid();

            // The header tells the column's type; a click sorts by it on the server.
            u.Hover(grid.Header("price"), new Avalonia.Point(4, 4));
            ToolTip.GetTip(grid.Header("price")).ShouldBe("price: " + editor.TypeLineOf("price"));
            editor.TypeLineOf("price").ShouldContain("decimal");
            u.ClickHeader(grid, "price");
            await editor.Loaded();
            u.ClickHeader(grid, "price");
            await editor.Loaded();
            editor.Rows[0][1].ShouldBe("alpha");
            grid.Header("price").Content.ShouldBe("price ↓");

            // A value filter from a cell's menu, then cleared.
            u.ChooseFromCellMenu(grid, 0, "qty", T("Table.FilterLocal"));
            await u.AnswerPrompt(h, ">4");
            editor.Rows.Count.ShouldBe(2);
            u.Button(T("Table.ClearLocalFilters"));
            editor.Rows.Count.ShouldBe(3);

            // Copied without the names (Ctrl+C) and with them (the menu).
            u.ClickCell(grid, 0, "name");
            u.Press(PhysicalKey.C, RawInputModifiers.Control);
            await Until(() => h.ClipboardText().Result?.StartsWith("1\talpha", StringComparison.Ordinal) == true, "the copied row");
            u.ChooseFromCellMenu(grid, 0, "name", T("Table.CopyMore"), T("Table.CopyWithNames"));
            await Until(() => h.ClipboardText().Result?.StartsWith("id\tname\tprice", StringComparison.Ordinal) == true
                && h.ClipboardText().Result!.Contains("alpha", StringComparison.Ordinal), "the names and the row");

            // Shift-click extends the selection: count, sum, average, minimum and maximum.
            u.ClickCell(grid, 0, "qty");
            u.ClickCell(grid, 2, "qty", RawInputModifiers.Shift);
            await Until(() => editor.SelectionSummary is not null, "the statistics");
            editor.SelectionSummary.ShouldStartWith("3 cells · sum 15");
            h.Screenshot("mssql-grid-statistics");

            // A double-clicked row selects all its cells.
            u.ClickCell(grid, 1, "name");
            u.DoubleClick(grid.Cell(1, "name"));
            await Until(() => editor.SelectedCells.Count == editor.VisibleColumns.Count, "the whole row");
            editor.SelectedCells.Select(c => c.Row).Distinct().ShouldHaveSingleItem();
            editor.SelectionSummary.ShouldNotBeNull().ShouldStartWith($"{editor.VisibleColumns.Count} cells");
            u.ClickCell(grid, 2, "name");
            await Until(() => editor.SelectedCells.Count == 1, "one cell again");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0007", "GRID-0013", "GRID-0017", "GRID-0018", "GRID-0227", "GRID-0228")]
    public async Task Values_show_as_json_xml_or_in_full_and_numbers_and_borders_follow_the_settings()
    {
        var db = await ms.NewDatabaseAsync("vals", Items);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);

            // A thousands separator, and red lines between the cells (a colour that is not one is not kept).
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.TypeInto(T("Settings.GridGroup"), "'");
            u.TypeInto(T("Settings.GridDecimal"), ",");
            u.TypeInto(T("Settings.GridNumberFormat"), "N2");
            u.TypeInto(u.Find<TextBox>(T("Settings.GridBorderColor")), "red");
            h.Services.Settings.Current.DataEditor.BorderColor.ShouldBeEmpty();
            u.TypeInto(u.Find<TextBox>(T("Settings.GridBorderColor")), "#d73a49");
            h.Services.Settings.Current.DataEditor.BorderColor.ShouldBe("#D73A49");

            var editor = await u.OpenTable(h, "dbo", "items");
            var grid = h.Grid();
            editor.Rows[0].Display[2].ShouldBe("1'234'567,50");
            grid.HorizontalGridLinesBrush.ShouldBeOfType<SolidColorBrush>().Color.ShouldBe(Color.Parse("#D73A49"));
            grid.VerticalGridLinesBrush.ShouldBeOfType<SolidColorBrush>().Color.ShouldBe(Color.Parse("#D73A49"));
            h.Screenshot("mssql-grid-look");

            // JSON kept in nvarchar: shown as JSON, indented, or as a tree.
            var panel = editor.Value;
            u.ClickCell(grid, 0, "doc");
            u.Toggle(T("Table.ValuePanel"));
            panel.View.ShouldBe(ValueView.Json);
            panel.Text.ShouldContain("\"a\": 1");
            u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Tree"));
            panel.Tree.ShouldHaveSingleItem();

            // XML kept in varchar: shown formatted.
            u.ClickCell(grid, 0, "x");
            panel.View.ShouldBe(ValueView.Xml);
            panel.Text.ShouldBe("<a>\n  <b>1</b>\n</a>".ReplaceLineEndings());

            // Text longer than 65,535 characters comes whole.
            u.ClickCell(grid, 0, "big");
            panel.Text.Length.ShouldBe(70000);
            panel.Header.ShouldContain("70000");

            // JSON detection off: JSON in a text column stays text.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.Check(T("Settings.GridDetectJson"), false);
            h.Services.Settings.Current.DataEditor.DetectJsonInText.ShouldBeFalse();
            h.ViewModel.Factory.Show(editor);
            u.ClickCell(h.Grid(), 2, "doc");
            u.ClickCell(h.Grid(), 0, "doc");
            await Until(() => panel.View == ValueView.Text, "the text view");
            panel.Text.ShouldBe("{\"a\":1,\"b\":[1,2]}");

            // The border colour cleared: the theme's lines again.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.TypeInto(u.Find<TextBox>(T("Settings.GridBorderColor")), string.Empty);
            h.Services.Settings.Current.DataEditor.BorderColor.ShouldBeEmpty();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0003", "GRID-0234")]
    public async Task Rows_are_saved_as_csv_text_json_xml_excel_or_markdown_in_the_chosen_encoding()
    {
        var db = await ms.NewDatabaseAsync("save", Items);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            ms.Add(h, database: db);
            var editor = await u.OpenTable(h, "dbo", "items");
            u.ChooseFromCellMenu(h.Grid(), 0, "name", T("Table.Export"));
            var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
            var folder = Folder();
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "items.csv"));
            u.Button(T("Prompt.Browse"));
            u.Check(T("Export.Selection"), false);
            foreach (var (format, start) in new[]
            {
                ("CSV", "id,name,price"), (T("Enum.ExportFormat.Text"), "id"), ("JSON", "["), ("XML", "<?xml"), ("Markdown", "| id"), ("Excel (XLSX)", "PK"),
            })
            {
                u.Pick(T("Export.Format"), format);
                u.Button(T("Export.Start"));
                await Until(() => !export.IsRunning, "the export");
                export.StatusIsError.ShouldBeFalse(export.Status);
                (await File.ReadAllTextAsync(export.FilePath)).TrimStart().ShouldStartWith(start, customMessage: format);
            }

            // Text in UTF-16 with its byte-order mark, then in a Latin-1.
            u.Pick(T("Export.Format"), "CSV");
            u.Pick(T("Export.Encoding"), "utf-16");
            u.Check(T("Export.Bom"));
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the export");
            var bytes = await File.ReadAllBytesAsync(export.FilePath);
            bytes[..2].ShouldBe(new byte[] { 0xFF, 0xFE });
            Encoding.Unicode.GetString(bytes[2..]).ShouldContain("gamma");
            u.Check(T("Export.Bom"), false);
            u.Pick(T("Export.Encoding"), "iso-8859-1");
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the export");
            (await File.ReadAllBytesAsync(export.FilePath))[..2].ShouldBe("id"u8.ToArray());
            editor.Rows.Count.ShouldBe(3);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0221", "GRID-0222", "GRID-0193")]
    public async Task Results_from_several_servers_come_apart_or_in_one_grid_with_their_server_and_login()
    {
        var first = await ms.NewDatabaseAsync("one", Items);
        var second = await ms.NewDatabaseAsync("two", Items + "\nDELETE FROM dbo.items WHERE id = 3;");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var alpha = ms.Add(h, "Alpha", first);
            ms.Add(h, "Beta", second);
            var console = h.ViewModel.OpenConsole(alpha, string.Empty);
            u.Write(h, console, "SELECT id, name FROM dbo.items ORDER BY id;");
            u.Click(h.In<ToggleButton>(console, T("Console.SeveralTargets")));
            u.Click(h.In<CheckBox>(console, "Alpha"));
            u.Click(h.In<CheckBox>(console, "Beta"));

            // Apart: a grid per server.
            u.Click(h.In<Button>(console, T("Console.RunOnTargets")));
            await Until(() => !console.IsRunning && console.Results.Count == 2, "a grid per server");
            console.Results.Select(r => r.Title).ShouldBe([Loc("Console.TargetResult", "Alpha", 1), Loc("Console.TargetResult", "Beta", 1)]);
            console.Results.Select(r => r.Rows.Count).ShouldBe([3, 2]);

            // In one grid, each row with the server it came from and the login it ran as.
            u.Click(h.In<CheckBox>(console, T("Console.MergeTargetResults")));
            u.Click(h.In<CheckBox>(console, T("Console.AddServerColumns")));
            u.Click(h.In<Button>(console, T("Console.RunOnTargets")));
            await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Rows.Count == 5, "one grid");
            var merged = console.Results.Single();
            merged.Title.ShouldBe(Loc("Console.MergedResult", 1));
            merged.Columns.Select(c => c.Name).ShouldBe([T("Console.ServerColumn"), T("Console.LoginColumn"), "id", "name"]);
            merged.Rows.Select(r => $"{r[0]}|{r[1]}|{r[3]}").ShouldBe(["Alpha|sa|alpha", "Alpha|sa|beta", "Alpha|sa|gamma", "Beta|sa|alpha", "Beta|sa|beta"]);
            h.Screenshot("mssql-merged-results");

            // Merged without the extra columns; a pinned grid stays.
            u.Click(h.In<CheckBox>(console, T("Console.AddServerColumns")));
            u.ResultTab(h, console, merged.Title);
            u.Click(h.In<ToggleButton>(console, T("Console.Pin")));
            merged.IsPinned.ShouldBeTrue();
            u.Click(h.In<Button>(console, T("Console.RunOnTargets")));
            await Until(() => !console.IsRunning && console.Results.Count == 2, "the plain merged grid");
            var pinned = h.ViewOf(console).GetVisualDescendants().OfType<TabItem>().First(t => t.Tag == merged);
            ToolTip.GetTip(pinned).ShouldBe(merged.Sql + "\n" + merged.Summary);
            console.Results[1].Columns.Select(c => c.Name).ShouldBe(["id", "name"]);
            console.Results[1].Rows.Count.ShouldBe(5);

            // A script that returns no rows leaves the pinned grid alone.
            u.Write(h, console, "SET NOCOUNT ON;");
            u.Click(h.In<Button>(console, T("Console.RunOnTargets")));
            await Until(() => !console.IsRunning && console.Results.Count == 1, "only the pinned grid");
            console.SelectedResult.ShouldBe(merged);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(first);
            await ms.DropDatabaseAsync(second);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0233", "GRID-0231")]
    public async Task Rows_can_be_discarded_after_a_run_or_opened_in_a_tab_of_their_own()
    {
        var db = await ms.NewDatabaseAsync("discard", Items);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = ms.Add(h, database: db);
            var console = h.ViewModel.OpenConsole(source, string.Empty);
            u.Write(h, console, "SELECT id, name FROM dbo.items");

            // Discarded: the rows are read, counted and dropped.
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Click(h.In<CheckBox>(console, T("Console.DiscardResults")));
            console.DiscardResults.ShouldBeTrue();
            u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
            await Until(() => !console.IsRunning && console.Output.Contains(Loc("Console.Discarded", 3L)), "the discarded rows");
            console.Results.ShouldBeEmpty();

            // Kept again, and opened in a tab of its own.
            u.Click(h.In<CheckBox>(console, T("Console.DiscardResults")));
            u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the grid");
            u.Click(h.In<Button>(console, T("Console.OpenInTab")));
            var tab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ResultDocumentViewModel>();
            tab.Result.Rows.Count.ShouldBe(3);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);
}
