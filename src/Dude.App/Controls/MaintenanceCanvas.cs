using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;

namespace Dude.App.Controls;

/// <summary>
/// The canvas of the maintenance plan designer: the shown subplan's task cards on a dotted sheet and the arrows between
/// them. Tasks dropped from the toolbox land where they are dropped; a card is dragged to move it; a drag from a card's
/// right-hand dot to another card draws an arrow; a click selects a card or an arrow; Delete removes the selection.
/// </summary>
public sealed class MaintenanceCanvas : Control
{
    /// <summary>A task of the toolbox being dragged (its name).</summary>
    public static readonly DataFormat<string> TaskFormat = DataFormat.CreateStringApplicationFormat("dude-maintenance-task");

    public static readonly StyledProperty<MaintenanceDesignerViewModel?> DesignerProperty =
        AvaloniaProperty.Register<MaintenanceCanvas, MaintenanceDesignerViewModel?>(nameof(Designer));

    /// <summary>The colours of the arrows: success, failure, completion.</summary>
    private static readonly IBrush[] KindBrushes =
    [
        new SolidColorBrush(Color.Parse("#2E9E5B")).ToImmutable(),
        new SolidColorBrush(Color.Parse("#D64545")).ToImmutable(),
        new SolidColorBrush(Color.Parse("#4C7BD9")).ToImmutable(),
    ];

    /// <summary>The stripe colours of the task families: checks, space, indexes, statistics, backups, cleanups.</summary>
    private static readonly IBrush[] TaskBrushes =
    [
        .. new[] { "#7A5AF8", "#B7791F", "#0E9384", "#0E9384", "#2E90FA", "#C11574", "#667085", "#667085" }
            .Select(c => new SolidColorBrush(Color.Parse(c)).ToImmutable()),
    ];

    private static readonly IBrush Shadow = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)).ToImmutable();

    private MaintenanceTaskNode? _moving;

    private Point _grab;

    private MaintenanceTaskNode? _linking;

    private Point _pointer;

    static MaintenanceCanvas()
    {
        FocusableProperty.OverrideDefaultValue<MaintenanceCanvas>(true);
    }

    public MaintenanceCanvas()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(TaskFormat) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.DataTransfer.TryGetValue(TaskFormat) is { } task)
            {
                var at = e.GetPosition(this);
                Designer!.Drop(task, at.X - (MaintenanceTaskNode.Width / 2), at.Y - (MaintenanceTaskNode.Height / 2));
            }
        });
    }

    public MaintenanceDesignerViewModel? Designer => GetValue(DesignerProperty);

    private MaintenanceSubplanDesign Shown => Designer!.Subplan!; // the canvas shows only while there is a subplan

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DesignerProperty && change.NewValue is MaintenanceDesignerViewModel designer)
        {
            designer.Redrawn += (_, _) =>
            {
                InvalidateMeasure();
                InvalidateVisual();
            };
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var nodes = Shown.Nodes;
        return new Size(Math.Max(900, nodes.Select(n => n.X + MaintenanceTaskNode.Width + 240).DefaultIfEmpty(0).Max()),
            Math.Max(520, nodes.Select(n => n.Y + MaintenanceTaskNode.Height + 160).DefaultIfEmpty(0).Max()));
    }

    private IBrush Resource(string key) => (IBrush)this.FindResource(ActualThemeVariant, key)!;

    public override void Render(DrawingContext context)
    {
        // The last subplan removed: the canvas hides, though the renderer may still ask it for a frame.
        if (Designer!.Subplan is not { } subplan)
        {
            return;
        }

        context.FillRectangle(Resource("DudeSurfaceBrush"), new Rect(Bounds.Size));
        var dots = Resource("DudeBorderBrush");
        for (var x = 12.0; x < Bounds.Width; x += 24)
        {
            for (var y = 12.0; y < Bounds.Height; y += 24)
            {
                context.FillRectangle(dots, new Rect(x, y, 2, 2));
            }
        }

        foreach (var arrow in subplan.Arrows)
        {
            DrawArrow(context, arrow);
        }

        var order = MaintenancePlans.Order(subplan.Tasks, subplan.Links).ToList();
        foreach (var node in subplan.Nodes)
        {
            DrawCard(context, node, order.IndexOf(node.Task));
        }

        if (_linking is { } from)
        {
            var (x, y) = from.Port;
            context.DrawLine(new Pen(KindBrushes[(int)Designer!.NewArrowKind], 2, new DashStyle([4, 3], 0)), new Point(x, y), _pointer);
        }
    }

    private void DrawArrow(DrawingContext context, MaintenanceArrow arrow)
    {
        var brush = KindBrushes[(int)arrow.Kind];
        var ((x1, y1), (x2, y2)) = arrow.Ends;
        var pen = new Pen(brush, arrow.IsSelected ? 3.5 : 2, arrow.Kind == MaintenanceLinkKind.Completion ? new DashStyle([6, 3], 0) : null);
        context.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));

        // The head: a filled wedge at the card it reaches.
        var angle = Math.Atan2(y2 - y1, x2 - x1);
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(new Point(x2, y2), true);
            g.LineTo(new Point(x2 - (12 * Math.Cos(angle - 0.4)), y2 - (12 * Math.Sin(angle - 0.4))));
            g.LineTo(new Point(x2 - (12 * Math.Cos(angle + 0.4)), y2 - (12 * Math.Sin(angle + 0.4))));
            g.EndFigure(true);
        }

        context.DrawGeometry(brush, null, head);

        // The label: a pill in the middle saying when the arrow is followed.
        var text = Text(arrow.KindText, 10, brush, FontWeight.SemiBold);
        var pill = new Rect(((x1 + x2) / 2) - (text.Width / 2) - 6, ((y1 + y2) / 2) - (text.Height / 2) - 2, text.Width + 12, text.Height + 4);
        context.DrawRectangle(Resource("DudeFieldBrush"), new Pen(brush, arrow.IsSelected ? 2 : 1), pill, 8, 8);
        context.DrawText(text, new Point(pill.X + 6, pill.Y + 2));
    }

    private void DrawCard(DrawingContext context, MaintenanceTaskNode node, int step)
    {
        var card = new Rect(node.X, node.Y, MaintenanceTaskNode.Width, MaintenanceTaskNode.Height);
        context.DrawRectangle(Shadow, null, card.Translate(new Vector(2, 3)), 8, 8);
        context.DrawRectangle(Resource("DudeFieldBrush"), new Pen(node.IsSelected ? Resource("DudeAccentBrush") : Resource("DudeBorderBrush"), node.IsSelected ? 2 : 1), card, 8, 8);
        context.DrawRectangle(TaskBrushes[MaintenancePlans.Tasks.ToList().IndexOf(node.Task)], null, new Rect(node.X, node.Y + 8, 5, MaintenanceTaskNode.Height - 16), 2, 2);
        context.DrawText(Text(node.Task, 13, Resource("DudeTextBrush"), FontWeight.SemiBold), new Point(node.X + 14, node.Y + 9));
        var detail = step < 0 ? Loc.Instance["Ms.Designer.Unreached"] : Loc.Instance.Format("Ms.Designer.Step", step + 1);
        context.DrawText(Text(detail, 11, Resource("DudeMutedTextBrush"), FontWeight.Normal), new Point(node.X + 14, node.Y + 31));
        var (x, y) = node.Port;
        context.DrawEllipse(Resource("DudeAccentBrush"), new Pen(Resource("DudeFieldBrush"), 2), new Point(x, y), 6, 6);
    }

    private static FormattedText Text(string text, double size, IBrush brush, FontWeight weight) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var at = e.GetPosition(this);
        var subplan = Shown;
        if (subplan.PortAt(at.X, at.Y) is { } port)
        {
            _linking = port;
            _pointer = at;
        }
        else if (subplan.NodeAt(at.X, at.Y) is { } node)
        {
            Designer!.Select(node);
            _moving = node;
            _grab = new Point(at.X - node.X, at.Y - node.Y);
        }
        else
        {
            Designer!.Select(subplan.ArrowAt(at.X, at.Y));
            return;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_moving is { } node)
        {
            node.X = Math.Max(0, at.X - _grab.X);
            node.Y = Math.Max(0, at.Y - _grab.Y);
        }
        else if (_linking is not null)
        {
            _pointer = at;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var at = e.GetPosition(this);
        if (_linking is { } from && Shown.NodeAt(at.X, at.Y) is { } to)
        {
            Designer!.Connect(from, to);
        }

        _linking = null;
        _moving = null;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Delete or Key.Back)
        {
            Designer!.DeleteSelected();
            e.Handled = true;
        }
    }
}
