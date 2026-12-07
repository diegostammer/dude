using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.Controls;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Drivers.MySql;
using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Modeling;

namespace Dude.App.Tests;

/// <summary>Edge cases of the modeling view models and controls the user-level tests do not reach.</summary>
public class ModelUnitTests
{
    private static ModelDocumentViewModel Open(Harness h, string name = "unit") => new(h.Services, Path.Combine(h.Root, name + ModelFile.Extension));

    private static ModelTable Table(string name, params string[] columns) => new()
    {
        Name = name,
        Columns = [.. columns.Select(c => new ModelColumn { Name = c, Type = "INT" })],
    };

    [AvaloniaFact]
    [Feature("MODL-0036", "MODL-0037", "MODL-0045")]
    public void The_model_document_reopens_files_resolves_tables_and_keeps_edits_through_undo()
    {
        using var h = new Harness();
        var first = Open(h);
        Icon.GeometryFor(first.TabIcon).ShouldNotBeNull("the tab shows an icon");
        var schema = first.Model.Schemas[0];
        var customers = Table("customers", "id");
        customers.Indexes.Add(new ModelIndex { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] });
        first.Change("add", () => schema.Tables.Add(customers));
        first.Save();

        // A saved file opens as it was; a tab id gives the file back.
        var again = new ModelDocumentViewModel(h.Services, first.Path);
        again.Model.Schemas[0].Tables.ShouldHaveSingleItem().Name.ShouldBe("customers");
        ModelDocumentViewModel.PathOf(ModelDocumentViewModel.IdFor(first.Path)).ShouldBe(first.Path);
        ModelDocumentViewModel.PathOf("model::x").ShouldBeNull();
        ModelDocumentViewModel.PathOf("other").ShouldBeNull();

        // The table editor resolves "schema.table" and plain names; unknown ids have no editor.
        var orders = Table("orders", "id", "customer_id");
        again.Change("add", () => again.Model.Schemas[0].Tables.Add(orders));
        again.Edit(orders.Id);
        var designer = again.Editor.ShouldBeOfType<TableDesignViewModel>();
        designer.Resolve("mydb.customers")!.Value.Table.Name.ShouldBe("customers");
        designer.Resolve("nowhere").ShouldBeNull();
        again.Edit("no-such-id");
        again.Editor.ShouldBeNull();
        again.CloseEditor();
        again.DeleteEdited(); // nothing edited: nothing deleted
        again.Model.Schemas[0].Tables.Count.ShouldBe(2);

        // Undo on a diagram page keeps that page; an editor whose object is gone closes.
        again.SelectedPage = again.Pages[1];
        again.AddScript();
        var script = again.Model.Scripts.ShouldHaveSingleItem();
        again.Edit(script.Id);
        again.Undo();
        again.Editor.ShouldBeNull("the script is gone");
        again.SelectedPage.ShouldBeOfType<DiagramViewModel>();
        again.Redo();

        // An edited script, note or account stays open through an undo of another change.
        again.Edit(again.Model.Scripts[0].Id);
        again.Change("other", () => { });
        again.Undo();
        again.Editor.ShouldBeOfType<TextItemEditorViewModel>();
        again.AddNote();
        again.Change("other", () => { });
        again.Undo();
        again.Editor.ShouldBeOfType<TextItemEditorViewModel>();
        again.AddUser();
        again.Change("other", () => { });
        again.Undo();
        again.Editor.ShouldBeOfType<AccountEditorViewModel>();

        // A diagram chosen in the list that is no longer in the model is not deleted twice.
        again.SelectedDiagram = new ModelItem("gone", "Gone", string.Empty);
        again.DeleteDiagram();
        again.SelectedDiagram = null;
        again.DeleteDiagram();
        again.Model.Diagrams.Count.ShouldBe(1);
    }

    [AvaloniaFact]
    [Feature("MODL-0038", "MODL-0040", "MODL-0041", "MODL-0048")]
    public async Task The_diagram_drops_places_moves_and_edits_figures_in_every_case()
    {
        using var h = new Harness();
        var model = Open(h);
        var diagram = (DiagramViewModel)model.Pages[1];
        var schema = model.Model.Schemas[0];
        var table = Table("customers", "id");
        var view = new ModelView { Name = "v", Definition = "SELECT 1" };
        var group = new ModelRoutineGroup { Name = "g" };
        var type = new ModelDataType { Name = "money" };
        model.Change("add", () =>
        {
            schema.Tables.Add(table);
            schema.Views.Add(view);
            schema.RoutineGroups.Add(group);
            model.Model.DataTypes.Add(type);
        });

        // Catalog objects dropped on the diagram, once each; what is no diagram object is not placed.
        diagram.Drop(table.Id, 10, 10);
        diagram.Drop(view.Id, 300, 10);
        diagram.Drop(group.Id, 10, 300);
        diagram.Drop(type.Id, 300, 300);
        diagram.Drop(table.Id, 500, 500);
        diagram.Drop(schema.Id, 500, 500);
        diagram.Diagram.Figures.Select(f => f.Kind).ShouldBe([FigureKind.Table, FigureKind.View, FigureKind.RoutineGroup, FigureKind.DataType]);

        // Turning a tool off goes back to selecting.
        diagram.IsTable = true;
        diagram.IsTable = false;
        diagram.Tool.ShouldBe(DiagramTool.Select);

        // Dragging two figures (no properties palette) without snapping.
        model.Model.Options.SnapToGrid = false;
        diagram.SelectAll();
        var start = diagram.Diagram.Figures[0].X;
        await diagram.PressAsync(15, 15, add: true);
        diagram.Move(18, 15, pressed: true);
        diagram.Release();
        diagram.Diagram.Figures[0].X.ShouldBe(start + 3);

        // A double click on a drawing or on a figure from another model opens nothing.
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Note, X = 800, Y = 800, Width = 100, Height = 50, Text = "n" });
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Table, ObjectId = "elsewhere", ModelFile = "bad" + ModelFile.Extension, X = 1000, Y = 1000 });
        await File.WriteAllTextAsync(Path.Combine(h.Root, "bad" + ModelFile.Extension), "not a model");
        diagram.Refresh();
        diagram.Open(810, 810);
        diagram.Open(1010, 1010);
        model.Editor.ShouldBeNull();

        // Nothing selected: arranging commands do nothing.
        diagram.Release();
        await diagram.PressAsync(2000, 2000);
        diagram.Release();
        diagram.BringToFront();

        // The palette: empty text, colour and font clear them; a colour that is no colour keeps the old one.
        await diagram.PressAsync(810, 810);
        diagram.Release();
        var properties = diagram.Properties.ShouldNotBeNull();
        properties.Text = string.Empty;
        properties.Color = "not a colour";
        properties.Color.ShouldBe("#FFFFFF");
        properties.Color = " ";
        properties.FontFamily = "Serif";
        properties.FontFamily = " ";
        diagram.Diagram.Figures.Single(f => f.Kind == FigureKind.Note).ShouldSatisfyAllConditions(
            f => f.Text.ShouldBeNull(), f => f.Color.ShouldBeNull(), f => f.FontFamily.ShouldBeNull());

        // A table placed in a model without schemas gets one.
        model.Change("drop schemas", () => model.Model.Schemas.Clear());
        diagram = (DiagramViewModel)model.Pages[1];
        diagram.Tool = DiagramTool.Table;
        await diagram.PressAsync(1500, 100);
        diagram.Release();
        model.Model.Schemas.ShouldHaveSingleItem().Name.ShouldBe("mydb");

        // Paths typed with ~ start at the home folder; events without listeners are fine.
        ModelPaths.Expand("~/x.png").ShouldBe(Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/x.png"));
        diagram.ZoomIn();
        diagram.SetViewport(0, 0, 10, 10);
        diagram.ScrollTo(-5, -5);
    }

    [AvaloniaFact]
    [Feature("MODL-0059", "MODL-0061", "MODL-0062", "MODL-0064")]
    public void Engineering_tasks_list_accounts_fall_back_to_mydb_and_report_a_clean_model()
    {
        using var h = new Harness();
        var model = Open(h);
        model.Change("accounts", () =>
        {
            model.Model.Users.Add(new ModelUser { Name = "app", Host = "%" });
            model.Model.Users.Add(new ModelUser { Name = "reader", IsRole = true });
        });
        model.ForwardToScript();
        var forward = model.ActiveTask.ShouldBeOfType<ForwardEngineerViewModel>();
        forward.Objects.Select(o => o.Label).ShouldContain("app@%");
        forward.Objects.Select(o => o.Label).ShouldContain("reader");
        var script = forward.Script;
        forward.TargetVersion = null!;
        forward.Script.ShouldBe(script, "no version: the script stays");

        // Importing with a blank default schema uses mydb; a model without schemas offers mydb too.
        model.ImportScript();
        var import = model.ActiveTask.ShouldBeOfType<ImportScriptViewModel>();
        import.Script = "CREATE TABLE t (id INT PRIMARY KEY);";
        import.DefaultSchema = " ";
        import.Import();
        model.Model.Schemas.Single(s => s.Name == "mydb").Tables.ShouldContain(t => t.Name == "t");
        model.Change("drop schemas", () => model.Model.Schemas.Clear());
        new ImportScriptViewModel(model).DefaultSchema.ShouldBe("mydb");

        // A model with nothing wrong reports no issues; an issue without an object opens nothing.
        model.Change("clean", () => model.Model.Users.Clear());
        model.Validate();
        var validation = model.ActiveTask.ShouldBeOfType<ValidationViewModel>();
        validation.Issues.ShouldBeEmpty();
        validation.Status.ShouldBe(Localization.Loc.Instance["Model.NoIssues"]);
        validation.SelectedIssue = new IssueRow("c", "s", "m", null);
        validation.SelectedIssue = null;
        model.Editor.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("MODL-0046", "MODL-0037")]
    public void Object_editors_store_defaults_as_absent_values()
    {
        using var h = new Harness();
        var model = Open(h);
        var view = new ModelView { Name = "v", Definition = "SELECT 1", Algorithm = "MERGE", Security = "INVOKER", CheckOption = "LOCAL" };
        model.Change("add", () => model.Model.Schemas[0].Views.Add(view));
        model.Edit(view.Id);
        var editor = model.Editor.ShouldBeOfType<ViewEditorViewModel>();
        editor.Algorithm = "UNDEFINED";
        editor.Security = "DEFINER";
        editor.CheckOption = "NONE";
        (view.Algorithm, view.Security, view.CheckOption).ShouldBe((null, null, null));

        model.Edit(model.Model.Schemas[0].Id);
        model.Editor.ShouldBeOfType<SchemaEditorViewModel>().Charset = " ";
        model.Model.Schemas[0].Charset.ShouldBeNull();
        model.AddUser();
        var account = model.Editor.ShouldBeOfType<AccountEditorViewModel>();
        account.Host = " ";
        model.Model.Users[0].Host.ShouldBe("%");
        account.AddPrivilege();
        var privilege = account.Privileges.ShouldHaveSingleItem();
        privilege.Schema = "shop";
        privilege.Object = "orders";
        privilege.Schema = " ";
        privilege.Object = " ";
        (privilege.Schema, privilege.Object).ShouldBe(("*", "*"));
        ModelOptionsViewModel.Colour(null, "#000000").ShouldBe("#000000");
    }

    [AvaloniaFact]
    [Feature("DSGN-0011", "DSGN-0035", "DSGN-0036", "DSGN-0037", "DSGN-0067", "DSGN-0069")]
    public void The_table_designer_ignores_what_has_no_target_and_selects_from_the_structure_tree()
    {
        var changes = 0;
        var table = Table("empty");
        var designer = new TableDesignViewModel(table, MySqlModelSql.Instance, () => [], _ => { }, () => changes++);

        // No column: nothing to remove, move, default or paste after; an index takes "id".
        designer.RemoveColumn();
        designer.MoveColumnUp();
        designer.SetDefault(null);
        designer.AddKeyColumns();
        designer.AddPartition();
        designer.PartitionCount = "4";
        designer.SubMethod = "HASH";
        designer.SubExpression = "id";
        designer.SubCount = "2";
        table.Partitioning.ShouldBeNull("not partitioned: the partition fields do nothing");
        designer.AddIndex();
        table.Indexes.ShouldHaveSingleItem().Columns[0].Column.ShouldBe("id");
        changes.ShouldBe(1);

        // Moves stop at the ends; a column pasted with nothing selected goes last.
        designer.AddColumn();
        designer.AddColumn();
        designer.SelectedColumn = designer.Columns[0];
        designer.MoveColumnUp();
        designer.SelectedColumn = designer.Columns[^1];
        designer.MoveColumnDown();
        designer.SetDefault(null);
        designer.SelectedColumn!.Default.ShouldBe(string.Empty);
        typeof(TableDesignViewModel).GetField("_copied", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.SetValue(null, null);
        designer.PasteColumn(); // nothing copied yet
        table.Columns.Count.ShouldBe(2);
        designer.CopyColumn();
        designer.SelectedColumn = null;
        designer.PasteColumn();
        table.Columns.Count.ShouldBe(3);

        // Structure nodes select indexes, foreign keys, checks and triggers.
        designer.AddForeignKey();
        designer.AddCheck();
        designer.AddTrigger();
        foreach (var node in designer.Structure.SelectMany(n => n.Children.Prepend(n)).ToList())
        {
            designer.SelectedNode = node;
        }

        designer.SelectedNode = null;
        designer.SelectedIndex.ShouldNotBeNull();
        designer.SelectedTrigger.ShouldNotBeNull();
        var key = designer.SelectedForeignKey.ShouldNotBeNull();
        designer.AddKeyColumns(); // the referenced table is unknown
        key.ReferencedColumns = "a, b";
        key.OnDelete = " ";
        key.OnDelete.ShouldBe(string.Empty);
        key.OnUpdate = "CASCADE";
        key.OnDelete = "RESTRICT";
        key.OnDelete.ShouldBe("RESTRICT");
        key.OnUpdate.ShouldBe("CASCADE");
        key.OnDelete = string.Empty;
        key.OnUpdate = string.Empty;
        table.ForeignKeys[0].ReferencedColumns.ShouldBe(["a", "b"]);
        (table.ForeignKeys[0].OnDelete, table.ForeignKeys[0].OnUpdate).ShouldBe((null, null));
        key.OnUpdate.ShouldBe(string.Empty);

        // Partition fields: bad numbers clear them; LIST partitions start with IN (0).
        designer.PartitionMethod = "LIST";
        designer.PartitionCount = "x";
        designer.SubMethod = "KEY";
        designer.SubMethod = string.Empty;
        designer.SubExpression = " ";
        designer.SubCount = "0";
        designer.AddPartition();
        table.Partitioning!.Partitions.ShouldHaveSingleItem().Values.ShouldBe("IN (0)");
        designer.Comment = " ";
        table.Comment.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("DSGN-0071", "DSGN-0074")]
    public void The_live_table_designer_parses_tab_ids_and_skips_unknown_templates()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "My", DriverId = "mysql", Host = "localhost", Port = 1, Database = "shop", User = "root" });
        TableDesignDocumentViewModel.TableOf("table-design:x:shop::y").ShouldBe(("shop", (string?)null));
        TableDesignDocumentViewModel.TableOf("table-design:x").ShouldBeNull();
        var design = new TableDesignDocumentViewModel(h.Services, source, "shop", null);
        design.Template = "no such template";
        design.Template = null;
        design.Designer.Table.Columns.ShouldHaveSingleItem().Name.ShouldBe("id");
        design.Designer.AddColumn();
        design.OpenInConsole(); // nobody listens: nothing happens
    }

    [AvaloniaFact]
    [Feature("DSGN-0011", "DSGN-0071")]
    public void Explorer_design_requests_open_the_table_designer_for_model_engines_and_forms_otherwise()
    {
        using var h = new Harness();
        var mysql = h.Services.DataSources.Save(new DataSource { Name = "My", DriverId = "mysql", Host = "localhost", Port = 1, Database = "shop", User = "root" });
        var bare = h.Services.DataSources.Save(new DataSource { Name = "Bare", DriverId = "mysql", Host = "localhost", Port = 1, User = "root" });
        h.Services.Drivers.Register(new FormOnlyDriver());
        var formOnly = h.Services.DataSources.Save(new DataSource { Name = "Forms", DriverId = "forms", Host = "localhost", Port = 1, Database = "shop", User = "root" });
        var explorer = h.ViewModel.Factory.Explorer;
        DudeDocument? Opened() => h.ViewModel.Factory.ActiveDocument as DudeDocument;

        var sales = new DbObject(ObjectKind.Schema, "sales");
        var orders = sales.Add(new DbObject(ObjectKind.Table, "orders"));
        explorer.Selected = new ObjectNode(new DataSourceNode(explorer, mysql), "shop", sales);
        explorer.NewObject("table");
        Opened().ShouldBeOfType<TableDesignDocumentViewModel>().Schema.ShouldBe("sales");
        explorer.NewObject("view");
        Opened().ShouldBeOfType<DesignDocumentViewModel>("other objects open in their form");
        explorer.Selected = new ObjectNode(new DataSourceNode(explorer, mysql), "shop", orders);
        explorer.NewObject("index");
        explorer.Selected = new DatabaseNode(new DataSourceNode(explorer, mysql), new DbObject(ObjectKind.Database, "shop"));
        explorer.NewObject("table");
        Opened().ShouldBeOfType<TableDesignDocumentViewModel>().Schema.ShouldBe("shop", "the data source's database");
        explorer.Selected = new DataSourceNode(explorer, bare);
        explorer.NewObject("table");
        Opened().ShouldBeOfType<TableDesignDocumentViewModel>().Schema.ShouldBe(string.Empty);
        explorer.Selected = new ObjectNode(new DataSourceNode(explorer, formOnly), "shop", new DbObject(ObjectKind.Schema, "public"));
        explorer.NewObject("table");
        Opened().ShouldBeOfType<DesignDocumentViewModel>("an engine without models designs tables in a form");

        // Session restore and opening files.
        var path = Path.Combine(h.Root, "restored" + ModelFile.Extension);
        ModelFile.Save(ModelDocumentViewModel.NewModel("restored"), path);
        h.ViewModel.CreateDocument(ModelDocumentViewModel.KindName, ModelDocumentViewModel.IdFor(path)).ShouldBeOfType<ModelDocumentViewModel>();
        h.ViewModel.CreateDocument(ModelDocumentViewModel.KindName, ModelDocumentViewModel.IdFor(path + ".gone")).ShouldBeNull();
        h.ViewModel.CreateDocument(TableDesignDocumentViewModel.KindName, TableDesignDocumentViewModel.IdFor(mysql, "shop", "orders")).ShouldBeOfType<TableDesignDocumentViewModel>();
        h.ViewModel.CreateDocument(TableDesignDocumentViewModel.KindName, "table-design:bad").ShouldBeNull();
        h.ViewModel.OpenFiles([path + ".gone" + ModelFile.Extension]);
        h.ViewModel.OpenFiles([path]);
        Opened().ShouldBeOfType<ModelDocumentViewModel>().Path.ShouldBe(path);
    }

    [AvaloniaFact]
    [Feature("MODL-0058", "MODL-0038")]
    public void Prints_every_kind_of_figure_and_draws_without_a_diagram()
    {
        using var h = new Harness();
        var pdf = Path.Combine(h.Root, "all.pdf");
        DiagramPrinter.Print(
            [
                new SceneEllipse(0, 0, 20, 20, "#FF0000", "not a colour"),
                new SceneLine([new ScenePoint(0, 0), new ScenePoint(30, 30)], "#000000"),
                new SceneImage(40, 40, 10, 10, "not base64"),
            ],
            (0, 0, 60, 60),
            "all",
            pdf);
        new FileInfo(pdf).Length.ShouldBeGreaterThan(0);

        // Canvas and navigator without a diagram: pointer and keys do nothing.
        var canvas = new DiagramCanvas { Diagram = null, Width = 100, Height = 100, Focusable = true };
        var navigator = new DiagramNavigator { Diagram = null, Width = 100, Height = 100 };
        var window = h.Window;
        window.Content = new StackPanel { Children = { new ScrollViewer { Content = canvas, Height = 100 }, navigator } };
        Harness.Pump();
        canvas.ReportViewport();
        new DiagramCanvas().ReportViewport(); // not in a scroll viewer
        Point On(Control control, double x, double y) => control.TranslatePoint(new Point(x, y), window)!.Value;
        foreach (var control in new Control[] { canvas, navigator })
        {
            window.MouseMove(On(control, 50, 50));
            window.MouseDown(On(control, 50, 50), MouseButton.Left);
            window.MouseMove(On(control, 60, 60));
            window.MouseUp(On(control, 60, 60), MouseButton.Left);
            window.MouseMove(On(control, 70, 70));
            Harness.Pump();
        }

        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.None);
        Harness.Pump();

        // A canvas with an image that is no image draws a frame; keys other than digits pass on.
        var model = Open(h);
        var diagram = (DiagramViewModel)model.Pages[1];
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Image, ImageData = "not base64", X = 5, Y = 5, Width = 20, Height = 20 });
        canvas.Diagram = diagram;
        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.Alt);
        Harness.Pump();
    }

    [AvaloniaFact]
    [Feature("DSGN-0075")]
    public void Table_template_names_must_be_new_and_the_settings_filter_finds_modeling_options()
    {
        using var h = new Harness();
        var settings = h.ViewModel.Settings;
        settings.TemplateName = "nothing chosen";
        settings.SelectedTableTemplate = "audit";
        settings.TemplateName = " ";
        settings.AddTableTemplate();
        settings.TemplateName = "audit";
        settings.TemplateName.ShouldBe("template", "the name is taken");
        settings.TemplateColumns = "id INT";
        settings.SelectedTableTemplate = null;
        settings.TemplateColumns = "ignored";
        settings.RemoveTableTemplate();
        h.Services.Settings.Current.Modeling.TableTemplates.Select(t => t.Name).ShouldBe(["audit", "template"]);
        settings.Filter = "alter lock";
        settings.VisiblePages.Select(p => p.Id).ShouldContain("modeling");
    }

    /// <summary>An engine that designs objects in forms but has no data model.</summary>
    private sealed class FormOnlyDriver : IDriver
    {
        public DriverInfo Info { get; } = MySqlDriver.Instance.Info with { Id = "forms", Name = "Forms" };

        public Sdk.Dialects.SqlDialect Dialect => MySqlDriver.Instance.Dialect;

        public Sdk.Design.IObjectDesigner Designer => MySqlDesigner.Instance;

        public ConnectionSettings ParseUrl(string url) => throw new NotSupportedException();

        public string BuildUrl(ConnectionSettings settings) => "forms://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [AvaloniaFact]
    [Feature("MODL-0062")]
    public async Task Drops_and_right_clicks_on_the_diagram_act_only_on_what_they_are_for()
    {
        using var h = new Harness();
        var model = new ModelDocumentViewModel(h.Services, Path.Combine(h.Root, "clicks" + ModelFile.Extension));
        model.Change("add", () => model.Model.Schemas[0].Tables.Add(new ModelTable { Name = "t", Columns = [new ModelColumn { Name = "id", Type = "INT" }] }));
        var diagram = (DiagramViewModel)model.Pages[1];
        diagram.Drop(model.Model.Schemas[0].Tables[0].Id, 10, 10);
        var figure = diagram.Diagram.Figures.Single();

        // A drop onto a canvas showing no diagram, or of something that is no model object: nothing is placed.
        var canvas = new DiagramCanvas { Diagram = null, Width = 600, Height = 400 };
        var item = new DataTransferItem();
        item.Set(DiagramCanvas.ObjectFormat, figure.ObjectId!);
        var data = new DataTransfer();
        data.Add(item);
        canvas.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, canvas, default, KeyModifiers.None));
        canvas.Diagram = diagram;
        canvas.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, new DataTransfer(), canvas, default, KeyModifiers.None));
        diagram.Diagram.Figures.ShouldHaveSingleItem();

        // Right clicks: with another tool, on nothing, on the table (selected), on it again.
        var window = h.Window;
        window.Content = canvas;
        Harness.Pump();
        Point On(double x, double y) => canvas.TranslatePoint(new Point(x, y), window)!.Value;
        void RightClick(Point at)
        {
            window.MouseDown(at, MouseButton.Right);
            window.MouseUp(at, MouseButton.Right);
            Harness.Pump();
        }

        var inside = On(figure.X + 5, figure.Y + 5);
        diagram.Selected.Clear(); // the drop picked the new figure
        diagram.Tool = DiagramTool.Hand;
        RightClick(inside);
        diagram.Selected.ShouldBeEmpty();
        diagram.Tool = DiagramTool.Select;
        RightClick(On(500, 350));
        diagram.Selected.ShouldBeEmpty();
        RightClick(inside);
        await ExplorerUserExtensions.Until(() => diagram.Selected.Contains(figure.Id), "the table selected");
        RightClick(inside);
        diagram.Selected.ShouldBe([figure.Id]);
    }
}
