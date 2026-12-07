using Avalonia;
using Avalonia.Media;
using Dude.App.ViewModels;
using Dude.Tools.Values;

namespace Dude.App.Controls;

/// <summary>
/// What a map tab draws under the shapes: the sea, DUDE's offline vector map (land, meridians and parallels) when it is
/// shown, then the tiles of the user's layers that have arrived, bottom layer first. Where a tile is missing (still
/// loading, or its server failed), the vector map shows through.
/// </summary>
internal static class MapLayers
{
    private static readonly IBrush Sea = new SolidColorBrush(Color.Parse("#FFE6EEF5"));
    private static readonly IBrush Land = new SolidColorBrush(Color.Parse("#FFF6F3EA"));
    private static readonly IPen Coast = new Pen(new SolidColorBrush(Color.Parse("#FF9AA7B4")), 0.8);
    private static readonly IPen Grid = new Pen(new SolidColorBrush(Color.Parse("#40708090")), 0.6);

    public static void Render(DrawingContext context, GeoMapViewModel map, Size size)
    {
        context.FillRectangle(Sea, new Rect(size));
        if (map.ShowVectorMap)
        {
            foreach (var ring in WorldMap.Land)
            {
                context.DrawGeometry(Land, Coast, Ring(ring, map.Project));
            }

            foreach (var line in WorldMap.Graticule(map.GraticuleStep))
            {
                context.DrawLine(Grid, map.Project(line[0]), map.Project(line[1]));
            }
        }

        foreach (var tile in map.Tiles())
        {
            if (map.TileImage(tile) is { } image)
            {
                using (context.PushOpacity(tile.Layer.Opacity))
                {
                    context.DrawImage(image, tile.Bounds);
                }
            }
        }
    }

    private static StreamGeometry Ring(IReadOnlyList<(double X, double Y)> ring, Func<(double X, double Y), Point> project)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        g.BeginFigure(project(ring[0]), true);
        foreach (var point in ring.Skip(1))
        {
            g.LineTo(project(point));
        }

        g.EndFigure(true);
        return geometry;
    }
}
