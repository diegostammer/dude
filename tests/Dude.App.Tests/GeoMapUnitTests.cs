using Avalonia;
using Avalonia.Headless.XUnit;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using static Dude.App.Tests.ConnectionUserExtensions;
using static Dude.App.Tests.GeoMapUiTests;

namespace Dude.App.Tests;

/// <summary>The map's view (fitting, zoom limits, tiles of each layer) and the tile cache, where the screen does not reach.</summary>
public class GeoMapUnitTests
{
    [AvaloniaFact]
    [Feature("GRID-0107")]
    public void The_view_fits_the_shapes_once_and_zooms_within_its_limits()
    {
        using var h = new Harness();
        Should.Throw<ArgumentNullException>(() => new GeoMapViewModel("t", "d", [], null!));
        new GeoMapViewModel("t", "d", [], h.Services).IsGeographic.ShouldBeFalse("nothing to place");

        // A single point: as close as a fit goes, once the map has a size.
        var single = new GeoMapViewModel("t", "d", [Point(10, 10, "a")], h.Services);
        single.Resize(new Size(0, 300));
        single.Resize(new Size(400, 0));
        single.Zoom.ShouldBe(0, "no size yet");
        single.Resize(new Size(800, 600));
        single.Zoom.ShouldBe(GeoMapViewModel.FitMaxZoom);
        single.Project((10, 10)).ShouldBe(new Point(400, 300));
        single.ZoomAt(1, new Point(400, 300));
        single.Resize(new Size(400, 300));
        single.Zoom.ShouldBe(GeoMapViewModel.FitMaxZoom + 1, "fitted only once");
        single.GraticuleStep.ShouldBe(1);
        for (var i = 0; i < 10; i++)
        {
            single.ZoomAt(1, default);
        }

        single.Zoom.ShouldBe(GeoMapViewModel.MaxZoom);
        single.ZoomAt(0, default);
        single.Zoom.ShouldBe(GeoMapViewModel.MaxZoom);

        // Wide and tall shapes: the width or the height stops the fit.
        var wide = new GeoMapViewModel("t", "d", [Point(-170, 0, "w"), Point(170, 0, "e")], h.Services);
        wide.Resize(new Size(800, 600));
        wide.Zoom.ShouldBe(1);
        wide.GraticuleStep.ShouldBe(30);
        var tall = new GeoMapViewModel("t", "d", [Point(0, -80, "s"), Point(0, 80, "n")], h.Services);
        tall.Resize(new Size(800, 600));
        tall.Zoom.ShouldBe(1);

        // Zooming keeps the point under the pointer where it is, down to the whole world.
        var east = wide.Project((170, 0));
        wide.ZoomAt(1, east);
        wide.Project((170, 0)).X.ShouldBe(east.X, 0.001);
        wide.ZoomAt(1, default);
        wide.ZoomAt(1, default);
        wide.GraticuleStep.ShouldBe(10);
        for (var i = 0; i < 6; i++)
        {
            wide.ZoomAt(-1, default);
        }

        wide.Zoom.ShouldBe(0);
        var control = new Dude.App.Controls.ShapeMap { Map = wide, Revision = 3 };
        (control.Map, control.Revision).ShouldBe((wide, 3));
    }

    [AvaloniaFact]
    [Feature("GRID-0107")]
    public void Each_layer_shows_its_tiles_within_its_zoom_range()
    {
        using var h = new Harness();
        var layers = h.Services.Settings.Current.DataEditor.Map.Layers; // until the first save
        var map = new GeoMapViewModel("t", "d", [Point(2.35, 48.85, "Paris")], h.Services);
        map.Resize(new Size(512, 512));
        for (var i = 0; i < 5; i++)
        {
            map.ZoomAt(1, default);
        }

        map.Zoom.ShouldBe(19);
        layers.Add(new TileLayer { Name = "hidden", UrlTemplate = "http://127.0.0.1:1/{z}/{x}/{y}", Visible = false });
        layers.Add(new TileLayer { Name = "far", UrlTemplate = "http://127.0.0.1:1/{z}/{x}/{y}", MinZoom = 20 });
        layers.Add(new TileLayer { Name = "coarse", UrlTemplate = "http://127.0.0.1:1/{z}/{x}/{y}", MaxZoom = 17 });
        var tiles = map.Tiles();
        tiles.ShouldAllBe(t => t.Layer.Name == "coarse" && t.Z == 17, "hidden and out-of-range layers draw nothing");
        tiles[0].Bounds.Width.ShouldBe(1024, "a level-17 tile at zoom 19 is four times larger");
        Should.Throw<ArgumentNullException>(() => map.TileImage(null!));

        // A layer from an https address, with no name and no key header.
        map.NewUrl = " https://tiles.example.com/{z}/{x}/{y}.png ";
        map.NewOpacity = 40;
        map.AddLayerCommand.Execute(null);
        var added = h.Services.Settings.Current.DataEditor.Map.Layers[^1];
        (added.Name, added.UrlTemplate, added.Opacity, added.ApiKeyHeader).ShouldBe(("tiles.example.com", "https://tiles.example.com/{z}/{x}/{y}.png", 0.4, (string?)null));
        map.Layers.Count.ShouldBe(4);
        map.Attribution.ShouldBeEmpty();
        map.Layers[0].Template.ShouldBe("http://127.0.0.1:1/{z}/{x}/{y}");

        // Rows of layers another map removed meanwhile change nothing.
        var row = map.Layers[0];
        h.Services.Settings.Current.DataEditor.Map.Layers.Clear();
        row.Visible = false;
        row.Visible.ShouldBeFalse();
        map.MoveLayerUpCommand.Execute(row);
        map.RemoveLayerCommand.Execute(row);
        h.Services.Settings.Current.DataEditor.Map.Layers.ShouldBeEmpty();
        map.Layers.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("GRID-0107")]
    public async Task The_tile_cache_fetches_each_tile_once_keeps_the_recent_ones_and_remembers_failures()
    {
        using var tiles = new TileServer();
        using var cache = new TileCache(new SocketsHttpHandler(), _ => null, capacity: 2);
        cache.Count.ShouldBe(0);
        var layer = new TileLayer { UrlTemplate = tiles.Url + "/cache/{z}/{x}/{y}.png", ApiKeyHeader = "X-Key" };
        var done = 0;
        void Done() => Interlocked.Increment(ref done);

        // Asked twice while on its way: fetched once, both told; asked again once here: nothing happens.
        cache.Request(layer, 1, 0, 0, Done);
        cache.Request(layer, 1, 0, 0, Done);
        await Until(() => done == 2, "the tile");
        cache.Get(layer, 1, 0, 0).ShouldNotBeNull();
        cache.Request(layer, 1, 0, 0, Done);
        tiles.Asked("cache").Count.ShouldBe(1);
        tiles.Requests.ShouldAllBe(r => r.Key == null, "a key header without a saved key sends nothing");

        // The least recently used picture goes first.
        cache.Request(layer, 1, 1, 0, Done);
        await Until(() => done == 3, "the second tile");
        cache.Get(layer, 1, 0, 0).ShouldNotBeNull();
        cache.Request(layer, 1, 0, 1, Done);
        await Until(() => done == 4, "the third tile");
        cache.Count.ShouldBe(2);
        cache.Get(layer, 1, 1, 0).ShouldBeNull();
        cache.Get(layer, 1, 0, 0).ShouldNotBeNull();

        // A failed tile is remembered and not asked for again.
        var broken = new TileLayer { UrlTemplate = tiles.Url + "/fail/{z}/{x}/{y}.png" };
        cache.Request(broken, 0, 0, 0, Done);
        await Until(() => done == 5, "the failure");
        cache.HasFailed(broken, 0, 0, 0).ShouldBeTrue();
        cache.HasFailed(layer, 1, 0, 0).ShouldBeFalse();
        cache.Request(broken, 0, 0, 0, Done);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        done.ShouldBe(5);
        tiles.Asked("fail").Count.ShouldBe(1);

        Should.Throw<ArgumentNullException>(() => cache.Get(null!, 0, 0, 0));
        Should.Throw<ArgumentNullException>(() => cache.HasFailed(null!, 0, 0, 0));
        Should.Throw<ArgumentNullException>(() => cache.Request(null!, 0, 0, 0, Done));
    }
}
