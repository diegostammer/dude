using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.App.Tests;

/// <summary>
/// The modeling tasks and the diagram at their edges: no data source chosen, nothing to run or import, servers that
/// cannot be reached, report templates that are not there, and pointer tools pressed where they have nothing to do.
/// </summary>
public class ModelEdgeTests
{
    private static ModelDocumentViewModel Open(Harness h, string name = "edge") => new(h.Services, Path.Combine(h.Root, name + ModelFile.Extension));

    private static DataSource Unreachable(Harness h, string driver = "mysql") =>
        h.Services.DataSources.Save(new DataSource { Name = "Nowhere", DriverId = driver, Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    private static void AddTable(ModelDocumentViewModel model, string name = "customers") => model.Change("add", () =>
        model.Model.Schemas[0].Tables.Add(new ModelTable { Name = name, Columns = [new ModelColumn { Name = "id", Type = "INT" }] }));

    [AvaloniaFact]
    [Feature("MODL-0060", "MODL-0063", "MODL-0127")]
    public async Task Tasks_without_a_data_source_or_a_script_do_nothing_and_unreachable_servers_are_reported()
    {
        using var h = new Harness();
        var model = Open(h);
        AddTable(model);

        // No data source at all: nothing is read, compared or run.
        var forward = new ForwardEngineerViewModel(model, toServer: true);
        forward.Source.ShouldBeNull();
        await forward.RunOnServerCommand.ExecuteAsync(null);
        var reverse = new ReverseEngineerViewModel(model);
        await reverse.LoadCommand.ExecuteAsync(null);
        await reverse.ImportCommand.ExecuteAsync(null);
        var sync = new ModelSyncViewModel(model);
        await sync.CompareCommand.ExecuteAsync(null);
        sync.Script = "SELECT 1";
        await sync.ApplyToDatabaseCommand.ExecuteAsync(null);
        new[] { forward.Status, reverse.Status, sync.Status }.ShouldAllBe(s => s.Length == 0);

        // A data source but nothing to run.
        var source = Unreachable(h);
        forward.Source = source;
        forward.Script = string.Empty;
        await forward.RunOnServerCommand.ExecuteAsync(null);
        sync.Source = source;
        sync.Script = string.Empty;
        await sync.ApplyToDatabaseCommand.ExecuteAsync(null);
        forward.Status.ShouldBeEmpty();
        sync.Status.ShouldBeEmpty();

        // A server that cannot be reached: running the script and reading the database fail with their reason.
        forward.Script = "CREATE TABLE t (id INT);";
        await forward.RunOnServerCommand.ExecuteAsync(null);
        forward.StatusIsError.ShouldBeTrue();
        reverse.Source = source;
        await reverse.LoadCommand.ExecuteAsync(null);
        reverse.StatusIsError.ShouldBeTrue();
        reverse.IsBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("MODL-0067", "MODL-0068")]
    public async Task A_custom_report_template_that_is_not_there_is_reported_and_the_report_is_written_only_where_chosen()
    {
        using var h = new Harness();
        var model = Open(h);
        var report = new ReportViewModel(model) { Template = "Custom" };
        await report.SaveCommand.ExecuteAsync(null);
        report.StatusIsError.ShouldBeTrue("no template file chosen");

        var template = Path.Combine(h.Root, "report.md");
        await File.WriteAllTextAsync(template, "# report", TestContext.Current.CancellationToken);
        var asked = new List<string?>();
        model.AskPath = (_, suggested) =>
        {
            asked.Add(suggested);
            return Task.FromResult<string?>(null);
        };
        await report.BrowseTemplateCommand.ExecuteAsync(null);
        report.TemplateFile = template;
        report.Status = string.Empty;
        await report.SaveCommand.ExecuteAsync(null); // no file chosen to write
        report.Status.ShouldBeEmpty();
        await report.BrowseTemplateCommand.ExecuteAsync(null);
        asked.ShouldBe([null, Path.ChangeExtension(model.Path, ".md"), template]);
    }

    [AvaloniaFact]
    [Feature("MODL-0038", "MODL-0040", "MODL-0041")]
    public async Task Diagram_tools_pressed_where_they_have_nothing_to_do_change_nothing()
    {
        using var h = new Harness();
        var model = Open(h);
        AddTable(model);
        var diagram = (DiagramViewModel)model.Pages[1];
        var table = model.Model.Schemas[0].Tables[0];
        diagram.Drop(table.Id, 10, 10);
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Note, X = 600, Y = 600, Width = 100, Height = 50, Text = "n" });
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Table, ObjectId = "elsewhere", ModelFile = "other" + ModelFile.Extension, X = 900, Y = 900 });
        diagram.Refresh();

        // The hand moves the view only; a relationship needs two tables of this model.
        diagram.Tool = DiagramTool.Hand;
        await diagram.PressAsync(15, 15);
        diagram.Release();
        diagram.Tool = DiagramTool.OneToMany;
        await diagram.PressAsync(610, 610);
        diagram.Release();
        await diagram.PressAsync(910, 910);
        diagram.Release();
        model.Model.Schemas[0].Tables[0].ForeignKeys.ShouldBeEmpty();

        // A new table goes to the first schema when the selection is a note.
        diagram.Tool = DiagramTool.Select;
        await diagram.PressAsync(610, 610);
        diagram.Release();
        diagram.Tool = DiagramTool.Table;
        await diagram.PressAsync(1500, 100);
        diagram.Release();
        model.Model.Schemas[0].Tables.Count.ShouldBe(2);

        // Deleting from the model: the table goes; the note and the other model's figure leave this diagram only.
        diagram.Tool = DiagramTool.Select;
        diagram.SelectAll();
        diagram.DeleteFromModel();
        model.Model.Schemas[0].Tables.ShouldBeEmpty();
        diagram.Diagram.Figures.ShouldBeEmpty();

        // Related tables of a model with no live database: only real tables would be asked for, and nothing is read.
        AddTable(model, "kept");
        diagram.Drop(model.Model.Schemas[0].Tables[0].Id, 10, 10);
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Note, X = 300, Y = 300 });
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Table, X = 500, Y = 300 });
        diagram.Diagram.Figures.Add(new DiagramFigure { Kind = FigureKind.Table, ObjectId = "gone", X = 700, Y = 300 });
        await diagram.PressAsync(3000, 3000); // nothing selected: every figure counts
        diagram.Release();
        await diagram.AddRelatedTablesCommand.ExecuteAsync(null);
        diagram.Diagram.Figures.Count.ShouldBe(4);
        await diagram.PressAsync(15, 15); // the selected table only
        diagram.Release();
        await diagram.AddRelatedTablesCommand.ExecuteAsync(null);
        diagram.Diagram.Figures.Count.ShouldBe(4);
        diagram.Diagram.Figures.Clear();

        // Another model's table: no file chosen.
        await diagram.AddFromOtherModelCommand.ExecuteAsync(null);

        // A diagram chosen in the list that is no longer in the model is not renamed.
        var asked = false;
        model.AskText = (_, _) =>
        {
            asked = true;
            return Task.FromResult<string?>("x");
        };
        model.SelectedDiagram = new ModelItem("gone", "Gone", string.Empty);
        await model.RenameDiagramCommand.ExecuteAsync(null);
        asked.ShouldBeFalse();

        // No diagram chosen: nothing is asked; one chosen and no name given: it keeps its name.
        model.SelectedDiagram = null;
        await model.RenameDiagramCommand.ExecuteAsync(null);
        asked.ShouldBeFalse();
        var first = model.Model.Diagrams[0];
        model.SelectedDiagram = new ModelItem(first.Id, first.Name, string.Empty);
        model.AskText = (_, _) => Task.FromResult<string?>(string.Empty);
        var name = first.Name;
        await model.RenameDiagramCommand.ExecuteAsync(null);
        first.Name.ShouldBe(name);

        // A new table while the selection names a figure no longer on the diagram: the first schema.
        diagram.Selected.Add("no-such-figure");
        diagram.Tool = DiagramTool.Table;
        await diagram.PressAsync(1500, 100);
        diagram.Release();
        model.Model.Schemas[0].Tables.ShouldContain(t => t.Name != "kept");
    }

    /// <summary>Reaches the objects a task offers to import.</summary>
    private sealed class ImportableProbe(ModelDocumentViewModel document) : ModelTaskViewModel(document)
    {
        public IReadOnlyList<string> Of(DbObject root) => [.. Importable(root).Select(o => o.Name)];
    }

    [AvaloniaFact]
    [Feature("MODL-0060", "MODL-0062")]
    public void Data_sources_and_objects_offered_follow_the_models_engine_and_contents()
    {
        using var h = new Harness();
        var model = Open(h);
        foreach (var driver in new[] { "mysql", "postgresql", "sqlserver" })
        {
            h.Services.DataSources.Save(new DataSource { Name = driver, DriverId = driver, Host = "127.0.0.1", Port = 1 });
        }

        // An empty model reads any engine with model SQL; one with objects only its own.
        var empty = new ImportableProbe(model).DataSources.Select(s => s.DriverId).ToList();
        empty.ShouldContain("mysql");
        empty.ShouldContain("sqlserver");
        AddTable(model);
        new ImportableProbe(model).DataSources.Select(s => s.DriverId).ShouldBe(["mysql"]);

        // SQL Server models hold sequences, synonyms and types of user schemas; MySQL models do not.
        var root = new DbObject(ObjectKind.Database, "db");
        var dbo = root.Add(new DbObject(ObjectKind.Schema, "dbo"));
        var sys = root.Add(new DbObject(ObjectKind.Schema, "sys") { IsSystem = true });
        dbo.Add(new DbObject(ObjectKind.Table, "t"));
        dbo.Add(new DbObject(ObjectKind.Sequence, "seq"));
        dbo.Add(new DbObject(ObjectKind.Synonym, "syn"));
        dbo.Add(new DbObject(ObjectKind.Type, "money2"));
        dbo.Add(new DbObject(ObjectKind.Type, "builtin") { IsSystem = true });
        dbo.Add(new DbObject(ObjectKind.Index, "ix"));
        sys.Add(new DbObject(ObjectKind.Type, "sysname"));
        root.Add(new DbObject(ObjectKind.Type, "loose"));
        new ImportableProbe(model).Of(root).ShouldBe(["t"]);
        var server = Open(h, "server");
        server.UseEngine("sqlserver");
        new ImportableProbe(server).Of(root).Order(StringComparer.Ordinal).ShouldBe(["money2", "seq", "syn", "t"]);

        // Back to MySQL: the default schema comes back with its character set.
        var back = Open(h, "back");
        back.UseEngine("sqlserver");
        back.UseEngine("mysql");
        back.Model.Schemas.ShouldHaveSingleItem().Charset.ShouldBe("utf8mb4");

        // A view's check options follow the engine; a type's field without a type is an INT.
        var view = new ModelView { Name = "v" };
        new ViewEditorViewModel(model, view).CheckOptions.Count.ShouldBeGreaterThan(new ViewEditorViewModel(server, view).CheckOptions.Count);
        var type = new ModelDataType { Name = "point" };
        new DataTypeEditorViewModel(server, type) { Fields = "x\ny DECIMAL(9,2)" }.Fields.ShouldBe("x INT\ny DECIMAL(9,2)");
    }

    [AvaloniaFact]
    [Feature("MODL-0036", "MODL-0060")]
    public async Task New_models_cancelled_or_named_with_their_extension_and_from_a_workspace_folder()
    {
        using var h = new Harness();
        var u = new User(h);

        // File › New model and Model from database, the path prompt cancelled: nothing opens.
        u.Menu(ModelUserExtensions.T("Menu.File"), ModelUserExtensions.T("Cmd.NewModel"));
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the path prompt");
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.DismissMenu(h);
        u.Menu(ModelUserExtensions.T("Menu.File"), ModelUserExtensions.T("Cmd.ModelFromDatabase"));
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the path prompt");
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.DismissMenu(h);
        u.Menu(ModelUserExtensions.T("Menu.File"), ModelUserExtensions.T("Cmd.OpenModel"));
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the path prompt");
        h.ViewModel.Prompt.Text.ShouldStartWith("~");
        u.Press(Avalonia.Input.PhysicalKey.Escape);
        u.DismissMenu(h);
        h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().ShouldBeEmpty();

        // A database diagram's file is named after the data source and database, without characters a file name may not have.
        // A server that cannot be reached is reported on the diagram, reading tables and saving them back alike.
        var diagram = await h.ViewModel.OpenDatabaseDiagramAsync(new DataSource { Name = "a/b\\c:d", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, Database = "db" }, ["dbo.t"]);
        Path.GetFileName(diagram.Path).ShouldBe("a_b_c_d - db" + ModelFile.Extension);
        diagram.StatusIsError.ShouldBeTrue();
        diagram.Status.ShouldContain("127.0.0.1:1");
        diagram.StatusIsError = false;
        await diagram.SaveToDatabaseCommand.ExecuteAsync(null);
        diagram.StatusIsError.ShouldBeTrue();
        h.ViewModel.Factory.CloseDockable(diagram);

        // In a workspace the prompt starts in its folder; a name typed with the extension keeps it.
        var folder = Path.Combine(h.Root, "ws");
        h.Services.Workspaces.Create(folder, "Shop work");
        u.Menu(ModelUserExtensions.T("Menu.File"), ModelUserExtensions.T("Cmd.NewModel"));
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the path prompt");
        h.ViewModel.Prompt.Text.ShouldStartWith(folder);
        u.AnswerPrompt(Path.Combine(h.Root, "named" + ModelFile.Extension));
        await u.ChooseEngine(h);
        await ConnectionUserExtensions.Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel, "the model tab");
        ((ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!).Path.ShouldBe(Path.Combine(h.Root, "named" + ModelFile.Extension));
        u.DismissMenu(h);
        u.Menu(ModelUserExtensions.T("Menu.File"), ModelUserExtensions.T("Cmd.OpenModel"));
        await ConnectionUserExtensions.Until(() => h.ViewModel.Prompt.IsOpen, "the path prompt");
        h.ViewModel.Prompt.Text.ShouldStartWith(folder);
        u.Press(Avalonia.Input.PhysicalKey.Escape);
    }

    [AvaloniaFact]
    [Feature("MODL-0060")]
    public void The_model_s_keys_wait_only_while_one_of_its_boxes_has_the_keyboard()
    {
        using var h = new Harness();
        var model = Open(h);
        var view = new Dude.App.Views.ModelView { DataContext = model };
        model.IsTyping.ShouldBeFalse("the tab is in no window");
        var box = new Avalonia.Controls.TextBox();
        var window = new Avalonia.Controls.Window { Content = new Avalonia.Controls.DockPanel { Children = { box, view } } };
        window.Show();
        Harness.Pump();
        model.IsTyping.ShouldBeFalse("nothing has the keyboard");
        box.Focus();
        Harness.Pump();
        model.IsTyping.ShouldBeTrue();
        window.Close();
    }
}

/// <summary>Reverse engineering when the server goes away between reading the database and importing from it.</summary>
[Collection(ModelServerCollection.Name)]
public class ModelServerEdgeTests(ModelServer server)
{
    [AvaloniaFact]
    [Feature("MODL-0060")]
    public async Task An_import_from_a_server_gone_since_the_objects_were_listed_is_reported()
    {
        using var h = new Harness();
        var model = new ModelDocumentViewModel(h.Services, Path.Combine(h.Root, "gone" + ModelFile.Extension));
        var source = server.Add(h);
        var reverse = new ReverseEngineerViewModel(model) { Source = source };
        await reverse.LoadCommand.ExecuteAsync(null);
        reverse.StatusIsError.ShouldBeFalse(reverse.Status);
        reverse.Objects.ShouldNotBeEmpty();
        reverse.SelectAll();
        reverse.Source = source with { Port = 1 };
        await reverse.ImportCommand.ExecuteAsync(null);
        reverse.StatusIsError.ShouldBeTrue();
        reverse.IsBusy.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("DSGN-0011", "DSGN-0072")]
    public async Task The_live_table_designer_completes_and_refreshes_only_a_shown_and_expanded_data_source()
    {
        var table = $"ed_{Guid.NewGuid():N}"[..11];
        using var h = new Harness();
        var u = new User(h);
        var source = server.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Open("shop");
        u.ChooseFromSubmenu(await RowOf(u, "shop"), ModelUserExtensions.T("Explorer.NewObject"), ModelUserExtensions.T("Design.Kind.table"));
        var design = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableDesignDocumentViewModel>();
        await ConnectionUserExtensions.Until(() => !design.IsWorking, "the designer");
        design.CompleteSql("SELECT * FROM ", 14).ShouldNotBeNull("completion reads the explorer's metadata");

        // Applied with the data source expanded, then collapsed: only the expanded tree is read again.
        design.Designer.Table.Name = table; // the name the created table is read back by
        design.Script = $"CREATE TABLE shop.{table} (id INT)";
        await design.ApplyCommand.ExecuteAsync(null);
        design.StatusIsError.ShouldBeFalse(design.Status);
        var node = h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);
        node.IsExpanded = false;
        design.Script = $"ALTER TABLE shop.{table} ADD a INT";
        await design.ApplyCommand.ExecuteAsync(null);
        design.StatusIsError.ShouldBeFalse(design.Status);

        // A data source taken off the explorer: completion has no metadata, Apply refreshes nothing.
        h.Services.DataSources.Remove(source.Id).ShouldBeTrue();
        await ConnectionUserExtensions.Until(() => !h.ViewModel.Factory.Explorer.Roots.OfType<DataSourceNode>().Any(), "the data source to leave the tree");
        design.CompleteSql("SELECT * FROM ", 14).ShouldNotBeNull();
        design.Script = $"ALTER TABLE shop.{table} ADD b INT";
        await design.ApplyCommand.ExecuteAsync(null);
        design.StatusIsError.ShouldBeFalse(design.Status);
        await server.Run($"DROP TABLE {table}");
        await h.Services.Connections.DisconnectAllAsync();
    }

    private static async Task<Avalonia.Controls.Control> RowOf(User u, string label)
    {
        Avalonia.Controls.Control? row = null;
        await ConnectionUserExtensions.Until(() =>
        {
            try
            {
                row = u.TreeRow(label);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }, label + " in the tree");
        return row!;
    }
}
