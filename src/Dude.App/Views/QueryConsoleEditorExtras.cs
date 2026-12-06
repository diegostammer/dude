using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using Dude.Sql.Editing;

namespace Dude.App.Views;

/// <summary>The editor's extra layers: sticky lines, the scrollbar lens, the animated caret and results inside the text.</summary>
public sealed partial class QueryConsoleView
{
    private readonly InlineResultGenerator _inlineResults = new();
    private DispatcherTimer? _caretTimer;
    private Point? _caretFrom;
    private DateTime _caretStarted;

    /// <summary>Where the animated caret is drawn now (text view coordinates); null when the caret is not animated.</summary>
    internal Point? AnimatedCaret { get; private set; }

    /// <summary>Where the animated caret is heading.</summary>
    internal Point? CaretTarget { get; private set; }

    internal bool CaretAnimating => _caretTimer?.IsEnabled == true;

    private void InstallEditorExtras()
    {
        var textView = _editor.TextArea.TextView;
        textView.ScrollOffsetChanged += (_, _) => UpdateStickyLines();
        textView.VisualLinesChanged += (_, _) => UpdateStickyLines();
        textView.ElementGenerators.Add(_inlineResults);
        _editor.TextArea.Caret.PositionChanged += (_, _) => AnimateCaret();
        _editor.Document.Changed += (_, _) =>
        {
            if (_inlineResults.Clear())
            {
                textView.Redraw();
            }
        };
        _editor.TemplateApplied += (_, _) => Dispatcher.UIThread.Post(HookScrollbar);
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(HookScrollbar);
    }

    // ---- Sticky lines ---------------------------------------------------------------------------

    /// <summary>Pins the headers of the statement (and blocks) the top visible line is in.</summary>
    internal void UpdateStickyLines()
    {
        var header = this.FindControl<Border>("StickyHeader")!;
        var textView = _editor.TextArea.TextView;
        if (_console is not { } console || !EditorOptions.StickyLines || !textView.VisualLinesValid || textView.VisualLines.Count == 0)
        {
            header.IsVisible = false;
            return;
        }

        var top = textView.VisualLines[0].FirstDocumentLine;
        var statement = console.Outline.LastOrDefault(o => o.Start <= top.Offset && o.End >= top.Offset);
        var lines = _editor.Text.Split('\n');
        var headers = statement is null ? [] : Dude.Sql.Editing.StickyLines.Headers(lines, top.LineNumber - 1, statement.Line - 1);
        var items = this.FindControl<ItemsControl>("StickyLines")!;
        items.Items.Clear();
        foreach (var index in headers)
        {
            var line = index + 1;
            var button = new Button
            {
                Content = lines[index].TrimEnd(),
                Padding = new Thickness(6, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                FontFamily = _editor.FontFamily,
                FontSize = _editor.FontSize,
            };
            AutomationProperties.SetName(button, Loc.Instance.Format("Console.StickyLine", line));
            button.Click += (_, _) =>
            {
                _editor.ScrollTo(line, 1);
                _editor.CaretOffset = _editor.Document.GetLineByNumber(line).Offset;
            };
            items.Items.Add(button);
        }

        header.Margin = new Thickness(_editor.TextArea.LeftMargins.Sum(m => m.Bounds.Width), 0, 18, 0);
        header.IsVisible = headers.Count > 0;
    }

    // ---- Scrollbar lens -------------------------------------------------------------------------

    private ScrollBar? _scrollbar;

    private void HookScrollbar()
    {
        if (_scrollbar is not null || Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_editor).OfType<ScrollBar>().FirstOrDefault(s => s.Orientation == Orientation.Vertical) is not { } bar)
        {
            return;
        }

        _scrollbar = bar;
        bar.PointerMoved += (_, e) => ShowLens(e.GetPosition(bar).Y);
        bar.PointerExited += (_, _) => this.FindControl<Popup>("Lens")!.IsOpen = false;
    }

    /// <summary>Shows the lines around the scrollbar position <paramref name="y"/> beside the scrollbar.</summary>
    internal void ShowLens(double y)
    {
        var lens = this.FindControl<Popup>("Lens")!;
        if (!EditorOptions.ScrollbarLens || _scrollbar is not { } bar || bar.Bounds.Height <= 0)
        {
            lens.IsOpen = false;
            return;
        }

        var lines = _editor.Text.Split('\n');
        var center = (int)Math.Clamp(y / bar.Bounds.Height * lines.Length, 0, lines.Length - 1);
        var first = Math.Max(0, center - 3);
        this.FindControl<TextBlock>("LensText")!.Text = string.Join('\n', lines.Skip(first).Take(7).Select((l, i) => $"{first + i + 1,4}  {l.TrimEnd()}"));
        lens.PlacementTarget = bar;
        lens.VerticalOffset = Math.Max(0, y - 40);
        lens.IsOpen = true;
    }

    // ---- Animated caret -------------------------------------------------------------------------

    private void AnimateCaret()
    {
        var mode = EditorOptions.CaretAnimation;
        var caret = _editor.TextArea.Caret;
        if (mode == CaretAnimation.None)
        {
            _caretTimer?.Stop();
            AnimatedCaret = CaretTarget = null;
            caret.CaretBrush = null;
            return;
        }

        caret.CaretBrush = Brushes.Transparent;
        var textView = _editor.TextArea.TextView;
        var target = textView.GetVisualPosition(caret.Position, VisualYPosition.LineTop);
        _caretFrom = AnimatedCaret ?? target;
        CaretTarget = target;
        _caretStarted = DateTime.UtcNow;
        _caretTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => StepCaret());
        _caretTimer.Start();
        StepCaret();
    }

    /// <summary>Moves the drawn caret toward its target: quickly (snappy) or with an easing glide.</summary>
    internal void StepCaret()
    {
        if (_caretFrom is not { } from || CaretTarget is not { } to)
        {
            _caretTimer?.Stop();
            return;
        }

        var duration = EditorOptions.CaretAnimation == CaretAnimation.Gliding ? 160.0 : 60.0;
        var t = Math.Min(1, (DateTime.UtcNow - _caretStarted).TotalMilliseconds / duration);
        var eased = 1 - Math.Pow(1 - t, 3);
        AnimatedCaret = new Point(from.X + ((to.X - from.X) * eased), from.Y + ((to.Y - from.Y) * eased));
        _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        if (t >= 1)
        {
            _caretTimer!.Stop(); // started by AnimateCaret, the only place that sets a target
        }
    }

    // ---- Results inside the text ----------------------------------------------------------------

    /// <summary>Shows each result with a known statement under that statement's last line (when the console asks).</summary>
    private void UpdateInlineResults(QueryConsoleViewModel console)
    {
        var document = _editor.Document;
        var blocks = new Dictionary<int, Control>();
        if (console.InlineResults)
        {
            foreach (var result in console.Results.Where(r => r.StatementEnd is { } end && end <= document.TextLength))
            {
                var lineEnd = document.GetLineByOffset(result.StatementEnd!.Value).EndOffset;
                if (!blocks.ContainsKey(lineEnd))
                {
                    blocks[lineEnd] = InlineBlock(console, result);
                }
            }
        }

        _inlineResults.Set(blocks);
        _editor.TextArea.TextView.Redraw();
    }

    /// <summary>A result as it shows inside the editor: its title and summary over a short, read-only grid.</summary>
    private Control InlineBlock(QueryConsoleViewModel console, ResultTabViewModel result)
    {
        var close = new Button { Content = "×", Padding = new Thickness(6, 0), FontSize = 12 };
        AutomationProperties.SetName(close, Loc.Instance["Console.HideInline"]);
        close.Click += (_, _) =>
        {
            result.StatementEnd = null;
            UpdateInlineResults(console);
        };
        var title = new TextBlock { Text = $"{result.Title} · {result.Summary}", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
        result.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ResultTabViewModel.Summary))
            {
                title.Text = $"{result.Title} · {result.Summary}";
            }
        };
        var body = ResultBody(result);
        body.MaxHeight = 150;
        var block = new Border
        {
            // Below the statement's own text: one line down.
            Margin = new Thickness(0, _editor.TextArea.TextView.DefaultLineHeight + 2, 0, 4),
            Padding = new Thickness(6, 3),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Width = Math.Max(240, _editor.TextArea.TextView.Bounds.Width - 40),
            Child = new DockPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { title, close }, [DockPanel.DockProperty] = Avalonia.Controls.Dock.Top }, body } },
        };
        block.Bind(Border.BorderBrushProperty, block.GetResourceObservable("DudeBorderBrush"));
        block.Bind(Border.BackgroundProperty, block.GetResourceObservable("DudeSurfaceBrush"));
        AutomationProperties.SetName(block, Loc.Instance.Format("Console.InlineResult", result.Title));

        // The block's baseline is the text's, so the text keeps its place and the block hangs below it.
        TextBlock.SetBaselineOffset(block, _editor.TextArea.TextView.DefaultBaseline);

        // The block hangs under its line, from the text's left edge.
        block.LayoutUpdated += (_, _) => HangUnderLine(block, _editor.TextArea.TextView);
        return block;
    }

    /// <summary>Puts controls inside the text at the end of lines (offset → control).</summary>
    private sealed class InlineResultGenerator : VisualLineElementGenerator
    {
        private Dictionary<int, Control> _blocks = [];

        public void Set(Dictionary<int, Control> blocks) => _blocks = blocks;

        /// <summary>Forgets every block (the text changed under them); true when there were some.</summary>
        public bool Clear()
        {
            var had = _blocks.Count > 0;
            _blocks = [];
            return had;
        }

        public override int GetFirstInterestedOffset(int startOffset)
        {
            var lineEnd = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
            return _blocks.Keys.Where(k => k >= startOffset && k <= lineEnd).DefaultIfEmpty(-1).Min();
        }

        public override VisualLineElement? ConstructElement(int offset) =>
            new InlineObjectElement(0, _blocks[offset]); // only offsets GetFirstInterestedOffset named
    }

    /// <summary>
    /// Shifts an inline block so it starts at the text's left edge, wherever its line places it. A block that is not in the
    /// text view's window (closing, or not shown yet) has no position there and stays as it is.
    /// </summary>
    internal static void HangUnderLine(Control block, Visual textView)
    {
        if (block.TranslatePoint(default, textView) is not { } at)
        {
            return;
        }

        // The position includes the current shift: undo it to find where the line puts the block.
        var shift = block.RenderTransform is TranslateTransform current ? current.X : 0;
        var wanted = -(at.X - shift) + 4;
        if (Math.Abs(wanted - shift) > 0.5)
        {
            block.RenderTransform = new TranslateTransform(wanted, 0);
        }
    }
}
