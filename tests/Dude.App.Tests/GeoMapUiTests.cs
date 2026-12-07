using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Tools.Values;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The map of spatial values as a user works with it: longitudes and latitudes on DUDE's own vector map, zoomed and
/// moved; tile layers from the user's tile servers added, ordered, hidden and removed; tiles that fail to load.
/// </summary>
public class GeoMapUiTests
{
    public static GeoFeature Point(double longitude, double latitude, string name) =>
        new([new Shape(ShapeKind.Point, [[(longitude, latitude)]])], [$"name: {name}"]);

    private static GeoMapViewModel Open(Harness h, params GeoFeature[] features)
    {
        var map = new GeoMapViewModel("Map of cities", "cities", features, h.Services);
        h.ViewModel.Factory.OpenDocument(map);
        Harness.Pump();
        return map;
    }

    private static ShapeMap MapOf(Harness h) =>
        h.Window.GetVisualDescendants().OfType<ShapeMap>().Single(m => m.IsEffectivelyVisible && m.FindAncestorOfType<GeoMapView>() is not null);

    /// <summary>The tiles of a layer the map shows now.</summary>
    private static HashSet<(int Z, int X, int Y)> Shown(GeoMapViewModel map, string layer) =>
        [.. map.Tiles().Where(t => t.Layer.Name == layer).Select(t => (t.Z, t.X, t.Y))];

    private static void Number(User u, string name, string value) =>
        u.TypeInto(u.Find<NumericUpDown>(name).GetVisualDescendants().OfType<TextBox>().First(), value);

    /// <summary>A button (by its accessible name) in the layer list's row of <paramref name="layer"/>.</summary>
    private static Button RowButton(Harness h, string layer, string button)
    {
        Harness.Pump();
        var row = h.Window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.IsEffectivelyVisible && AutomationProperties.GetName(p) == layer && p.DataContext is MapLayerRow);
        return row.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == button);
    }

    private static void AddLayer(User u, string name, string url)
    {
        u.FillField(T("Map.LayerName"), name);
        u.FillField(T("Map.UrlTemplate"), url);
        u.Click(T("Map.AddLayer"));
    }

    [AvaloniaFact]
    [Feature("GRID-0107")]
    public async Task Tile_layers_are_added_ordered_hidden_and_removed_and_the_map_asks_for_the_tiles_it_shows()
    {
        using var h = new Harness();
        var u = new User(h);
        using var tiles = new TileServer();
        Dude.Core.Settings.MapSettings Settings() => h.Services.Settings.Current.DataEditor.Map; // saving replaces the settings
        var map = Open(h, Point(2.35, 48.85, "Paris"), Point(12.5, 41.9, "Rome"));
        var view = MapOf(h);
        map.IsGeographic.ShouldBeTrue();
        var fitted = map.Zoom;
        fitted.ShouldBeGreaterThan(2, "fitted to the two cities");
        u.Find<TextBlock>(map.ZoomLabel).IsEffectivelyVisible.ShouldBeTrue();
        Settings().Layers.ShouldBeEmpty();
        tiles.Requests.ShouldBeEmpty("without a layer nothing is fetched");

        // The layers, with the note that the tile servers' terms are the user's to follow.
        u.Click(u.Find<ToggleButton>(T("Map.Layers")));
        u.Find<TextBlock>(T("Map.TermsNote")).IsEffectivelyVisible.ShouldBeTrue();

        // Addresses that are no tile template, and a zoom range upside down, are refused.
        foreach (var bad in new[] { "no address {z} {x} {y}", "ftp://tiles.test/{z}/{x}/{y}.png", "http://tiles.test/{x}/{y}.png", "http://tiles.test/{z}/{y}.png", "http://tiles.test/{z}/{x}.png" })
        {
            u.FillField(T("Map.UrlTemplate"), bad);
            u.Click(T("Map.AddLayer"));
            map.LayerError.ShouldBe(T("Map.BadTemplate"), bad);
        }

        u.Find<TextBlock>(T("Map.BadTemplate")).IsEffectivelyVisible.ShouldBeTrue();
        u.FillField(T("Map.UrlTemplate"), tiles.Url + "/{s}/streets/{z}/{x}/{y}.png");
        Number(u, T("Map.MinZoom"), "12");
        Number(u, T("Map.MaxZoom"), "3");
        u.Click(T("Map.AddLayer"));
        map.LayerError.ShouldBe(T("Map.BadZoom"));
        Settings().Layers.ShouldBeEmpty();

        // A layer with subdomains, a credit and an API key.
        Number(u, T("Map.MinZoom"), "0");
        Number(u, T("Map.MaxZoom"), "18");
        Number(u, T("Map.Opacity"), "100");
        u.FillField(T("Map.Subdomains"), "a,b");
        u.FillField(T("Map.Attribution"), "© Street tiles");
        u.FillField(T("Map.KeyHeader"), "X-Key");
        u.FillField(T("Map.Key"), "street-key");
        AddLayer(u, "Streets", tiles.Url + "/{s}/streets/{z}/{x}/{y}.png");
        map.LayerError.ShouldBeNull();
        var streets = Settings().Layers.ShouldHaveSingleItem();
        var streetsKey = streets.SecretKey;
        (streets.Name, streets.Subdomains, streets.Attribution, streets.MinZoom, streets.MaxZoom, streets.Opacity, streets.ApiKeyHeader)
            .ShouldBe(("Streets", "a,b", "© Street tiles", 0, 18, 1.0, "X-Key"));
        h.Services.Secrets.Get(streets.SecretKey).ShouldBe("street-key");
        u.TextOf(T("Map.UrlTemplate")).ShouldBeEmpty("the form is ready for the next layer");
        u.Find<TextBlock>("© Street tiles").IsEffectivelyVisible.ShouldBeTrue();

        // The tiles the map shows are asked for, with the key, from both subdomains; they arrive and are drawn.
        await Until(() => Shown(map, "Streets").IsSubsetOf(tiles.Asked("streets")), "the tiles of the view");
        tiles.Asked("streets").SetEquals(Shown(map, "Streets")).ShouldBeTrue("only the tiles in view");
        tiles.Requests.ShouldAllBe(r => r.Key == "street-key");
        tiles.Requests.Select(r => r.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)[0]).Distinct().Order().ShouldBe(["a", "b"]);
        await Until(() => map.Tiles().All(t => h.Services.Tiles.Get(t.Layer, t.Z, t.X, t.Y) is not null), "the tiles to arrive");
        TileServer.PixelAt(view, new Point(3, 3)).ShouldBe(TileServer.Colour);
        h.Screenshot("map-tile-layers");

        // The wheel zooms in: the next level's tiles; the buttons zoom out, in, and back to the shapes.
        u.Wheel(view, new Vector(0, 1));
        map.Zoom.ShouldBe(fitted + 1);
        await Until(() => Shown(map, "Streets").IsSubsetOf(tiles.Asked("streets")), "the closer tiles");
        Shown(map, "Streets").ShouldAllBe(t => t.Z == fitted + 1);
        u.Click(T("Map.ZoomOut"));
        map.Zoom.ShouldBe(fitted);
        u.Click(T("Map.ZoomIn"));
        u.Click(T("Map.ZoomIn"));
        map.Zoom.ShouldBe(fitted + 2);
        u.Find<TextBlock>(map.ZoomLabel).ShouldNotBeNull();
        u.Click(T("Map.Fit"));
        map.Zoom.ShouldBe(fitted);

        // Dragging moves the map; the tiles now in view are asked for.
        var paris = map.Project((2.35, 48.85));
        var middle = new Point(view.Bounds.Width / 2, view.Bounds.Height - 20);
        u.Slide(view, middle, middle + new Point(-300, 0));
        map.Project((2.35, 48.85)).X.ShouldBe(paris.X - 300, 0.5);
        await Until(() => Shown(map, "Streets").IsSubsetOf(tiles.Asked("streets")), "the tiles moved into view");

        // The cities still answer the pointer.
        u.PointAt(h, view, map.Project((12.5, 41.9)), click: true);
        map.Popup.ShouldNotBeNull().Lines.ShouldContain("name: Rome");

        // A second layer, named after its server, drawn above; moved lower and higher (not past the top).
        AddLayer(u, string.Empty, tiles.Url + "/labels/{z}/{x}/{y}.png");
        Settings().Layers.Select(l => l.Name).ShouldBe(["Streets", "127.0.0.1"]);
        await Until(() => Shown(map, "127.0.0.1").IsSubsetOf(tiles.Asked("labels")), "the second layer's tiles");
        tiles.Requests.Where(r => r.Path.Contains("/labels/", StringComparison.Ordinal)).ShouldAllBe(r => r.Key == null);
        u.Click(RowButton(h, "127.0.0.1", T("Map.Lower")));
        Settings().Layers.Select(l => l.Name).ShouldBe(["127.0.0.1", "Streets"]);
        u.Click(RowButton(h, "127.0.0.1", T("Map.Higher")));
        u.Click(RowButton(h, "127.0.0.1", T("Map.Higher")));
        Settings().Layers.Select(l => l.Name).ShouldBe(["Streets", "127.0.0.1"]);
        map.Tiles().Select(t => t.Layer.Name).Distinct().ShouldBe(["Streets", "127.0.0.1"], "drawn bottom first");

        // Hidden, a layer is not drawn and its credit goes; shown again.
        u.Check("Streets", false);
        Settings().Layers.Single(l => l.Name == "Streets").Visible.ShouldBeFalse();
        Shown(map, "Streets").ShouldBeEmpty();
        u.TryFind<TextBlock>("© Street tiles").ShouldBeNull();
        u.Check("Streets");
        Shown(map, "Streets").ShouldNotBeEmpty();

        // The built-in vector map is turned off and on.
        u.Check(T("Map.ShowVectorMap"), false);
        Settings().ShowVectorMap.ShouldBeFalse();
        map.ShowVectorMap.ShouldBeFalse();
        u.Check(T("Map.ShowVectorMap"));
        Settings().ShowVectorMap.ShouldBeTrue();

        // Removed, with its key; the panel closes.
        u.Click(RowButton(h, "Streets", T("Map.Remove")));
        Settings().Layers.ShouldHaveSingleItem().Name.ShouldBe("127.0.0.1");
        h.Services.Secrets.Get(streetsKey).ShouldBeNull();
        u.Click(u.Find<ToggleButton>(T("Map.Layers")));
        u.TryFind<TextBlock>(T("Map.TermsNote")).ShouldBeNull();
        var saved = new Dude.Core.Settings.SettingsStore(h.Services.Paths.SettingsFile);
        saved.Load();
        saved.Current.DataEditor.Map.Layers.ShouldHaveSingleItem().Name.ShouldBe("127.0.0.1", "the layers are saved");
    }

    [AvaloniaFact]
    [Feature("GRID-0107")]
    public async Task A_tile_that_cannot_be_loaded_leaves_the_built_in_vector_map_showing()
    {
        using var h = new Harness();
        var u = new User(h);
        using var tiles = new TileServer();
        var map = Open(h, Point(2.35, 48.85, "Paris"), Point(12.5, 41.9, "Rome"));
        var view = MapOf(h);
        u.Click(u.Find<ToggleButton>(T("Map.Layers")));
        var corner = new Point(3, 3);
        var plain = TileServer.PixelAt(view, corner);
        plain.ShouldNotBe(TileServer.Colour);

        // A server that fails, then one that answers something that is no picture: the vector map stays.
        AddLayer(u, "Broken", tiles.Url + "/fail/{z}/{x}/{y}.png");
        await Until(() => map.Tiles().All(t => h.Services.Tiles.HasFailed(t.Layer, t.Z, t.X, t.Y)), "the tiles to fail");
        TileServer.PixelAt(view, corner).ShouldBe(plain);
        var asked = tiles.Requests.Count;
        TileServer.PixelAt(view, corner);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        tiles.Requests.Count.ShouldBe(asked, "a failed tile is not asked for again");
        AddLayer(u, "Junk", tiles.Url + "/junk/{z}/{x}/{y}.png");
        await Until(() => map.Tiles().All(t => h.Services.Tiles.HasFailed(t.Layer, t.Z, t.X, t.Y)), "the junk tiles to fail");
        TileServer.PixelAt(view, corner).ShouldBe(plain);

        // A layer that works, above them, covers the map.
        AddLayer(u, "Working", tiles.Url + "/good/{z}/{x}/{y}.png");
        await Until(() => map.Tiles().Where(t => t.Layer.Name == "Working").All(t => h.Services.Tiles.Get(t.Layer, t.Z, t.X, t.Y) is not null), "the working tiles");
        TileServer.PixelAt(view, corner).ShouldBe(TileServer.Colour);
    }

    [AvaloniaFact]
    [Feature("GRID-0107")]
    public void Coordinates_that_are_no_longitudes_and_latitudes_are_drawn_without_a_map()
    {
        using var h = new Harness();
        var u = new User(h);
        var plot = new GeoFeature([new Shape(ShapeKind.Polygon, [[(0, 0), (500_000, 0), (500_000, 400_000), (0, 0)]])], ["name: plot"]);
        var map = Open(h, plot);
        map.IsGeographic.ShouldBeFalse();
        map.View.ShouldBeNull();
        map.Layers.ShouldBeEmpty();
        u.Find<TextBlock>(T("Map.NotGeographic")).IsEffectivelyVisible.ShouldBeTrue();
        u.TryFind<Button>(T("Map.ZoomIn")).ShouldBeNull("nothing to zoom");
        var view = MapOf(h);

        // The wheel and a drag do not move the shapes; pointing at the plot shows its row.
        var inside = ShapeMap.Projection(map.Shapes, view.Bounds.Size)((400_000, 100_000));
        u.Wheel(view, new Vector(0, 1));
        u.Slide(view, new Point(5, 5), new Point(60, 60));
        ShapeMap.Projection(map.Shapes, view.Bounds.Size)((400_000, 100_000)).ShouldBe(inside);
        u.PointAt(h, view, inside);
        map.Popup.ShouldNotBeNull().Lines.ShouldContain("name: plot");
        u.PointAt(h, view, inside, click: true);
        map.SelectedIndex.ShouldBe(0);
    }
}
