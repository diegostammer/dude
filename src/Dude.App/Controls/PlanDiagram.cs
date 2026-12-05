using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Dude.App.ViewModels;

namespace Dude.App.Controls;

/// <summary>
/// An execution plan drawn as a tree of boxes: each node shows its operation, cost, rows and share of the plan, is
/// tinted by that share, and the most expensive path is drawn in a strong colour. Zoomable; a click selects a node.
/// </summary>
public sealed class PlanDiagram : Control
{
    public static readonly StyledProperty<PlanViewModel?> PlanProperty = AvaloniaProperty.Register<PlanDiagram, PlanViewModel?>(nameof(Plan));

    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<PlanDiagram, double>(nameof(Zoom), 1);

    private const double BoxWidth = 190;
    private const double BoxHeight = 64;
    private const double Gap = 18;
    private const double Level = 34;

    private static readonly IBrush Box = new SolidColorBrush(Color.Parse("#F6F8FA"));
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#24292F"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#57606A"));
    private static readonly IPen Border = new Pen(new SolidColorBrush(Color.Parse("#8C959F")), 1);
    private static readonly IPen Selected = new Pen(new SolidColorBrush(Color.Parse("#0969DA")), 2.5);
    private static readonly IPen Edge = new Pen(new SolidColorBrush(Color.Parse("#8C959F")), 1.2);
    private static readonly IPen Heavy = new Pen(new SolidColorBrush(Color.Parse("#E8743B")), 3);

    private readonly Dictionary<PlanRowViewModel, Rect> _boxes = [];

    static PlanDiagram()
    {
        AffectsMeasure<PlanDiagram>(PlanProperty, ZoomProperty);
        AffectsRender<PlanDiagram>(PlanProperty, ZoomProperty);
    }

    public PlanViewModel? Plan
    {
        get => GetValue(PlanProperty);
        set => SetValue(PlanProperty, value);
    }

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlanProperty)
        {
            if (change.OldValue is PlanViewModel old)
            {
                old.PropertyChanged -= OnPlanChanged;
            }

            if (change.NewValue is PlanViewModel plan)
            {
                plan.PropertyChanged += OnPlanChanged;
            }
        }
    }

    private void OnPlanChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => InvalidateVisual();

    /// <summary>Lays the tree out: leaves side by side, each parent centred over its children.</summary>
    private Size Layout()
    {
        _boxes.Clear();
        if (Plan is not { } plan)
        {
            return default;
        }

        var next = 0.0;
        double Place(PlanRowViewModel row, int depth)
        {
            double centre;
            if (row.Children.Count == 0)
            {
                centre = next + (BoxWidth / 2);
                next += BoxWidth + Gap;
            }
            else
            {
                var centres = row.Children.Select(c => Place(c, depth + 1)).ToList();
                centre = (centres[0] + centres[^1]) / 2;
            }

            _boxes[row] = new Rect(centre - (BoxWidth / 2) + Gap, Gap + (depth * (BoxHeight + Level)), BoxWidth, BoxHeight);
            return centre;
        }

        Place(plan.Roots[0], 0);
        return new Size(_boxes.Values.Max(b => b.Right) + Gap, _boxes.Values.Max(b => b.Bottom) + Gap);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = Layout();
        return new Size(size.Width * Zoom, size.Height * Zoom);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Plan is not { } plan)
        {
            return;
        }

        Layout();
        using var zoom = context.PushTransform(Matrix.CreateScale(Zoom, Zoom));
        foreach (var (row, box) in _boxes)
        {
            foreach (var child in row.Children)
            {
                var target = _boxes[child];
                context.DrawLine(child.OnHeavyRoute ? Heavy : Edge, new Point(box.Center.X, box.Bottom), new Point(target.Center.X, target.Top));
            }
        }

        var typeface = new Typeface(FontFamily.Default);
        foreach (var (row, box) in _boxes)
        {
            context.DrawRectangle(Box, null, box, 6, 6);
            context.DrawRectangle(row.Heat, row == plan.SelectedRow ? Selected : row.OnHeavyRoute ? Heavy : Border, box, 6, 6);

            // A bar along the bottom as long as the node's share.
            context.FillRectangle(Heavy.Brush!, new Rect(box.Left + 1, box.Bottom - 4, Math.Max(0, (box.Width - 2) * row.Share), 3));
            void Line(string text, double y, IBrush brush, FontWeight weight = FontWeight.Normal)
            {
                var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(typeface.FontFamily, FontStyle.Normal, weight), 11, brush)
                {
                    MaxTextWidth = box.Width - 12,
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                context.DrawText(formatted, new Point(box.Left + 6, box.Top + y));
            }

            if (row.AccessColor is { } access)
            {
                // The access type's colour along the left edge, from blue (cheap) to red (full scan).
                context.FillRectangle(new SolidColorBrush(Color.Parse(access)), new Rect(box.Left + 1, box.Top + 4, 4, box.Height - 10));
            }

            Line((row.HasIssues ? "⚠ " : string.Empty) + row.Node.Operation, 4, Ink, FontWeight.SemiBold);
            Line(row.BoxLabel, 18, Muted);
            Line($"{row.Cost}  ·  {row.Rows}", 32, Muted);
            Line(row.ShareText + (row.Time.Length > 0 ? "  ·  " + row.Time : string.Empty), 46, Ink);
        }
    }

    /// <summary>Draws the whole plan at 100% into a PNG file.</summary>
    public static void SavePng(PlanViewModel plan, string file)
    {
        var diagram = new PlanDiagram { Plan = plan };
        diagram.Measure(Size.Infinity);
        diagram.Arrange(new Rect(diagram.DesiredSize));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)Math.Ceiling(diagram.DesiredSize.Width), (int)Math.Ceiling(diagram.DesiredSize.Height)));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.White, new Rect(diagram.DesiredSize));
        }

        bitmap.Render(diagram);
        bitmap.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    /// <summary>A click on a node selects it.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetPosition(this) / Zoom;
        if (Plan is { } plan && _boxes.FirstOrDefault(b => b.Value.Contains(point)).Key is { } row)
        {
            plan.SelectedRow = row;
            InvalidateVisual();
        }
    }
}
