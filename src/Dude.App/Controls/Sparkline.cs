using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Dude.App.Controls;

/// <summary>A small line chart of recent values (dashboard tiles), scaled to its own minimum and maximum.</summary>
public sealed class Sparkline : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<Sparkline, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<Sparkline, IBrush?>(nameof(Stroke), Brushes.SteelBlue);

    static Sparkline() => AffectsRender<Sparkline>(ValuesProperty, StrokeProperty);

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>Where each value goes in a box of <paramref name="size"/>; a flat series sits in the middle.</summary>
    internal static IReadOnlyList<Point> Layout(IReadOnlyList<double> values, Size size)
    {
        if (values.Count == 0)
        {
            return [];
        }

        var min = values.Min();
        var range = values.Max() - min;
        var step = values.Count > 1 ? size.Width / (values.Count - 1) : 0;
        return [.. values.Select((v, i) => new Point(i * step, range == 0 ? size.Height / 2 : size.Height - ((v - min) / range * size.Height)))];
    }

    public override void Render(DrawingContext context)
    {
        var points = Layout(Values ?? [], Bounds.Size);
        if (points.Count == 0)
        {
            return;
        }

        var pen = new Pen(Stroke, 1.5);
        if (points.Count == 1)
        {
            context.DrawEllipse(Stroke, null, points[0], 2, 2);
            return;
        }

        for (var i = 1; i < points.Count; i++)
        {
            context.DrawLine(pen, points[i - 1], points[i]);
        }
    }
}
