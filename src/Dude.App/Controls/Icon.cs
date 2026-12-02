using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Dude.App.Controls;

/// <summary>
/// A line icon from <see cref="IconData"/>, stroked in the current foreground colour. Icons are drawn on a
/// 24-unit grid and scaled to the control's size (16 px by default), so they stay sharp at any zoom.
/// </summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<Icon, string?>(nameof(Kind));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

    /// <summary>Stroke width in grid units (24 = icon size); 1.6 gives a 1 px line at 16 px.</summary>
    public static readonly StyledProperty<double> StrokeWidthProperty = AvaloniaProperty.Register<Icon, double>(nameof(StrokeWidth), 1.6);

    private static readonly Dictionary<string, Geometry> Cache = new(StringComparer.Ordinal);

    static Icon()
    {
        AffectsRender<Icon>(KindProperty, ForegroundProperty, StrokeWidthProperty);
        WidthProperty.OverrideDefaultValue<Icon>(16);
        HeightProperty.OverrideDefaultValue<Icon>(16);
    }

    public string? Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public double StrokeWidth
    {
        get => GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    /// <summary>The parsed geometry of an icon, or null when the name is unknown.</summary>
    public static Geometry? GeometryFor(string? kind)
    {
        if (kind is null || !IconData.Paths.TryGetValue(kind, out var data))
        {
            return null;
        }

        lock (Cache)
        {
            if (!Cache.TryGetValue(kind, out var geometry))
            {
                geometry = StreamGeometry.Parse(data);
                Cache[kind] = geometry;
            }

            return geometry;
        }
    }

    public override void Render(DrawingContext context)
    {
        if (GeometryFor(Kind) is not { } geometry || Foreground is not { } brush)
        {
            return;
        }

        var scale = Math.Min(Bounds.Width, Bounds.Height) / 24;
        var offset = new Vector((Bounds.Width - (24 * scale)) / 2, (Bounds.Height - (24 * scale)) / 2);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset)))
        {
            context.DrawGeometry(null, new Pen(brush, StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
        }
    }
}
