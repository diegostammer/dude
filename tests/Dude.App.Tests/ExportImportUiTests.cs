using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Npgsql;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Export to files and import from files, operated through the export tab, the import wizard and the explorer.</summary>
[Collection(PostgresUiCollection.Name)]
public class ExportImportUiTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    private static string Folder(string name)
    {
        var folder = Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static async Task<DataSource> Setup(Harness h, PostgresUi pg, string schema, string extra = "")
    {
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS {schema} CASCADE;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.parts (id serial PRIMARY KEY, name text NOT NULL, price numeric(8,2), note text);
            INSERT INTO {schema}.parts (name, price, note) SELECT 'part ' || i, i * 2, CASE WHEN i = 2 THEN 'a;b' END FROM generate_series(1, 120) i;
            {extra}
            """);
        return source;
    }

    private static async Task<object?> Scalar(Harness h, DataSource source, string sql)
    {
        var active = h.ViewModel.Factory.ActiveDocument;
        var console = h.ViewModel.OpenConsole(source, sql);
        await console.RunScriptAsync();
        var value = console.Results.Single().Rows.Single()[0];
        h.ViewModel.Factory.CloseDockable(console);
        h.ViewModel.Factory.Show(active!);
        Harness.Pump();
        return value;
    }

    private static TextBox Box(User u, string key) => u.Find<TextBox>(T(key));

    private static async Task Exported(ExportViewModel export)
    {
        await Until(() => !export.IsRunning, "the export");
        export.StatusIsError.ShouldBeFalse(export.Status);
    }

    [AvaloniaFact]
    [Feature("IOEX-0050", "IOEX-0090", "GRID-0153", "GRID-0156", "IOEX-0033", "IOEX-0087", "IOEX-0008")]
    public async Task Rows_are_exported_to_files_in_every_format_with_their_options()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var folder = Folder("export");
        await Setup(h, pg, "ed_export");
        var editor = await u.OpenTable(h, "ed_export", "parts");
        var grid = h.Grid();

        // Three selected rows, exported from the toolbar as CSV to a file chosen with Browse.
        u.ClickCell(grid, 0, "name");
        u.ClickCell(grid, 2, "name", RawInputModifiers.Shift);
        u.Button(T("Table.Export"));
        var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        export.SelectionOnly.ShouldBeTrue();
        h.Screenshot("80-export");
        var csv = Path.Combine(folder, "parts.csv");
        dialogs.SaveAs.Enqueue(csv);
        u.Button(T("Prompt.Browse"));
        export.FilePath.ShouldBe(csv);
        u.Button(T("Export.Start"));
        await Exported(export);
        (await File.ReadAllTextAsync(csv)).ShouldBe("id,name,price,note\n1,part 1,2.00,\n2,part 2,4.00,a;b\n3,part 3,6.00,\n");

        // Delimited with every option: delimiter, quotes, NULL text, no header, CRLF, UTF-16 with a BOM, dates.
        u.Check(T("Export.Selection"), false);
        u.Pick(T("Export.Format"), T("Enum.ExportFormat.Dsv"));
        export.FilePath.ShouldEndWith(".txt");
        u.TypeInto(Box(u, "Export.Delimiter"), ";");
        u.Pick(T("Export.Quoting"), T("Enum.QuoteMode.Always"));
        u.TypeInto(Box(u, "Export.NullText"), "NULL");
        u.Check(T("Export.Header"), false);
        u.Pick(T("Export.LineEnding"), "CRLF");
        u.Pick(T("Export.Encoding"), "utf-16");
        u.Check(T("Export.Bom"));
        u.TypeInto(Box(u, "Export.DateFormat"), "yyyy");
        u.Pick(T("Export.Binary"), "Base64");
        u.Button(T("Export.Start"));
        await Exported(export);
        var dsv = await File.ReadAllBytesAsync(export.FilePath);
        dsv[..2].ShouldBe(new byte[] { 0xFF, 0xFE });
        var text = Encoding.Unicode.GetString(dsv[2..]);
        text.ShouldStartWith("\"1\";\"part 1\";\"2.00\";NULL\r\n\"2\";\"part 2\";\"4.00\";\"a;b\"\r\n");
        text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length.ShouldBe(120);

        // JSON, compact; SQL INSERTs in batches; aligned text; Excel; HTML, XML, Markdown, JSON Lines, TSV.
        u.Pick(T("Export.Encoding"), "utf-8");
        u.Check(T("Export.Bom"), false);
        u.Pick(T("Export.LineEnding"), "LF");
        u.Pick(T("Export.Format"), "JSON");
        u.Check(T("Export.Pretty"), false);
        u.Button(T("Export.Start"));
        await Exported(export);
        (await File.ReadAllTextAsync(export.FilePath)).ShouldStartWith("[{\"id\":1,\"name\":\"part 1\",\"price\":2.00,\"note\":null}");
        u.Pick(T("Export.Format"), "SQL INSERT");
        u.TypeInto(Box(u, "Export.TableName"), "copy_of_parts");
        u.TypeInto(Box(u, "Export.RowsPerInsert"), "0");
        u.Button(T("Export.Start"));
        export.Status.ShouldBe(T("Export.BadRowsPerInsert"));
        u.TypeInto(Box(u, "Export.RowsPerInsert"), "50");
        u.Button(T("Export.Start"));
        await Exported(export);
        var sql = await File.ReadAllTextAsync(export.FilePath);
        sql.Split("INSERT INTO copy_of_parts", StringSplitOptions.None).Length.ShouldBe(4);
        foreach (var (format, start) in new[] { ("Excel (XLSX)", "PK"), ("HTML", "<!DOCTYPE html>"), ("XML", "<?xml"), ("Markdown", "| id"), ("JSON Lines", "{\"id\":1"), ("TSV", "\"1\"\t\"part 1\""), (T("Enum.ExportFormat.Text"), "  1 | part 1") })
        {
            u.Pick(T("Export.Format"), format);
            u.Button(T("Export.Start"));
            await Exported(export);
            (await File.ReadAllTextAsync(export.FilePath)).ShouldStartWith(start);
        }

        // A file in a folder that does not exist; a custom delimiter left empty.
        u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "missing", "x.csv"));
        u.Button(T("Export.Start"));
        export.Status.ShouldBe(T("Export.BadFile"));
        u.Pick(T("Export.Format"), T("Enum.ExportFormat.Dsv"));
        u.TypeInto(Box(u, "Export.Delimiter"), string.Empty);
        u.Button(T("Export.Start"));
        export.Status.ShouldBe(T("Export.NoDelimiter"));

        // Saved settings come back in the next export (opened from the command palette).
        u.Pick(T("Export.Format"), "TSV");
        u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "saved.tsv"));
        u.Check(T("Export.SaveSettings"));
        u.Button(T("Export.Start"));
        await Exported(export);
        h.ViewModel.Factory.Show(editor);
        u.ChooseFromCellMenu(h.Grid(), 0, "name", T("Table.Export"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>().Format.ShouldBe(ExportFormat.Tsv);
        h.ViewModel.Factory.Show(editor);
        u.RunFromPalette(T("Table.Export"));
        var next = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        next.ShouldNotBe(export);
        next.Format.ShouldBe(ExportFormat.Tsv);
        next.HasSelection.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("IOEX-0090", "IOEX-0050")]
    public async Task The_explorer_exports_whole_tables_and_a_running_export_can_be_cancelled()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder("export-big");
        await Setup(h, pg, "ed_export_big", "CREATE TABLE ed_export_big.big AS SELECT i AS id, repeat('x', 200) AS filler FROM generate_series(1, 400000) i;");
        await u.ExpandSource(h, "Shop");
        u.Open("ed_export_big");
        u.Open(T("Explorer.Tables"));
        u.ChooseFromMenu(u.TreeRow("parts"), T("Explorer.ExportData"));
        var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "parts.csv"));
        u.Pick(T("Export.Format"), "CSV");
        u.Check(T("Export.Header"));
        u.Button(T("Export.Start"));
        await Exported(export);
        (await File.ReadAllLinesAsync(export.FilePath)).Length.ShouldBe(121);
        h.Services.Tasks.Tasks.ShouldContain(t => t.Title == string.Format(T("Export.Task"), "ed_export_big.parts"));

        u.ChooseFromMenu(u.TreeRow("big"), T("Explorer.ExportData"));
        export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "big.json"));
        u.Pick(T("Export.Format"), "JSON");
        u.Button(T("Export.Start"));
        export.IsRunning.ShouldBeTrue();
        h.Screenshot("81-export-running");
        u.Button(T("Common.Cancel"));
        await Until(() => !export.IsRunning, "the cancelled export");
        export.Status.ShouldBe(T("Export.Cancelled"));
        File.Exists(export.FilePath).ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("IOEX-0026", "IOEX-0029", "IOEX-0047", "IOEX-0055", "IOEX-0060", "IOEX-0072")]
    public async Task Files_are_imported_into_new_and_existing_tables_with_mapping_modes_and_errors()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var folder = Folder("import");
        var source = await Setup(h, pg, "ed_import", """
            CREATE TABLE ed_import.stock (sku text PRIMARY KEY, name text, price numeric);
            INSERT INTO ed_import.stock VALUES ('A', 'Old apple', 0);
            """);
        var fruit = Path.Combine(folder, "fruit.csv");
        await File.WriteAllTextAsync(fruit, "sku,name,price\nA,Apple,1.5\nB,Banana,2\n");
        await u.ExpandSource(h, "Shop");
        u.Open("ed_import");

        // A new table from a CSV file: the schema's menu, the file read and previewed, the types inferred.
        u.ChooseFromMenu(u.TreeRow("ed_import"), T("Explorer.ImportData"));
        var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
        import.CreateTable.ShouldBeTrue();
        import.TableName.ShouldBe("ed_import.");
        u.Button(T("Import.Start"));
        import.Status.ShouldBe(T("Import.NoFile"));
        u.TypeInto(Box(u, "Import.File"), fruit);
        u.Button(T("Import.Read"));
        import.Mapping.Select(m => (m.Source, m.TypeName)).ShouldBe([("sku", "text"), ("name", "text"), ("price", "numeric")]);
        import.FileSummary.ShouldBe(string.Format(T("Import.FileSummary"), 2, 3));
        u.Button(T("Import.Start"));
        import.Status.ShouldBe(T("Import.NoTable"));
        var preview = u.Find<DataGrid>(T("Import.Preview"));
        u.Click(preview.GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible));
        preview.SelectedIndex.ShouldBe(0);
        u.Check(T("Import.CreateTable"), false);
        u.Check(T("Import.CreateTable"));
        u.TypeInto(Box(u, "Import.Table"), "ed_import.fruit");
        u.TypeInto(u.Find<TextBox>(string.Format(T("Import.TypeColumn"), "price")), "numeric(6,2)");
        h.Screenshot("82-import");
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the import");
        import.StatusIsError.ShouldBeFalse(import.Status);
        (await Scalar(h, source, "SELECT sum(price)::text FROM ed_import.fruit")).ShouldBe("3.50");

        // Into an existing table (its own menu, the file from Browse): update rows with the same key, one column left out.
        u.Open(T("Explorer.Tables"));
        u.ChooseFromMenu(u.TreeRow("stock"), T("Explorer.ImportData"));
        import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
        import.TableName.ShouldBe("ed_import.stock");
        import.CreateTable.ShouldBeFalse();
        dialogs.Files.Enqueue([fruit]);
        u.Button(T("Prompt.Browse"));
        await Until(() => import.IsLoaded, "the file from Browse");
        u.Pick(T("Import.Mode"), T("Enum.ImportMode.Upsert"));
        u.Button(T("Import.Start"));
        import.Status.ShouldBe(T("Import.NoKey"));
        u.TypeInto(Box(u, "Import.Keys"), "sku");
        u.Check(string.Format(T("Import.IncludeColumn"), "name"), false);
        u.Check(T("Import.DisableTriggers"));
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the upsert");
        import.StatusIsError.ShouldBeFalse(import.Status);
        (await Scalar(h, source, "SELECT string_agg(sku || ':' || coalesce(name, '-') || ':' || price, ',' ORDER BY sku) FROM ed_import.stock")).ShouldBe("A:Old apple:1.5,B:-:2");

        // Rows that fail: recorded one by one, or the whole import stops.
        var bad = Path.Combine(folder, "bad.txt");
        await File.WriteAllTextAsync(bad, "C;Cherry;cheap\nD;Date;4\n");
        u.TypeInto(Box(u, "Import.File"), bad);
        u.TypeInto(Box(u, "Import.Delimiter"), ";");
        u.Check(T("Import.Header"), false);
        u.Button(T("Import.Read"));
        import.Mapping.Select(m => m.Source).ShouldBe(["column1", "column2", "column3"]);
        u.TypeInto(u.Find<TextBox>(string.Format(T("Import.TargetColumn"), "column1")), "sku");
        u.TypeInto(u.Find<TextBox>(string.Format(T("Import.TargetColumn"), "column2")), "name");
        u.TypeInto(u.Find<TextBox>(string.Format(T("Import.TargetColumn"), "column3")), "price");
        u.Check(string.Format(T("Import.IncludeColumn"), "column2"));
        u.Pick(T("Import.Mode"), T("Enum.ImportMode.SkipDuplicates"));
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the stopped import");
        import.Status.ShouldStartWith(T("Import.Stopped")[..10]);
        import.Errors.ShouldHaveSingleItem().ShouldStartWith(string.Format(T("Import.RowError"), 1, string.Empty));
        u.Check(T("Import.StopOnError"), false);
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the import with an error");
        import.Errors.Count.ShouldBe(1);
        (await Scalar(h, source, "SELECT count(*) FROM ed_import.stock")).ShouldBe(3L);
        h.Screenshot("83-import-errors");

        // Excel sheets and JSON files.
        var xlsx = Path.Combine(folder, "sheet.xlsx");
        await using (var stream = File.Create(xlsx))
        {
            ColumnInfo[] columns = [new() { Ordinal = 0, Name = "sku", TypeName = "text" }, new() { Ordinal = 1, Name = "price", TypeName = "numeric" }];
            await RowExporter.WriteAsync(stream, columns, new[] { new object?[] { "E", 5m }, ["F", 6m] }.ToAsyncEnumerable(), new ExportOptions { Format = ExportFormat.Xlsx }, cancellationToken: TestContext.Current.CancellationToken);
        }

        u.TypeInto(Box(u, "Import.File"), xlsx);
        u.Check(T("Import.Header"));
        u.Button(T("Import.Read"));
        import.Sheets.ShouldNotBeEmpty();
        u.Pick(T("Import.Sheet"), import.Sheets[0]);
        import.Mapping.Select(m => m.Source).ShouldBe(["sku", "price"]);
        u.Pick(T("Import.Mode"), T("Enum.ImportMode.Append"));
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the Excel import");
        import.StatusIsError.ShouldBeFalse(import.Status);
        var json = Path.Combine(folder, "rows.json");
        await File.WriteAllTextAsync(json, """[{"sku": "G", "price": 7}]""");
        u.TypeInto(Box(u, "Import.File"), json);
        u.Button(T("Import.Read"));
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the JSON import");
        (await Scalar(h, source, "SELECT count(*) FROM ed_import.stock")).ShouldBe(6L);

        // Truncate first; a file that cannot be read; no columns chosen.
        u.Pick(T("Import.Mode"), T("Enum.ImportMode.TruncateFirst"));
        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the truncating import");
        (await Scalar(h, source, "SELECT count(*) FROM ed_import.stock")).ShouldBe(1L);
        u.Check(string.Format(T("Import.IncludeColumn"), "sku"), false);
        u.Check(string.Format(T("Import.IncludeColumn"), "price"), false);
        u.Button(T("Import.Start"));
        import.Status.ShouldBe(T("Import.NoColumns"));
        u.TypeInto(Box(u, "Import.File"), Path.Combine(folder, "nothing.csv"));
        u.Button(T("Import.Read"));
        import.StatusIsError.ShouldBeTrue();
        import.IsLoaded.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("IOEX-0026")]
    public async Task A_running_import_can_be_cancelled()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder("import-big");
        var source = await Setup(h, pg, "ed_import_big", "CREATE TABLE ed_import_big.big (id int, label text);");
        var file = Path.Combine(folder, "big.csv");
        await File.WriteAllLinesAsync(file, Enumerable.Range(1, 200_000).Select(i => $"{i},label {i}").Prepend("id,label"), TestContext.Current.CancellationToken);
        var import = h.ViewModel.OpenImport(source, "ed_import_big", "big");

        // Another session holds the table, so the import waits on it until it is cancelled, however fast the machine.
        await using var other = new NpgsqlConnection($"Host={pg.Host};Port={pg.Port};Username=dude;Password={PostgresUi.Password};Database=shop;Pooling=false");
        await other.OpenAsync(TestContext.Current.CancellationToken);
        await using var hold = await other.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var lockTable = new NpgsqlCommand("LOCK TABLE ed_import_big.big IN ACCESS EXCLUSIVE MODE", other, hold))
        {
            await lockTable.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        // Started straight after Read: the import takes the file once it is read.
        u.TypeInto(Box(u, "Import.File"), file);
        u.Button(T("Import.Read"));
        u.Button(T("Import.Start"));
        await Until(() => import.Status == T("Import.Running"), "the import to start");
        import.IsRunning.ShouldBeTrue(import.Status);
        u.Button(T("Common.Cancel"));
        await Until(() => !import.IsRunning, "the cancelled import");
        import.Status.ShouldBe(T("Import.Cancelled"));
        await hold.RollbackAsync(TestContext.Current.CancellationToken);
        (await Scalar(h, source, "SELECT count(*) FROM ed_import_big.big")).ShouldBe(0L);
    }

    /// <summary>Drops a file from the desktop onto a control, as the platform reports it.</summary>
    private static void DropFile(Harness h, Control target, string file)
    {
        var item = h.Window.StorageProvider.TryGetFileFromPathAsync(file).GetAwaiter().GetResult().ShouldNotBeNull();
        var data = new Avalonia.Input.DataTransfer();
        data.Add(Avalonia.Input.DataTransferItem.CreateFile(item));
        target.BringIntoView();
        Harness.Pump();
        var point = target.TranslatePoint(new Avalonia.Point(target.Bounds.Width / 2, target.Bounds.Height / 2), h.Window)!.Value;
        foreach (var step in new[] { Avalonia.Input.Raw.RawDragEventType.DragEnter, Avalonia.Input.Raw.RawDragEventType.DragOver, Avalonia.Input.Raw.RawDragEventType.Drop })
        {
            h.Window.DragDrop(point, step, data, DragDropEffects.Copy, RawInputModifiers.None);
            Harness.Pump();
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0023")]
    public async Task Files_dropped_on_a_table_or_its_grid_open_the_import()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder("drop");
        await Setup(h, pg, "ed_drop");
        var file = Path.Combine(folder, "parts.csv");
        await File.WriteAllTextAsync(file, "name,price\nnew,1\n", TestContext.Current.CancellationToken);
        var editor = await u.OpenTable(h, "ed_drop", "parts");

        // Text dropped on the grid is not a file: nothing happens.
        var text = new Avalonia.Input.DataTransfer();
        text.Add(Avalonia.Input.DataTransferItem.CreateText("just text"));
        var grid = h.Grid();
        var centre = grid.TranslatePoint(new Point(grid.Bounds.Width / 2, grid.Bounds.Height / 2), h.Window)!.Value;
        foreach (var step in new[] { Avalonia.Input.Raw.RawDragEventType.DragEnter, Avalonia.Input.Raw.RawDragEventType.DragOver, Avalonia.Input.Raw.RawDragEventType.Drop })
        {
            h.Window.DragDrop(centre, step, text, DragDropEffects.Copy, RawInputModifiers.None);
            Harness.Pump();
        }

        h.ViewModel.Factory.ActiveDocument.ShouldBe(editor);
        DropFile(h, h.Grid(), file);
        await Until(() => h.ViewModel.Factory.ActiveDocument is ImportViewModel { IsLoaded: true }, "the import of the dropped file");
        var import = (ImportViewModel)h.ViewModel.Factory.ActiveDocument!;
        import.TableName.ShouldBe("ed_drop.parts");
        import.Mapping.Select(m => m.Source).ShouldBe(["name", "price"]);

        DropFile(h, u.TreeRow("parts"), file);
        await Until(() => h.ViewModel.Factory.ActiveDocument is ImportViewModel { IsLoaded: true } other && other != import, "the import from the explorer");
        editor.Table.Name.ShouldBe("parts");
    }

    [AvaloniaFact]
    [Feature("DATA-0023", "DATA-0028", "GRID-0076", "GRID-0077")]
    public async Task A_CSV_file_opens_as_a_table_and_is_saved_back()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder("csv");
        var file = Path.Combine(folder, "people.csv");
        await File.WriteAllTextAsync(file, "name;age\nAda;36\nBob;41\n", TestContext.Current.CancellationToken);
        DropFile(h, h.Window, file);
        var csv = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CsvTableViewModel>();
        csv.Columns.ShouldBe(["name", "age"]);
        csv.Delimiter.ShouldBe(';');
        var grid = h.Window.GetVisualDescendants().OfType<Avalonia.Controls.DataGrid>().First(g => g.IsEffectivelyVisible && g.ItemsSource == csv.Rows);
        u.EditCell(grid, 0, "age", "37");
        csv.IsDirty.ShouldBeTrue();
        u.Button(T("Csv.AddRow"));
        u.EditCell(grid, 2, "name", "Cy");
        u.ClickCell(grid, 1, "name");
        u.Button(T("Csv.DeleteRows"));
        h.Screenshot("84-csv-table");
        u.Button(T("Csv.Save"));
        await Until(() => !csv.IsDirty, "the save");
        (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe("name;age\nAda;37\nCy;\n");
        await File.WriteAllTextAsync(file, "name;age\nZed;1\n", TestContext.Current.CancellationToken);
        u.Button(T("Csv.Reload"));
        csv.Rows.ShouldHaveSingleItem()[0].ShouldBe("Zed");
        h.ViewModel.CreateDocument(CsvTableViewModel.KindName, csv.Id).ShouldBeOfType<CsvTableViewModel>().Path.ShouldBe(file);
        h.ViewModel.CreateDocument(CsvTableViewModel.KindName, "csv:x").ShouldBeNull();
        File.Delete(file);
        u.Button(T("Csv.Reload"));
        csv.StatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("IOEX-0046", "IOEX-0052")]
    public async Task Exports_fill_in_file_name_variables_and_can_be_zipped()
    {
        using var h = new Harness();
        var u = new User(h);
        var folder = Folder("export-zip");
        await Setup(h, pg, "ed_zip");
        await u.OpenTable(h, "ed_zip", "parts");
        u.Button(T("Table.Export"));
        var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "${table}-${date}-${unknown}.csv"));
        u.Check(T("Export.Zip"));
        u.Button(T("Export.Start"));
        await Exported(export);
        var zip = Directory.GetFiles(folder).ShouldHaveSingleItem();
        Path.GetFileName(zip).ShouldBe($"ed_zip.parts-{DateTime.Now:yyyy-MM-dd}-${{unknown}}.csv.zip");
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        var entry = archive.Entries.ShouldHaveSingleItem();
        entry.FullName.ShouldBe(Path.GetFileNameWithoutExtension(zip));
        using var reader = new StreamReader(entry.Open());
        (await reader.ReadToEndAsync(TestContext.Current.CancellationToken)).ShouldStartWith("id,name,price,note\n1,part 1,");

        // A file that cannot be written (a read-only folder) ends the export with the system's message.
        if (OperatingSystem.IsWindows())
        {
            return; // folder permissions work differently there
        }

        u.Check(T("Export.Zip"), false);
        var locked = Directory.CreateDirectory(Path.Combine(folder, "locked")).FullName;
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        u.TypeInto(Box(u, "Export.File"), Path.Combine(locked, "out.csv"));
        u.Button(T("Export.Start"));
        await Until(() => !export.IsRunning && export.StatusIsError, "the failed export");
        export.Status.ShouldNotBeNull().ShouldContain(locked);
    }
}
