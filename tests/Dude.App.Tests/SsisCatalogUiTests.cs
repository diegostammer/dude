using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The Integration Services catalog as a user manages it from the data source's SQL Server tools: a server without
/// SSISDB says so; with one (the catalog's views and procedures, see <see cref="FakeSsisCatalog"/>), a folder is made
/// and described, an .ispac project deployed, an environment made with variables, the project made to reference it,
/// parameters set to values and to variables and cleared, the package run with the environment, 32-bit and a logging
/// level, stopped, run again waiting for it to end, its messages read, a catalog property changed, and everything
/// deleted again.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SsisCatalogUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    /// <summary>Says yes to the statements shown and waits for the status the run leaves (a success or the catalog's refusal).</summary>
    private static async Task<string> Yes(User u, SsisCatalogViewModel tool)
    {
        await Until(() => u.TryFind<Button>("ConfirmYes") is not null, "the confirmation");
        var changed = false;
        void Seen(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => changed |= e.PropertyName == nameof(tool.Status);
        tool.PropertyChanged += Seen;
        try
        {
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => changed && !tool.IsBusy, "the statements to run");
            return tool.Status!;
        }
        finally
        {
            tool.PropertyChanged -= Seen;
        }
    }

    /// <summary>Says yes and checks the run worked.</summary>
    private static async Task Ran(User u, SsisCatalogViewModel tool, string? status = null)
    {
        var shown = await Yes(u, tool);
        tool.StatusIsError.ShouldBeFalse(shown);
        shown.ShouldBe(status ?? Format("Admin.Done", 1));
    }

    /// <summary>Says yes and checks the catalog refused.</summary>
    private static async Task Refused(User u, SsisCatalogViewModel tool, string message)
    {
        (await Yes(u, tool)).ShouldBe(message);
        tool.StatusIsError.ShouldBeTrue();
    }

    /// <summary>Clicks the catalog tree's row of <paramref name="node"/>, expanding the rows above it.</summary>
    private static async Task Choose(User u, SsisCatalogViewModel tool, SsisNode node)
    {
        var tree = u.Find<TreeView>(T("Ssis.Catalog"));
        foreach (var parent in Ancestors(tool.Nodes, node)!)
        {
            var row = Row(tree, parent);
            if (!row.IsExpanded)
            {
                u.Click(row.GetVisualDescendants().OfType<ToggleButton>().First(t => t.FindAncestorOfType<TreeViewItem>() == row));
            }
        }

        var item = Row(tree, node);
        u.Click(item.GetVisualDescendants().OfType<TextBlock>().First(t => t.FindAncestorOfType<TreeViewItem>() == item));
        tool.Selected.ShouldBe(node);
        await Until(() => !tool.IsBusy, "the node's details");
    }

    /// <summary>The nodes above <paramref name="node"/>, from the top.</summary>
    private static List<SsisNode>? Ancestors(IEnumerable<SsisNode> nodes, SsisNode node)
    {
        foreach (var n in nodes)
        {
            if (n == node)
            {
                return [];
            }

            if (Ancestors(n.Children, node) is { } below)
            {
                return [n, .. below];
            }
        }

        return null;
    }

    private static TreeViewItem Row(TreeView tree, SsisNode node)
    {
        Harness.Pump();
        return tree.GetVisualDescendants().OfType<TreeViewItem>().First(i => i.DataContext == node);
    }

    private static SsisNode Node(SsisCatalogViewModel tool, SsisNodeKind kind, string label) => tool.All().Single(n => n.Kind == kind && n.Label == label);

    /// <summary>An .ispac file: a zip with the project's manifest.</summary>
    private static string Ispac(string folder, string name)
    {
        var path = Path.Combine(folder, name + ".ispac");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(zip.CreateEntry("@Project.manifest").Open()))
        {
            writer.Write("<SSIS:Project xmlns:SSIS=\"www.microsoft.com/SqlServer/SSIS\" />");
        }

        return path;
    }

    [AvaloniaFact]
    [Feature("ADMN-0140", "CONN-0301")]
    public async Task A_server_without_the_catalog_says_so()
    {
        await FakeSsisCatalog.DropAsync(Server);
        var (h, u, _) = Open();
        using var _h = h;
        u.ChooseFromSubmenu(u.TreeRow("Ms"), T("Explorer.SqlServerTools"), T("Ssis.Menu"));
        var tool = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SsisCatalogViewModel>();
        await Loaded(tool);
        tool.Status.ShouldBe(T("Ssis.NoCatalog"));
        tool.Title.ShouldBe(Format("Ssis.Title", "Ms"));
        tool.TabIcon.ShouldBe("Package");
        u.Find<Button>(T("Ssis.CreateFolder")).IsEnabled.ShouldBeFalse();
        u.Find<Button>(T("Ssis.Deploy")).IsEnabled.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("ADMN-0140", "CONN-0301")]
    public async Task Folders_projects_environments_parameters_and_executions_are_managed_through_the_catalog()
    {
        await FakeSsisCatalog.CreateAsync(Server);
        try
        {
            var (h, u, dialogs) = Open();
            using var _h = h;
            var tool = await OpenTool<SsisCatalogViewModel>(h, u, "Ssis.Menu");
            tool.Status.ShouldBe(Format("Ssis.Loaded", 0, 0, 0));
            tool.HasCatalog.ShouldBeTrue();

            // A folder: the prompt cancelled, then named; the same name again is refused by the catalog.
            u.Click(u.Find<Button>(T("Ssis.CreateFolder")));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the prompt");
            u.Click(u.Find<Button>(T("Common.Cancel")));
            tool.Nodes.ShouldBeEmpty();
            u.Click(u.Find<Button>(T("Ssis.CreateFolder")));
            await u.AnswerPrompt(h, "Finance");
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("EXEC SSISDB.catalog.create_folder @folder_name = N'Finance';");
            await Ran(u, tool);
            tool.Nodes.Select(n => n.Label).ShouldBe(["Finance"]);
            u.Click(u.Find<Button>(T("Ssis.CreateFolder")));
            await u.AnswerPrompt(h, "Finance");
            await Refused(u, tool, "The folder already exists.");

            // Its description.
            await Choose(u, tool, Node(tool, SsisNodeKind.Folder, "Finance"));
            tool.IsFolder.ShouldBeTrue();
            u.Click(u.Find<Button>(T("Ssis.Describe")));
            await u.AnswerPrompt(h, "Month-end loads");
            await Ran(u, tool);
            (await Server.ScalarAsync("SELECT description FROM catalog.folders WHERE name = N'Finance'", FakeSsisCatalog.Database)).ShouldBe("Month-end loads");

            // Deploy: the picker cancelled; a file that is not a project refused; Sales.ispac deployed under its name.
            dialogs.Files.Enqueue([]);
            u.Click(u.Find<Button>(T("Ssis.Deploy")));
            h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
            var bad = Path.Combine(h.Root, "notes.ispac");
            await File.WriteAllTextAsync(bad, "not a zip", TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([bad]);
            u.Click(u.Find<Button>(T("Ssis.Deploy")));
            await u.AnswerPrompt(h, "Notes");
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            await Refused(u, tool, "The project file is not valid.");
            var ispac = Ispac(h.Root, "Sales");
            dialogs.Files.Enqueue([ispac]);
            u.Click(u.Find<Button>(T("Ssis.Deploy")));
            await Until(() => h.ViewModel.Prompt.IsOpen, "the prompt");
            h.ViewModel.Prompt.Text.ShouldBe("Sales");
            u.Answer("Sales");
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            var size = new FileInfo(ispac).Length;
            h.ViewModel.Confirm.Message.ShouldContain($"@project_stream = <Sales.ispac: {size.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} bytes>");
            u.Click(u.Find<Button>("ConfirmNo"));
            tool.Nodes[0].Children[0].Children.ShouldBeEmpty();
            dialogs.Files.Enqueue([ispac]);
            u.Click(u.Find<Button>(T("Ssis.Deploy")));
            await u.AnswerPrompt(h, "Sales");
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            await Ran(u, tool, Format("Ssis.Deployed", "Sales", "Finance"));
            (await Server.ScalarAsync("SELECT stream_length FROM catalog.projects WHERE name = N'Sales'", FakeSsisCatalog.Database)).ShouldBe((int)size);
            Node(tool, SsisNodeKind.Package, "Load.dtsx").Package!.Project.ShouldBe("Sales");

            // An environment with variables: one plain, one sensitive (its value not shown), one deleted again.
            u.Click(u.Find<Button>(T("Ssis.CreateEnvironment")));
            await u.AnswerPrompt(h, "Production");
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Environment, "Production"));
            tool.IsEnvironment.ShouldBeTrue();
            u.Click(u.Find<Button>(T("Ssis.AddVariable")));
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            u.TypeInto(T("Ssis.VariableName"), "Server");
            u.TypeInto(T("Ssis.VariableValue"), "prod-sql");
            u.TypeInto(u.Find<TextBox>(T("Agent.Description")), "The production server");
            u.Click(u.Find<Button>(T("Ssis.AddVariable")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("DECLARE @value sql_variant = CAST(N'prod-sql' AS nvarchar(4000));");
            h.ViewModel.Confirm.Message.ShouldContain("@data_type = N'String', @sensitive = 0, @value = @value");
            await Ran(u, tool);
            u.TypeInto(T("Ssis.VariableName"), "Password");
            u.TypeInto(T("Ssis.VariableValue"), "s3cret");
            u.Check(T("Ssis.Sensitive"));
            u.Click(u.Find<Button>(T("Ssis.AddVariable")));
            await Ran(u, tool);
            u.TypeInto(T("Ssis.VariableName"), "Retries");
            u.Pick(T("Console.FieldType"), "Int32");
            u.TypeInto(T("Ssis.VariableValue"), "3");
            u.Check(T("Ssis.Sensitive"), false);
            u.Click(u.Find<Button>(T("Ssis.AddVariable")));
            await Ran(u, tool);
            tool.Variables.Select(v => (v.Name, v.Value)).ShouldBe([("Password", null), ("Retries", "3"), ("Server", "prod-sql")]);
            (await Server.ScalarAsync("SELECT SQL_VARIANT_PROPERTY(value, 'BaseType') FROM catalog.environment_variables WHERE name = N'Retries'", FakeSsisCatalog.Database)).ShouldBe("int");
            var variables = u.Find<DataGrid>(T("Variables.List"));
            u.Find<Button>(T("Ssis.DeleteVariable")).IsEnabled.ShouldBeFalse();
            u.ClickCell(variables, 1, T("Console.FieldType"));
            tool.Variable!.Name.ShouldBe("Retries");
            u.Click(u.Find<Button>(T("Ssis.DeleteVariable")));
            await Ran(u, tool);
            tool.Variables.Select(v => v.Name).ShouldBe(["Password", "Server"]);

            // The project references the environment; its parameters read a value, then a variable, then the default again.
            await Choose(u, tool, Node(tool, SsisNodeKind.Project, "Sales"));
            tool.IsProject.ShouldBeTrue();
            tool.Parameters.Select(p => (p.Name, p.Value)).ShouldBe([("ServerName", "localhost")]); // no connection manager parameters
            u.Pick(T("Ssis.Environment"), @"Finance\Production");
            u.Click(u.Find<Button>(T("Ssis.AddReference")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("@reference_type = 'R'");
            await Ran(u, tool);
            tool.References.Select(r => r.ToString()).ShouldBe([@".\Production"]);
            tool.ReferencedVariables.ShouldBe(["Password", "Server"]);

            // And an environment of another folder (an absolute reference): its variables join the ones offered.
            u.Click(u.Find<Button>(T("Ssis.CreateFolder")));
            await u.AnswerPrompt(h, "Shared");
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Folder, "Shared"));
            u.Click(u.Find<Button>(T("Ssis.CreateEnvironment")));
            await u.AnswerPrompt(h, "Common");
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Environment, "Common"));
            u.TypeInto(T("Ssis.VariableName"), "Server");
            u.Pick(T("Console.FieldType"), "String");
            u.TypeInto(T("Ssis.VariableValue"), "shared-sql");
            u.Click(u.Find<Button>(T("Ssis.AddVariable")));
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Project, "Sales"));
            u.Pick(T("Ssis.Environment"), @"Shared\Common");
            u.Click(u.Find<Button>(T("Ssis.AddReference")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("@reference_type = 'A', @environment_folder_name = N'Shared'");
            await Ran(u, tool);
            tool.References.Select(r => r.ToString()).ShouldBe([@"Shared\Common", @".\Production"]);
            tool.ReferencedVariables.ShouldBe(["Server", "Password"]);
            var parameters = u.Find<DataGrid>(T("MsReports.Parameters"));
            u.ClickCell(parameters, 0, T("Templates.Parameter"));
            tool.ParameterValue.ShouldBe("localhost");
            u.TypeInto(T("Ssis.ParameterValue"), "sql01");
            u.Click(u.Find<Button>(T("Ssis.SetParameter")));
            await Ran(u, tool);
            tool.Parameters.Single().Value.ShouldBe("sql01");
            u.ClickCell(parameters, 0, T("Templates.Parameter"));
            u.Pick(T("Ssis.Variable"), "Server");
            u.Click(u.Find<Button>(T("Ssis.UseVariable")));
            await Ran(u, tool);
            tool.Parameters.Single().Value.ShouldBe("@Server");
            u.ClickCell(parameters, 0, T("Templates.Parameter"));
            tool.ParameterVariable.ShouldBe("Server");
            tool.ParameterValue.ShouldBeEmpty();
            u.Click(u.Find<Button>(T("Ssis.ClearParameter")));
            await Ran(u, tool);
            tool.Parameters.Single().Value.ShouldBe("localhost");

            // A package's own parameter, typed as the package declares it.
            await Choose(u, tool, Node(tool, SsisNodeKind.Package, "Load.dtsx"));
            tool.IsPackage.ShouldBeTrue();
            u.ClickCell(parameters, 0, T("Templates.Parameter"));
            tool.Parameter!.Name.ShouldBe("BatchSize");
            u.TypeInto(T("Ssis.ParameterValue"), "500");
            u.Click(u.Find<Button>(T("Ssis.SetParameter")));
            await Ran(u, tool);
            (await Server.ScalarAsync("SELECT SQL_VARIANT_PROPERTY(default_value, 'BaseType') FROM catalog.object_parameters WHERE parameter_name = N'BatchSize'", FakeSsisCatalog.Database)).ShouldBe("int");

            // Run it with the environment, 32-bit and verbose logging (saying no first); its messages; stop it.
            u.Click(u.Find<Button>(T("Ssis.Execute")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            u.Click(u.Find<Button>("ConfirmNo"));
            tool.Status.ShouldBe(Format("Admin.Done", 1));
            u.Pick(T("Ssis.ExecuteEnvironment"), @".\Production");
            u.Pick(T("Ssis.LoggingLevel"), T("Ssis.Logging.3"));
            u.Check(T("Agent.Use32Bit"));
            u.Click(u.Find<Button>(T("Ssis.Execute")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("@parameter_name = N'LOGGING_LEVEL', @parameter_value = 3;");
            await Ran(u, tool, Format("Ssis.Started", "Load.dtsx"));
            var run = (await Server.RowsAsync("SELECT reference_id, use32bitruntime FROM catalog.executions", FakeSsisCatalog.Database)).Single();
            run[0].ShouldBe(tool.References.Single(r => r.Environment == "Production").Id);
            run[1].ShouldBe(true);
            tool.Executions.Single().Status.ShouldBe(T("Ssis.Status.2"));
            tool.Executions.Single().Package.ShouldBe(@"Finance\Sales\Load.dtsx");
            tool.Executions.Single().Start.ShouldNotBeEmpty();
            tool.Executions.Single().End.ShouldBeEmpty();
            tool.Executions.Single().ExecutedAs.ShouldBe("sa");
            u.Find<Button>(T("Agent.Stop")).IsEnabled.ShouldBeFalse();
            u.Click(u.Find<TabItem>(T("Ssis.Executions")));
            var executions = u.Find<DataGrid>(T("Ssis.Executions"));
            u.ClickCell(executions, 0, T("Ssis.Package"));
            await Until(() => !tool.IsBusy && tool.Messages.Rows.Count == 1, "the messages");
            tool.Messages.Rows[0].ShouldContain("Load.dtsx: package started.");
            tool.Messages.Columns.ShouldBe([T("MsReports.Col.time"), T("MsReports.Col.type"), T("MsReports.Col.message")]);
            h.Screenshot("ssis-catalog");
            u.Click(u.Find<Button>(T("Agent.Stop")));
            await Ran(u, tool);
            tool.Execution!.Status.ShouldBe(T("Ssis.Status.3"));
            tool.Messages.Rows.Count.ShouldBe(2);
            tool.CanStop.ShouldBeFalse();

            // Again without an environment, waiting until it ends.
            u.Pick(T("Ssis.ExecuteEnvironment"), T("Ssis.NoEnvironment"));
            u.Check(T("Ssis.Synchronized"));
            u.Click(u.Find<Button>(T("Ssis.Execute")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("@reference_id = NULL");
            h.ViewModel.Confirm.Message.ShouldContain("N'SYNCHRONIZED', @parameter_value = 1;");
            await Ran(u, tool, Format("Ssis.Started", "Load.dtsx"));
            u.Click(u.Find<Button>(T("Ssis.RefreshReports")));
            await Until(() => !tool.IsBusy && tool.Executions.Count == 2, "the report");
            tool.Executions[0].Status.ShouldBe(T("Ssis.Status.7"));
            tool.Executions[0].End.ShouldNotBeEmpty();
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !tool.IsBusy && tool.Executions.Count == 2, "the reload");

            // A catalog property: the retention window, then a name the catalog does not know.
            u.Click(u.Find<TabItem>(T("Properties.Title")));
            tool.Properties.Rows.ShouldContain(r => r[0] == "RETENTION_WINDOW" && r[1] == "365");
            u.Click(u.Find<Button>(T("Ssis.Configure"))); // no value: nothing to do
            u.TypeInto(T("Ssis.PropertyValue"), "30");
            u.Click(u.Find<Button>(T("Ssis.Configure")));
            await Ran(u, tool);
            tool.Properties.Rows.ShouldContain(r => r[0] == "RETENTION_WINDOW" && r[1] == "30");
            u.TypeInto(T("Inspector.Property"), "NO_SUCH_PROPERTY");
            u.Click(u.Find<Button>(T("Ssis.Configure")));
            await Refused(u, tool, "The property is not valid.");

            // An environment deleted while referenced: the reference stays, without variables to offer; then both references removed.
            await Choose(u, tool, Node(tool, SsisNodeKind.Environment, "Common"));
            u.Click(u.Find<Button>(T("Ssis.Delete")));
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Project, "Sales"));
            tool.References.Count.ShouldBe(2);
            tool.ReferencedVariables.ShouldBe(["Password", "Server"]);
            u.Find<Button>(T("Ssis.RemoveReference")).IsEnabled.ShouldBeFalse();
            u.Click(u.Find<ListBox>(T("Ssis.References")).GetVisualDescendants().OfType<ListBoxItem>().First());
            u.Click(u.Find<Button>(T("Ssis.RemoveReference")));
            await Ran(u, tool);
            u.Click(u.Find<ListBox>(T("Ssis.References")).GetVisualDescendants().OfType<ListBoxItem>().Single());
            u.Click(u.Find<Button>(T("Ssis.RemoveReference")));
            await Ran(u, tool);
            tool.References.ShouldBeEmpty();

            // Delete the folder (refused while it holds things), the project, the environment, the folders.
            await Choose(u, tool, Node(tool, SsisNodeKind.Folder, "Finance"));
            u.Click(u.Find<Button>(T("Ssis.Delete")));
            await Refused(u, tool, "The folder is not empty.");
            await Choose(u, tool, Node(tool, SsisNodeKind.Project, "Sales"));
            u.Click(u.Find<Button>(T("Ssis.Delete")));
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Environment, "Production"));
            u.Click(u.Find<Button>(T("Ssis.Delete")));
            await Ran(u, tool);
            tool.Selected.ShouldBeNull();
            u.Find<Button>(T("Ssis.Delete")).IsEnabled.ShouldBeFalse();
            await Choose(u, tool, Node(tool, SsisNodeKind.Folder, "Finance"));
            u.Click(u.Find<Button>(T("Ssis.Delete")));
            await Ran(u, tool);
            await Choose(u, tool, Node(tool, SsisNodeKind.Folder, "Shared"));
            u.Click(u.Find<Button>(T("Ssis.Delete")));
            await Ran(u, tool);
            tool.Nodes.ShouldBeEmpty();
            tool.Status.ShouldBe(Format("Admin.Done", 1));
        }
        finally
        {
            await FakeSsisCatalog.DropAsync(Server);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0140")]
    public async Task Commands_without_what_they_need_do_nothing_and_run_without_a_confirmation_when_there_is_none()
    {
        await FakeSsisCatalog.CreateAsync(Server);
        try
        {
            var (h, u, _) = Open();
            using var _h = h;
            var tool = await OpenTool<SsisCatalogViewModel>(h, u, "Ssis.Menu");

            // Nothing chosen.
            await tool.DescribeFolder();
            await tool.Deploy();
            await tool.CreateEnvironment();
            await tool.Delete();
            await tool.SetParameter();
            await tool.UseVariable();
            await tool.ClearParameter();
            await tool.AddReference();
            await tool.RemoveReference();
            await tool.DeleteVariable();
            await tool.Execute();
            await tool.Stop();
            h.ViewModel.Confirm.IsOpen.ShouldBeFalse();
            h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
            await tool.AddVariable();
            tool.Status.ShouldBe(T("Ms.Incomplete"));

            // A folder, with no prompt or file picker; then the prompts cancelled or left empty.
            await Server.ExecuteAsync("EXEC catalog.create_folder N'F';", FakeSsisCatalog.Database);
            await tool.RefreshAsync();
            tool.Selected = tool.Nodes.Single();
            await Until(() => !tool.IsBusy, "the folder");
            tool.Selected.ToString().ShouldBe("F");
            tool.AskText = null;
            tool.PickFiles = null;
            await tool.CreateFolder();
            await tool.DescribeFolder();
            await tool.Deploy();
            await tool.CreateEnvironment();
            await tool.AddVariable(); // a folder is not an environment
            tool.Status.ShouldBe(T("Ms.Incomplete"));
            var ispac = Ispac(h.Root, "Sales");
            tool.PickFiles = (_, _) => Task.FromResult<IReadOnlyList<string>>([ispac]);
            await tool.Deploy(); // no prompt for the name
            tool.AskText = (_, _) => Task.FromResult<string?>(null);
            await tool.CreateFolder();
            await tool.DescribeFolder();
            await tool.Deploy();
            await tool.CreateEnvironment();
            tool.AskText = (_, _) => Task.FromResult<string?>(string.Empty);
            await tool.Deploy();
            tool.Nodes.Single().Children[0].Children.ShouldBeEmpty();

            // No one to confirm: deployed and run straight away.
            tool.AskText = (_, text) => Task.FromResult<string?>(text);
            tool.Confirm = null;
            await tool.Deploy();
            tool.Status.ShouldBe(Format("Ssis.Deployed", "Sales", "F"));

            // The projects group: nothing to delete. The project: no parameter, variable or environment chosen; not a package to run.
            tool.Selected = tool.Nodes.Single().Children[0];
            await Until(() => !tool.IsBusy, "the group");
            tool.CanDelete.ShouldBeFalse();
            await tool.Delete();
            tool.Selected = Node(tool, SsisNodeKind.Project, "Sales");
            await Until(() => !tool.IsBusy, "the project");
            await tool.SetParameter();
            await tool.ClearParameter();
            await tool.UseVariable();
            tool.Parameter = tool.Parameters.Single();
            await tool.UseVariable(); // no variable
            tool.ParameterVariable = string.Empty;
            await tool.UseVariable();
            await tool.AddReference();
            await tool.Execute();
            (await Server.ScalarAsync("SELECT COUNT(*) FROM catalog.executions", FakeSsisCatalog.Database)).ShouldBe(0);
            tool.Parameters.Single().Value.ShouldBe("localhost");

            // A parameter without a default shows an empty value; a run with a reference that is no longer listed runs without one.
            tool.Parameter = tool.Parameters.Single() with { DesignDefault = null };
            tool.ParameterValue.ShouldBeEmpty();
            tool.Selected = Node(tool, SsisNodeKind.Package, "Load.dtsx");
            await Until(() => !tool.IsBusy, "the package");
            tool.ExecuteReference = 3;
            await tool.Execute();
            tool.Status.ShouldBe(Format("Ssis.Started", "Load.dtsx"));
            (await Server.ScalarAsync("SELECT reference_id FROM catalog.executions", FakeSsisCatalog.Database)).ShouldBeNull();

            // An execution not yet started has no start.
            new SsisExecutionRow(new Dude.Tools.SqlServer.SsisExecution(1, "F", "P", "K", 1, null, null, "sa")).Start.ShouldBeEmpty();
        }
        finally
        {
            await FakeSsisCatalog.DropAsync(Server);
        }
    }

    [AvaloniaFact]
    public void The_catalog_view_without_a_tool_shows_nothing()
    {
        var window = new Window { Content = new Dude.App.Views.SsisCatalogView() };
        window.Show();
        Harness.Pump();
        window.Close();
    }
}
