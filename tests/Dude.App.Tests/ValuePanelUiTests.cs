using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The value panel and the record view, operated as a user does.</summary>
[Collection(PostgresUiCollection.Name)]
public class ValuePanelUiTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAQAAAAECAIAAAAmkwkpAAAAEElEQVR4nGP4H6ABRwzEcQBvIhdxVjvtSQAAAABJRU5ErkJggg==";

    private static async Task<DataSource> Setup(Harness h, PostgresUi pg)
    {
        var source = pg.Add(h);
        await h.RunSql(source, $$"""
            DROP SCHEMA IF EXISTS ed_values CASCADE;
            CREATE SCHEMA ed_values;
            CREATE TABLE ed_values.cells (id serial PRIMARY KEY, txt text, doc jsonb, x xml, data bytea, pic bytea, born bigint, tags text[], flag boolean);
            INSERT INTO ed_values.cells (txt, doc, x, data, pic, born, tags, flag) VALUES
              ('hello', '{"a": 1}', '<a><b/></a>', '\x48656c6c6f', decode('{{Png}}', 'base64'), 1700000000, '{a,b}', true);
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

    [AvaloniaFact]
    [Feature("DATA-0067")]
    public async Task Values_are_saved_to_files_and_read_from_them()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg);
        var editor = await u.OpenTable(h, "ed_values", "cells");
        var grid = h.Grid();
        var panel = editor.Value;
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "values")).FullName;
        u.ClickCell(grid, 0, "txt");
        u.Toggle(T("Table.ValuePanel"));

        // No file dialog, or the dialog cancelled: nothing is written or read.
        editor.PickFile = null;
        u.Button(T("Value.SaveFile"));
        u.Button(T("Value.LoadFile"));
        panel.FileStatus.ShouldBeNull();
        editor.PickFile = _ => Task.FromResult<string?>(null);
        u.Button(T("Value.SaveFile"));
        u.Button(T("Value.LoadFile"));
        panel.FileStatus.ShouldBeNull();

        // Text is written as text, bytes as they are; and read back the same way.
        var answer = Path.Combine(folder, "txt.txt");
        editor.PickFile = _ => Task.FromResult<string?>(answer);
        u.Button(T("Value.SaveFile"));
        await Until(() => panel.FileStatus is not null, "the saved text");
        File.ReadAllText(answer).ShouldBe("hello");
        File.WriteAllText(answer, "from a file");
        u.Button(T("Value.LoadFile"));
        await Until(() => editor.Rows[0][1] as string == "from a file", "the loaded text");
        u.ClickCell(grid, 0, "data");
        answer = Path.Combine(folder, "data.bin");
        u.Button(T("Value.SaveFile"));
        await Until(() => File.Exists(answer), "the saved bytes");
        File.ReadAllBytes(answer).ShouldBe("Hello"u8.ToArray());
        File.WriteAllBytes(answer, [1, 2, 3]);
        u.Button(T("Value.LoadFile"));
        await Until(() => editor.Rows[0][4] is byte[] { Length: 3 }, "the loaded bytes");

        // A NULL has nothing to save.
        u.ClickCell(grid, 0, "txt");
        u.Button(T("Value.SetNull"));
        answer = Path.Combine(folder, "null.txt");
        u.Button(T("Value.SaveFile"));
        File.Exists(answer).ShouldBeFalse();

        // XML that is not well formed is not applied.
        u.ClickCell(grid, 0, "x");
        u.TypeInto(Box(u, "Value.Text"), "<a>");
        u.Button(T("Value.Apply"));
        panel.Problem.ShouldNotBeNull();

        // An image cannot be set to NULL from the panel.
        u.ClickCell(grid, 0, "pic");
        panel.CanApply.ShouldBeFalse();
        panel.SetNull();
        editor.Rows[0][5].ShouldNotBeNull();
        editor.RevertAll();
    }

    [AvaloniaFact]
    [Feature("DATA-0067", "GRID-0055", "GRID-0062", "GRID-0149", "GRID-0065", "GRID-0171", "GRID-0131", "GRID-0061", "GRID-0173", "GRID-0172", "GRID-0063", "GRID-0241", "GRID-0165", "DATA-0006", "DATA-0030", "DATA-0034", "DATA-0065", "DATA-0066", "DATA-0026", "DATA-0048", "DATA-0053", "DATA-0082", "DATA-0046")]
    public async Task The_value_panel_shows_and_edits_text_JSON_XML_binary_images_times_and_arrays()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg);
        var editor = await u.OpenTable(h, "ed_values", "cells");
        var grid = h.Grid();
        var panel = editor.Value;

        // Text: edit, apply, NULL.
        u.ClickCell(grid, 0, "txt");
        u.Toggle(T("Table.ValuePanel"));
        panel.Header.ShouldStartWith("txt · text");
        panel.View.ShouldBe(ValueView.Text);
        panel.Text.ShouldBe("hello");
        h.Screenshot("71-value-panel-text");
        u.TypeInto(Box(u, "Value.Text"), "a longer text\nwith two lines");
        u.Button(T("Value.Apply"));
        editor.Rows[0][1].ShouldBe("a longer text\nwith two lines");
        u.Button(T("Value.SetNull"));
        editor.Rows[0][1].ShouldBeNull();

        // JSON: shown indented, checked, formatted and applied.
        u.ClickCell(grid, 0, "doc");
        panel.View.ShouldBe(ValueView.Json);
        panel.Text.ShouldBe("{\n  \"a\": 1\n}".ReplaceLineEndings());
        u.TypeInto(Box(u, "Value.Text"), "{\"b\": [1, 2");
        u.Button(T("Value.Format"));
        panel.Problem.ShouldNotBeNull();
        u.Button(T("Value.Apply"));
        editor.Rows[0][2].ShouldBe("{\"a\": 1}");
        u.TypeInto(Box(u, "Value.Text"), "{\"b\":[1,2]}");
        u.Button(T("Value.Format"));
        panel.Problem.ShouldBeNull();
        panel.Text.ShouldContain("\n");
        u.Button(T("Value.Apply"));
        editor.Rows[0][2].ShouldBe(panel.Text);
        h.Screenshot("72-value-panel-json");
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Text"));
        panel.View.ShouldBe(ValueView.Text);

        // XML.
        u.ClickCell(grid, 0, "x");
        panel.View.ShouldBe(ValueView.Xml);
        panel.Text.ShouldBe("<a>\n  <b />\n</a>".ReplaceLineEndings());
        u.TypeInto(Box(u, "Value.Text"), "<a><c>1</c></a>");
        u.Button(T("Value.Format"));
        panel.Text.ShouldContain("  <c>1</c>");

        // Binary: a hex dump, hex editing, and the bytes as text in an encoding.
        u.ClickCell(grid, 0, "data");
        panel.View.ShouldBe(ValueView.Hex);
        panel.HexDump.ShouldContain("|Hello|");
        u.TypeInto(Box(u, "Value.HexEdit"), "zz");
        u.Button(T("Value.Apply"));
        panel.Problem.ShouldBe(T("Value.BadHex"));
        u.TypeInto(Box(u, "Value.HexEdit"), "41 42 43");
        u.Button(T("Value.Apply"));
        editor.Rows[0][4].ShouldBe(new byte[] { 0x41, 0x42, 0x43 });
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Encoded"));
        panel.Text.ShouldBe("ABC");
        u.Pick(T("Value.Encoding"), "Latin-1");
        u.TypeInto(Box(u, "Value.Text"), "é");
        u.Button(T("Value.Apply"));
        editor.Rows[0][4].ShouldBe(new byte[] { 0xE9 });

        // An image, and a number read as a UNIX time.
        u.ClickCell(grid, 0, "pic");
        panel.View.ShouldBe(ValueView.Image);
        h.EditorView().GetVisualDescendants().OfType<Image>().First(i => i.IsEffectivelyVisible).Source.ShouldNotBeNull();
        h.Screenshot("73-value-panel-image");
        u.ClickCell(grid, 0, "born");
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.UnixTime"));
        panel.UnixText.ShouldNotBeNull().ShouldStartWith("2023-11-14 22:13:20 UTC");

        // Arrays: items edited one by one.
        u.ClickCell(grid, 0, "tags");
        panel.View.ShouldBe(ValueView.Array);
        panel.Items.Select(i => i.Text).ShouldBe(["a", "b"]);
        u.Button(T("Value.AddItem"));
        var boxes = h.EditorView().GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == T("Value.Item")).ToList();
        u.TypeInto(boxes[^1], "c d");
        u.Click(h.EditorView().GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == T("Value.RemoveItem")));
        panel.Items.Select(i => i.Text).ShouldBe(["b", "c d"]);
        u.Button(T("Value.Apply"));
        editor.Rows[0][7].ShouldBe("{b,\"c d\"}");
        panel.Items.Select(i => i.Text).ShouldBe(["b", "c d"]); // the staged text reads back as items
        panel.SelectedView.ShouldBe(ValueView.Array);
        h.Screenshot("74-value-panel-array");

        // Saved as typed values.
        u.Button(T("Table.Submit"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        (await Scalar(h, source, "SELECT encode(data, 'hex') || ' ' || array_to_string(tags, '|') || ' ' || (doc->'b'->>1) FROM ed_values.cells")).ShouldBe("e9 b|c d 2");

        // Shift+Enter in the grid shows and hides the panel.
        u.ClickCell(h.Grid(), 0, "txt");
        u.Press(PhysicalKey.Enter, RawInputModifiers.Shift);
        editor.IsValuePanelOpen.ShouldBeFalse();
        u.Press(PhysicalKey.Enter, RawInputModifiers.Shift);
        editor.IsValuePanelOpen.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("DATA-0067", "GRID-0062", "GRID-0061")]
    public async Task Nulls_and_text_that_is_no_array_show_empty_and_without_a_cell_the_panel_changes_nothing()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg);
        await h.RunSql(source, "INSERT INTO ed_values.cells (tags) VALUES ('{x,NULL}');");
        var editor = await u.OpenTable(h, "ed_values", "cells");
        var grid = h.Grid();
        var panel = editor.Value;

        // Before the panel follows a cell, it has nothing to load, to set to NULL or to look up.
        editor.PickFile = _ => throw new InvalidOperationException("no file is asked for");
        await panel.LoadFromFileAsync();
        panel.SetNull();
        panel.LookupFilter = "x";
        panel.HasLookup.ShouldBeFalse();
        editor.HasChanges.ShouldBeFalse();

        // A picture cannot be loaded from a file in the panel.
        u.ClickCell(grid, 0, "pic");
        u.Toggle(T("Table.ValuePanel"));
        panel.CanApply.ShouldBeFalse();
        await panel.LoadFromFileAsync();
        editor.HasChanges.ShouldBeFalse();

        // NULL bytes read as no text in an encoding; an array with a NULL item; a NULL array has no items.
        u.ClickCell(grid, 1, "data");
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Encoded"));
        panel.Text.ShouldBeEmpty();
        u.ClickCell(grid, 1, "tags");
        panel.Items.Select(i => i.Text).ShouldBe(["x", null]);
        u.Button(T("Value.SetNull"));
        panel.Items.ShouldBeEmpty();

        // Text typed into an array that is no array reads back as no items.
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Text"));
        u.TypeInto(Box(u, "Value.Text"), "not an array");
        u.Button(T("Value.Apply"));
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Array"));
        panel.Items.ShouldBeEmpty();
        editor.RevertAll();

        // A yes/no value reads as text.
        u.ClickCell(grid, 0, "flag");
        panel.Views.ShouldBe([ValueView.Text]);
    }

    [AvaloniaFact]
    [Feature("GRID-0040", "GRID-0148", "GRID-0240", "GRID-0130", "DATA-0061", "DATA-0046")]
    public async Task The_record_view_edits_every_column_of_the_current_row()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg);
        var editor = await u.OpenTable(h, "ed_values", "cells");
        u.ClickCell(h.Grid(), 0, "txt");
        u.Toggle(T("Table.Record"));
        editor.Value.Fields.Select(f => f.Name).ShouldBe(["id", "txt", "doc", "x", "data", "pic", "born", "tags", "flag"]);
        h.Screenshot("75-record-view");
        u.TypeInto(u.Find<TextBox>("txt"), "from the form");
        u.Click(u.Find<TextBox>("born"));
        editor.Rows[0][1].ShouldBe("from the form");
        u.TypeInto(u.Find<TextBox>("born"), "42");
        u.Click(u.Find<TextBox>("txt"));
        editor.Rows[0][6].ShouldBe("42");
        editor.Value.Fields.Single(f => f.Name == "born").Text.ShouldBe("42");
        u.Button(T("Table.RevertAll"));
        editor.Value.Fields.Single(f => f.Name == "txt").Text.ShouldBe("hello");
        u.Button(T("Table.ClosePanel"));
        editor.IsPanelOpen.ShouldBeFalse();
    }
}
