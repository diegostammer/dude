using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Dude.Tools.Grid;

namespace Dude.App.Controls;

/// <summary>
/// A chart of a result: bars (vertical or horizontal), lines, areas, points, a pie or a doughnut, with axis labels and a
/// legend. Drawn on a white background so that a copied or saved picture looks the same in every theme.
/// </summary>
public sealed class ResultChart : Control
{
    public static readonly StyledProperty<ChartData?> DataProperty = AvaloniaProperty.Register<ResultChart, ChartData?>(nameof(Data));

    public static readonly StyledProperty<ChartKind> KindProperty = AvaloniaProperty.Register<ResultChart, ChartKind>(nameof(Kind));

    public static readonly StyledProperty<string?> XAxisLabelProperty = AvaloniaProperty.Register<ResultChart, string?>(nameof(XAxisLabel));

    public static readonly StyledProperty<string?> YAxisLabelProperty = AvaloniaProperty.Register<ResultChart, string?>(nameof(YAxisLabel));

    public static readonly StyledProperty<ChartLegend> LegendProperty = AvaloniaProperty.Register<ResultChart, ChartLegend>(nameof(Legend));

    /// <summary>Series colours, in turn.</summary>
    internal static readonly IReadOnlyList<Color> Palette =
    [
        Color.Parse("#4F81BD"), Color.Parse("#E07B39"), Color.Parse("#59A14F"), Color.Parse("#B07AA1"),
        Color.Parse("#EDC948"), Color.Parse("#76B7B2"), Color.Parse("#E15759"), Color.Parse("#9C755F"),
    ];

    private static readonly Typeface Font = new("Inter");
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#30363D"));
    private static readonly Pen AxisPen = new(new SolidColorBrush(Color.Parse("#9AA4B2")), 1);
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.Parse("#E5E8EC")), 1);

    static ResultChart() => AffectsRender<ResultChart>(DataProperty, KindProperty, XAxisLabelProperty, YAxisLabelProperty, LegendProperty);

    public ChartData? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public ChartKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public string? XAxisLabel
    {
        get => GetValue(XAxisLabelProperty);
        set => SetValue(XAxisLabelProperty, value);
    }

    public string? YAxisLabel
    {
        get => GetValue(YAxisLabelProperty);
        set => SetValue(YAxisLabelProperty, value);
    }

    public ChartLegend Legend
    {
        get => GetValue(LegendProperty);
        set => SetValue(LegendProperty, value);
    }

    internal static IBrush Brush(int index) => new SolidColorBrush(Palette[index % Palette.Count]);

    private static FormattedText Text(string text, double size = 11) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, size, Ink);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.White, bounds);
        var data = Data ?? ChartData.Empty;
        if (data.Series.Count == 0 || data.Categories.Count == 0)
        {
            return;
        }

        var area = DrawLegend(context, bounds.Deflate(8), data);
        if (Kind is ChartKind.Pie or ChartKind.Doughnut)
        {
            DrawPie(context, area, data);
            if (Kind == ChartKind.Doughnut)
            {
                DrawHole(context, area);
            }

            return;
        }

        DrawAxes(context, area, data);
    }

    /// <summary>The legend's names in the series' colours (the slices' for a pie); returns the room left for the chart.</summary>
    private Rect DrawLegend(DrawingContext context, Rect area, ChartData data)
    {
        if (Legend == ChartLegend.None)
        {
            return area;
        }

        var names = Kind is ChartKind.Pie or ChartKind.Doughnut ? data.Categories : [.. data.Series.Select(s => s.Name)];
        var texts = names.Select(n => Text(n)).ToList();
        if (Legend == ChartLegend.Right)
        {
            var width = texts.Max(t => t.Width) + 22;
            for (var i = 0; i < texts.Count; i++)
            {
                var at = new Point(area.Right - width, area.Top + (i * 18));
                context.FillRectangle(Brush(i), new Rect(at.X, at.Y + 3, 10, 10));
                context.DrawText(texts[i], new Point(at.X + 14, at.Y));
            }

            return area.WithWidth(Math.Max(0, area.Width - width - 8));
        }

        var y = Legend == ChartLegend.Top ? area.Top : area.Bottom - 16;
        var x = area.Left;
        for (var i = 0; i < texts.Count; i++)
        {
            context.FillRectangle(Brush(i), new Rect(x, y + 3, 10, 10));
            context.DrawText(texts[i], new Point(x + 14, y));
            x += texts[i].Width + 28;
        }

        return Legend == ChartLegend.Top ? new Rect(area.Left, area.Top + 22, area.Width, Math.Max(0, area.Height - 22)) : area.WithHeight(Math.Max(0, area.Height - 22));
    }

    private static void DrawPie(DrawingContext context, Rect area, ChartData data)
    {
        var values = data.Series[0].Values.Select(v => Math.Max(0, v ?? 0)).ToList();
        var total = values.Sum();
        var radius = Math.Max(1, (Math.Min(area.Width, area.Height) / 2) - 4);
        var centre = area.Center;
        var start = -Math.PI / 2;
        for (var i = 0; i < values.Count && total > 0; i++)
        {
            var sweep = values[i] / total * 2 * Math.PI;
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(centre, true);
                g.LineTo(centre + new Point(Math.Cos(start) * radius, Math.Sin(start) * radius));
                g.ArcTo(centre + new Point(Math.Cos(start + sweep) * radius, Math.Sin(start + sweep) * radius), new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise);
                g.EndFigure(true);
            }

            context.DrawGeometry(Brush(i), new Pen(Brushes.White, 1), geometry);
            start += sweep;
        }
    }

    /// <summary>A hole in the middle turns the pie into a doughnut.</summary>
    private static void DrawHole(DrawingContext context, Rect area)
    {
        var radius = Math.Max(1, (Math.Min(area.Width, area.Height) / 2) - 4);
        context.DrawEllipse(Brushes.White, null, area.Center, radius / 2, radius / 2);
    }

    private void DrawAxes(DrawingContext context, Rect area, ChartData data)
    {
        var values = data.Series.SelectMany(s => s.Values).OfType<double>().ToList();
        var (min, max, step) = Charting.Axis(values.Count == 0 ? 0 : values.Min(), values.Count == 0 ? 1 : values.Max());
        var horizontal = Kind == ChartKind.HorizontalBar;
        var tickWidth = Enumerable.Range(0, (int)Math.Round((max - min) / step) + 1).Max(i => Text(Tick(min + (i * step))).Width);
        var plot = new Rect(
            area.Left + (horizontal ? data.Categories.Max(c => Text(c).Width) : tickWidth) + 24,
            area.Top + 4,
            0,
            0);
        plot = plot.WithWidth(Math.Max(10, area.Right - plot.Left - 4)).WithHeight(Math.Max(10, area.Bottom - plot.Top - 36));

        // Value axis: grid lines and ticks.
        for (var value = min; value <= max + (step / 2); value += step)
        {
            var share = (value - min) / (max - min);
            var label = Text(Tick(value));
            if (horizontal)
            {
                var x = plot.Left + (share * plot.Width);
                context.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
                context.DrawText(label, new Point(x - (label.Width / 2), plot.Bottom + 4));
            }
            else
            {
                var y = plot.Bottom - (share * plot.Height);
                context.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                context.DrawText(label, new Point(plot.Left - label.Width - 6, y - (label.Height / 2)));
            }
        }

        context.DrawLine(AxisPen, plot.BottomLeft, plot.TopLeft);
        context.DrawLine(AxisPen, plot.BottomLeft, plot.BottomRight);
        DrawAxisLabels(context, area, plot);
        var slots = data.Categories.Count;
        double Position(double value) => (value - min) / (max - min);
        switch (Kind)
        {
            case ChartKind.Bar or ChartKind.HorizontalBar:
                DrawBars(context, plot, data, horizontal, Position);
                break;
            case ChartKind.Scatter:
                for (var s = 0; s < data.Series.Count; s++)
                {
                    for (var i = 0; i < slots; i++)
                    {
                        if (data.Series[s].Values[i] is { } v)
                        {
                            context.DrawEllipse(Brush(s), null, new Point(plot.Left + ((i + 0.5) / slots * plot.Width), plot.Bottom - (Position(v) * plot.Height)), 4, 4);
                        }
                    }
                }

                break;
            default:
                DrawLines(context, plot, data, Position);
                break;
        }

        // Category labels under the plot (beside it for horizontal bars), every one that fits.
        var every = Math.Max(1, (int)Math.Ceiling(slots * 60 / Math.Max(1, horizontal ? plot.Height * 3 : plot.Width)));
        for (var i = 0; i < slots; i += every)
        {
            var label = Text(data.Categories[i]);
            var at = horizontal
                ? new Point(plot.Left - label.Width - 6, plot.Top + ((i + 0.5) / slots * plot.Height) - (label.Height / 2))
                : new Point(plot.Left + ((i + 0.5) / slots * plot.Width) - (label.Width / 2), plot.Bottom + 4);
            context.DrawText(label, at);
        }
    }

    private static string Tick(double value) => value.ToString("G6", CultureInfo.CurrentCulture);

    private void DrawAxisLabels(DrawingContext context, Rect area, Rect plot)
    {
        if (XAxisLabel is { Length: > 0 } x)
        {
            var text = Text(x, 12);
            context.DrawText(text, new Point(plot.Center.X - (text.Width / 2), area.Bottom - text.Height));
        }

        if (YAxisLabel is { Length: > 0 } y)
        {
            var text = Text(y, 12);
            using (context.PushTransform(Matrix.CreateTranslation(-text.Width / 2, -text.Height / 2) * Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(area.Left + (text.Height / 2), plot.Center.Y)))
            {
                context.DrawText(text, default);
            }
        }
    }

    private static void DrawBars(DrawingContext context, Rect plot, ChartData data, bool horizontal, Func<double, double> position)
    {
        var slots = data.Categories.Count;
        var groups = data.Series.Count;
        var slot = (horizontal ? plot.Height : plot.Width) / slots;
        var bar = slot * 0.8 / groups;
        var zero = position(0);
        for (var s = 0; s < groups; s++)
        {
            for (var i = 0; i < slots; i++)
            {
                if (data.Series[s].Values[i] is not { } value)
                {
                    continue;
                }

                var from = Math.Min(zero, position(value));
                var length = Math.Abs(position(value) - zero);
                var offset = (i * slot) + (slot * 0.1) + (s * bar);
                var rect = horizontal
                    ? new Rect(plot.Left + (from * plot.Width), plot.Top + offset, length * plot.Width, bar)
                    : new Rect(plot.Left + offset, plot.Bottom - ((from + length) * plot.Height), bar, length * plot.Height);
                context.FillRectangle(Brush(s), rect);
            }
        }
    }

    private void DrawLines(DrawingContext context, Rect plot, ChartData data, Func<double, double> position)
    {
        var slots = data.Categories.Count;
        for (var s = 0; s < data.Series.Count; s++)
        {
            var points = data.Series[s].Values
                .Select((v, i) => v is { } value ? new Point(plot.Left + ((i + 0.5) / slots * plot.Width), plot.Bottom - (position(value) * plot.Height)) : (Point?)null)
                .OfType<Point>().ToList();
            if (points.Count == 0)
            {
                continue;
            }

            if (Kind == ChartKind.Area)
            {
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(new Point(points[0].X, plot.Bottom - (position(0) * plot.Height)), true);
                    points.ForEach(p => g.LineTo(p));
                    g.LineTo(new Point(points[^1].X, plot.Bottom - (position(0) * plot.Height)));
                    g.EndFigure(true);
                }

                context.DrawGeometry(new SolidColorBrush(Palette[s % Palette.Count], 0.35), null, geometry);
            }

            var pen = new Pen(Brush(s), 2);
            for (var i = 1; i < points.Count; i++)
            {
                context.DrawLine(pen, points[i - 1], points[i]);
            }

            points.ForEach(p => context.DrawEllipse(Brush(s), null, p, 2.5, 2.5));
        }
    }
}
