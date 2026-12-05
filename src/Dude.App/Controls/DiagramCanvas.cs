using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Tools.Modeling;

namespace Dude.App.Controls;

/// <summary>Draws diagram scenes (the canvas, the navigator and PNG export use it).</summary>
public static class SceneDrawing
{
    private static readonly Dictionary<string, IBrush> Brushes = new(StringComparer.Ordinal);

    public static IBrush? Brush(string? colour)
    {
        if (colour is null)
        {
            return null;
        }

        if (!Brushes.TryGetValue(colour, out var brush))
        {
            brush = Color.TryParse(colour, out var parsed) ? new SolidColorBrush(parsed).ToImmutable() : Avalonia.Media.Brushes.Gray;
            Brushes[colour] = brush;
        }

        return brush;
    }

    private static Pen? Pen(string? colour, double width = 1, bool dashed = false) =>
        colour is null ? null : new Pen(Brush(colour), width, dashed ? new DashStyle([4, 3], 0) : null);

    /// <summary>Draws the scene in diagram units (the caller scales and moves the context).</summary>
    public static void Draw(DrawingContext context, IReadOnlyList<ScenePrimitive> scene)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(scene);
        foreach (var primitive in scene)
        {
            switch (primitive)
            {
                case SceneRect r:
                    context.DrawRectangle(Brush(r.Fill), Pen(r.Stroke, 1, r.Dashed), new Rect(r.X, r.Y, r.Width, r.Height), r.Radius, r.Radius);
                    break;
                case SceneEllipse e:
                    context.DrawEllipse(Brush(e.Fill), Pen(e.Stroke), new Rect(e.X, e.Y, e.Width, e.Height));
                    break;
                case SceneLine l:
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open())
                    {
                        g.BeginFigure(new Point(l.Points[0].X, l.Points[0].Y), false);
                        foreach (var p in l.Points.Skip(1))
                        {
                            g.LineTo(new Point(p.X, p.Y));
                        }

                        g.EndFigure(false);
                    }

                    context.DrawGeometry(null, Pen(l.Stroke, l.Width, l.Dashed), geometry);
                    break;
                case SceneText t:
                    var text = new FormattedText(t.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily(t.Font), FontStyle.Normal, t.Bold ? FontWeight.Bold : FontWeight.Normal), t.Size, Brush(t.Color));
                    context.DrawText(text, new Point(t.X, t.Y));
                    break;
                default: // the last kind of primitive
                    DrawImage(context, (SceneImage)primitive);
                    break;
            }
        }
    }

    private static void DrawImage(DrawingContext context, SceneImage image)
    {
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(image.Base64));
            using var bitmap = new Bitmap(stream);
            context.DrawImage(bitmap, new Rect(image.X, image.Y, image.Width, image.Height));
        }
        catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException or NullReferenceException or IOException)
        {
            context.DrawRectangle(null, Pen("#9AA4B2", 1, true), new Rect(image.X, image.Y, image.Width, image.Height));
        }
    }

    /// <summary>The scene as a PNG file (white background, the bounds' size).</summary>
    public static void Png(IReadOnlyList<ScenePrimitive> scene, (double X, double Y, double Width, double Height) bounds, string path)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height)));
        using (var context = bitmap.CreateDrawingContext())
        {
            context.FillRectangle(Avalonia.Media.Brushes.White, new Rect(0, 0, bounds.Width, bounds.Height));
            using (context.PushTransform(Matrix.CreateTranslation(-bounds.X, -bounds.Y)))
            {
                Draw(context, scene);
            }
        }

        bitmap.Save(path, new PngBitmapEncoderOptions());
    }
}

/// <summary>
/// The diagram canvas: draws the diagram's scene at its zoom and turns the pointer into the diagram's actions (select,
/// move, create, relate, erase, hover highlight, double click to edit, pan with the hand tool), catalog objects dropped
/// on it, and marker keys (Ctrl+digit sets, digit jumps).
/// </summary>
public sealed class DiagramCanvas : Control
{
    public static readonly DataFormat<string> ObjectFormat = DataFormat.CreateStringApplicationFormat("dude-model-object");

    public static readonly StyledProperty<DiagramViewModel?> DiagramProperty = AvaloniaProperty.Register<DiagramCanvas, DiagramViewModel?>(nameof(Diagram));

    private Point? _panFrom;
    private bool _pressed;

    static DiagramCanvas()
    {
        FocusableProperty.OverrideDefaultValue<DiagramCanvas>(true);
        AffectsMeasure<DiagramCanvas>(DiagramProperty);
    }

    public DiagramCanvas()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(ObjectFormat) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (Diagram is { } diagram && e.DataTransfer.TryGetValue(ObjectFormat) is { } id)
            {
                var at = Unscaled(e.GetPosition(this));
                diagram.Drop(id, at.X, at.Y);
            }
        });
    }

    public DiagramViewModel? Diagram
    {
        get => GetValue(DiagramProperty);
        set => SetValue(DiagramProperty, value);
    }

    private double Zoom => Diagram!.Zoom; // asked only while a diagram is shown

    private Point Unscaled(Point point) => new(point.X / Zoom, point.Y / Zoom);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DiagramProperty)
        {
            if (change.OldValue is DiagramViewModel old)
            {
                old.SceneChanged -= OnSceneChanged;
                old.ScrollRequested -= OnScrollRequested;
            }

            if (change.NewValue is DiagramViewModel diagram)
            {
                diagram.SceneChanged += OnSceneChanged;
                diagram.ScrollRequested += OnScrollRequested;
                diagram.Refresh();
            }
        }
    }

    private ScrollViewer? Scroller => this.FindAncestorOfType<ScrollViewer>();

    private void OnSceneChanged(object? sender, EventArgs e)
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void OnScrollRequested(object? sender, (double X, double Y) at)
    {
        if (Scroller is { } scroller)
        {
            scroller.Offset = new Vector(at.X * Zoom, at.Y * Zoom);
            ReportViewport();
        }
    }

    /// <summary>Tells the diagram which part the scroll viewer shows (the navigator draws it).</summary>
    public void ReportViewport()
    {
        if (Scroller is { } scroller && Diagram is { } diagram)
        {
            diagram.SetViewport(scroller.Offset.X / Zoom, scroller.Offset.Y / Zoom, scroller.Viewport.Width / Zoom, scroller.Viewport.Height / Zoom);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Diagram is not { } diagram)
        {
            return default;
        }

        var bounds = DiagramScene.Bounds(diagram.Diagram, 200);
        return new Size(Math.Max(diagram.Diagram.Width, bounds.X + bounds.Width) * Zoom, Math.Max(diagram.Diagram.Height, bounds.Y + bounds.Height) * Zoom);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Avalonia.Media.Brushes.White, new Rect(Bounds.Size));
        if (Diagram is { } diagram)
        {
            using (context.PushTransform(Matrix.CreateScale(Zoom, Zoom)))
            {
                SceneDrawing.Draw(context, diagram.Scene);
            }
        }
    }

    protected override async void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (Diagram is not { } diagram)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        var at = Unscaled(point.Position);
        if (point.Properties.IsRightButtonPressed)
        {
            // A right click selects what is under it for the context menu.
            if (diagram.Tool == DiagramTool.Select && DiagramScene.FigureAt(diagram.Diagram, at.X, at.Y) is { } figure && !diagram.Selected.Contains(figure.Id))
            {
                await diagram.PressAsync(at.X, at.Y).ConfigureAwait(true);
                diagram.Release();
            }

            return;
        }

        if (e.ClickCount == 2)
        {
            diagram.Open(at.X, at.Y);
            return;
        }

        _pressed = true;
        if (diagram.Tool == DiagramTool.Hand)
        {
            _panFrom = e.GetPosition(Scroller);
            return;
        }

        await diagram.PressAsync(at.X, at.Y, e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control)).ConfigureAwait(true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Diagram is not { } diagram)
        {
            return;
        }

        if (_panFrom is { } from && Scroller is { } scroller)
        {
            var now = e.GetPosition(scroller);
            scroller.Offset = new Vector(Math.Max(0, scroller.Offset.X - (now.X - from.X)), Math.Max(0, scroller.Offset.Y - (now.Y - from.Y)));
            _panFrom = now;
            ReportViewport();
            return;
        }

        var at = Unscaled(e.GetPosition(this));
        diagram.Move(at.X, at.Y, _pressed);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _pressed = false;
        _panFrom = null;
        Diagram?.Release();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Diagram is not { } diagram || e.Key is < Key.D1 or > Key.D9)
        {
            return;
        }

        // Ctrl+Shift+digit sets a marker (Ctrl+digit opens a favourite), the digit alone goes back to it.
        var number = e.Key - Key.D0;
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            diagram.SetMarker(number);
        }
        else if (e.KeyModifiers == KeyModifiers.None)
        {
            diagram.GoToMarker(number);
        }
        else
        {
            return;
        }

        e.Handled = true;
    }
}

/// <summary>The navigator: the whole diagram small, the canvas' viewport as a frame that can be dragged.</summary>
public sealed class DiagramNavigator : Control
{
    public static readonly StyledProperty<DiagramViewModel?> DiagramProperty = AvaloniaProperty.Register<DiagramNavigator, DiagramViewModel?>(nameof(Diagram));

    private bool _dragging;

    public DiagramViewModel? Diagram
    {
        get => GetValue(DiagramProperty);
        set => SetValue(DiagramProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DiagramProperty)
        {
            if (change.OldValue is DiagramViewModel old)
            {
                old.SceneChanged -= OnSceneChanged;
            }

            if (change.NewValue is DiagramViewModel diagram)
            {
                diagram.SceneChanged += OnSceneChanged;
            }

            InvalidateVisual();
        }
    }

    private void OnSceneChanged(object? sender, EventArgs e) => InvalidateVisual();

    private (double Scale, double Width, double Height) Fit()
    {
        var diagram = Diagram!.Diagram;
        var bounds = DiagramScene.Bounds(diagram, 0);
        var width = Math.Max(diagram.Width, bounds.X + bounds.Width);
        var height = Math.Max(diagram.Height, bounds.Y + bounds.Height);
        return (Math.Min(Bounds.Width / width, Bounds.Height / height), width, height);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Avalonia.Media.Brushes.White, new Rect(Bounds.Size));
        if (Diagram is not { } diagram || Bounds.Width <= 0)
        {
            return;
        }

        var (scale, _, _) = Fit();
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            SceneDrawing.Draw(context, diagram.Scene);
        }

        var v = diagram.Viewport;
        context.DrawRectangle(null, new Pen(SceneDrawing.Brush("#2F81F7"), 2), new Rect(v.X * scale, v.Y * scale, v.Width * scale, v.Height * scale));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragging = true;
        Center(e.GetPosition(this));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
        {
            Center(e.GetPosition(this));
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
    }

    /// <summary>Moves the viewport so that its centre is at the point.</summary>
    private void Center(Point point)
    {
        if (Diagram is not { } diagram)
        {
            return;
        }

        var (scale, _, _) = Fit();
        var v = diagram.Viewport;
        diagram.ScrollTo((point.X / scale) - (v.Width / 2), (point.Y / scale) - (v.Height / 2));
    }
}
