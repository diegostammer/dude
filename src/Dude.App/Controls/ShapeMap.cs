using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Dude.App.ViewModels;
using Dude.Tools.Values;

namespace Dude.App.Controls;

/// <summary>
/// Draws spatial values as vector shapes, fitted to the control (x to the right, y up, the aspect kept): polygons
/// filled, lines stroked, points as dots; the current row's shapes stand out. With a <see cref="Map"/> (a map tab of
/// longitudes and latitudes), the map's view places them instead (Web Mercator, zoomed with the wheel and moved by
/// dragging), over DUDE's offline world map and the user's tile layers.
/// </summary>
public sealed class ShapeMap : Control
{
    public static readonly StyledProperty<IReadOnlyList<MapShape>> ShapesProperty =
        AvaloniaProperty.Register<ShapeMap, IReadOnlyList<MapShape>>(nameof(Shapes), []);

    /// <summary>The clicked shape's index (null: none); set by the map, bindable both ways.</summary>
    public static readonly StyledProperty<int?> SelectedIndexProperty =
        AvaloniaProperty.Register<ShapeMap, int?>(nameof(SelectedIndex), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The index of the shape under the pointer (null: none).</summary>
    public static readonly StyledProperty<int?> HoveredIndexProperty =
        AvaloniaProperty.Register<ShapeMap, int?>(nameof(HoveredIndex), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Where the pointer last pointed at a shape.</summary>
    public static readonly StyledProperty<Point> PointerAtProperty =
        AvaloniaProperty.Register<ShapeMap, Point>(nameof(PointerAt), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>The map tab's view (null fits the shapes to the control, with nothing under them).</summary>
    public static readonly StyledProperty<GeoMapViewModel?> MapProperty =
        AvaloniaProperty.Register<ShapeMap, GeoMapViewModel?>(nameof(Map));

    /// <summary>Changes whenever the map must be drawn again (it moved, a tile arrived, a layer changed).</summary>
    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<ShapeMap, int>(nameof(Revision));

    /// <summary>Where a drag over a map tab started, and that map.</summary>
    private (Point From, GeoMapViewModel Map)? _drag;

    static ShapeMap() => AffectsRender<ShapeMap>(ShapesProperty, MapProperty, RevisionProperty);

    public GeoMapViewModel? Map
    {
        get => GetValue(MapProperty);
        set => SetValue(MapProperty, value);
    }

    public int Revision
    {
        get => GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public IReadOnlyList<MapShape> Shapes => GetValue(ShapesProperty);

    public int? SelectedIndex
    {
        get => GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public int? HoveredIndex
    {
        get => GetValue(HoveredIndexProperty);
        set => SetValue(HoveredIndexProperty, value);
    }

    public Point PointerAt
    {
        get => GetValue(PointerAtProperty);
        set => SetValue(PointerAtProperty, value);
    }

    protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerAt = e.GetPosition(this);
        SelectedIndex = HitTest(Shapes, Bounds.Size, PointerAt, Map is { } map ? map.Project : null);
        _drag = Map is { } dragged ? (PointerAt, dragged) : null;
    }

    protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);

        // Dragging moves a map tab's view.
        if (_drag is { } drag)
        {
            drag.Map.Pan(at - drag.From);
            _drag = (at, drag.Map);
            return;
        }

        HoveredIndex = HitTest(Shapes, Bounds.Size, at, Map is { } view ? view.Project : null);
        if (HoveredIndex is not null)
        {
            PointerAt = at;
        }
    }

    protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag = null;
    }

    /// <summary>The wheel zooms a map tab's view in and out around the pointer.</summary>
    protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Map?.ZoomAt(e.Delta.Y, e.GetPosition(this));
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Map?.Resize(e.NewSize);
    }

    /// <summary>The index of the topmost shape at a point (points within a few pixels, lines near their stroke, polygons inside), or null.</summary>
    internal static int? HitTest(IReadOnlyList<MapShape> shapes, Size size, Point at, Func<(double X, double Y), Point>? view = null)
    {
        if (shapes.Count == 0)
        {
            return null;
        }

        var project = view ?? Projection(shapes, size);
        var reach = new Pen(Brushes.Black, 8);
        for (var i = shapes.Count - 1; i >= 0; i--)
        {
            var shape = shapes[i].Shape;
            var hit = shape.Kind switch
            {
                ShapeKind.Point => Point.Distance(project(shape.Parts[0][0]), at) <= 8,
                ShapeKind.Polygon => Figure(shape, project) is var polygon && (polygon.FillContains(at) || polygon.StrokeContains(reach, at)),
                _ => Figure(shape, project).StrokeContains(reach, at),
            };
            if (hit)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>A line or polygon as a geometry in the control's coordinates.</summary>
    private static StreamGeometry Figure(Shape shape, Func<(double X, double Y), Point> project)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        foreach (var part in shape.Parts.Where(p => p.Count > 0))
        {
            g.BeginFigure(project(part[0]), shape.Kind == ShapeKind.Polygon);
            foreach (var point in part.Skip(1))
            {
                g.LineTo(project(point));
            }

            g.EndFigure(shape.Kind == ShapeKind.Polygon);
        }

        return geometry;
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
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the whole map takes pointer input
        var map = Map;
        if (map is not null)
        {
            MapLayers.Render(context, map, Bounds.Size);
        }

        var shapes = Shapes;
        if (shapes.Count == 0)
        {
            return;
        }

        var project = map is null ? Projection(shapes, Bounds.Size) : map.Project;
        foreach (var (shape, current) in shapes.OrderBy(s => s.IsCurrent).Select(s => (s.Shape, s.IsCurrent)))
        {
            var pen = current ? CurrentStroke : Stroke;
            var fill = current ? CurrentFill : Fill;
            if (shape.Kind == ShapeKind.Point)
            {
                context.DrawEllipse(fill, pen, project(shape.Parts[0][0]), 4, 4);
                continue;
            }

            context.DrawGeometry(shape.Kind == ShapeKind.Polygon ? fill : null, pen, Figure(shape, project));
        }
    }
}
