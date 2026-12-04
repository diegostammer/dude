using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Dude.App.ViewModels;
using Dude.Tools.Values;

namespace Dude.App.Controls;

/// <summary>
/// Draws spatial values as vector shapes, fitted to the control (x to the right, y up, the aspect kept): polygons
/// filled, lines stroked, points as dots; the current row's shapes stand out.
/// </summary>
public sealed class ShapeMap : Control
{
    public static readonly StyledProperty<IReadOnlyList<MapShape>> ShapesProperty =
        AvaloniaProperty.Register<ShapeMap, IReadOnlyList<MapShape>>(nameof(Shapes), []);

    static ShapeMap() => AffectsRender<ShapeMap>(ShapesProperty);

    public IReadOnlyList<MapShape> Shapes
    {
        get => GetValue(ShapesProperty);
        set => SetValue(ShapesProperty, value);
    }

    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#4058A6FF"));
    private static readonly IBrush CurrentFill = new SolidColorBrush(Color.Parse("#60F85149"));
    private static readonly IPen Stroke = new Pen(new SolidColorBrush(Color.Parse("#FF3B82C4")), 1.5);
    private static readonly IPen CurrentStroke = new Pen(new SolidColorBrush(Color.Parse("#FFF85149")), 2.5);

    /// <summary>Maps a coordinate into the control: the shapes' bounds fill it with a margin, the aspect kept.</summary>
    internal static Func<(double X, double Y), Point> Projection(IReadOnlyList<MapShape> shapes, Size size)
    {
        const double margin = 12;
        var (minX, minY, maxX, maxY) = Dude.Tools.Values.Geometry.Bounds(shapes.Select(s => s.Shape));
        var width = Math.Max(maxX - minX, 1e-9);
        var height = Math.Max(maxY - minY, 1e-9);
        var scale = Math.Min((size.Width - (2 * margin)) / width, (size.Height - (2 * margin)) / height);
        var left = (size.Width - (width * scale)) / 2;
        var top = (size.Height - (height * scale)) / 2;
        return p => new Point(left + ((p.X - minX) * scale), top + ((maxY - p.Y) * scale));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var shapes = Shapes;
        if (shapes.Count == 0)
        {
            return;
        }

        var project = Projection(shapes, Bounds.Size);
        foreach (var (shape, current) in shapes.OrderBy(s => s.IsCurrent).Select(s => (s.Shape, s.IsCurrent)))
        {
            var pen = current ? CurrentStroke : Stroke;
            var fill = current ? CurrentFill : Fill;
            if (shape.Kind == ShapeKind.Point)
            {
                context.DrawEllipse(fill, pen, project(shape.Parts[0][0]), 4, 4);
                continue;
            }

            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                foreach (var part in shape.Parts.Where(p => p.Count > 0))
                {
                    g.BeginFigure(project(part[0]), shape.Kind == ShapeKind.Polygon);
                    foreach (var point in part.Skip(1))
                    {
                        g.LineTo(project(point));
                    }

                    g.EndFigure(shape.Kind == ShapeKind.Polygon);
                }
            }

            context.DrawGeometry(shape.Kind == ShapeKind.Polygon ? fill : null, pen, geometry);
        }
    }
}
