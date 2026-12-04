using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Dude.Sdk.Plans;

namespace Dude.App.Controls;

/// <summary>One frame of a flame graph: a plan node, where it starts and how wide it is (0..1), and its depth.</summary>
public sealed record FlameFrame(PlanNode Node, double X, double Width, int Depth);

/// <summary>
/// A plan as a flame graph (drawn top-down): each operation is a bar as wide as its share of the plan's total cost,
/// or of its startup cost, with the operations it reads from beneath it.
/// </summary>
public sealed class FlameGraph : Control
{
    public static readonly StyledProperty<QueryPlan?> PlanProperty = AvaloniaProperty.Register<FlameGraph, QueryPlan?>(nameof(Plan));

    public static readonly StyledProperty<bool> ByStartupProperty = AvaloniaProperty.Register<FlameGraph, bool>(nameof(ByStartup));

    private const double FrameHeight = 24;

    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#24292F"));
    private static readonly IPen Edge = new Pen(Brushes.White, 1);

    static FlameGraph()
    {
        AffectsMeasure<FlameGraph>(PlanProperty, ByStartupProperty);
        AffectsRender<FlameGraph>(PlanProperty, ByStartupProperty);
    }

    public QueryPlan? Plan
    {
        get => GetValue(PlanProperty);
        set => SetValue(PlanProperty, value);
    }

    public bool ByStartup
    {
        get => GetValue(ByStartupProperty);
        set => SetValue(ByStartupProperty, value);
    }

    /// <summary>The frames drawn now.</summary>
    public IReadOnlyList<FlameFrame> Frames => Plan is { } plan ? Layout(plan.Root, ByStartup) : [];

    /// <summary>
    /// Lays out a plan: the root fills the width; children share their parent's width in proportion to their own cost
    /// (never more than the parent). A node without a cost counts as 0.
    /// </summary>
    public static IReadOnlyList<FlameFrame> Layout(PlanNode root, bool byStartup)
    {
        ArgumentNullException.ThrowIfNull(root);
        var frames = new List<FlameFrame>();
        double Cost(PlanNode node) => Math.Max(0, (byStartup ? node.StartupCost : node.TotalCost) ?? 0);
        void Place(PlanNode node, double x, double width, int depth)
        {
            frames.Add(new FlameFrame(node, x, width, depth));
            var own = Cost(node);
            var sum = node.Children.Sum(Cost);
            var scale = sum <= 0 ? 0 : Math.Min(1, own <= 0 ? 1 : own / sum) * width / sum;
            foreach (var child in node.Children)
            {
                var childWidth = Cost(child) * scale;
                Place(child, x, childWidth, depth + 1);
                x += childWidth;
            }
        }

        Place(root, 0, 1, 0);
        return frames;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var depth = Frames.Count == 0 ? 0 : Frames.Max(f => f.Depth) + 1;
        return new Size(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, depth * FrameHeight);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        foreach (var frame in Frames.Where(f => f.Width * width >= 1))
        {
            var rect = new Rect(frame.X * width, frame.Depth * FrameHeight, frame.Width * width, FrameHeight - 1);
            var heat = (byte)(200 - Math.Min(140, frame.Depth * 20));
            context.FillRectangle(new SolidColorBrush(Color.FromRgb(240, heat, 90)), rect);
            context.DrawRectangle(null, Edge, rect);
            var cost = (ByStartup ? frame.Node.StartupCost : frame.Node.TotalCost)?.ToString("N1", CultureInfo.CurrentCulture) ?? "–";
            var text = new FormattedText($"{frame.Node.Operation} ({cost})", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Ink)
            {
                MaxTextWidth = Math.Max(1, rect.Width - 6),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(text, new Point(rect.X + 3, rect.Y + 5));
        }
    }
}
