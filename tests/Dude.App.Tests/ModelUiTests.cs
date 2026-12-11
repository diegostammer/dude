using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Settings;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>User steps of the model tab: a new model, its pages, the canvas, the palettes and the task panel.</summary>
internal static class ModelUserExtensions
{
    public static string T(string key) => Loc.Instance[key];

    /// <summary>File › New model, answering the path prompt with a file under the test's folder.</summary>
    public static async Task<ModelDocumentViewModel> NewModel(this User u, Harness h, string name = "shop", string engine = "MySQL / MariaDB")
    {
        u.Menu(T("Menu.File"), T("Cmd.NewModel"));
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the path prompt");
        u.AnswerPrompt(Path.Combine(h.Root, name));
        await u.ChooseEngine(h, engine);
        await ConnectionUserExtensions.Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel, "the model tab");
        u.DismissMenu(h);
        return (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    /// <summary>Answers the new model's question of which engine it targets.</summary>
    public static async Task ChooseEngine(this User u, Harness h, string engine = "MySQL / MariaDB")
    {
        await ConnectionUserExtensions.Until(() => h.ViewModel.Choice.IsOpen, "the engine question");
        u.DismissMenu(h); // the File menu stays open behind the prompt
        h.ViewModel.Choice.Message.ShouldBe(T("Model.ChooseEngine"));
        u.Answer(h, engine);
        await ConnectionUserExtensions.Until(() => !h.ViewModel.Choice.IsOpen, "the engine question to close");
    }

    /// <summary>A menu left open behind a prompt: the user clicks away, onto the dimmed window, to close it.</summary>
    public static void DismissMenu(this User u, Harness h)
    {
        Harness.Pump();
        if (h.Window.GetVisualDescendants().OfType<MenuItem>().Any(m => m.IsSubMenuOpen))
        {
            var away = new Point(h.Window.Bounds.Width - 30, h.Window.Bounds.Height - 8); // the status bar
            h.Window.MouseDown(away, MouseButton.Left);
            h.Window.MouseUp(away, MouseButton.Left);
            Harness.Pump();
        }
    }

    /// <summary>
    /// Clicks the visible control named <paramref name="name"/> once the scroll viewer around it has brought it fully into
    /// view (a panel that just opened can still be moving it).
    /// </summary>
    public static void Tap(this User u, string name)
    {
        var control = u.Find<Control>(name);
        for (var i = 0; i < 40; i++)
        {
            control.BringIntoView();
            Harness.Pump();
            var surface = TopLevel.GetTopLevel(control)!;
            if (control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), surface) is { } point
                && surface.InputHitTest(point) is Visual hit && (hit == control || hit.GetVisualAncestors().Contains(control)))
            {
                break;
            }

            Thread.Sleep(25);
        }

        u.Click(control);
    }

    /// <summary>Clicks the page tab (overview or a diagram) whose page is <paramref name="page"/>.</summary>
    public static void Page(this User u, Harness h, object page)
    {
        Harness.Pump();
        u.Click(h.Window.GetVisualDescendants().OfType<TabItem>().First(t => t.DataContext == page && t.IsEffectivelyVisible));
    }

    /// <summary>Opens the first diagram's page.</summary>
    public static DiagramViewModel FirstDiagram(this User u, Harness h, ModelDocumentViewModel model)
    {
        var diagram = model.Pages.OfType<DiagramViewModel>().First();
        u.Page(h, diagram);
        model.Diagram.ShouldBe(diagram);
        return diagram;
    }

    /// <summary>Clicks the tab (of a tab strip) whose header reads <paramref name="header"/>.</summary>
    public static void HeaderTab(this User u, Harness h, string header)
    {
        Harness.Pump();
        u.Click(h.Window.GetVisualDescendants().OfType<TabItem>().First(t => t.Header as string == header && t.IsEffectivelyVisible));
    }

    /// <summary>Opens the expander whose header reads <paramref name="header"/> (when it is closed).</summary>
    public static void Expand(this User u, Harness h, string header)
    {
        Harness.Pump();
        var expander = h.Window.GetVisualDescendants().OfType<Expander>().First(e => e.Header as string == header && e.IsEffectivelyVisible);
        if (!expander.IsExpanded)
        {
            u.Click(expander.GetVisualDescendants().OfType<ToggleButton>().First());
        }
    }

    public static DiagramCanvas Canvas(this User u) => u.Find<DiagramCanvas>(T("Model.Canvas"));

    /// <summary>Clicks a diagram point (in diagram units) on the canvas.</summary>
    public static void ClickCanvas(this User u, DiagramViewModel diagram, double x, double y) =>
        u.ClickAt(u.Canvas(), new Point(x * diagram.Zoom, y * diagram.Zoom));

    /// <summary>Picks a tool of the diagram's tool bar.</summary>
    public static void Tool(this User u, string key) => u.Click(u.Find<ToggleButton>(T(key)));

    /// <summary>Places a figure with a tool by clicking the canvas; returns it.</summary>
    public static DiagramFigure Place(this User u, DiagramViewModel diagram, string toolKey, double x, double y)
    {
        u.Tool(toolKey);
        var before = diagram.Diagram.Figures.ToList();
        u.ClickCanvas(diagram, x, y);
        return diagram.Diagram.Figures.Except(before).ShouldHaveSingleItem();
    }

    /// <summary>Presses at one canvas point, drags to another and lets go (in diagram units).</summary>
    public static void DragOnCanvas(this User u, Harness h, DiagramViewModel diagram, (double X, double Y) from, (double X, double Y) to)
    {
        var canvas = u.Canvas();
        u.Hover(canvas, new Point(from.X * diagram.Zoom, from.Y * diagram.Zoom));
        var start = canvas.TranslatePoint(new Point(from.X * diagram.Zoom, from.Y * diagram.Zoom), h.Window)!.Value;
        var end = canvas.TranslatePoint(new Point(to.X * diagram.Zoom, to.Y * diagram.Zoom), h.Window)!.Value;
        h.Window.MouseDown(start, MouseButton.Left);
        Harness.Pump();
        for (var i = 1; i <= 4; i++)
        {
            h.Window.MouseMove(start + ((end - start) * (i / 4.0)));
            Harness.Pump();
        }

        h.Window.MouseUp(end, MouseButton.Left);
        Harness.Pump();
    }

    /// <summary>Right-clicks a diagram point and chooses <paramref name="item"/> in the canvas menu.</summary>
    public static void CanvasMenu(this User u, Harness h, DiagramViewModel diagram, (double X, double Y) at, string item)
    {
        var canvas = u.Canvas();
        var point = new Point(at.X * diagram.Zoom, at.Y * diagram.Zoom);
        u.Hover(canvas, point);
        var spot = canvas.TranslatePoint(point, h.Window)!.Value;
        h.Window.MouseDown(spot, MouseButton.Right);
        h.Window.MouseUp(spot, MouseButton.Right);
        Harness.Pump();
        var entry = h.Window.GetVisualDescendants().OfType<Control>().Select(c => c.ContextMenu).OfType<ContextMenu>().Where(m => m.IsOpen)
            .SelectMany(m => m.GetLogicalDescendants().OfType<MenuItem>()).FirstOrDefault(m => m.Header as string == item)
            ?? throw new InvalidOperationException($"The canvas menu has no item \"{item}\".");
        u.Click(entry);
    }

    /// <summary>Clicks a diagram point with Shift held (adds to the selection).</summary>
    public static void ShiftClickCanvas(this User u, Harness h, DiagramViewModel diagram, (double X, double Y) at)
    {
        var canvas = u.Canvas();
        var point = new Point(at.X * diagram.Zoom, at.Y * diagram.Zoom);
        u.Hover(canvas, point);
        var spot = canvas.TranslatePoint(point, h.Window)!.Value;
        h.Window.MouseDown(spot, MouseButton.Left, RawInputModifiers.Shift);
        h.Window.MouseUp(spot, MouseButton.Left, RawInputModifiers.Shift);
        Harness.Pump();
    }

    /// <summary>Double-clicks a diagram point.</summary>
    public static void DoubleClickCanvas(this User u, Harness h, DiagramViewModel diagram, (double X, double Y) at)
    {
        var canvas = u.Canvas();
        var point = new Point(at.X * diagram.Zoom, at.Y * diagram.Zoom);
        u.Hover(canvas, point);
        var spot = canvas.TranslatePoint(point, h.Window)!.Value;
        for (var i = 0; i < 2; i++)
        {
            h.Window.MouseDown(spot, MouseButton.Left);
            h.Window.MouseUp(spot, MouseButton.Left);
        }

        Harness.Pump();
    }

    /// <summary>The text of a list's row showing <paramref name="text"/> (the name in the column grid's row of a column).</summary>
    public static TextBlock ListRow(this User u, string list, string text)
    {
        var box = u.Find<ListBox>(list);
        Harness.Pump();
        return box.GetRealizedContainers().OfType<ListBoxItem>().SelectMany(c => c.GetVisualDescendants().OfType<TextBlock>()).FirstOrDefault(t => t.Text == text)
            ?? throw new InvalidOperationException($"The list {list} has no row \"{text}\".");
    }

    /// <summary>Opens a menu of the model tab's menu bar and clicks one of its items.</summary>
    public static void ModelMenu(this User u, string menuKey, string item)
    {
        var top = u.Find<MenuItem>(T(menuKey));
        if (!top.IsSubMenuOpen)
        {
            u.Click(top);
        }

        u.Click(u.Find<MenuItem>(item));
    }

    /// <summary>Answers the open prompt (a path or a name) by typing over it and pressing Enter.</summary>
    public static async Task Reply(this User u, Harness h, string text)
    {
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the prompt");
        u.AnswerPrompt(text);
        await ConnectionUserExtensions.Until(() => !h.ViewModel.Prompt.IsOpen, "the prompt to close");
    }

    /// <summary>Types into the visible text box with this accessible name and leaves it with Tab.</summary>
    public static void Field(this User u, string name, string text)
    {
        u.TypeInto(u.Find<TextBox>(name), text);
        u.Press(PhysicalKey.Tab);
    }

    /// <summary>Types into the visible auto-complete box with this accessible name and leaves it with Tab.</summary>
    public static void Suggest(this User u, string name, string text)
    {
        u.TypeInto(u.Find<AutoCompleteBox>(name), text);
        u.Press(PhysicalKey.Tab);
    }

    /// <summary>Clicks the row of a list showing <paramref name="text"/>.</summary>
    public static void Row(this User u, string list, string text)
    {
        var box = u.Find<ListBox>(list);
        Harness.Pump();
        var row = box.GetRealizedContainers().OfType<ListBoxItem>().FirstOrDefault(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text || (t.Inlines?.Text?.StartsWith(text, StringComparison.Ordinal) ?? false)))
            ?? throw new InvalidOperationException($"The list {list} has no row \"{text}\".");
        u.Click(row);
    }
}

/// <summary>
/// The model tab end to end, as a user works with it: File › New model, the overview, diagrams and their tools, the
/// palettes, undo and saving, and the editors of model objects.
/// </summary>
public class ModelUiTests
{
    private static string T(string key) => Loc.Instance[key];

    [AvaloniaFact]
    [Feature("MODL-0036", "MODL-0037", "MODL-0038", "MODL-0045", "MODL-0046", "MODL-0062")]
    public async Task The_overview_lists_diagrams_schemas_accounts_scripts_notes_and_data_types_and_edits_them()
    {
        using var h = new Harness();
        var u = new User(h);
        var model = await u.NewModel(h);
        File.Exists(Path.Combine(h.Root, "shop.dudemodel")).ShouldBeTrue("a new model is written at once");
        model.SelectedPage.ShouldBeOfType<ModelOverviewPage>();
        u.Find<ListBox>(T("Model.Diagrams")).ItemCount.ShouldBe(1);
        h.Screenshot("model-overview");

        // Diagrams: add one (it opens), back to the overview, rename, open and delete it.
        u.Tap(T("Model.AddDiagram"));
        model.Model.Diagrams.Count.ShouldBe(2);
        model.Diagram.ShouldNotBeNull().Name.ShouldBe(model.Model.Diagrams[1].Name);
        u.Page(h, model.Pages[0]);
        u.Row(T("Model.Diagrams"), model.Model.Diagrams[1].Name);
        u.Tap(T("Model.RenameDiagram"));
        await u.Reply(h, "Orders");
        model.Model.Diagrams[1].Name.ShouldBe("Orders");
        u.Row(T("Model.Diagrams"), "Orders");
        u.Tap(T("Model.OpenDiagram"));
        model.Diagram.ShouldNotBeNull().Name.ShouldBe("Orders");
        u.Page(h, model.Pages[0]);
        u.Row(T("Model.Diagrams"), "Orders");
        u.Tap(T("Model.DeleteDiagram"));
        model.Model.Diagrams.ShouldHaveSingleItem();

        // A schema: its editor opens; a routine is added to it and edited.
        u.Tap(T("Model.AddSchema"));
        var schema = model.Model.Schemas[1];
        model.Editor.ShouldBeOfType<SchemaEditorViewModel>();
        u.Field(T("Design.Field.name"), "sales");
        u.Field(T("Design.Field.comment"), "Orders and invoices");
        u.Field(T("Design.Field.charset"), "utf8mb4");
        u.Field(T("Design.Field.collation"), "utf8mb4_0900_ai_ci");
        schema.Name.ShouldBe("sales");
        schema.Comment.ShouldBe("Orders and invoices");
        schema.Collation.ShouldBe("utf8mb4_0900_ai_ci");
        u.Tap(T("Model.AddRoutine"));
        var routine = schema.Routines.ShouldHaveSingleItem();
        model.Editor.ShouldBeOfType<RoutineEditorViewModel>();
        u.Field(T("Design.Field.name"), "total");
        u.Pick(T("Properties.Kind"), T("Design.Kind.function"));
        u.Field(T("Design.Field.body"), "CREATE FUNCTION total() RETURNS INT RETURN 1");
        routine.Name.ShouldBe("total");
        routine.Kind.ShouldBe("function");
        routine.Definition.ShouldStartWith("CREATE FUNCTION total()");
        h.Screenshot("model-routine-editor");
        u.Tap(T("Model.CloseEditor"));
        model.IsEditing.ShouldBeFalse();
        u.Row(T("Explorer.Schemas"), "sales");
        model.Editor.ShouldBeOfType<SchemaEditorViewModel>();
        u.Tap(T("Model.AddRoutine"));
        schema.Routines.Select(r => r.Name).ShouldBe(["total", "routine"]);
        u.Tap(T("Explorer.Delete"));
        schema.Routines.ShouldHaveSingleItem();
        u.Row(T("Explorer.Schemas"), "sales");

        // Users and roles with privileges.
        u.Tap(T("Model.AddRole"));
        var role = model.Model.Users.ShouldHaveSingleItem();
        role.IsRole.ShouldBeTrue();
        u.Field(T("Design.Field.name"), "reader");
        u.Tap(T("Model.AddUser"));
        var user = model.Model.Users[1];
        u.Field(T("Design.Field.name"), "app");
        u.Field(T("Design.Field.host"), "10.0.0.%");
        u.Field(T("Model.GrantedRoles"), "reader");
        u.Tap(T("Model.AddPrivilege"));
        u.Field(T("Design.Kind.schema"), "sales");
        u.Field(T("Model.PrivilegeObject"), "orders");
        u.Field(T("Model.PrivilegeList"), "select, insert");
        u.Check(T("Model.GrantOption"));
        var privilege = user.Privileges.ShouldHaveSingleItem();
        (user.Name, user.Host, string.Join(",", user.Roles)).ShouldBe(("app", "10.0.0.%", "reader"));
        (privilege.Schema, privilege.Object, string.Join(",", privilege.Privileges), privilege.GrantOption).ShouldBe(("sales", "orders", "SELECT,INSERT", true));
        h.Screenshot("model-account-editor");
        u.Tap(T("Model.AddPrivilege"));
        user.Privileges.Count.ShouldBe(2);
        u.Tap(T("Model.RemovePrivilege"));
        user.Privileges.ShouldHaveSingleItem();
        u.Row(T("Model.Privileges"), "SELECT, INSERT ON sales.orders");
        u.Tap(T("Model.RemovePrivilege"));
        user.Privileges.ShouldBeEmpty();
        u.Row(T("Model.Accounts"), "reader");
        model.Editor.ShouldBeOfType<AccountEditorViewModel>().IsRole.ShouldBeTrue();

        // A script: written in the model, opened in a new tab.
        u.Tap(T("Model.AddScript"));
        u.Field(T("Design.Field.name"), "seed");
        u.Field(T("Model.ItemText"), "INSERT INTO t VALUES (1);");
        model.Model.Scripts.ShouldHaveSingleItem().Text.ShouldBe("INSERT INTO t VALUES (1);");
        u.Tap(T("Model.OpenScript"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe("INSERT INTO t VALUES (1);");
        u.Click(u.TabHeader(h, model));
        u.Row(T("Model.Scripts"), "seed");
        model.Editor.ShouldBeOfType<TextItemEditorViewModel>().IsScript.ShouldBeTrue();
        u.Tap(T("Model.AddScript"));
        model.Model.Scripts.Count.ShouldBe(2);
        u.Tap(T("Explorer.Delete"));
        model.Model.Scripts.ShouldHaveSingleItem();

        // A note, then deleted with the editor's Delete.
        u.Tap(T("Model.AddNote"));
        u.Field(T("Design.Field.name"), "todo");
        u.Field(T("Model.ItemText"), "Ask about invoices");
        model.Model.Notes.ShouldHaveSingleItem().Text.ShouldBe("Ask about invoices");
        u.Tap(T("Model.AddNote"));
        model.Model.Notes.Count.ShouldBe(2);
        u.Tap(T("Explorer.Delete"));
        u.Row(T("DataSource.Notes"), "todo");
        u.Tap(T("Explorer.Delete"));
        model.Model.Notes.ShouldBeEmpty();
        model.IsEditing.ShouldBeFalse();

        // Data types, and the diagram that shows them.
        u.Tap(T("Model.AddDataType"));
        var type = model.Model.DataTypes.ShouldHaveSingleItem();
        u.Field(T("Design.Field.name"), "address");
        u.Pick(T("Properties.Kind"), T("Model.TypeKind.Structured"));
        u.Field(T("Model.BaseType"), "JSON");
        u.Field(T("Design.Field.comment"), "A postal address");
        u.Field(T("Model.Fields"), "street VARCHAR(80)");
        (type.Name, type.Kind, type.BaseType, type.Comment).ShouldBe(("address", DataTypeKind.Structured, "JSON", "A postal address"));
        type.Fields.ShouldHaveSingleItem().Type.ShouldBe("VARCHAR(80)");
        h.Screenshot("model-data-type-editor");
        u.Tap(T("Model.CloseEditor"));
        u.Row(T("Model.DataTypes"), "address");
        model.Editor.ShouldBeOfType<DataTypeEditorViewModel>();
        u.Tap(T("Model.CloseEditor"));
        u.Tap(T("Model.DataTypesDiagram"));
        model.Diagram.ShouldNotBeNull().Diagram.Figures.ShouldHaveSingleItem().Kind.ShouldBe(FigureKind.DataType);
        h.Screenshot("model-data-types-diagram");

        // A second type joins the diagram; the first keeps its place.
        u.Page(h, model.Pages[0]);
        u.Tap(T("Model.AddDataType"));
        u.Tap(T("Model.CloseEditor"));
        model.Model.DataTypes.Count.ShouldBe(2);
        u.Tap(T("Model.DataTypesDiagram"));
        model.Diagram.ShouldNotBeNull().Diagram.Figures.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    [Feature("MODL-0051", "MODL-0052", "MODL-0053", "MODL-0054", "MODL-0055", "MODL-0056", "MODL-0057")]
    public async Task Model_options_set_naming_display_colours_fonts_and_grid_with_undo_redo_and_saving()
    {
        using var h = new Harness(s => s.Settings.Current.Modeling.AutoSaveSeconds = 1);
        var u = new User(h);
        var model = await u.NewModel(h);
        var o = model.Model.Options;
        u.Expand(h, T("Model.Options"));
        u.Pick(T("Model.ModelTargetVersion"), "5.7");
        u.Field(T("Model.Naming.PrimaryKeyColumn"), "{table}_id");
        u.Field(T("Model.Naming.PrimaryKeyType"), "BIGINT");
        u.Field(T("Model.Naming.ColumnName"), "col{n}");
        u.Field(T("Model.Naming.ColumnType"), "TEXT");
        u.Field(T("Model.Naming.ForeignKeyName"), "fk_{stable}{n}");
        u.Field(T("Model.Naming.ForeignKeyColumn"), "{dtable}_ref");
        u.Field(T("Model.Naming.AssociativeTable"), "{stable}_has_{dtable}");
        u.Field(T("Model.Naming.IndexName"), "ix_{column}");
        u.Pick(T("Model.Naming.OnDelete"), "CASCADE");
        u.Pick(T("Model.Naming.OnUpdate"), "RESTRICT");
        (o.TargetVersion, o.PrimaryKeyColumn, o.PrimaryKeyType, o.ColumnName, o.ColumnType).ShouldBe(("5.7", "{table}_id", "BIGINT", "col{n}", "TEXT"));
        (o.ForeignKeyName, o.ForeignKeyColumn, o.AssociativeTable, o.IndexName).ShouldBe(("fk_{stable}{n}", "{dtable}_ref", "{stable}_has_{dtable}", "ix_{column}"));
        (o.ForeignKeyOnDelete, o.ForeignKeyOnUpdate).ShouldBe(("CASCADE", "RESTRICT"));

        u.Check(T("Model.ShowColumnTypes"), false);
        u.Check(T("Model.ShowColumnFlags"));
        u.Check(T("Model.ShowSchemaNames"));
        u.Check(T("Model.ShowCaptions"));
        u.Check(T("Model.ShowLineCrossings"), false);
        u.SetNumber(T("Model.MaxColumns"), 12);
        u.SetNumber(T("Model.MaxEnumLength"), 8);
        (o.ShowColumnTypes, o.ShowColumnFlags, o.ShowSchemaNames, o.ShowCaptions, o.ShowLineCrossings, o.MaxColumns, o.MaxEnumLength).ShouldBe((false, true, true, true, false, 12, 8));

        u.Suggest(T("Model.TableColour"), "#112233");
        u.Suggest(T("Model.ViewColour"), "#445566");
        u.Suggest(T("Model.GroupColour"), "#778899");
        u.Suggest(T("Model.LayerColour"), "#AABBCC");
        u.Suggest(T("Model.NoteColour"), "#DDEEFF");
        o.NoteColor.ShouldBe("#DDEEFF");
        u.Suggest(T("Model.NoteColour"), "#FFF6BF");
        u.Suggest(T("Model.NoteColour"), "not a colour");
        u.Pick(T("Model.Font"), "Serif");
        u.SetNumber(T("Settings.FontSize"), 13);
        (o.TableColor, o.ViewColor, o.RoutineGroupColor, o.LayerColor, o.NoteColor, o.FontFamily, o.FontSize).ShouldBe(("#112233", "#445566", "#778899", "#AABBCC", "#FFF6BF", "Serif", 13));
        u.Check(T("Model.ShowGrid"), false);
        u.Check(T("Model.SnapToGrid"), false);
        u.SetNumber(T("Model.GridSize"), 25);
        (o.ShowGrid, o.SnapToGrid, o.GridSize).ShouldBe((false, false, 25));
        h.Screenshot("model-options");

        // Undo and redo: the tool bar, the Model menu and the keys.
        u.Tap(T("Model.UndoButton"));
        model.Model.Options.GridSize.ShouldBe(10);
        u.ModelMenu("Model.Menu.Model", model.UndoTitle);
        model.Model.Options.SnapToGrid.ShouldBeTrue();
        u.ModelMenu("Model.Menu.Model", model.RedoTitle);
        model.Model.Options.SnapToGrid.ShouldBeFalse();
        u.Tap(T("Model.RedoButton"));
        model.Model.Options.GridSize.ShouldBe(25);
        u.Row(T("Model.Diagrams"), T("Model.MainDiagram")); // out of the text boxes, which undo their own typing
        u.Press(PhysicalKey.Z, RawInputModifiers.Control);
        model.Model.Options.GridSize.ShouldBe(10);
        u.Press(PhysicalKey.Y, RawInputModifiers.Control);
        model.Model.Options.GridSize.ShouldBe(25);

        // Saving: the button, the menu, Ctrl+S; then auto-save after a change.
        var file = Path.Combine(h.Root, "shop.dudemodel");
        u.Tap(T("Model.SaveModel"));
        model.IsModified.ShouldBeFalse();
        Dude.Tools.Modeling.ModelFile.Load(file).Options.GridSize.ShouldBe(25);
        u.Expand(h, T("Model.Options"));
        u.Check(T("Model.ShowGrid"));
        u.ModelMenu("Model.Menu.Model", T("Csv.Save"));
        Dude.Tools.Modeling.ModelFile.Load(file).Options.ShowGrid.ShouldBeTrue();
        u.Check(T("Model.ShowGrid"), false);
        u.Row(T("Model.Diagrams"), T("Model.MainDiagram"));
        u.Press(PhysicalKey.S, RawInputModifiers.Control);
        Dude.Tools.Modeling.ModelFile.Load(file).Options.ShowGrid.ShouldBeFalse();
        u.Check(T("Model.ShowCaptions"), false);
        model.IsModified.ShouldBeTrue();
        await Until(() => !model.IsModified, "the auto-save", 10);
        model.Status.ShouldBe(Loc.Instance.Format("Model.AutoSaved", "shop.dudemodel"));
        Dude.Tools.Modeling.ModelFile.Load(file).Options.ShowCaptions.ShouldBeFalse();
    }

    /// <summary>A 1×1 PNG, the picture the image tool places.</summary>
    private static string Picture(Harness h)
    {
        var path = Path.Combine(h.Root, "logo.png");
        File.WriteAllBytes(path, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        return path;
    }

    private static (double X, double Y) Inside(DiagramFigure figure) => (figure.X + 30, figure.Y + 10);

    [AvaloniaFact]
    [Feature("MODL-0038", "MODL-0039", "MODL-0040", "MODL-0041", "MODL-0043", "MODL-0044", "MODL-0045")]
    public async Task The_diagram_tools_place_figures_relate_tables_erase_and_pan()
    {
        using var h = new Harness();
        var u = new User(h);
        var model = await u.NewModel(h);
        var diagram = u.FirstDiagram(h, model);
        var schema = model.Model.Schemas[0];

        // Figures: two tables, a view, a routine group, a layer, a note, a label, a shape and a picture.
        var orders = u.Place(diagram, "Model.Figure.Table", 40, 40);
        var customers = u.Place(diagram, "Model.Figure.Table", 320, 40);
        diagram.IsSelect.ShouldBeTrue("a placed figure goes back to the select tool");
        var view = u.Place(diagram, "Model.Figure.View", 40, 330);
        var group = u.Place(diagram, "Model.Figure.RoutineGroup", 240, 330);
        var layer = u.Place(diagram, "Model.Figure.Layer", 460, 300);
        var note = u.Place(diagram, "Model.Figure.Note", 40, 440);
        var label = u.Place(diagram, "Model.Figure.Label", 240, 450);
        var shape = u.Place(diagram, "Model.Figure.Shape", 500, 340);
        u.Tool("Model.Figure.Image");
        u.ClickCanvas(diagram, 560, 160);
        await u.Reply(h, Picture(h));
        var image = diagram.Diagram.Figures.Last();
        image.Kind.ShouldBe(FigureKind.Image);
        image.ImageData.ShouldNotBeNullOrEmpty();
        (orders.Kind, view.Kind, group.Kind, layer.Kind, note.Kind, label.Kind, shape.Kind)
            .ShouldBe((FigureKind.Table, FigureKind.View, FigureKind.RoutineGroup, FigureKind.Layer, FigureKind.Note, FigureKind.Label, FigureKind.Shape));
        diagram.Diagram.Figures[0].ShouldBe(layer, "a layer lies behind the figures");
        schema.Tables.Count.ShouldBe(2);
        schema.Views.ShouldHaveSingleItem();
        schema.RoutineGroups.ShouldHaveSingleItem();
        shape.Group.ShouldBeNull();
        layer.Contains(shape.X + 5, shape.Y + 5).ShouldBeTrue();

        // The view's editor: name, algorithm, security, check option and query.
        u.DoubleClickCanvas(h, diagram, Inside(view));
        model.Editor.ShouldBeOfType<ViewEditorViewModel>();
        u.Field(T("Design.Field.name"), "big_orders");
        u.Pick(T("Design.Field.algorithm"), "MERGE");
        u.Pick(T("Design.Field.security"), "INVOKER");
        u.Pick(T("Design.Field.checkOption"), "CASCADED");
        u.Field(T("Design.Field.query"), "SELECT 1 AS one");
        var modelView = schema.Views.Single();
        (modelView.Name, modelView.Algorithm, modelView.Security, modelView.CheckOption, modelView.Definition)
            .ShouldBe(("big_orders", "MERGE", "INVOKER", "CASCADED", "SELECT 1 AS one"));
        u.Tap(T("Model.CloseEditor"));

        // A routine group shows the routines chosen in its editor.
        u.Page(h, model.Pages[0]);
        u.Row(T("Explorer.Schemas"), "mydb");
        u.Tap(T("Model.AddRoutine"));
        u.Tap(T("Model.CloseEditor"));
        u.Page(h, diagram);
        u.DoubleClickCanvas(h, diagram, Inside(group));
        model.Editor.ShouldBeOfType<RoutineGroupEditorViewModel>();
        u.Field(T("Design.Field.name"), "reports");
        u.Check("routine");
        schema.RoutineGroups.Single().Routines.ShouldBe(["routine"]);
        schema.RoutineGroups.Single().Name.ShouldBe("reports");
        h.Screenshot("model-routine-group");
        u.Tap(T("Model.CloseEditor"));

        // The image tool asks for a picture; no file, no figure.
        var count = diagram.Diagram.Figures.Count;
        u.Tool("Model.Figure.Image");
        u.ClickCanvas(diagram, 600, 40);
        await u.Reply(h, Path.Combine(h.Root, "missing.png"));
        diagram.Diagram.Figures.Count.ShouldBe(count);
        diagram.IsSelect.ShouldBeTrue();

        // Relationships: click the child table, then the parent.
        var child = (ModelTable)model.Model.Find(orders.ObjectId!)!;
        var parent = (ModelTable)model.Model.Find(customers.ObjectId!)!;
        foreach (var tool in new[] { "Model.Tool.OneToMany", "Model.Tool.OneToOne", "Model.Tool.OneToOneIdentifying", "Model.Tool.OneToManyIdentifying" })
        {
            u.Tool(tool);
            diagram.Hint.ShouldBe(T("Model.Hint.RelateChild"));
            u.ClickCanvas(diagram, Inside(orders).X, Inside(orders).Y);
            diagram.Hint.ShouldBe(T("Model.Hint.RelateParent"));
            u.ClickCanvas(diagram, Inside(customers).X, Inside(customers).Y);
        }

        child.ForeignKeys.Count.ShouldBe(4);
        child.ForeignKeys.ShouldAllBe(k => k.ReferencedTable == parent.Name);
        child.PrimaryKey!.Columns.Count.ShouldBeGreaterThan(1, "identifying relationships put the key into the child's primary key");
        u.Tool("Model.Tool.ManyToMany");
        u.ClickCanvas(diagram, Inside(orders).X, Inside(orders).Y);
        u.ClickCanvas(diagram, Inside(customers).X, Inside(customers).Y);
        schema.Tables.Count.ShouldBe(3, "n:m adds the associative table");
        diagram.Diagram.Figures.Count(f => f.Kind == FigureKind.Table).ShouldBe(3);
        child.Columns.Add(new ModelColumn { Name = "buyer", Type = "INT" });
        u.Tool("Model.Tool.ExistingColumns");
        u.ClickCanvas(diagram, Inside(orders).X, Inside(orders).Y);
        u.ClickCanvas(diagram, Inside(customers).X, Inside(customers).Y);
        await u.Reply(h, "buyer");
        child.ForeignKeys.ShouldContain(k => k.Columns.SequenceEqual(new[] { "buyer" }));
        u.Tool("Model.Tool.ExistingColumns");
        u.ClickCanvas(diagram, Inside(orders).X, Inside(orders).Y);
        u.ClickCanvas(diagram, Inside(customers).X, Inside(customers).Y);
        await u.Reply(h, "nothing");
        model.Status.ShouldBe(T("Model.ColumnsDoNotMatch"));
        h.Screenshot("model-diagram-tools");

        // A relationship line: hovering highlights it, a click opens the child table.
        var line = DiagramScene.Lines(model.Model, diagram.Diagram).First(l => l.Child == child);
        var (a, b) = (line.Points[0], line.Points[1]);
        var middle = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var before = diagram.Scene;
        u.Hover(u.Canvas(), new Point(middle.Item1, middle.Item2));
        diagram.Scene.ShouldNotBeSameAs(before);
        u.ClickCanvas(diagram, middle.Item1, middle.Item2);
        model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.ShouldBe(child);
        u.Tap(T("Model.CloseEditor"));

        // Select drags figures; the eraser takes one off; the hand pans the canvas.
        var x = orders.X;
        u.DragOnCanvas(h, diagram, Inside(orders), (Inside(orders).X + 40, Inside(orders).Y + 40));
        orders.X.ShouldBe(x + 40);
        u.Tool("Model.Tool.Eraser");
        u.ClickCanvas(diagram, label.X + 5, label.Y + 5);
        diagram.Diagram.Figures.ShouldNotContain(label);
        u.Tool("Model.Tool.Hand");
        diagram.Hint.ShouldBe(T("Model.Hint.Hand"));
        var scroller = u.Canvas().FindAncestorOfType<ScrollViewer>()!;
        u.DragOnCanvas(h, diagram, (400, 400), (300, 300));
        scroller.Offset.X.ShouldBeGreaterThan(0);
        u.Tool("Model.Tool.Select");
        diagram.IsSelect.ShouldBeTrue();

        // Every diagram shares the model's objects: a second diagram shows the same table.
        u.Page(h, model.Pages[0]);
        u.Tap(T("Model.AddDiagram"));
        var second = model.Diagram.ShouldNotBeNull();
        second.ShouldNotBe(diagram);
        u.Place(second, "Model.Figure.Table", 40, 40);
        second.Diagram.Figures.ShouldHaveSingleItem();
        schema.Tables.Count.ShouldBe(4);
    }

    [AvaloniaFact]
    [Feature("MODL-0023", "MODL-0042", "MODL-0048", "MODL-0049", "MODL-0050", "MODL-0057")]
    public async Task Palettes_the_canvas_menu_and_markers_arrange_and_edit_figures()
    {
        using var h = new Harness();
        var u = new User(h);
        var model = await u.NewModel(h);
        var diagram = u.FirstDiagram(h, model);
        var a = u.Place(diagram, "Model.Figure.Table", 40, 40);
        var b = u.Place(diagram, "Model.Figure.Table", 300, 40);
        var note = u.Place(diagram, "Model.Figure.Note", 40, 300);
        var shape = u.Place(diagram, "Model.Figure.Shape", 300, 300);

        // The properties palette edits the selected figure.
        u.ClickCanvas(diagram, note.X + 10, note.Y + 10);
        u.HeaderTab(h, T("Properties.Title"));
        u.Field(T("Model.FigureText"), "Remember the invoices");
        u.Suggest(T("Model.FigureColour"), "#FFCC00");
        u.SetNumber(T("Model.FigureX"), 60);
        u.SetNumber(T("Model.FigureY"), 320);
        u.SetNumber(T("Model.FigureWidth"), 200);
        u.SetNumber(T("Model.FigureHeight"), 90);
        u.Suggest(T("Model.Font"), "Serif");
        u.SetNumber(T("Settings.FontSize"), 14);
        u.Check(T("Model.Locked"));
        (note.Text, note.Color, note.X, note.Y, note.Width, note.Height, note.FontFamily, note.FontSize, note.Locked)
            .ShouldBe(("Remember the invoices", "#FFCC00", 60d, 320d, 200d, 90d, "Serif", (double?)14, true));
        u.ClickCanvas(diagram, shape.X + 10, shape.Y + 10);
        u.Pick(T("Model.FigureShape"), T("Model.Shape.ellipse"));
        shape.Shape.ShouldBe("ellipse");
        h.Screenshot("model-properties");

        // The canvas menu: edit, order, lock, group, remove and delete.
        u.CanvasMenu(h, diagram, Inside(a), T("Model.EditObject"));
        model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.Id.ShouldBe(a.ObjectId);
        u.Tap(T("Model.CloseEditor"));
        u.CanvasMenu(h, diagram, Inside(a), T("Model.BringToFront"));
        diagram.Diagram.Figures[^1].ShouldBe(a);
        u.CanvasMenu(h, diagram, Inside(a), T("Model.SendToBack"));
        diagram.Diagram.Figures[0].ShouldBe(a);
        u.CanvasMenu(h, diagram, Inside(a), T("Model.Lock"));
        a.Locked.ShouldBeTrue();
        u.CanvasMenu(h, diagram, Inside(a), T("Model.Lock"));
        a.Locked.ShouldBeFalse();
        u.ClickCanvas(diagram, Inside(a).X, Inside(a).Y);
        u.ShiftClickCanvas(h, diagram, Inside(b));
        diagram.Selected.Count.ShouldBe(2);
        u.CanvasMenu(h, diagram, Inside(b), T("Model.Group"));
        a.Group.ShouldNotBeNull().ShouldBe(b.Group);
        u.CanvasMenu(h, diagram, Inside(b), T("Model.Ungroup"));
        (a.Group, b.Group).ShouldBe((null, null));
        u.ClickCanvas(diagram, Inside(b).X, Inside(b).Y);
        u.CanvasMenu(h, diagram, Inside(b), T("Model.RemoveFromDiagram"));
        diagram.Diagram.Figures.ShouldNotContain(b);
        model.Model.Find(b.ObjectId!).ShouldNotBeNull("the table stays in the model");
        u.CanvasMenu(h, diagram, (shape.X + 10, shape.Y + 10), T("Model.DeleteFromModel"));
        diagram.Diagram.Figures.ShouldNotContain(shape);

        // The catalog: a double click opens a table, a drag puts it back on the diagram.
        u.HeaderTab(h, T("Model.Catalog"));
        u.ToggleExpanded("mydb");
        var tableB = (ModelTable)model.Model.Find(b.ObjectId!)!;
        u.DoubleClick(u.TreeRow(tableB.Name));
        model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.ShouldBe(tableB);
        u.Tap(T("Model.CloseEditor"));
        u.Click(u.TreeRow(tableB.Name), MouseButton.Right); // a right press starts no drag
        u.CloseMenus();
        var item = new DataTransferItem();
        item.Set(DiagramCanvas.ObjectFormat, tableB.Id);
        var data = new DataTransfer();
        data.Add(item);
        u.Drag(u.TreeRow(tableB.Name), data, at: u.Canvas().TranslatePoint(new Point(320, 60), h.Window));
        diagram.Diagram.Figures.ShouldContain(f => f.ObjectId == tableB.Id);
        u.DoubleClickCanvas(h, diagram, Inside(a));
        model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.Id.ShouldBe(a.ObjectId);
        u.Tap(T("Model.CloseEditor"));

        model.Change("type", () => model.Model.DataTypes.Add(new ModelDataType { Name = "money" }));
        u.DoubleClick(u.TreeRow(T("Model.DataTypes")));
        model.Editor.ShouldBeNull("the data types group is no object");
        var catalog = u.Find<TreeView>(T("Model.Catalog"));
        var empty = new Point(catalog.Bounds.Width / 2, catalog.Bounds.Height - 6);
        u.ClickAt(catalog, empty);
        u.ClickAt(catalog, empty); // a double click below the rows
        model.Editor.ShouldBeNull("nothing there");

        // The navigator: zoom and the viewport.
        u.HeaderTab(h, T("Model.Navigator"));
        u.Tap(T("Model.ZoomIn"));
        diagram.Zoom.ShouldBe(1.25);
        u.Tap(T("Model.ZoomOut"));
        u.Tap(T("Model.ZoomOut"));
        diagram.Zoom.ShouldBe(0.75);
        u.Tap(T("Model.ZoomReset"));
        diagram.Zoom.ShouldBe(1);
        var slider = u.Find<Slider>(T("Plan.Zoom"));
        u.ClickAt(slider, new Point(slider.Bounds.Width - 4, slider.Bounds.Height / 2));
        diagram.Zoom.ShouldBeGreaterThan(1);
        u.Tap(T("Model.ZoomReset"));
        h.Screenshot("model-navigator");

        // Markers: Ctrl+Shift+digit remembers the place, the digit goes back to it.
        u.ClickCanvas(diagram, 620, 480);
        u.Press(PhysicalKey.Digit2, RawInputModifiers.Control | RawInputModifiers.Alt);
        diagram.Diagram.Markers.ShouldBeEmpty("other chords are not markers");
        u.Press(PhysicalKey.Digit1, RawInputModifiers.Control | RawInputModifiers.Shift);
        diagram.Diagram.Markers.ShouldHaveSingleItem().Number.ShouldBe(1);
        model.Status.ShouldBe(Loc.Instance.Format("Model.MarkerSet", 1));
        var navigator = u.Find<DiagramNavigator>(T("Model.Navigator"));
        u.ClickAt(navigator, new Point(navigator.Bounds.Width - 4, navigator.Bounds.Height - 4));
        var scroller = u.Canvas().FindAncestorOfType<ScrollViewer>()!;
        scroller.Offset.X.ShouldBeGreaterThan(0, "the navigator moves the view");
        u.ClickCanvas(diagram, (scroller.Offset.X + 20) / diagram.Zoom, (scroller.Offset.Y + 20) / diagram.Zoom);
        u.Press(PhysicalKey.Digit1);
        scroller.Offset.X.ShouldBe(0);
        model.Status.ShouldBe(Loc.Instance.Format("Model.MarkerGone", 1));
    }

    [AvaloniaFact]
    [Feature("MODL-0010", "MODL-0015", "MODL-0023", "MODL-0038", "MODL-0058")]
    public async Task The_diagram_menu_arranges_combines_models_exports_copies_and_prints()
    {
        using var h = new Harness();
        var other = ModelDocumentViewModel.NewModel("crm");
        ModelEditing.AddTable(other, other.Schemas[0], "contacts");
        ModelFile.Save(other, Path.Combine(h.Root, "crm.dudemodel"));
        var u = new User(h);
        var model = await u.NewModel(h);
        var diagram = u.FirstDiagram(h, model);
        var a = u.Place(diagram, "Model.Figure.Table", 40, 40);
        var b = u.Place(diagram, "Model.Figure.Table", 60, 60);

        u.ModelMenu("Model.Menu.Diagram", T("Model.AutoArrange"));
        (b.Y >= a.Y + a.Height || b.X >= a.X + a.Width).ShouldBeTrue("arranged tables do not overlap");
        u.ModelMenu("Model.Menu.Diagram", T("Model.SelectAll"));
        diagram.Selected.Count.ShouldBe(2);
        u.ModelMenu("Model.Menu.Diagram", T("Model.OtherModel"));
        await u.Reply(h, Path.Combine(h.Root, "crm.dudemodel"));
        var linked = diagram.Diagram.Figures.Where(f => f.ModelFile is not null).ShouldHaveSingleItem();
        linked.ModelFile.ShouldBe("crm.dudemodel");
        u.ModelMenu("Model.Menu.Diagram", T("Model.OtherModel"));
        await u.Reply(h, Path.Combine(h.Root, "nothing.dudemodel"));
        model.Status.ShouldBe(Loc.Instance.Format("Model.NotAModel", Path.Combine(h.Root, "nothing.dudemodel")));
        h.Screenshot("model-other-model");

        async Task<string> Export(string item, string name)
        {
            u.ModelMenu("Model.Menu.Diagram", T(item));
            var path = Path.Combine(h.Root, name);
            await u.Reply(h, path);
            File.Exists(path).ShouldBeTrue(name);
            model.Status.ShouldBe(Loc.Instance.Format("Model.Exported", path));
            return path;
        }

        File.ReadAllBytes(await Export("Model.ExportPng", "erd.png"))[1..4].ShouldBe("PNG"u8.ToArray());
        File.ReadAllText(await Export("Model.ExportSvg", "erd.svg")).ShouldContain("contacts");
        File.ReadAllText(await Export("Model.ExportPdf", "erd.pdf")).ShouldStartWith("%PDF");
        File.ReadAllText(await Export("Model.ExportPostScript", "erd.eps")).ShouldStartWith("%!PS");
        File.ReadAllText(await Export("Objects.Print", "erd-print.pdf")).ShouldStartWith("%PDF");
        u.ModelMenu("Model.Menu.Diagram", T("Model.CopySvg"));
        (await h.ClipboardText()).ShouldNotBeNull().ShouldStartWith("<svg");
        model.Status.ShouldBe(T("Model.Copied"));
    }

    [AvaloniaFact]
    [Feature("DSGN-0011", "DSGN-0035", "DSGN-0036", "DSGN-0037", "DSGN-0067", "DSGN-0068", "DSGN-0069", "DSGN-0070", "DSGN-0077", "DSGN-0078", "DSGN-0079")]
    public async Task The_table_designer_edits_columns_keys_checks_triggers_partitions_options_and_rows()
    {
        using var h = new Harness();
        var u = new User(h);
        var model = await u.NewModel(h);
        var diagram = u.FirstDiagram(h, model);
        var figure = u.Place(diagram, "Model.Figure.Table", 40, 40);
        var parentFigure = u.Place(diagram, "Model.Figure.Table", 300, 40);
        var parent = (ModelTable)model.Model.Find(parentFigure.ObjectId!)!;
        u.DoubleClickCanvas(h, diagram, Inside(figure));
        var designer = model.Editor.ShouldBeOfType<TableDesignViewModel>();
        var table = designer.Table;

        // Columns: add, name, type, details and flags.
        u.Tap(T("Model.AddColumn"));
        u.Tap(T("Model.AddColumn"));
        table.Columns.Count.ShouldBe(3);
        u.Field(T("Design.Field.name"), "email");
        u.Suggest(T("Properties.DataType"), "varchar(120)");
        u.Field(T("Properties.Default"), "'none'");
        u.Field(T("Properties.OnUpdate"), "CURRENT_TIMESTAMP");
        u.Field(T("Design.Field.comment"), "Where we write");
        u.Field(T("Design.Field.charset"), "utf8mb4");
        u.Field(T("Design.Field.collation"), "utf8mb4_bin");
        var email = table.Column("email").ShouldNotBeNull();
        (email.Type, email.Default, email.OnUpdate, email.Comment, email.Charset, email.Collation)
            .ShouldBe(("VARCHAR(120)", "'none'", "CURRENT_TIMESTAMP", "Where we write", "utf8mb4", "utf8mb4_bin"));
        foreach (var flag in new[] { "NN", "UQ", "B", "UN", "ZF", "AI", "G" })
        {
            u.Check($"{T("Model.Flag." + flag)} email");
        }

        u.Field(T("Properties.Generated"), "LOWER(name)");
        u.Check(T("Model.Stored"));
        (email.NotNull, table.IsUnique("email"), email.Binary, email.Unsigned, email.ZeroFill, email.AutoIncrement, email.Generated, email.Stored)
            .ShouldBe((true, true, true, true, true, true, "LOWER(name)", true));
        u.Check($"{T("Model.Flag.PK")} email");
        table.PrimaryKey!.Columns.Select(c => c.Column).ShouldBe(["id", "email"]);
        u.Check($"{T("Model.Flag.PK")} email", false);
        u.Check($"{T("Model.Flag.UQ")} email", false);
        u.Check($"{T("Model.Flag.G")} email", false);
        (table.PrimaryKey!.Columns.Count, table.IsUnique("email"), email.Generated).ShouldBe((1, false, (string?)null));
        h.Screenshot("model-table-designer");

        // Moving, the column menu (defaults, move, copy, paste, remove) and the buttons.
        u.Tap(T("Model.MoveUp"));
        table.Columns[1].ShouldBe(email);
        u.Tap(T("Model.MoveDown"));
        table.Columns[2].ShouldBe(email);
        var grid = T("Model.ColumnGrid");
        foreach (var (entry, value) in new[] { ("NULL", "NULL"), ("0", "0"), ("''", "''"), ("CURRENT_TIMESTAMP", "CURRENT_TIMESTAMP"), (T("Model.NoDefault"), null) })
        {
            u.ChooseFromSubmenu(u.ListRow(grid, "email"), T("Model.SetDefault"), entry);
            email.Default.ShouldBe(value);
        }

        u.ChooseFromMenu(u.ListRow(grid, "email"), T("Model.MoveUp"));
        table.Columns[1].ShouldBe(email);
        u.ChooseFromMenu(u.ListRow(grid, "email"), T("Model.MoveDown"));
        table.Columns[2].ShouldBe(email);
        u.ChooseFromMenu(u.ListRow(grid, "email"), T("Model.CopyColumn"));
        u.ChooseFromMenu(u.ListRow(grid, "email"), T("Model.PasteColumn"));
        table.Columns.Select(c => c.Name).ShouldContain("email2");
        u.ChooseFromMenu(u.ListRow(grid, "email2"), T("Model.RemoveColumn"));
        table.Column("email2").ShouldBeNull();
        u.Click(u.ListRow(grid, "column"));
        u.Tap(T("Model.RemoveColumn"));
        table.Columns.Select(c => c.Name).ShouldBe(["id", "email"]);

        // The structure tree shows a column on its tab.
        u.ToggleExpanded(T("Explorer.Columns"));
        u.Click(u.TreeRow("id"));
        designer.SelectedColumn!.Name.ShouldBe("id");

        // Indexes with prefix lengths, descending parts, method, block size, parser, comment and visibility.
        u.HeaderTab(h, T("Explorer.Indexes"));
        u.Tap(T("Model.AddIndex"));
        u.Field(T("Design.Field.name"), "ix_email");
        u.Pick(T("Properties.Kind"), "Unique");
        u.Field(T("Explorer.Columns"), "email(10) DESC, id");
        u.Pick(T("Design.Field.using"), "BTREE");
        u.Field(T("Design.Field.keyBlockSize"), "8");
        u.Field(T("Design.Field.parser"), "ngram");
        u.Field(T("Design.Field.comment"), "lookup");
        u.Check(T("Design.Field.visible"), false);
        var index = table.Indexes.Single(i => i.Name == "ix_email");
        (index.Kind, index.Columns[0].Length, index.Columns[0].Descending, index.Using, index.KeyBlockSize, index.Parser, index.Comment, index.Visible)
            .ShouldBe((IndexKind.Unique, (int?)10, true, "BTREE", "8", "ngram", "lookup", false));
        u.Tap(T("Model.AddIndex"));
        table.Indexes.Count.ShouldBe(3);
        u.Tap(T("Model.RemoveIndex"));
        table.Indexes.Count.ShouldBe(2);
        u.Click(u.ListRow(T("Explorer.Indexes"), "ix_email (email(10) DESC, id)"));
        designer.SelectedIndex!.Index.ShouldBe(index);

        // Foreign keys: referenced table and columns, rules, and the missing local columns.
        u.HeaderTab(h, T("Explorer.ForeignKeys"));
        u.Tap(T("Model.AddForeignKey"));
        u.Field(T("Design.Field.name"), "fk_parent");
        u.Suggest(T("Properties.References"), "mydb." + parent.Name);
        u.Pick(T("Properties.OnDelete"), "CASCADE");
        u.Pick(T("Properties.OnUpdate"), "SET NULL");
        var key = table.ForeignKeys.Single();
        (key.Name, key.ReferencedTable, string.Join(",", key.ReferencedColumns), key.OnDelete, key.OnUpdate).ShouldBe(("fk_parent", parent.Name, "id", "CASCADE", "SET NULL"));
        u.Tap(T("Model.AddKeyColumns"));
        key.Columns.ShouldBe([parent.Name + "_id"]);
        table.Column(parent.Name + "_id").ShouldNotBeNull();
        u.Field(T("Explorer.Columns"), "email");
        u.Field(T("Model.ReferencedColumns"), "id");
        key.Columns.ShouldBe(["email"]);
        u.Tap(T("Model.AddForeignKey"));
        u.Tap(T("Model.RemoveForeignKey"));
        table.ForeignKeys.ShouldHaveSingleItem();
        u.Click(u.ListRow(T("Explorer.ForeignKeys"), designer.ForeignKeys[0].Summary));
        designer.SelectedForeignKey!.Key.ShouldBe(key);

        // Checks and triggers.
        u.HeaderTab(h, T("Explorer.Checks"));
        u.Tap(T("Model.AddCheck"));
        u.Field(T("Design.Field.name"), "chk_email");
        u.Field(T("Properties.Expression"), "email <> ''");
        u.Check(T("Model.Enforced"), false);
        var check = table.Checks.ShouldHaveSingleItem();
        (check.Name, check.Expression, check.Enforced).ShouldBe(("chk_email", "email <> ''", false));
        u.Tap(T("Model.AddCheck"));
        u.Tap(T("Model.RemoveCheck"));
        table.Checks.ShouldHaveSingleItem();
        u.Click(u.ListRow(T("Explorer.Checks"), "chk_email: email <> ''"));
        designer.SelectedCheck!.Check.ShouldBe(check);
        u.HeaderTab(h, T("Explorer.Triggers"));
        u.Tap(T("Model.AddTrigger"));
        u.Field(T("Design.Field.name"), "trg_email");
        u.Field(T("Design.Field.order"), "FOLLOWS other");
        u.Pick(T("Design.Field.timing"), "AFTER");
        u.Pick(T("Design.Field.event"), "UPDATE");
        u.Field(T("Design.Field.body"), "BEGIN END");
        var trigger = table.Triggers.ShouldHaveSingleItem();
        (trigger.Name, trigger.Order, trigger.Timing, trigger.Event, trigger.Body).ShouldBe(("trg_email", "FOLLOWS other", "AFTER", "UPDATE", "BEGIN END"));
        u.Tap(T("Model.AddTrigger"));
        u.Tap(T("Model.RemoveTrigger"));
        table.Triggers.ShouldHaveSingleItem();
        u.Click(u.ListRow(T("Explorer.Triggers"), "trg_email (AFTER UPDATE)"));
        designer.SelectedTrigger!.Trigger.ShouldBe(trigger);

        // Partitioning and subpartitioning.
        u.HeaderTab(h, T("Model.Partitioning"));
        u.Pick(T("Design.Field.strategy"), "RANGE");
        u.Field(T("Model.PartitionExpression"), "id");
        u.Field(T("Model.PartitionCount"), "4");
        u.Pick(T("Model.SubMethod"), "HASH");
        u.Field(T("Model.SubExpression"), "id");
        u.Field(T("Model.SubCount"), "2");
        u.Tap(T("Model.AddPartition"));
        u.Field(T("Design.Field.name"), "p_low");
        u.Field(T("Design.Field.values"), "LESS THAN (100)");
        u.Field(T("Design.Field.comment"), "small ids");
        var partitioning = table.Partitioning.ShouldNotBeNull();
        (partitioning.Method, partitioning.Expression, partitioning.Count, partitioning.SubMethod, partitioning.SubExpression, partitioning.SubCount)
            .ShouldBe(("RANGE", "id", (int?)4, "HASH", "id", (int?)2));
        var partition = partitioning.Partitions.ShouldHaveSingleItem();
        (partition.Name, partition.Values, partition.Comment).ShouldBe(("p_low", "LESS THAN (100)", "small ids"));
        u.Tap(T("Model.AddPartition"));
        u.Tap(T("Model.RemovePartition"));
        partitioning.Partitions.ShouldHaveSingleItem();
        u.Click(u.ListRow(T("Model.Partitions"), "p_low LESS THAN (100)"));
        designer.SelectedPartition!.Partition.ShouldBe(partition);
        h.Screenshot("model-table-partitions");

        // Options and rows to insert.
        u.HeaderTab(h, T("DataSource.TabOptions"));
        u.Field(T("Design.Field.name"), "customers");
        u.Suggest(T("Design.Field.engine"), "MyISAM");
        u.Field(T("Design.Field.charset"), "latin1");
        u.Field(T("Design.Field.collation"), "latin1_swedish_ci");
        u.Pick(T("Model.RowFormat"), "DYNAMIC");
        u.Field(T("Model.AutoIncrementStart"), "100");
        u.Field(T("Design.Field.keyBlockSize"), "16");
        u.Pick(T("Model.StatsPersistent"), "1");
        u.Field(T("Design.Field.comment"), "Our buyers");
        (table.Name, table.Engine, table.Charset, table.Collation, table.RowFormat, table.AutoIncrement, table.KeyBlockSize, table.StatsPersistent, table.Comment)
            .ShouldBe(("customers", "MyISAM", "latin1", "latin1_swedish_ci", "DYNAMIC", "100", "16", "1", "Our buyers"));
        u.HeaderTab(h, T("Model.Inserts"));
        u.Field(T("Model.Inserts"), "1, NULL");
        table.Inserts.ShouldHaveSingleItem().ShouldBe(["1", null]);
        u.HeaderTab(h, T("Explorer.Columns"));
        h.Screenshot("model-table-designer-done");
    }

    private const string ShopScript = """
        CREATE TABLE customers (id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, name VARCHAR(40));
        CREATE TABLE orders (id INT NOT NULL PRIMARY KEY, customer_id INT, CONSTRAINT fk_customer FOREIGN KEY (customer_id) REFERENCES customers (id));
        CREATE TABLE odd (n INT AUTO_INCREMENT);
        CREATE VIEW big_orders AS SELECT id FROM orders;
        """;

    [AvaloniaFact]
    [Feature("MODL-0047", "MODL-0059", "MODL-0061", "MODL-0054", "MODL-0064", "MODL-0065", "MODL-0066", "MODL-0067", "MODL-0068")]
    public async Task A_script_is_imported_validated_documented_and_forward_engineered_to_a_script()
    {
        using var h = new Harness();
        var u = new User(h);
        var model = await u.NewModel(h);
        var sql = Path.Combine(h.Root, "shop.sql");
        File.WriteAllText(sql, ShopScript);

        // Import an SQL script into the model.
        u.ModelMenu("Model.Menu.Engineering", T("Model.ImportScript"));
        var import = model.ActiveTask.ShouldBeOfType<ImportScriptViewModel>();
        u.Tap(T("Model.OpenScriptFile"));
        await u.Reply(h, Path.Combine(h.Root, "missing.sql"));
        import.StatusIsError.ShouldBeTrue();
        u.Tap(T("Model.OpenScriptFile"));
        await u.Reply(h, sql);
        u.Find<TextBox>(T("Model.ScriptToImport")).Text.ShouldBe(ShopScript);
        u.Field(T("DataSource.DefaultSchema"), "shop");
        u.Pick(T("Model.ConflictRule"), T("Model.Rule.Duplicate"));
        u.Check(T("Model.PlaceOnDiagram"), false);
        u.Check(T("Model.PlaceOnDiagram"));
        u.Tap(T("Model.Import"));
        import.Status.ShouldBe(Loc.Instance.Format("Model.Imported", 4, 0, 0));
        var shop = model.Model.Schemas.Single(s => s.Name == "shop");
        shop.Tables.Select(t => t.Name).ShouldBe(["customers", "orders", "odd"]);
        model.Model.Diagrams.Count.ShouldBe(2, "the imported tables get a diagram of their own");
        u.Pick(T("Model.ConflictRule"), T("Model.Rule.Skip"));
        u.Tap(T("Model.Import"));
        import.Status.ShouldBe(Loc.Instance.Format("Model.Imported", 0, 0, 4));
        h.Screenshot("model-import-script");
        u.Tap(T("Model.CloseTask"));
        model.HasTask.ShouldBeFalse();

        // Validation lists the problems; a click opens the object.
        u.ModelMenu("Model.Menu.Model", T("Model.Validate"));
        var validation = model.ActiveTask.ShouldBeOfType<ValidationViewModel>();
        validation.Issues.ShouldContain(i => i.Message.Contains("odd", StringComparison.Ordinal));
        u.Tap(T("Model.ValidateAgain"));
        u.Click(u.ListRow(T("Plan.Issues"), validation.Issues.First(i => i.Message.Contains("odd", StringComparison.Ordinal)).Message));
        model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.Name.ShouldBe("odd");
        u.Tap(T("Model.CloseEditor"));
        h.Screenshot("model-validation");

        // Reports: the HTML and text templates, and a custom one.
        u.ModelMenu("Model.Menu.Model", T("Model.Report"));
        var report = model.ActiveTask.ShouldBeOfType<ReportViewModel>();
        foreach (var part in new[] { "Explorer.Columns", "Explorer.Indexes", "Explorer.ForeignKeys", "Explorer.Triggers", "Explorer.Views", "Model.Routines" })
        {
            u.Check(T(part), false);
            u.Check(T(part));
        }

        u.Check(T("Explorer.Triggers"), false);
        report.Triggers.ShouldBeFalse();
        u.Tap(T("Model.SaveReport"));
        await u.Reply(h, Path.Combine(h.Root, "shop.html"));
        File.ReadAllText(Path.Combine(h.Root, "shop.html")).ShouldContain("customers");
        u.Pick(T("Design.Field.template"), T("Plan.Text"));
        u.Tap(T("Model.SaveReport"));
        await u.Reply(h, Path.Combine(h.Root, "shop.txt"));
        File.ReadAllText(Path.Combine(h.Root, "shop.txt")).ShouldContain("orders");
        u.Pick(T("Design.Field.template"), T("Model.CustomTemplate"));
        u.Field(T("Model.TemplateFile"), Path.Combine(h.Root, "none.md"));
        u.Tap(T("Model.SaveReport"));
        report.StatusIsError.ShouldBeTrue();
        var template = Path.Combine(h.Root, "tables.md");
        File.WriteAllText(template, "# {{MODEL_NAME}}\n{{#SCHEMAS}}{{#TABLES}}- {{TABLE_NAME}}\n{{/TABLES}}{{/SCHEMAS}}");
        u.Tap(T("Common.Browse"));
        await u.Reply(h, template);
        u.Tap(T("Model.SaveReport"));
        await u.Reply(h, Path.Combine(h.Root, "tables-out.md"));
        File.ReadAllText(Path.Combine(h.Root, "tables-out.md")).ShouldContain("- customers");
        h.Screenshot("model-report");

        // Forward engineering to a script: version, options, object filter, then save, copy and open it.
        u.ModelMenu("Model.Menu.Engineering", T("Model.ForwardToScript"));
        var forward = model.ActiveTask.ShouldBeOfType<ForwardEngineerViewModel>();
        u.Pick(T("Model.TargetVersion"), "5.7");
        forward.Script.ShouldContain("CREATE TABLE");
        foreach (var option in new[] { "Model.DropObjects", "Model.DropSchemas", "Model.SortAlphabetically", "Model.SkipForeignKeys", "Model.SeparateIndexes" })
        {
            u.Check(T(option));
        }

        u.Check(T("Model.GenerateUse"), false);
        u.Check(T("Model.IncludeInserts"), false);
        (forward.TargetVersion, forward.DropObjects, forward.DropSchemas, forward.SortAlphabetically, forward.SkipForeignKeys, forward.SeparateIndexes, forward.GenerateUse, forward.IncludeInserts)
            .ShouldBe(("5.7", true, true, true, true, true, false, false));
        forward.Script.ShouldContain("DROP TABLE");
        forward.Script.IndexOf("`customers`", StringComparison.Ordinal).ShouldBeLessThan(forward.Script.IndexOf("`odd`", StringComparison.Ordinal));
        foreach (var kind in new[] { "Explorer.Tables", "Explorer.Views", "Model.Routines", "Explorer.Triggers", "Model.Accounts" })
        {
            u.Check(T(kind), false);
            u.Check(T(kind));
        }

        u.Check(T("Explorer.Views"), false);
        forward.Script.ShouldNotContain("big_orders");
        u.Check(T("Explorer.Views"));
        u.Tap(T("Model.SelectNone"));
        forward.Script.ShouldNotContain("CREATE TABLE");
        u.Tap(T("Model.SelectAll"));
        u.Check("shop.odd", false);
        forward.Script.ShouldNotContain("`odd`");
        u.Click(u.Find<TextBox>(T("Model.ReviewScript"))); // the user reads the script
        h.Screenshot("model-forward-script");
        u.Tap(T("Model.SaveScript"));
        await u.Reply(h, Path.Combine(h.Root, "create.sql"));
        File.ReadAllText(Path.Combine(h.Root, "create.sql")).ShouldBe(forward.Script);
        u.Tap(T("Model.CopyScript"));
        (await h.ClipboardText()).ShouldBe(forward.Script);
        u.Tap(T("Model.OpenScript"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe(forward.Script);
    }

    [AvaloniaFact]
    [Feature("DSGN-0072", "DSGN-0075", "MODL-0051", "MODL-0052")]
    public async Task Settings_set_undo_depth_auto_save_alter_defaults_and_table_templates()
    {
        using var h = new Harness();
        var u = new User(h);
        ModelingSettings M() => h.Services.Settings.Current.Modeling;
        u.OpenSettingsPage(T("Settings.Page.Modeling"));
        u.SetNumber(T("Settings.ModelUndoSteps"), 2);
        u.SetNumber(T("Settings.ModelAutoSave"), 0);
        u.Pick(T("Settings.AlterAlgorithm"), "INPLACE");
        u.Pick(T("Settings.AlterLock"), "SHARED");
        (M().UndoSteps, M().AutoSaveSeconds, M().AlterAlgorithm, M().AlterLock).ShouldBe((2, 0, "INPLACE", "SHARED"));
        u.Tap(T("Settings.AddTableTemplate"));
        u.Field(T("Settings.TemplateName"), "keyed");
        u.Field(T("Settings.TemplateColumns"), "id INT PK NN");
        M().TableTemplates.Select(t => t.Name).ShouldBe(["audit", "keyed"]);
        M().TableTemplates[1].Columns.ShouldBe("id INT PK NN");
        u.Pick(T("Settings.TableTemplates"), "audit");
        u.Find<TextBox>(T("Settings.TemplateColumns")).Text.ShouldStartWith("id BIGINT PK AI UN");
        u.Tap(T("Settings.RemoveTableTemplate"));
        M().TableTemplates.ShouldHaveSingleItem().Name.ShouldBe("keyed");
        h.Screenshot("settings-modeling");

        // The model keeps two undo steps and does not save by itself.
        var model = await u.NewModel(h);
        u.Tap(T("Model.AddSchema"));
        u.Tap(T("Model.AddSchema"));
        u.Tap(T("Model.AddSchema"));
        model.History.Count.ShouldBe(2);
        await Task.Delay(1200);
        Harness.Pump();
        model.IsModified.ShouldBeTrue("auto-save is off");
    }
}
