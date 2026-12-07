using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class MapSettingsTests
{
    [Fact]
    [Feature("GRID-0107")]
    public void A_tile_layer_fills_its_url_template_and_takes_its_subdomains_in_turn()
    {
        var settings = new MapSettings();
        settings.ShowVectorMap.ShouldBeTrue();
        settings.Layers.ShouldBeEmpty("DUDE has no tile service of its own");

        var layer = new TileLayer { UrlTemplate = "https://{s}.tiles.test/{z}/{x}/{y}.png?key=1", Subdomains = " a, b ,c" };
        (layer.MinZoom, layer.MaxZoom, layer.Opacity, layer.Visible, layer.ApiKeyHeader).ShouldBe((0, 19, 1.0, true, (string?)null));
        layer.Url(3, 4, 2).ShouldBe("https://a.tiles.test/3/4/2.png?key=1");
        layer.Url(3, 4, 3).ShouldBe("https://b.tiles.test/3/4/3.png?key=1");
        layer.Url(3, 5, 3).ShouldBe("https://c.tiles.test/3/5/3.png?key=1");
        new TileLayer { UrlTemplate = "https://{s}tiles.test/{z}/{x}/{y}" }.Url(1, 0, 1).ShouldBe("https://tiles.test/1/0/1", "no subdomains: {s} is left out");
        layer.SecretKey.ShouldBe($"map-layer:{layer.Id:N}:key");
        new TileLayer().Id.ShouldNotBe(layer.Id);
        new DataEditorSettings().Map.ShouldNotBeNull();
    }
}
