using Dude.Tools.Values;

namespace Dude.Tools.Tests;

public class WebMercatorTests
{
    [Fact]
    [Feature("GRID-0107")]
    public void Longitudes_and_latitudes_map_to_the_square_world_of_tiles()
    {
        WebMercator.Project(0, 0).X.ShouldBe(0.5, 1e-12);
        WebMercator.Project(0, 0).Y.ShouldBe(0.5, 1e-12);
        WebMercator.Project(-180, WebMercator.MaxLatitude).X.ShouldBe(0, 1e-12);
        WebMercator.Project(-180, WebMercator.MaxLatitude).Y.ShouldBe(0, 1e-6);
        WebMercator.Project(180, -89).Y.ShouldBe(1, 1e-6, "latitudes beyond the square are taken at its edge");
        var (x, y) = WebMercator.Project(2.35, 48.85);
        var (longitude, latitude) = WebMercator.Unproject(x, y);
        longitude.ShouldBe(2.35, 1e-9);
        latitude.ShouldBe(48.85, 1e-9);

        // Zoom 2 is 4 × 4 tiles; a rectangle beyond the world is clamped to it.
        WebMercator.Tiles(2, 0.3, 0.1, 0.6, 0.3).ShouldBe([(1, 0), (2, 0), (1, 1), (2, 1)]);
        WebMercator.Tiles(0, -1, -1, 2, 2).ShouldBe([(0, 0)]);
        WebMercator.Tiles(1, -0.5, 0.9, 0.2, 3).ShouldBe([(0, 1)]);
    }

    [Fact]
    [Feature("GRID-0107")]
    public void Only_longitude_and_latitude_shapes_are_geographic()
    {
        var paris = new Shape(ShapeKind.Point, [[(2.35, 48.85)]]);
        var plan = new Shape(ShapeKind.Polygon, [[(0, 0), (500_000, 0), (500_000, 4_000_000), (0, 0)]]);
        WebMercator.IsGeographic([paris]).ShouldBeTrue();
        WebMercator.IsGeographic([paris, plan]).ShouldBeFalse();
        WebMercator.IsGeographic([new Shape(ShapeKind.Point, [[(10, 95)]])]).ShouldBeFalse();
        WebMercator.IsGeographic([]).ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => WebMercator.IsGeographic(null!));
    }

    [Fact]
    [Feature("GRID-0107")]
    public void The_offline_vector_map_has_the_land_and_a_grid()
    {
        WorldMap.Land.Count.ShouldBeGreaterThan(100);
        WorldMap.Land.All(ring => ring.Count >= 4 && ring[0].Equals(ring[ring.Count - 1])).ShouldBeTrue("every ring is closed");
        WorldMap.Land.SelectMany(r => r).ShouldAllBe(p => Math.Abs(p.X) <= 180 && Math.Abs(p.Y) <= 90);
        WorldMap.Land.ShouldBeSameAs(WorldMap.Land, "it is read once");
        var grid = WorldMap.Graticule(30).ToList();
        grid.Count.ShouldBe(13 + 5);
        grid[0].ShouldBe([(-180, -WebMercator.MaxLatitude), (-180, WebMercator.MaxLatitude)]);
        grid[^1].ShouldBe([(-180, 60.0), (180, 60.0)]);
    }
}
