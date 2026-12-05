using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;

namespace Dude.App.Tests;

/// <summary>
/// The model view on a narrow window, as a user arranges it: the diagram keeps its room, the palettes, the object editor
/// and the task panel are resized with their splitters, the editor collapses and the palettes hide.
/// </summary>
public class ModelLayoutUiTests
{
    private static string T(string key) => Localization.Loc.Instance[key];

    /// <summary>Presses on a splitter, drags it by (<paramref name="dx"/>, <paramref name="dy"/>) and lets go.</summary>
    private static void DragSplitter(User u, Harness h, string name, double dx, double dy)
    {
        var splitter = u.Find<GridSplitter>(name);
        var centre = new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2);
        u.Hover(splitter, centre);
        var start = splitter.TranslatePoint(centre, h.Window)!.Value;
        h.Window.MouseDown(start, MouseButton.Left);
        Harness.Pump();
        for (var i = 1; i <= 4; i++)
        {
            h.Window.MouseMove(start + new Point(dx * i / 4, dy * i / 4));
            Harness.Pump();
        }

        h.Window.MouseUp(start + new Point(dx, dy), MouseButton.Left);
        Harness.Pump();
    }

    private static Grid Body(Harness h) => h.Window.GetVisualDescendants().OfType<ModelView>().Single().FindControl<Grid>("Body")!;

    private static double CanvasWidth(User u) => u.Find<TabControl>("PageTabs").Bounds.Width;

    [AvaloniaFact]
    [Feature("MODL-0048", "MODL-0049")]
    public async Task On_a_narrow_window_the_diagram_keeps_its_room_and_the_panels_resize_collapse_and_hide()
    {
        using var h = new Harness();
        h.Window.Width = 900;
        h.Window.Height = 640;
        var u = new User(h);
        var model = await u.NewModel(h);
        var diagram = u.FirstDiagram(h, model);
        var table = u.Place(diagram, "Model.Figure.Table", 40, 40);
        u.DoubleClickCanvas(h, diagram, (table.X + 20, table.Y + 20));
        model.IsEditing.ShouldBeTrue();
        u.ModelMenu("Model.Menu.Engineering", T("Model.Sync.Menu"));
        model.ActiveTask.ShouldBeOfType<ModelSyncViewModel>();
        Harness.Pump();

        // Every panel keeps to its share: the pages keep the rest of the view.
        var body = Body(h);
        var (width, height) = (body.Bounds.Width, body.Bounds.Height);
        body.ColumnDefinitions[0].ActualWidth.ShouldBeLessThanOrEqualTo(Math.Max(140, width * ModelView.PaletteShare) + 0.5);
        body.ColumnDefinitions[4].ActualWidth.ShouldBeLessThanOrEqualTo(Math.Max(220, width * ModelView.WideTaskShare) + 0.5);
        body.RowDefinitions[2].ActualHeight.ShouldBeLessThanOrEqualTo(Math.Max(140, height * ModelView.EditorShare) + 0.5);
        CanvasWidth(u).ShouldBeGreaterThan(width * 0.25, "the diagram is not squeezed out");
        h.Screenshot("model-narrow-window");

        // The splitters resize the editor, the task panel and the palettes; a size dragged is kept.
        var editor = body.RowDefinitions[2].ActualHeight;
        DragSplitter(u, h, T("Model.EditorSplitter"), 0, 40);
        body.RowDefinitions[2].ActualHeight.ShouldBeLessThan(editor - 20, "dragged down, the editor is lower");
        var task = body.ColumnDefinitions[4].ActualWidth;
        DragSplitter(u, h, T("Model.TaskSplitter"), 60, 0);
        body.ColumnDefinitions[4].ActualWidth.ShouldBeLessThan(task - 30, "dragged right, the task panel is narrower");
        var palettes = body.ColumnDefinitions[0].ActualWidth;
        DragSplitter(u, h, T("Model.PaletteSplitter"), -40, 0);
        body.ColumnDefinitions[0].ActualWidth.ShouldBeLessThan(palettes - 20, "dragged left, the palettes are narrower");
        var dragged = (body.RowDefinitions[2].ActualHeight, body.ColumnDefinitions[4].ActualWidth, body.ColumnDefinitions[0].ActualWidth);

        // A wider window keeps the dragged sizes.
        h.Window.Width = 1280;
        Harness.Pump();
        body.ColumnDefinitions[4].ActualWidth.ShouldBe(dragged.Item2, 1);
        body.ColumnDefinitions[0].ActualWidth.ShouldBe(dragged.Item3, 1);
        h.Window.Width = 900;
        Harness.Pump();

        // The editor collapses to its title bar; the palettes hide; the diagram takes the room.
        var canvasHeight = u.Find<TabControl>("PageTabs").Bounds.Height;
        u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Model.CollapseEditor")));
        model.EditorCollapsed.ShouldBeTrue();
        u.TryFind<GridSplitter>(T("Model.EditorSplitter")).ShouldBeNull();
        u.Find<TabControl>("PageTabs").Bounds.Height.ShouldBeGreaterThan(canvasHeight);
        var canvasWidth = CanvasWidth(u);
        u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Model.ShowPalettes")));
        model.ShowPalettes.ShouldBeFalse();
        CanvasWidth(u).ShouldBeGreaterThan(canvasWidth);
        h.Screenshot("model-narrow-collapsed");
        u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Model.ShowPalettes")));
        u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Model.CollapseEditor")));
        body.RowDefinitions[2].ActualHeight.ShouldBe(dragged.Item1, 1, "the editor comes back at its dragged height");

        // Another task gets the narrower panel.
        u.Tap(T("Model.CloseTask"));
        model.HasTask.ShouldBeFalse();
        body.ColumnDefinitions[4].ActualWidth.ShouldBe(0);
    }

    [AvaloniaFact]
    [Feature("MODL-0048")]
    public void A_model_view_without_a_model_lays_out_without_arranging_panels()
    {
        var view = new ModelView();
        var window = new Window { Width = 600, Height = 400, Content = view };
        window.Show();
        Harness.Pump();
        window.Width = 500;
        Harness.Pump();
        view.FindControl<Grid>("Body")!.ColumnDefinitions[0].Width.ShouldBe(new GridLength(230));
        window.Close();
    }
}
