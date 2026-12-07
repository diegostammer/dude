using Avalonia.Headless.XUnit;
using Dude.App.Controls;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Shouldly;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Odd inputs of the data editor's pieces: converters, SVG, grid looks, value panel fields, tables without a schema.</summary>
[Collection(PostgresUiCollection.Name)]
public sealed class DataEditorCoverageTests(PostgresUi pg) : IAsyncDisposable
{
    public async ValueTask DisposeAsync() => await GridUserExtensions.DropTestSchemas(pg);

    [AvaloniaFact]
    public void Every_enum_shown_in_lists_has_a_label()
    {
        Type[] enums = [typeof(Tools.Values.BinaryEncoding), typeof(Tools.Export.BinaryFormat), typeof(ValueView), typeof(Tools.Grid.DisplayFormat), typeof(Tools.Export.ExportFormat),
            typeof(Tools.Values.CodeLanguage), typeof(Core.Settings.GridDoubleClick), typeof(Core.Settings.PagerPlace)];
        foreach (var value in enums.SelectMany(e => Enum.GetValues(e).Cast<object>()))
        {
            DataConverters.Text(value).ShouldNotBeNullOrEmpty();
        }

        DataConverters.Text(null).ShouldBeEmpty();
        DataConverters.Text(42).ShouldBe("42");
        DataConverters.Text(Tools.Export.ExportFormat.Csv).ShouldBe("CSV");
        DataConverters.Text(new Silent()).ShouldBeEmpty();
    }

    /// <summary>An object whose text is null.</summary>
    private sealed class Silent
    {
        public override string? ToString() => null;
    }

    [AvaloniaFact]
    public void Svg_shapes_without_data_and_odd_transforms_still_draw()
    {
        var image = SvgImage.Load("""
            <svg>
              <path />
              <polyline />
              <g transform="translate() scale() rotate() matrix(1 2) translate(1 2 3) scale(1 2 3)"><rect width="1" height="1" /></g>
            </svg>
            """).ShouldNotBeNull();
        ((Avalonia.Media.DrawingGroup)image.Drawing!).Children.Count.ShouldBe(3); // an empty path, an empty polyline, the group
    }

    [AvaloniaFact]
    public void Columns_get_their_look_by_type()
    {
        var settings = new Core.Settings.DataEditorSettings { ColorByType = true, RightAlignNumbers = true };
        ColumnInfo Of(Type type) => new() { Ordinal = 0, Name = "c", TypeName = "t", ClrType = type };
        foreach (var type in (Type[])[typeof(DateTime), typeof(DateOnly), typeof(DateTimeOffset), typeof(TimeSpan)])
        {
            EditableGrid.LookOf(Of(type), settings)!.Foreground.ShouldBe(Avalonia.Media.Brushes.MediumPurple);
        }

        EditableGrid.LookOf(Of(typeof(bool)), settings)!.Foreground.ShouldBe(Avalonia.Media.Brushes.DarkOrange);
        EditableGrid.LookOf(Of(typeof(int)), settings)!.Alignment.ShouldBe(Avalonia.Media.TextAlignment.Right);
        EditableGrid.LookOf(Of(typeof(string)), settings).ShouldBeNull();
        EditableGrid.LookOf(Of(typeof(int)), new Core.Settings.DataEditorSettings()).ShouldBeNull();
        EditableGrid.LookOf(Of(typeof(int)), new Core.Settings.DataEditorSettings { RightAlignNumbers = true })!.Foreground.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Import_targets_and_blocked_exports()
    {
        ImportViewModel.TargetOf(".t").ShouldBeNull();
        ImportViewModel.TargetOf("s.t").ShouldBe(new TableRef("s", "t"));
        ImportViewModel.TargetOf("t").ShouldBe(new TableRef(null, "t"));
        ImportViewModel.TargetOf("s.").ShouldBeNull();
        MainWindowViewModel.TableOf(new DbObject(ObjectKind.Table, "lone")).ShouldBe(new TableRef(null, "lone"));
        var schema = new DbObject(ObjectKind.Schema, "s");
        MainWindowViewModel.TableOf(schema.Add(new DbObject(ObjectKind.Table, "t"))).ShouldBe(new TableRef("s", "t"));
        var source = new DataSource { Name = "Unit", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None };
        ExportRequest Request() => new(source, "t", [new ColumnInfo { Ordinal = 0, Name = "a", TypeName = "text" }], _ => AsyncEnumerable.Empty<object?[]>());

        // Without a policy the export runs; with exports restricted it is refused.
        using (var free = new Harness())
        {
            var allowed = new ExportViewModel(free.Services, Request()) { FilePath = Path.Combine(free.Root, "t.csv") };
            allowed.Export();
            await ExplorerUserExtensions.Until(() => !allowed.IsRunning, "the export");
            allowed.StatusIsError.ShouldBeFalse(allowed.Status);
        }

        using var h = AdminSecurityUiTests.WithPolicy("""{ "restrictions": ["export"] }""");
        var export = new ExportViewModel(h.Services, Request());
        export.Export();
        export.Status.ShouldBe(PolicyGuard.Blocked(Core.Settings.Restriction.Export));
        export.StatusIsError.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task Cells_fields_and_views_handle_nulls_and_unchanged_values()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, """
            DROP SCHEMA IF EXISTS ed_cov CASCADE;
            CREATE SCHEMA ed_cov;
            CREATE TABLE ed_cov.t (id int PRIMARY KEY, name text, data bytea, twice int GENERATED ALWAYS AS (id * 2) STORED);
            INSERT INTO ed_cov.t (id, name, data) VALUES (1, 'a', '\x01'), (2, NULL, NULL), (3, 'c', NULL), (4, 'd', NULL);
            CREATE TABLE ed_cov.empty (id int PRIMARY KEY);
            """);
        var editor = new TableEditorViewModel(h.Services, source, new TableRef("ed_cov", "t"));
        editor.PageSize = 2;
        await editor.ReloadAsync();
        editor.TotalRows.ShouldBeNull();
        editor.PageText.ShouldContain("?"); // more pages, total unknown
        await editor.CountRowsAsync();
        editor.PageText.ShouldContain("4");
        var empty = new TableEditorViewModel(h.Services, source, new TableRef("ed_cov", "empty"));
        await empty.ReloadAsync();
        empty.PageText.ShouldBe(string.Format(T("Table.PageEmpty"), "0"));

        // Grid cells: NULL to a value, a value to empty text.
        var nullRow = editor.Rows[1];
        nullRow[1] = 5; // a value that is not text
        editor.RevertAll();
        nullRow[1] = "x";
        editor.Rows[0][1] = "";
        editor.HasChanges.ShouldBeTrue();
        editor.RevertAll();

        // Record fields: unchanged text, empty text on NULL, a read-only (generated) field.
        editor.SelectedCells = [(nullRow, 1)];
        editor.Panel = EditorPanel.Record;
        editor.Value.Refresh();
        var name = editor.Value.Fields.Single(f => f.Name == "name");
        name.Text = string.Empty; // NULL stays NULL
        editor.HasChanges.ShouldBeFalse();
        var id = editor.Value.Fields.Single(f => f.Name == "id");
        id.Text = id.Text; // unchanged
        editor.Value.Fields.Single(f => f.Name == "twice").Text = "99";
        editor.HasChanges.ShouldBeFalse();
        name.Text = "named"; // NULL to a value
        editor.HasChanges.ShouldBeTrue();
        editor.RevertAll();
        id.Text = "7";
        editor.HasChanges.ShouldBeTrue();
        editor.RevertAll();

        // The value panel on a NULL text cell: tree and highlighted views, a language chosen; encodings outside the encoded view.
        editor.Panel = EditorPanel.Value;
        editor.SelectedCells = [(editor.Rows[1], 1)];
        editor.Value.Refresh();
        editor.Value.View = ValueView.Tree;
        editor.Value.Tree.ShouldBeEmpty();
        editor.Value.View = ValueView.Highlighted;
        editor.Value.Language = Tools.Values.CodeLanguage.Json;
        editor.Value.Tokens.ShouldBeEmpty();
        editor.SelectedCells = [(editor.Rows[0], 2)];
        editor.Value.Refresh();
        editor.Value.View = ValueView.Hex;
        editor.Value.Encoding = Tools.Values.BinaryEncoding.Latin1;
        editor.Value.View = ValueView.Encoded;
        editor.Value.Encoding = Tools.Values.BinaryEncoding.Utf8;
        editor.Value.Text.ShouldBe("\u0001");
    }

    [AvaloniaFact]
    public async Task Tables_found_without_a_schema_or_without_metadata()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, "DROP TABLE IF EXISTS public.ed_cov_plain; CREATE TABLE public.ed_cov_plain (id int PRIMARY KEY, name text); INSERT INTO public.ed_cov_plain VALUES (1, 'a');");
        try
        {
            // No metadata at all: headers show the type alone.
            var bare = new TableEditorViewModel(h.Services, source, new TableRef(null, "ed_cov_plain"));
            await bare.ReloadAsync();
            bare.TypeLineOf("name").ShouldBe("text");

            // Metadata of an engine without schemas: the table is found by its name alone.
            var root = new DbObject(ObjectKind.Database, "shop");
            var table = root.Add(new DbObject(ObjectKind.Table, "ed_cov_plain"));
            root.Add(new DbObject(ObjectKind.View, "other"));
            var found = new TableEditorViewModel(h.Services, source, new TableRef(null, "ed_cov_plain"), () => root);
            await found.ReloadAsync();
            found.Rows.Count.ShouldBe(1);
            found.TypeLineOf("id").ShouldBe("integer");
            table.Kind.ShouldBe(ObjectKind.Table);
        }
        finally
        {
            await h.RunSql(source, "DROP TABLE IF EXISTS public.ed_cov_plain;");
        }
    }

    [AvaloniaFact]
    public async Task Maps_from_a_spatial_column_type_and_without_a_listener()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, """
            DROP SCHEMA IF EXISTS ed_cov_geo CASCADE;
            CREATE SCHEMA ed_cov_geo;
            CREATE DOMAIN ed_cov_geo.geometry AS text;
            CREATE TABLE ed_cov_geo.t (id int PRIMARY KEY, g ed_cov_geo.geometry);
            INSERT INTO ed_cov_geo.t VALUES (1, 'POINT (1 2)'), (2, NULL);
            """);
        var editor = new TableEditorViewModel(h.Services, source, new TableRef("ed_cov_geo", "t"));
        await editor.ReloadAsync();
        editor.ShowOnMap(); // nobody opens the tab
        GeoMapViewModel? opened = null;
        editor.MapRequested += (_, map) => opened = map;
        editor.SelectedRows = [editor.Rows[1]];
        editor.SelectedCells = [(editor.Rows[1], 0)]; // the id column holds no shapes: the spatial column is used
        editor.ShowOnMap();
        opened.ShouldNotBeNull().Description.ShouldBe(string.Format(T("Map.Description"), 0, 1, "g"));
        editor.SelectedRows = [];
        editor.SelectedCells = [];
        editor.ShowOnMap();
        opened.Features.ShouldHaveSingleItem();
        opened.Popup.ShouldBeNull();
        opened.SelectedIndex = 0;
        opened.Popup.ShouldBe(opened.Features[0]);
        opened.ObjectKey.ShouldBe(opened.Id);
        h.ViewModel.Creators[GeoMapViewModel.KindName](opened.Id).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => new GeoMapViewModel("t", "d", null!, h.Services));
        ShapeMap.HitTest([], new Avalonia.Size(10, 10), default).ShouldBeNull();
        var point = Dude.Tools.Values.Geometry.Parse("POINT(1 2)")!.Select(s => new MapShape(s, false)).ToList();
        ShapeMap.HitTest(point, new Avalonia.Size(100, 100), new Avalonia.Point(-500, -500)).ShouldBeNull("far from the only point");
        new ShapeMap { SelectedIndex = 2 }.SelectedIndex.ShouldBe(2);
    }
}
