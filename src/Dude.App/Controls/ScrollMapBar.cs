using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Dude.App.Controls;

/// <summary>
/// A scrollbar drawn as a small map of the script: a stroke per line as long as its text, changed lines marked on the
/// left, problem lines on the right, and the part on screen framed. A click or a drag scrolls there.
/// </summary>
public sealed class ScrollMapBar : Control
{
    /// <summary>Longest line drawn at full width.</summary>
    private const int FullWidthColumns = 100;

    /// <summary>Tallest stroke per line, so that short scripts do not fill the bar with thick bars.</summary>
    private const double MaxLineHeight = 3;

    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#8A94A3"), 0.7);
    private static readonly IBrush ChangedBrush = new SolidColorBrush(Color.Parse("#3FA34D"));
    private static readonly IBrush ProblemBrush = new SolidColorBrush(Color.Parse("#E5484D"));
    private static readonly IBrush ViewportFill = new SolidColorBrush(Color.Parse("#4F81BD"), 0.18);
    private static readonly Pen ViewportPen = new(new SolidColorBrush(Color.Parse("#4F81BD"), 0.6), 1);

    public static readonly StyledProperty<IReadOnlyList<int>> LineLengthsProperty = AvaloniaProperty.Register<ScrollMapBar, IReadOnlyList<int>>(nameof(LineLengths), []);

    public static readonly StyledProperty<IReadOnlySet<int>> ChangedLinesProperty = AvaloniaProperty.Register<ScrollMapBar, IReadOnlySet<int>>(nameof(ChangedLines), new HashSet<int>());

    public static readonly StyledProperty<IReadOnlySet<int>> ProblemLinesProperty = AvaloniaProperty.Register<ScrollMapBar, IReadOnlySet<int>>(nameof(ProblemLines), new HashSet<int>());

    /// <summary>The part on screen: first and last line shown as fractions of all lines (0 to 1).</summary>
    public static readonly StyledProperty<(double From, double To)> ViewportProperty = AvaloniaProperty.Register<ScrollMapBar, (double From, double To)>(nameof(Viewport));

    static ScrollMapBar() => AffectsRender<ScrollMapBar>(LineLengthsProperty, ChangedLinesProperty, ProblemLinesProperty, ViewportProperty);

    public ScrollMapBar() => Cursor = new Cursor(StandardCursorType.Hand);

    /// <summary>The length of each line's text.</summary>
    public IReadOnlyList<int> LineLengths
    {
        get => GetValue(LineLengthsProperty);
        set => SetValue(LineLengthsProperty, value);
    }

    /// <summary>0-based lines changed since the script was opened.</summary>
    public IReadOnlySet<int> ChangedLines
    {
        get => GetValue(ChangedLinesProperty);
        set => SetValue(ChangedLinesProperty, value);
    }

    /// <summary>0-based lines with errors or warnings.</summary>
    public IReadOnlySet<int> ProblemLines
    {
        get => GetValue(ProblemLinesProperty);
        set => SetValue(ProblemLinesProperty, value);
    }

    public (double From, double To) Viewport
    {
        get => GetValue(ViewportProperty);
        set => SetValue(ViewportProperty, value);
    }

    /// <summary>A click or drag asks to show the line at this fraction of the script (0 to 1).</summary>
    public Action<double> ScrollTo { get; set; } = _ => { };

    /// <summary>The height of a line's stroke: the bar's height shared by the lines, at most <see cref="MaxLineHeight"/>.</summary>
    internal static double LineHeight(int lines, double height) => Math.Min(MaxLineHeight, height / Math.Max(1, lines));

    /// <summary>The fraction of the script at <paramref name="y"/>: the strokes stop where the lines do.</summary>
    internal static double FractionAt(double y, int lines, double height)
    {
        var used = Math.Max(1, LineHeight(lines, height) * lines);
        return Math.Clamp(y / used, 0, 1);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, bounds); // the whole bar takes clicks
        var lengths = LineLengths;
        var step = LineHeight(lengths.Count, bounds.Height);
        var stroke = Math.Max(1, step - 0.5);
        var width = bounds.Width - 8;
        for (var i = 0; i < lengths.Count; i++)
        {
            var y = i * step;
            if (lengths[i] > 0)
            {
                context.FillRectangle(Ink, new Rect(4, y, Math.Max(1, width * Math.Min(lengths[i], FullWidthColumns) / FullWidthColumns), stroke));
            }

            if (ChangedLines.Contains(i))
            {
                context.FillRectangle(ChangedBrush, new Rect(0, y, 3, Math.Max(2, stroke)));
            }

            if (ProblemLines.Contains(i))
            {
                context.FillRectangle(ProblemBrush, new Rect(bounds.Width - 4, y, 4, Math.Max(2, stroke)));
            }
        }

        var (from, to) = Viewport;
        var used = step * lengths.Count;
        var frame = new Rect(0, from * used, bounds.Width, Math.Max(4, (to - from) * used));
        context.DrawRectangle(ViewportFill, ViewportPen, frame);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Pointer.Capture(this);
            Scroll(e.GetPosition(this).Y);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Scroll(e.GetPosition(this).Y);
        }
    }

    private void Scroll(double y) => ScrollTo(FractionAt(y, LineLengths.Count, Bounds.Height));
}
