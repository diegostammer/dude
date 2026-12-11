using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Dude.Tools.Grid;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Data editor logic the end-to-end tests do not reach: edge cases, empty states and no listeners.</summary>
[Collection(PostgresUiCollection.Name)]
public class TableEditorUnitTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    private static readonly DataSource Nowhere = new() { Name = "Nowhere", Host = "127.0.0.1", Port = 1, Database = "none", User = "nobody", PasswordSource = PasswordSource.PgPass };

    /// <summary>An editor on its own (no view, no window wiring) with its rows loaded.</summary>
    private async Task<(Harness H, DataSource Source, TableEditorViewModel Editor)> Loaded(string schema, string extra = "")
    {
        var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS {schema} CASCADE;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.t (id int PRIMARY KEY, name text, n numeric, flag boolean, at timestamp, data bytea, twice int GENERATED ALWAYS AS (id * 2) STORED);
            INSERT INTO {schema}.t (id, name, n, flag, at, data) VALUES (1, 'a', 1.5, true, '2026-01-02', NULL), (2, 'b', 2, false, NULL, '\x00ff'), (3, NULL, NULL, NULL, NULL, NULL);
            {extra}
            """);
        var editor = new TableEditorViewModel(h.Services, source, new TableRef(schema, "t"));
        await editor.ReloadAsync();
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        return (h, source, editor);
    }

    [AvaloniaFact]
    public async Task Without_rows_or_listeners_the_editor_does_nothing_and_says_why()
    {
        using var h = new Harness();
        var editor = new TableEditorViewModel(h.Services, Nowhere, new TableRef(null, "t"));
        editor.PageText.ShouldBe(string.Format(T("Table.PageEmpty"), "?"));
        editor.KeyText.ShouldBeEmpty();
        editor.ChangeCountText.ShouldBeNull();
        editor.CanUndo.ShouldBeFalse();
        editor.IsGridFocused.ShouldBeFalse();
        editor.RevertAll();
        editor.Undo();
        editor.Redo();
        editor.RevertSelected();
        await editor.NextPageAsync();
        await editor.LastPageAsync(); // nothing to count without a connection
        editor.TotalRows.ShouldBeNull();
        await editor.BackAsync();
        await editor.ForwardAsync();
        await editor.FilterBySelectedValuesAsync();
        await editor.FilterContainsAsync();
        await editor.FilterColumnLocallyAsync();
        await editor.GoToRowAsync(); // no prompt: nothing asked
        await editor.CompareWithAsync();
        await editor.ChooseKeyAsync();
        await editor.CopyToClipboardAsync();
        await editor.PasteFromClipboardAsync();
        (await editor.CopyAsync()).Trim().ShouldBeEmpty();
        editor.Paste("x");
        editor.Status.ShouldBe(T("Table.ReadOnly"));
        editor.HideCurrentColumn();
        editor.TogglePinCurrentColumn();
        editor.ToggleHeatmapCurrentColumn();
        editor.ToggleWrapCurrentColumn();
        editor.Wraps(99).ShouldBeFalse();
        editor.GroupByCurrentColumn();
        editor.MoveColumnUp(null);
        editor.MoveColumn("nope", 0);
        editor.ShowGroup(null);
        editor.OpenReference(null);
        editor.FitColumns();
        editor.ResetColumnWidths();
        editor.IsTransposed = true;
        editor.TransposedRows.ShouldBeEmpty();
        editor.FindNext();
        editor.FindStatus.ShouldBe(T("Table.NoMatch"));
        editor.OpenReferencedRow();
        editor.Status.ShouldBe(T("Table.NoReference"));
        editor.Panel = EditorPanel.Value;
        editor.Value.HasCell.ShouldBeFalse();
        editor.Value.Header.ShouldBe(T("Value.NoCell"));
        editor.Value.Apply();
        editor.Value.SetNull();
        editor.CaptureState()["schema"].ShouldBeEmpty();
        editor.RestoreState(new Dictionary<string, string>());
        editor.Where.ShouldBeEmpty();
        editor.AutoRefreshSeconds = 5;
        editor.AutoRefreshSeconds = 0;
        await editor.CloseConnectionAsync();
    }

    [AvaloniaFact]
    public async Task Editing_edge_cases_stay_safe()
    {
        var (h, source, editor) = await Loaded("ed_unit_edit");
        using var _ = h;
        editor.KeyText.ShouldBe(string.Format(T("Table.Key"), "id"));
        var row = editor.Rows[2];

        // An untouched NULL committed as empty text, or the same value, is not an edit.
        row[1] = string.Empty;
        row[0] = 3;
        editor.HasChanges.ShouldBeFalse();

        // Generated columns cannot be set, from the menu or the panels.
        editor.SelectedCells = [(row, 6)];
        editor.SetNull();
        editor.StatusIsError.ShouldBeTrue();
        editor.SetCell(row, 6, "9");
        editor.StatusIsError.ShouldBeTrue();
        editor.SetExpression(" ");
        await editor.AskExpressionAsync(); // no prompt wired: nothing happens

        // A row added without a selection goes last; pasting without a selection adds rows; empty text is ignored.
        editor.SelectedCells = [];
        editor.SelectedRows = [];
        editor.AddRow();
        editor.Rows[^1].State.ShouldBe(Tools.Editing.RowState.Inserted);
        editor.Paste("x,y");
        editor.Rows.Count.ShouldBe(5);
        editor.Paste(string.Empty);
        (await editor.CopyAsync(ExportFormat.Csv)).ShouldStartWith("id,name");
        editor.RevertAll();

        // No listeners for export, references or fitting: nothing breaks.
        editor.Export();
        editor.FitColumns();
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.FindText = "b";
        editor.FindNext();
        editor.FindStatus.ShouldBeNull();
        editor.MoveColumnUp(editor.ColumnSettings[0]);
        editor.MoveColumn("name", 0);
        editor.VisibleColumns[0].Name.ShouldBe("name");
        editor.MoveColumn("name", 99);
        editor.ColumnSettings.First(s => s.Name == "name").IsVisible = false; // no view listening

        // A failing submit is in the history as failed.
        editor.Rows[0][2] = "not a number";
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeTrue();
        h.Services.History.Search(new Core.History.HistoryQuery { Text = "ed_unit_edit" }).ShouldContain(e => e.Status == Core.History.RunStatus.Failed);
        editor.RevertAll();

        // Auto-refresh waits while changes are pending.
        editor.Rows[0][1] = "pending";
        await editor.AutoRefreshAsync();
        editor.Rows[0][1].ShouldBe("pending");
        editor.RevertAll();

        // Only one column left visible cannot be hidden.
        foreach (var setting in editor.ColumnSettings)
        {
            setting.IsVisible = setting == editor.ColumnSettings[0];
        }

        editor.SelectedCells = [(editor.Rows[0], editor.VisibleColumns[0].Ordinal)];
        editor.HideCurrentColumn();
        editor.VisibleColumns.Count.ShouldBe(1);
        await editor.CloseConnectionAsync();
        source.Name.ShouldBe("Shop");
    }

    [AvaloniaFact]
    public async Task Groups_references_and_the_value_panel_handle_every_kind_of_value()
    {
        var (h, _, editor) = await Loaded("ed_unit_groups", """
            CREATE TABLE ed_unit_groups.child (id int PRIMARY KEY, t_id int REFERENCES ed_unit_groups.t);
            INSERT INTO ed_unit_groups.child VALUES (10, 1), (11, NULL);
            """);
        using var _ = h;

        // Groups of text (no sums) and of NULLs.
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.GroupByCurrentColumn();
        editor.Groups.ShouldContain(g => g.Key == null && g.Sum.Length == 0);
        editor.ShowGroup(editor.Groups.First(g => g.Key == null));
        editor.LocalFilterText.ShouldBe("name: NULL");
        editor.Rows.ShouldHaveSingleItem();
        editor.ClearLocalFilters();
        editor.GroupValueColumn = editor.Columns.First(c => c.Name == "n");
        editor.Groups.First(g => g.Value == "a").Average.ShouldNotBeEmpty();

        // References of a row: the child table's rows (with a model inspected on demand, no explorer).
        editor.Panel = EditorPanel.References;
        editor.References.ShouldHaveSingleItem().IsParent.ShouldBeFalse();
        editor.SelectedCells = [(editor.Rows[2], 0)];
        editor.References.ShouldHaveSingleItem();
        editor.OpenReference(editor.References[0]); // no listener
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.OpenReferencedRow();
        editor.Status.ShouldBe(T("Table.NoReference"));

        // The value panel's views for every kind of value.
        var panel = editor.Value;
        editor.Panel = EditorPanel.Value;
        ValueView[] Views(int row, int column)
        {
            editor.SelectedCells = [(editor.Rows[row], column)];
            editor.SelectionChanged();
            return [.. panel.Views];
        }

        Views(0, 0).ShouldBe([ValueView.Text, ValueView.UnixTime]);
        panel.SelectedView = null;
        panel.View.ShouldBe(ValueView.Text);
        panel.SelectedView = ValueView.UnixTime;
        panel.UnixText.ShouldNotBeNull();
        Views(0, 2).ShouldBe([ValueView.Text]); // a decimal
        Views(2, 2).ShouldBe([ValueView.Text, ValueView.Json, ValueView.Xml, ValueView.Highlighted, ValueView.Tree]); // NULL: any text view
        panel.View = ValueView.UnixTime;
        panel.UnixText.ShouldBeNull();
        Views(0, 3).ShouldBe([ValueView.Text]);
        Views(0, 4).ShouldBe([ValueView.Text]);
        Views(0, 5).ShouldBe([ValueView.Hex, ValueView.Encoded]); // NULL in a binary column
        panel.HexDump.ShouldBeEmpty();
        panel.View = ValueView.Encoded;
        panel.Text.ShouldBeEmpty();
        panel.Encoding = Tools.Values.BinaryEncoding.Latin1;
        Views(0, 1).ShouldBe([ValueView.Text, ValueView.Json, ValueView.Xml, ValueView.Highlighted, ValueView.Tree]);
        panel.View = ValueView.Json; // not JSON: shown as it is
        panel.Text.ShouldBe("a");
        panel.Format();
        panel.Problem.ShouldNotBeNull();
        panel.View = ValueView.Xml;
        panel.Text.ShouldBe("a");
        panel.Apply();
        panel.Problem.ShouldNotBeNull();
        panel.View = ValueView.Array;
        panel.Items.ShouldBeEmpty();
        panel.RemoveItem(null);
        Views(0, 6).Length.ShouldBe(2); // generated: read-only
        panel.CanApply.ShouldBeFalse();
        panel.Apply();
        panel.SetNull();

        // Record fields: read-only ones and NULLs keep their values.
        editor.Panel = EditorPanel.Record;
        var twice = panel.Fields.Single(f => f.Name == "twice");
        twice.IsReadOnly.ShouldBeTrue();
        twice.Text = "7";
        editor.HasChanges.ShouldBeFalse();
        var at = panel.Fields.Single(f => f.Name == "at");
        at.TypeName.ShouldNotBeEmpty();
        editor.SelectedCells = [(editor.Rows[2], 1)];
        editor.SelectionChanged();
        var name = panel.Fields.Single(f => f.Name == "name");
        name.Text.ShouldBeEmpty();
        name.Text = string.Empty; // NULL stays NULL
        editor.HasChanges.ShouldBeFalse();
        await editor.CloseConnectionAsync();
    }

    [AvaloniaFact]
    public async Task Export_import_and_compare_check_their_input()
    {
        using var h = new Harness();
        var request = new ExportRequest(Nowhere, "t", [new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "text" }], _ => AsyncEnumerable.Empty<object?[]>());
        Should.Throw<ArgumentNullException>(() => new ExportViewModel(h.Services, null!));
        Should.Throw<ArgumentNullException>(() => new ExportViewModel(null!, request));
        var export = new ExportViewModel(h.Services, request) { LineEnding = "CRLF" };
        export.Options()!.LineEnding.ShouldBe("\r\n");
        export.Description.ShouldBe(string.Format(T("Export.Rows"), "t"));
        export.RowsPerInsert = "many";
        export.Options().ShouldBeNull();
        export.RowsPerInsert = "1";
        export.TableName = string.Empty;
        export.Options()!.TableName.ShouldBe("t");
        export.FilePath = " ";
        export.Export();
        export.Status.ShouldBe(T("Export.BadFile"));
        export.Cancel(); // nothing running
        await export.BrowseAsync(); // no file chooser wired
        export.ObjectKey.ShouldBe(export.Id);

        Should.Throw<ArgumentNullException>(() => new ImportViewModel(h.Services, null!, null, null));
        Should.Throw<ArgumentNullException>(() => new ImportViewModel(null!, Nowhere, null, null));
        new ImportViewModel(h.Services, Nowhere, null, null).TableName.ShouldBeEmpty();
        new ImportViewModel(h.Services, Nowhere, null, "t").TableName.ShouldBe("t");
        var import = new ImportViewModel(h.Services, Nowhere, "s", null);
        import.TableName.ShouldBe("s.");
        import.Cancel();
        await import.BrowseAsync();
        ImportViewModel.TargetOf("t").ShouldBe(new TableRef(null, "t"));
        ImportViewModel.TargetOf(" s . t ").ShouldBe(new TableRef("s", "t"));
        ImportViewModel.TargetOf("s.").ShouldBeNull();
        ImportViewModel.TargetOf(".t").ShouldBeNull();
        ImportViewModel.TargetOf(" ").ShouldBeNull();

        Should.Throw<ArgumentNullException>(() => new CompareDataViewModel(h.Services, Nowhere, null!, new TableRef(null, "b")));
        Should.Throw<ArgumentNullException>(() => new CompareDataViewModel(h.Services, Nowhere, new TableRef(null, "a"), null!));
        Should.Throw<ArgumentNullException>(() => new CompareDataViewModel(null!, Nowhere, new TableRef(null, "a"), new TableRef(null, "b")));
        Should.Throw<ArgumentNullException>(() => new CompareDataViewModel(h.Services, null!, new TableRef(null, "a"), new TableRef(null, "b")));
        new CompareDataViewModel(h.Services, Nowhere, new TableRef(null, "a"), new TableRef(null, "b")).Right.ShouldBe("b");
    }

    [AvaloniaFact]
    public async Task The_explorer_menus_ignore_what_they_cannot_export_or_import()
    {
        using var h = new Harness();
        pg.Add(h);
        var u = new User(h);
        var node = await u.ExpandSource(h, "Shop");
        var count = h.ViewModel.Factory.OpenDocuments.Count;
        h.ViewModel.ExportObject(null);
        h.ViewModel.ExportObject(node);
        h.ViewModel.ImportInto(node);
        var sales = h.Nodes().OfType<ObjectNode>().First(n => n.Label == "sales");
        h.ViewModel.ExportObject(sales);
        h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(count);
        var function = h.Nodes().OfType<ObjectNode>().First(n => n.Label == "order_count");
        h.ViewModel.ImportInto(function);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>().TableName.ShouldBe("sales.");
        h.ViewModel.ImportInto(sales);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>().TableName.ShouldBe("sales.");
    }

    [AvaloniaFact]
    public void Converters_and_grid_pieces_cover_their_odd_inputs()
    {
        DataConverters.Text(null).ShouldBeEmpty();
        DataConverters.Text(DisplayFormat.Check).ShouldBe("☑ ☐");
        DataConverters.Text(new Odd()).ShouldBeEmpty();
        DataConverters.Text(42).ShouldBe("42");
        DataConverters.BytesToBitmap.Convert(null, typeof(object), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBeNull();
        DataConverters.BytesToBitmap.Convert(new byte[] { 1, 2, 3 }, typeof(object), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBeNull();
        GridRow.Text(new Odd(), System.Globalization.CultureInfo.InvariantCulture).ShouldBeEmpty();
        GridRow.OneLine("a\nb").ShouldBe("a ↵ b");
        EditableGrid.StyleRow(new DataGridRow()); // no row behind it yet
    }

    private sealed class Odd
    {
        public override string? ToString() => null;
    }

    [AvaloniaFact]
    public void Enum_and_set_members_come_from_the_column_type_and_its_listed_values()
    {
        using var h = new Harness();
        ColumnInfo Column(string name, ColumnSource? source = null) => new() { Ordinal = 0, Name = name, TypeName = "text", Source = source };
        var editor = new TableEditorViewModel(h.Services, Nowhere, new TableRef("shop", "t"));
        editor.SetMembersFor(Column("s")).ShouldBeNull("no metadata yet");

        var table = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "t");
        Dude.Sdk.Metadata.DbObject Add(string name, string? type, string? values)
        {
            var column = table.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, name) { Column = type is null ? null : new Dude.Sdk.Metadata.ColumnDetails(type, true, 1) });
            if (values is not null)
            {
                column.Properties["values"] = values;
            }

            return column;
        }

        Add("e", "enum('a','b')", "'a','b'");
        Add("s", "set('x','it''s')", "'x','it''s'");
        Add("bare", "set('x')", null);
        Add("n", "int", null);
        Add("untyped", null, null);
        typeof(TableEditorViewModel).GetField("_model", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(editor, table);

        editor.SetMembersFor(Column("s")).ShouldBe(["x", "it's"]);
        editor.SetMembersFor(Column("alias", new ColumnSource("shop", "t", "s"))).ShouldBe(["x", "it's"], "a result column names the table column it shows");
        editor.SetMembersFor(Column("e")).ShouldBeNull("an ENUM is not a SET");
        editor.ChoicesFor(Column("e")).ShouldBe(["a", "b"]);
        editor.SetMembersFor(Column("bare")).ShouldBeNull("no values listed");
        editor.SetMembersFor(Column("n")).ShouldBeNull();
        editor.SetMembersFor(Column("untyped")).ShouldBeNull();
        editor.SetMembersFor(Column("missing")).ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task More_edge_cases_of_the_editor_panels_files_and_views()
    {
        TableEditorViewModel.Recoverable(new IOException()).ShouldBeTrue();
        TableEditorViewModel.Recoverable(new OutOfMemoryException()).ShouldBeFalse();
        TableEditorViewModel.Recoverable(new StackOverflowException()).ShouldBeFalse();
        TableEditorViewModel.Recoverable(new AccessViolationException()).ShouldBeFalse();

        var (h, _, editor) = await Loaded("ed_unit_more");
        using var _ = h;

        // Edits through the grid row: a value cleared to empty text is an edit; tab-separated pastes.
        editor.Rows[0][1] = string.Empty;
        editor.Rows[0][1].ShouldBe(string.Empty);
        editor.SelectedCells = [(editor.Rows[1], 1)];
        editor.Paste("x\ty");
        editor.Rows[1][1].ShouldBe("x");
        editor.SelectedCells = [];
        editor.SetNull(); // nothing selected: nothing set
        editor.RevertAll();
        editor.ImportFile("nowhere.csv"); // nobody listening

        // A page that does not reach the end does not know the total.
        editor.PageSize = 1;
        editor.Where = "id > 0";
        await editor.ApplyFilterAsync();
        editor.PageText.ShouldEndWith("?");

        // Reveal on a column that is not hidden, the map without a current cell, choices without a model.
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.RevealCurrentColumn();
        editor.SelectedCells = [];
        editor.Panel = EditorPanel.Map;
        editor.MapText.ShouldBe(T("Table.MapNoColumn"));
        using (var h2 = new Harness())
        {
            new TableEditorViewModel(h2.Services, Nowhere, new TableRef(null, "t")).ChoicesFor(editor.Columns[1]).ShouldBeNull();
            var bare = new TableEditorViewModel(h2.Services, Nowhere, new TableRef(null, "t"));
            bare.SetCell(editor.Rows[0], 1, "x");
            bare.Status.ShouldBe(T("Table.ReadOnly"));
        }

        // The value panel: a referenced value without a row, a read-only record field, a NULL UNIX time.
        editor.Panel = EditorPanel.Value;
        editor.Value.UseValue(null);
        editor.Value.UseValue(new LookupItem(1, "1"));
        editor.SelectedCells = [(editor.Rows[0], 0)];
        editor.SelectionChanged();
        editor.Value.View = ValueView.Encoded;
        editor.Value.Encoding = Tools.Values.BinaryEncoding.Ascii; // not binary: nothing to decode
        editor.Value.View = ValueView.Array;
        await editor.Value.SaveToFileAsync(); // no file chooser
        await editor.Value.LoadFromFileAsync();
        await editor.CloseConnectionAsync();
    }

    [AvaloniaFact]
    public void Saved_views_survive_a_damaged_file_and_CSV_rows_go_where_asked()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "views.json");
        File.WriteAllText(file, "{ damaged");
        var store = new TableViewStore(file);
        store.Views("k").ShouldBeEmpty();
        store.Delete("k", "none");
        store.Save("k", new ViewModels.TableView("a", "", "", 10, []));
        store.Save("k", new ViewModels.TableView("a", "x", "", 10, []));
        store.Views("k").ShouldHaveSingleItem().Where.ShouldBe("x");
        store.Delete("k", "missing");
        store.Delete("k", "a");
        store.Views("k").ShouldBeEmpty();
        File.WriteAllText(file, "null");
        store.Views("k").ShouldBeEmpty();

        var tsv = Path.Combine(h.Root, "t.tsv");
        File.WriteAllText(tsv, "a\tb\n1\t2\n3\t4\n");
        var csv = new CsvTableViewModel(tsv);
        csv.Delimiter.ShouldBe('\t');
        csv.SelectedRows = [csv.Rows[0]];
        csv.AddRow();
        csv.Rows[1][0].ShouldBeNull();
        csv.Rows[1][0] = null; // unchanged
        csv.Rows[1][0] = "x";
        csv.IsDirty.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Views_let_go_of_their_editor_and_tables_without_metadata_offer_no_lookups()
    {
        var (h, source, editor) = await Loaded("ed_unit_views");
        using var _ = h;

        // A view whose editor goes away while rows are selected (a tab closing) keeps calm.
        var view = new Views.TableEditorView();
        var window = new Window { Content = view, Width = 900, Height = 600 };
        window.Show();
        view.DataContext = editor;
        Harness.Pump();
        var grid = view.FindControl<DataGrid>("Grid")!;
        grid.SelectedIndex = 0;
        Harness.Pump();
        view.DataContext = null;
        Harness.Pump();
        await editor.FilterByCurrentValueAsync(exclude: false); // the selection went with the view
        window.Close();

        // A CSV view moved from one file to another.
        var first = Path.Combine(h.Root, "a.csv");
        var second = Path.Combine(h.Root, "b.csv");
        File.WriteAllText(first, "x\n1\n");
        File.WriteAllText(second, "y\n2\n");
        var csvView = new Views.CsvTableView { DataContext = new CsvTableViewModel(first) };
        csvView.DataContext = new CsvTableViewModel(second);
        csvView.DataContext = null;

        // A table the metadata cannot describe (no schema named): no keys, choices or referenced values.
        await h.RunSql(source, "DROP TABLE IF EXISTS public.ed_unit_nometa; CREATE TABLE public.ed_unit_nometa (id int, ref int);");
        try
        {
            var bare = new TableEditorViewModel(h.Services, source, new TableRef(null, "ed_unit_nometa"));
            await bare.ReloadAsync();
            bare.CanEdit.ShouldBeFalse();
            bare.ForeignKeyOf(1).ShouldBeNull();
            bare.ChoicesFor(bare.Columns[1]).ShouldBeNull();
            (await bare.LookupAsync(1, string.Empty)).ShouldBeEmpty();
            await bare.CloseConnectionAsync();
        }
        finally
        {
            await h.RunSql(source, "DROP TABLE IF EXISTS public.ed_unit_nometa;");
        }
    }

    [AvaloniaFact]
    public async Task Last_branches_of_the_editor_panels_converters_and_files()
    {
        var (h, source, editor) = await Loaded("ed_unit_last", """
            CREATE TABLE ed_unit_last.child (id int PRIMARY KEY, t_id int REFERENCES ed_unit_last.t);
            """);
        using var _ = h;
        var culture = System.Globalization.CultureInfo.InvariantCulture;

        // Filtering by the current value, with and without excluding it; nothing set on a read-only editor.
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.FilterByCurrentValueAsync(exclude: true);
        editor.Where.ShouldBe("name <> 'a'");
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.FilterByCurrentValueAsync(exclude: false);
        await editor.ClearFilterAsync();
        editor.SelectedCells = [];
        editor.RevealCurrentColumn();
        using (var h2 = new Harness())
        {
            var bare = new TableEditorViewModel(h2.Services, Nowhere, new TableRef(null, "t")) { SelectedCells = [(editor.Rows[0], 1)] };
            bare.SetNull();
            bare.Status.ShouldBe(T("Table.ReadOnly"));
        }

        // The detail grid can be cleared.
        editor.DetailLink = editor.DetailLinks.ShouldHaveSingleItem();
        editor.Detail.ShouldNotBeNull();
        editor.DetailLink = null;
        editor.Detail.ShouldBeNull();

        // Value panel: an out-of-range UNIX time, the encoding of a value that is not binary, record fields.
        editor.Panel = EditorPanel.Value;
        editor.SelectedCells = [(editor.Rows[0], 0)];
        editor.SelectionChanged();
        editor.Value.View = ValueView.Encoded;
        editor.Value.Encoding = Tools.Values.BinaryEncoding.Utf16BigEndian;
        editor.Rows[0][0] = long.MaxValue.ToString(culture);
        editor.Value.View = ValueView.UnixTime;
        editor.RevertAll();
        editor.Panel = EditorPanel.Record;
        editor.SelectionChanged();
        var name = editor.Value.Fields.Single(f => f.Name == "name");
        name.Text = "a"; // the same text: no edit
        name.Text = "b";
        editor.Rows[0][1].ShouldBe("b");
        editor.RevertAll();

        // Typed editors' converters.
        var choice = new Views.EditableGrid.ChoiceText();
        choice.Convert(false, typeof(object), null, culture).ShouldBe("false");
        choice.ConvertBack("x", typeof(object), null, culture).ShouldBe("x");
        var date = new Views.EditableGrid.DateValue();
        date.Convert(new DateTime(2026, 1, 2, 3, 4, 5), typeof(object), null, culture).ShouldBe(new DateTime(2026, 1, 2, 3, 4, 5));
        date.Convert(new DateOnly(2026, 1, 2), typeof(object), null, culture).ShouldBe(new DateTime(2026, 1, 2));
        date.Convert("x", typeof(object), null, culture).ShouldBeNull();
        date.ConvertBack(null, typeof(object), null, culture).ShouldBeNull();
        var number = new Views.EditableGrid.NumberValue();
        number.ConvertBack(null, typeof(object), null, culture).ShouldBeNull();
        Views.EditableGrid.Editor(new ColumnInfo { Ordinal = 0, Name = "at", TypeName = "timestamp", ClrType = typeof(DateTime) }, null).ShouldBeOfType<CalendarDatePicker>();
        Views.EditableGrid.Editor(new ColumnInfo { Ordinal = 0, Name = "d", TypeName = "date", ClrType = typeof(DateOnly) }, null).ShouldBeOfType<CalendarDatePicker>();
        DataConverters.Text(Tools.Values.BinaryEncoding.Ascii).ShouldBe("ASCII");
        DataConverters.Text(ValueView.Xml).ShouldBe("XML");
        DataConverters.Text(ExportFormat.Tsv).ShouldBe("TSV");

        // Export: saved CRLF line endings come back; a second start while running is ignored.
        File.WriteAllText(Path.Combine(h.Services.Paths.Config, "export.json"), ExportSettings.ToJson(new ExportOptions { LineEnding = "\r\n" }));
        var export = new ExportViewModel(h.Services, new ExportRequest(source, "t", [new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "text" }], _ => SlowRows()));
        export.LineEnding.ShouldBe("CRLF");
        export.FilePath = Path.Combine(h.Root, "slow.csv");
        export.Export();
        export.IsRunning.ShouldBeTrue();
        export.Export();
        export.Cancel();
        await Until(() => !export.IsRunning, "the cancelled export");

        // CSV: TSV files are tables too; a row added without a selection goes last.
        CsvTableViewModel.Handles("x.TSV").ShouldBeTrue();
        CsvTableViewModel.Handles("x.txt").ShouldBeFalse();
        var csvFile = Path.Combine(h.Root, "c.csv");
        File.WriteAllText(csvFile, "a\n1\n");
        var csv = new CsvTableViewModel(csvFile);
        csv.AddRow();
        csv.Rows.Count.ShouldBe(2);

        // Import into an object outside any schema (an extension): no schema.
        await new User(h).ExpandSource(h, "Shop");
        var outside = h.Nodes().OfType<ObjectNode>().First(n => n.Model.Kind != Sdk.Metadata.ObjectKind.Schema && n.Model.Ancestor(Sdk.Metadata.ObjectKind.Schema) is null);
        h.ViewModel.ImportInto(outside);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>().TableName.ShouldBeEmpty();
        await editor.CloseConnectionAsync();
    }

    private static async IAsyncEnumerable<object?[]> SlowRows([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; ; i++)
        {
            await Task.Delay(20, cancellationToken);
            yield return [i];
        }
    }

    [AvaloniaFact]
    public async Task Cell_actions_and_tools_do_nothing_without_a_cell_a_value_or_a_listener()
    {
        var (h, _, editor) = await Loaded("ed_unit_actions");
        using var _h = h;

        // No current cell.
        editor.SelectedCells = [];
        await editor.OpenValueAsync();
        await editor.SaveValueAsync();
        await editor.LoadFullValueAsync();
        await editor.FilterCompareAsync(">");
        await editor.FilterPastedValuesAsync();
        await editor.PickFilterValueAsync();
        await editor.AddHighlightAsync();
        await editor.ToggleStripeCurrentColumnAsync();
        await editor.CopyCellAsync();
        await editor.SetSelectedCellsAsync();
        editor.ShowColumnStatistics();
        editor.Where.ShouldBeEmpty();

        // No listeners: nothing opens, saves or reads the clipboard.
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.OpenValueAsync();
        await editor.OpenRowsInAsync(Dude.Tools.Export.ExportFormat.Csv);
        await editor.SaveValueAsync();
        await editor.SaveSelectionTextAsync();
        await editor.FilterPastedValuesAsync();
        await editor.CopyCellAsync();
        await editor.JumpToColumnAsync();
        editor.PickFile = _ => Task.FromResult<string?>(null);
        await editor.SaveValueAsync();
        await editor.SaveSelectionTextAsync();
        editor.ReadClipboard = () => Task.FromResult<string?>(null);
        await editor.FilterPastedValuesAsync();
        editor.ReadClipboard = () => Task.FromResult<string?>(" , ");
        await editor.FilterPastedValuesAsync();
        editor.AskText = (_, _, _) => Task.FromResult<string?>("");
        await editor.PickFilterValueAsync();
        await editor.AddHighlightAsync();
        editor.AskText = (_, _, _) => Task.FromResult<string?>("nope");
        await editor.JumpToColumnAsync();
        await editor.LoadFullValueAsync(); // not a cut value
        editor.Where.ShouldBeEmpty();

        // A NULL cell: nothing to open or compare with.
        var opened = new List<string>();
        editor.Launch = target =>
        {
            opened.Add(target);
            return Task.FromResult(true);
        };
        editor.SelectedCells = [(editor.Rows[2], 1)];
        await editor.OpenValueAsync();
        await editor.FilterCompareAsync(">");
        opened.ShouldBeEmpty();
        editor.Where.ShouldBeEmpty();

        // Files are named after the column and the kind of value.
        TableEditorViewModel.ExtensionOf(new byte[] { 0xFF, 0xD8, 0xFF }).ShouldBe(".jpg");
        TableEditorViewModel.ExtensionOf("GIF89a"u8.ToArray()).ShouldBe(".gif");
        TableEditorViewModel.ExtensionOf("<!DOCTYPE html>").ShouldBe(".html");
        TableEditorViewModel.ExtensionOf("[1]").ShouldBe(".json");
        TableEditorViewModel.IsLink("ftp://example.org").ShouldBeTrue();
        TableEditorViewModel.IsLink("file:///etc").ShouldBeFalse();
        TableEditorViewModel.IsLink("no link").ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Column_details_format_profiles_and_highlight_colours_cover_their_cases()
    {
        var (h, _, editor) = await Loaded("ed_unit_look");
        using var _h = h;
        static ColumnSetting Setting(ColumnInfo column) => new(column, (_, _) => { });
        Setting(new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "varchar(5)", Length = 5, IsNullable = true }).Details
            .ShouldBe($"varchar(5) · {string.Format(T("Table.MetaLength"), 5)} · {T("Table.MetaNullable")}");
        Setting(new ColumnInfo { Ordinal = 0, Name = "b", TypeName = "numeric", Precision = 8, IsGenerated = true }).Details
            .ShouldBe($"numeric · {string.Format(T("Table.MetaPrecision"), 8, 0)} · {T("Table.MetaGenerated")}");
        editor.LanguageOf(99).ShouldBe(Tools.Values.CodeLanguage.None);

        // A decimal separator alone (no number pattern, no group separator) still applies.
        var settings = h.Services.Settings.Current.DataEditor;
        settings.DecimalSeparator = ",";
        editor.Rows[0].Refresh();
        editor.Rows[0].Display[2].ShouldBe("1,5");
        settings.DecimalSeparator = string.Empty;
        settings.GroupSeparator = "'";
        settings.NumberFormat = "N0";
        editor.Rows[0].Refresh();
        editor.Rows[0].Display[0].ShouldBe("1");

        foreach (var kind in Enum.GetValues<Tools.Values.TokenKind>())
        {
            (Views.ValuePanelView.BrushOf(kind) is null).ShouldBe(kind == Tools.Values.TokenKind.Text);
        }
    }

    [AvaloniaFact]
    public async Task Editor_paths_without_listeners_rights_or_rows_stay_safe()
    {
        var (h, _, editor) = await Loaded("ed_unit_paths", """
            INSERT INTO ed_unit_paths.t (id, name) VALUES (4, 'a');
            CREATE MATERIALIZED VIEW ed_unit_paths.v AS SELECT * FROM ed_unit_paths.t;
            CREATE TABLE ed_unit_paths.owners (id int PRIMARY KEY, name text);
            CREATE TABLE ed_unit_paths.pets (id int PRIMARY KEY, owner_id int REFERENCES ed_unit_paths.owners);
            INSERT INTO ed_unit_paths.pets VALUES (1, NULL);
            """);
        using var _h = h;

        // Grid rows without a look, and edits that change nothing.
        var row = new GridRow(editor.Buffer!, editor.Buffer!.Rows[2]);
        row.Display[1].ShouldBe("NULL");
        row.Backgrounds.ShouldAllBe(b => b == null);
        row[0] = row[0];
        row[1] = "";
        editor.HasChanges.ShouldBeFalse();

        // Nothing selected, no prompts, no listeners.
        editor.SelectedCells = [];
        await editor.FilterByCurrentValueAsync(exclude: false);
        await editor.AskExpressionAsync();
        await editor.ExpandCurrentColumnAsync();
        await editor.SubmitAsync(); // nothing to submit
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.AskExpressionAsync(); // no prompt
        await editor.ExpandReferenceAsync(); // not a foreign key
        editor.AskText = (_, _, _) => Task.FromResult<string?>(null);
        await editor.SetSelectedCellsAsync();
        editor.AskText = (_, _, _) => Task.FromResult<string?>("name");
        await editor.JumpToColumnAsync(); // no view listens for the cell
        editor.HasExpansions.ShouldBeFalse();

        // Going to a row with no view listening (and on another page), a local filter cleared, no view name.
        editor.SelectedCells = [];
        editor.AskText = (_, _, _) => Task.FromResult<string?>("4");
        editor.PageSize = 2;
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(2);
        editor.PageSize = 500;
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.AskText = (_, _, _) => Task.FromResult<string?>("a");
        await editor.FilterColumnLocallyAsync();
        editor.HasLocalFilters.ShouldBeTrue();
        editor.AskText = (_, _, _) => Task.FromResult<string?>(" ");
        await editor.FilterColumnLocallyAsync();
        editor.HasLocalFilters.ShouldBeFalse();
        editor.AskText = (_, _, _) => Task.FromResult<string?>(null);
        await editor.SaveViewAsync();
        editor.SavedViews.ShouldBeEmpty();

        // Counting with a broken filter, the last page without paging, a second sort level on the same column.
        editor.Where = "nonsense = 1";
        await editor.CountRowsAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Where = string.Empty;
        editor.PageSize = 0;
        await editor.LastPageAsync();
        await editor.ToggleSortAsync("name");
        await editor.ToggleSortAsync("name", add: true);
        editor.Sort.ShouldBe([new Tools.Editing.SortKey("name", Descending: true)]); // the level is replaced, not added twice
        await editor.ToggleSortAsync("name");
        await editor.ToggleSortAsync("name");

        // A key that is not unique: an update touching two rows is refused.
        await editor.ReloadAsync();
        editor.AskText = (_, _, _) => Task.FromResult<string?>("name");
        await editor.ChooseKeyAsync();
        await editor.Loaded();
        editor.SetCell(editor.Rows.First(r => (int)r[0]! == 1), 2, "9");
        editor.Confirm = (_, _) => Task.FromResult(true);
        await editor.SubmitAsync();
        editor.Status.ShouldBe(string.Format(T("Table.TooManyRows"), "UPDATE ed_unit_paths.t SET n = '9' WHERE name = 'a'"));

        // A view cannot be edited: batch edits say so.
        var view = new TableEditorViewModel(h.Services, editor.Source, new TableRef("ed_unit_paths", "v"));
        await view.ReloadAsync();
        view.CanEdit.ShouldBeFalse();
        view.SelectedCells = [(view.Rows[0], 1)];
        await view.SetSelectedCellsAsync();
        view.TransformCells(t => t);
        view.StatusIsError.ShouldBeTrue();

        // Text view before anything was read; hints and expansion when every foreign key is NULL.
        var empty = new TableEditorViewModel(h.Services, Nowhere, new TableRef(null, "t")) { IsTextView = true };
        empty.TextView.Trim().ShouldBeEmpty();
        h.Services.Settings.Current.DataEditor.ShowHints = true;
        var pets = new TableEditorViewModel(h.Services, editor.Source, new TableRef("ed_unit_paths", "pets"));
        await pets.ReloadAsync();
        pets.SelectedCells = [(pets.Rows[0], 1)];
        await pets.ExpandReferenceAsync();
        pets.Columns.Select(c => c.Name).ShouldContain("owner_id→name");
        pets.Rows[0].Row.Values[^1].ShouldBeNull();
        pets.SelectedCells = [(pets.Rows[0], pets.Columns.Single(c => c.Name == "owner_id→name").Ordinal)];
        await pets.ExpandCurrentColumnAsync(); // an expanded column does not expand again
        await pets.CollapseAsync();
        await pets.CollapseAsync(); // nothing left
        pets.HasExpansions.ShouldBeFalse();
    }

    [AvaloniaFact]
    public async Task Export_and_import_dialogs_without_a_file_picker_or_twice_started()
    {
        using var h = new Harness();
        var request = new ExportRequest(Nowhere, "t", [new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "text" }], _ => AsyncEnumerable.Empty<object?[]>());
        var export = new ExportViewModel(h.Services, request);
        var path = export.FilePath;
        await export.BrowseAsync();
        export.PickFile = _ => Task.FromResult<string?>(null);
        await export.BrowseAsync();
        export.FilePath.ShouldBe(path);
        var import = new ImportViewModel(h.Services, Nowhere, null, "t");
        await import.BrowseAsync();
        import.PickFile = _ => Task.FromResult<string?>(null);
        await import.BrowseAsync();
        import.FilePath.ShouldBeEmpty();
        ImportViewModel.TargetOf("a.").ShouldBeNull();
        ImportViewModel.TargetOf("").ShouldBeNull();
    }
    [AvaloniaFact]
    public async Task Listeners_maps_type_lines_and_the_value_panel_take_every_kind_of_cell()
    {
        var (h, source, editor) = await Loaded("ed_unit_listen", """
            UPDATE ed_unit_listen.t SET name = NULL WHERE id = 1;
            UPDATE ed_unit_listen.t SET name = 'GEOMETRYCOLLECTION EMPTY' WHERE id = 2;
            UPDATE ed_unit_listen.t SET name = 'POINT (1 2)' WHERE id = 3;
            COMMENT ON COLUMN ed_unit_listen.t.name IS 'the name';
            """);
        using var _ = h;

        // Cells: an untouched NULL given a value of another type, or text, is an edit.
        editor.Rows[0][1] = "typed";
        editor.Rows[2][2] = 4.5m;
        editor.HasChanges.ShouldBeTrue();
        editor.RevertAll();

        // A dropped file and the export go to whoever listens, every time.
        var imported = new List<string>();
        editor.ImportFile("before.csv");
        editor.ImportFileRequested += (_, path) => imported.Add(path);
        editor.ImportFile("rows.csv");
        imported.ShouldBe(["rows.csv"]);
        var exports = new List<ExportRequest>();
        editor.Export();
        editor.ExportRequested += (_, request) => exports.Add(request);
        editor.Export();
        editor.Export();
        exports.Count.ShouldBe(2);
        exports[0].Columns.Select(c => c.Ordinal).ShouldBe([0, 1, 2, 3, 4, 5, 6]);

        // Wrapping needs a current column the manager knows.
        editor.SelectedCells = [];
        editor.ToggleWrapCurrentColumn();
        editor.SelectedCells = [(editor.Rows[0], 99)];
        editor.ToggleWrapCurrentColumn();
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.ToggleWrapCurrentColumn();
        editor.Wraps(1).ShouldBeTrue();

        // The map takes the current column when one of its values is a shape (a NULL and an empty collection are not).
        GeoMapViewModel? map = null;
        editor.MapRequested += (_, m) => map = m;
        editor.SelectedRows = [];
        editor.ShowOnMap();
        map.ShouldNotBeNull().Description.ShouldContain("name");
        map = null;
        editor.SelectedCells = [];
        editor.ShowOnMap(); // no current column: the first spatial column, or latitude and longitude, of which there are none
        map.ShouldBeNull();
        editor.SelectedCells = [(editor.Rows[0], 0)];
        map = null;
        editor.ShowOnMap();
        map.ShouldBeNull("no shape in the id column and no spatial or latitude column");

        // The type line: with the column's comment, and for a column added after the model was read.
        editor.Panel = EditorPanel.References;
        await Until(() => editor.TypeLineOf("name").EndsWith("the name", StringComparison.Ordinal), "the column comment");
        editor.TypeLineOf("id").ShouldBe(editor.Columns[0].TypeName);
        await h.RunSql(source, "ALTER TABLE ed_unit_listen.t ADD COLUMN added int;");
        await editor.ReloadAsync();
        editor.TypeLineOf("added").ShouldBe(editor.Columns.Single(c => c.Name == "added").TypeName);

        // A relation the metadata has no table for (a sequence read as rows) has no model: its type lines have no comments.
        await h.RunSql(source, "CREATE SEQUENCE ed_unit_listen.counter;");
        var sequence = new TableEditorViewModel(h.Services, source, new TableRef("ed_unit_listen", "counter"));
        await sequence.ReloadAsync();
        sequence.Rows.ShouldHaveSingleItem();
        sequence.TypeLineOf("last_value").ShouldBe(sequence.Columns[0].TypeName);
        await sequence.CloseConnectionAsync();

        // Without shapes in the current column, the map takes the first spatial column.
        await h.RunSql(source, """
            CREATE DOMAIN ed_unit_listen.geometry_text AS text;
            CREATE TABLE ed_unit_listen.places (id int PRIMARY KEY, shape ed_unit_listen.geometry_text);
            INSERT INTO ed_unit_listen.places VALUES (1, 'POINT (1 2)');
            """);
        h.Services.Settings.Current.DataEditor.MapUrl = Tools.Values.GeoColumns.DefaultMapUrl;
        var places = new TableEditorViewModel(h.Services, source, new TableRef("ed_unit_listen", "places"));
        await places.ReloadAsync();
        GeoMapViewModel? placed = null;
        places.MapRequested += (_, m) => placed = m;
        places.SelectedCells = [(places.Rows[0], 0)];
        places.ShowOnMap();
        placed.ShouldNotBeNull().Description.ShouldContain("shape");
        await places.CloseConnectionAsync();

        // The value panel: highlighting and trees of NULLs and values, SET members without a cell or on read-only cells.
        var panel = editor.Value;
        editor.Panel = EditorPanel.Value;
        var member = new SetMember(panel, "red", false);
        member.IsChecked = true; // no cell
        editor.SelectedCells = [(editor.Rows[0], 1)];
        editor.SelectionChanged();
        panel.Language = Tools.Values.CodeLanguage.Json;
        panel.View = ValueView.Tree;
        panel.View = ValueView.Highlighted;
        editor.SelectedCells = [(editor.Rows[2], 1)];
        editor.SelectionChanged();
        panel.Language = Tools.Values.CodeLanguage.Css;
        panel.View = ValueView.Tree;
        panel.View = ValueView.Highlighted;
        member.IsChecked = false;
        editor.Rows[2][1].ShouldBe(string.Empty, "the ticked members (none) became the value");
        editor.RevertAll();
        editor.SelectedCells = [(editor.Rows[2], 6)];
        editor.SelectionChanged();
        member.IsChecked = true; // generated: read-only
        editor.HasChanges.ShouldBeFalse();

        // An import that ran can be cancelled afterwards (nothing left to stop).
        var csv = Path.Combine(h.Root, "rows.csv");
        File.WriteAllText(csv, "id,name\n10,ten\n");
        var import = new ImportViewModel(h.Services, source, "ed_unit_listen", "t") { FilePath = csv };
        await import.LoadAsync();
        await import.ImportAsync();
        import.Cancel();
        new ImportViewModel(h.Services, source, "ed_unit_listen", "t").TableName.ShouldBe("ed_unit_listen.t");
        await editor.CloseConnectionAsync();
    }

    [AvaloniaFact]
    public void Export_options_and_CSV_rows_take_every_setting()
    {
        using var h = new Harness();
        var request = new ExportRequest(Nowhere, "t", [new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "text" }], _ => AsyncEnumerable.Empty<object?[]>());
        var export = new ExportViewModel(h.Services, request) { LineEnding = "LF", DateFormat = "yyyy", TableName = "named" };
        var options = export.Options().ShouldNotBeNull();
        options.LineEnding.ShouldBe("\n");
        options.DateTimeFormat.ShouldBe("yyyy");
        options.TableName.ShouldBe("named");
        var many = new ExportViewModel(h.Services, request with { More = [request] }) { TableName = "named", DateFormat = string.Empty, LineEnding = "CRLF" };
        many.Options().ShouldNotBeNull().TableName.ShouldBe("t", "several tables keep their own names");
        new ExportViewModel(h.Services, request) { TableName = string.Empty }.Options().ShouldNotBeNull().TableName.ShouldBe("t");

        var changes = 0;
        var row = new CsvRow(["a"], () => changes++);
        row[0] = "b"; // nobody listening
        var raised = new List<string?>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        row[0] = "c";
        row[0] = "c";
        raised.ShouldBe(["Item[]"]);
        changes.ShouldBe(2);
    }

    [AvaloniaFact]
    [Feature("GRID-0037", "GRID-0001", "GRID-0075", "GRID-0130")]
    public async Task Going_finding_comparing_and_bulk_updates_handle_their_edges()
    {
        var (h, _, editor) = await Loaded("ed_unit_edges");
        using var _h = h;
        var requested = new List<(GridRow Row, int Column)>();
        editor.CellRequested += (_, cell) => requested.Add(cell);

        // Going to a row: without a current cell the first column, with one that column; a row on an earlier page;
        // rows added locally are not counted.
        editor.AddRow();
        editor.SelectedCells = [];
        editor.AskText = (_, _, _) => Task.FromResult<string?>("2");
        await editor.GoToRowAsync();
        requested[^1].Column.ShouldBe(editor.VisibleColumns[0].Ordinal);
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.GoToRowAsync();
        requested[^1].Column.ShouldBe(1);
        editor.RevertAll();
        editor.PageSize = 1;
        editor.AskText = (_, _, _) => Task.FromResult<string?>("3");
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(2);
        editor.AskText = (_, _, _) => Task.FromResult<string?>("1");
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(0);
        editor.PageSize = 500;
        await editor.ReloadAsync();
        var bare = new TableEditorViewModel(h.Services, Nowhere, new TableRef(null, "t")) { AskText = (_, _, _) => Task.FromResult<string?>("1") };
        await bare.GoToRowAsync();
        bare.StatusIsError.ShouldBeTrue("no rows read: there is no first row");

        // Finding: a pattern that is no regular expression; within the selected cells only.
        editor.FindRegex = true;
        editor.FindText = "(";
        editor.FindNext();
        editor.FindStatus.ShouldBe(T("Table.BadPattern"));
        editor.FindRegex = false;
        editor.FindText = "b";
        editor.SelectedCells = [(editor.Rows[1], 1)];
        editor.FindInSelection = true;
        editor.FindNext();
        editor.FindStatus.ShouldBeNull();
        editor.FindInSelection = false;

        // Comparing with a table named with or without its schema, with nobody listening, then with a listener.
        editor.AskText = (_, _, _) => Task.FromResult<string?>("other");
        await editor.CompareWithAsync();
        var compared = new List<TableRef>();
        editor.CompareRequested += (_, table) => compared.Add(table);
        await editor.CompareWithAsync();
        editor.AskText = (_, _, _) => Task.FromResult<string?>("elsewhere.other");
        await editor.CompareWithAsync();
        compared.ShouldBe([new TableRef("ed_unit_edges", "other"), new TableRef("elsewhere", "other")]);

        // Maps and the XML editor need a current row and column (and maps something to open them).
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.OpenOnlineMapAsync();
        await editor.OpenXmlEditorAsync(); // nobody to show it
        XmlEditorViewModel? xml = null;
        editor.XmlEditorRequested += (_, document) => xml = document;
        await editor.OpenXmlEditorAsync();
        xml.ShouldNotBeNull();
        editor.Launch = _ => throw new InvalidOperationException("nothing to open");
        editor.SelectedCells = [];
        editor.SelectedRows = [];
        await editor.OpenOnlineMapAsync();
        await editor.OpenXmlEditorAsync();
        editor.SelectedRows = [editor.Rows[0]];
        await editor.OpenOnlineMapAsync();
        await editor.OpenXmlEditorAsync();

        // A bulk update the server refuses says why; nothing is estimated without a connection.
        editor.BulkColumn = "n";
        editor.BulkIsExpression = true;
        editor.BulkValue = "no_such_function()";
        await editor.RunBulkAsync();
        editor.BulkStatusIsError.ShouldBeTrue();
        (await bare.EstimateBulkAsync()).ShouldBeNull();
        bare.Launch = _ => Task.FromResult(true);
        await bare.OpenRowsInAsync(Dude.Tools.Export.ExportFormat.Csv); // no rows read: an empty file
        editor.BulkValue = "7";
        editor.BulkIsExpression = false;
        await editor.RunBulkAsync();
        editor.BulkStatusIsError.ShouldBeFalse(editor.BulkStatus);
        editor.BulkColumn = null;
        await editor.RunBulkAsync(); // no column: nothing to run
    }

    [AvaloniaFact]
    [Feature("GRID-0075")]
    public async Task Expressions_ragged_pastes_and_rows_gone_from_the_server()
    {
        var (h, source, editor) = await Loaded("ed_unit_edges");
        using var _ = h;

        // An editor that cannot edit (nothing read yet) asks for no expression and runs no bulk update.
        var unread = new TableEditorViewModel(h.Services, Nowhere, new TableRef(null, "t")) { AskText = (_, _, _) => throw new InvalidOperationException("not asked"), BulkColumn = "n" };
        await unread.AskExpressionAsync();
        await unread.RunBulkAsync();
        unread.Status.ShouldNotBeNull();

        // The expression prompt: nobody to ask, then a cell without an edit, a cell with a value and one with an
        // expression (offered as the starting text); cancelling sets nothing.
        editor.SelectedCells = [];
        await editor.AskExpressionAsync();
        var row = editor.Rows.First(r => (int)r[0]! == 1);
        editor.SelectedCells = [(row, 1)];
        await editor.AskExpressionAsync();
        var offered = new List<string>();
        var answers = new Queue<string?>(["upper('x')", null, "lower('y')"]);
        editor.AskText = (_, text, _) =>
        {
            offered.Add(text);
            return Task.FromResult(answers.Dequeue());
        };
        await editor.AskExpressionAsync();
        await editor.AskExpressionAsync();
        editor.SetCell(row, 2, "7");
        editor.SelectedCells = [(row, 2)];
        await editor.AskExpressionAsync();
        offered.ShouldBe([string.Empty, "upper('x')", string.Empty]);
        editor.RevertAll();

        // A paste with a short line: the missing cells stay as they are.
        editor.SelectedCells = [(row, 1)];
        editor.Paste("p\tq\nr");
        editor.HasChanges.ShouldBeTrue();
        editor.RevertAll();

        // A row deleted on the server meanwhile: the update finds nothing; then a server error.
        await h.RunSql(source, "DELETE FROM ed_unit_edges.t WHERE id = 3");
        editor.SetCell(editor.Rows.First(r => (int)r[0]! == 3), 1, "gone");
        editor.Confirm = (_, _) => Task.FromResult(true);
        await editor.SubmitAsync();
        editor.Status.ShouldStartWith(T("Table.RowGone").Split('{')[0]);
        editor.RevertAll();
        editor.SetCell(editor.Rows.First(r => (int)r[0]! == 1), 2, "not a number");
        await editor.SubmitAsync();
        editor.StatusIsError.ShouldBeTrue();
        editor.Status.ShouldContain("numeric");
    }

    [AvaloniaFact]
    [Feature("GRID-0075")]
    public async Task Find_and_replace_skip_empty_cells_and_go_to_row_pages_only_when_needed()
    {
        var (h, _, editor) = await Loaded("ed_unit_find");
        using var _ = h;

        // Rows filtered by the find: cells without a value never match.
        editor.FindText = "a";
        editor.FindFilterRows = true;
        editor.FindFilterRows = false;

        // Replace in every shown cell, then only in the selection the find keeps to.
        editor.ReplaceText = "z";
        editor.ReplaceAll();
        editor.RevertAll();
        editor.SelectedCells = [(editor.Rows[0], 1), (editor.Rows[2], 1)];
        editor.FindInSelection = true;
        editor.ReplaceAll();
        editor.Rows[0][1].ShouldBe("z");
        editor.RevertAll();
        editor.FindInSelection = false;

        // Go to a row: on a later page, back on an earlier one, on the shown page, and without paging.
        editor.PageSize = 2;
        await editor.ReloadAsync();
        var answers = new Queue<string?>(["3", "1", "2", "3"]);
        editor.AskText = (_, _, _) => Task.FromResult(answers.Dequeue());
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(2);
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(0);
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(0);
        editor.PageSize = 0;
        await editor.ReloadAsync();
        await editor.GoToRowAsync();
        editor.Offset.ShouldBe(0);
    }

    [AvaloniaFact]
    [Feature("GRID-0075")]
    public async Task Maps_csv_loads_and_the_xml_editor_at_their_edges()
    {
        var (h, source, editor) = await Loaded("ed_unit_geo", """
            CREATE TABLE ed_unit_geo.places (id int PRIMARY KEY, latitude double precision, longitude double precision);
            INSERT INTO ed_unit_geo.places VALUES (1, 46.5, 6.6), (2, NULL, NULL);
            """);
        using var _ = h;

        // The online map: nobody to launch it, no row, a row without a cell, a value that is no point.
        await editor.OpenOnlineMapAsync();
        var launched = new List<string>();
        editor.Launch = url =>
        {
            launched.Add(url);
            return Task.FromResult(true);
        };
        editor.SelectedCells = [];
        editor.SelectedRows = [];
        await editor.OpenOnlineMapAsync();
        editor.SelectedRows = [editor.Rows[0]];
        await editor.OpenOnlineMapAsync();
        editor.SelectedCells = [(editor.Rows[0], 1)];
        await editor.OpenOnlineMapAsync();
        editor.Status.ShouldBe(T("Table.MapNothing"));
        launched.ShouldBeEmpty();

        // A table with latitude and longitude columns: a row with a point opens the map, one without says so.
        h.Services.Settings.Current.DataEditor.MapUrl = Tools.Values.GeoColumns.DefaultMapUrl;
        var places = new TableEditorViewModel(h.Services, source, new TableRef("ed_unit_geo", "places")) { Launch = editor.Launch };
        await places.ReloadAsync();
        places.SelectedCells = [(places.Rows.First(r => (int)r[0]! == 1), 0)];
        await places.OpenOnlineMapAsync();
        launched.ShouldHaveSingleItem().ShouldContain("46.5");
        places.SelectedCells = [(places.Rows.First(r => (int)r[0]! == 2), 0)];
        await places.OpenOnlineMapAsync();
        places.Status.ShouldBe(T("Table.MapNothing"));

        // Loading CSV rows: not where rows cannot be added, nobody to pick the file, no file picked.
        using var nowhere = new Harness();
        await new TableEditorViewModel(nowhere.Services, Nowhere, new TableRef(null, "t")).LoadCsvAsync();
        await editor.LoadCsvAsync();
        editor.PickFile = _ => Task.FromResult<string?>(null);
        await editor.LoadCsvAsync();
        editor.HasChanges.ShouldBeFalse();

        // The XML editor on an empty cell and on a value.
        var opened = new List<XmlEditorViewModel>();
        editor.XmlEditorRequested += (_, xml) => opened.Add(xml);
        editor.SelectedCells = [(editor.Rows.First(r => (int)r[0]! == 3), 1)];
        await editor.OpenXmlEditorAsync();
        editor.SelectedCells = [(editor.Rows.First(r => (int)r[0]! == 1), 1)];
        await editor.OpenXmlEditorAsync();
        opened.Select(x => x.Text).ShouldBe([string.Empty, "a"]);
    }
}
