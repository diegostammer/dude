using System.IO.Compression;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[CollectionDefinition(Name)]
public sealed class SqlServerToolsCollection : ICollectionFixture<SqlServerTestServer>
{
    public const string Name = "SQL Server tools UI";
}

/// <summary>A window with a SQL Server data source on the test server, and the user's file pickers.</summary>
public abstract class SqlServerUiTests(SqlServerTestServer server)
{
    protected SqlServerTestServer Server { get; } = server;

    protected static string Format(string key, params object[] values) => string.Format(System.Globalization.CultureInfo.CurrentCulture, T(key), values);

    protected (Harness H, User U, FakeFileDialogs Dialogs, DataSource Source) Open()
    {
        var h = new Harness(s => s.Drivers.Register(new FakeSqlServerDriver()));
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "Ms",
            DriverId = "sqlserver",
            Host = Server.Host,
            Port = Server.Port,
            User = "sa",
            PasswordSource = PasswordSource.Saved,
        });
        h.Services.Secrets.Set(source.SecretKey, SqlServerTestServer.SaPassword);
        return (h, new User(h), dialogs, source);
    }

    /// <summary>Shows the Projects tool window with its stripe button.</summary>
    protected static SqlProjectsToolViewModel ShowProjects(Harness h, User u)
    {
        if (u.TryFind<TreeView>(T("SqlProj.Title")) is null)
        {
            u.Click(u.Find<ToggleButton>(T("SqlProj.Title")));
        }

        return h.ViewModel.Factory.SqlProjects;
    }

    protected static async Task Done(SqlProjectsToolViewModel tool)
    {
        await Until(() => !tool.IsBusy, "the project tool");
        tool.StatusIsError.ShouldBeFalse(tool.Status + Environment.NewLine + string.Join(Environment.NewLine, tool.Problems));
    }

    protected static Task Idle(DudeDocument document) => Until(() => !document.IsBusy, "the tool to finish");

    /// <summary>Clicks a list's row beside its check box (the list takes the click, the box keeps its state).</summary>
    protected static void ClickRow(User u, string list, object row)
    {
        var box = u.Find<ListBox>(list);
        box.ScrollIntoView(row);
        Harness.Pump();
        u.Click((ListBoxItem)box.ContainerFromItem(row)!);
    }
}

/// <summary>
/// SQL projects as a user works with them: created, extended from item templates, built with their problems listed,
/// files left out and put back, properties (platform, variables, references, connections) edited, published with
/// options, variables and profiles, tables edited in the table designer, and DacFx downloaded after the licence is
/// accepted.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerProjectsUiTests(SqlServerTestServer server) : SqlServerUiTests(server)
{
    [AvaloniaFact]
    [Feature("COLB-0001", "COLB-0002", "COLB-0003", "COLB-0065", "COLB-0068", "COLB-0069", "COLB-0070")]
    public async Task Projects_are_created_extended_built_and_published_with_variables_options_and_profiles()
    {
        var database = $"pub_{Guid.NewGuid():N}"[..12];
        var (h, u, dialogs, source) = Open();
        using var _ = h;
        try
        {
            var tool = ShowProjects(h, u);

            // A new project in a folder the user picks, then a table, a view and a post-deployment script from templates.
            dialogs.Folders.Enqueue(h.Root);
            u.Click(u.Find<Button>(T("SqlProj.New")));
            await u.AnswerPrompt(h, "Shop");
            await Until(() => tool.Roots.Count == 1, "the new project");
            var project = tool.Roots[0].Project;
            project.FilePath.ShouldBe(Path.Combine(h.Root, "Shop", "Shop.sqlproj"));
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("SqlProj.AddItem"), T("Design.Template.table"));
            await u.AnswerPrompt(h, "Orders");
            await Until(() => File.Exists(project.PathOf("Tables/Orders.sql")), "the table file");
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(project.PathOf("Tables/Orders.sql"));
            File.WriteAllText(project.PathOf("Tables/Orders.sql"), "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Note NVARCHAR(100) NULL);");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("SqlProj.AddItem"), T("Design.Template.view"));
            await u.AnswerPrompt(h, "sales.Notes");
            await Until(() => File.Exists(project.PathOf("Views/Notes.sql")), "the view file");
            File.ReadAllText(project.PathOf("Views/Notes.sql")).ShouldContain("[sales].[Notes]");
            u.ChooseFromSubmenu(u.TreeRow("Views"), T("SqlProj.AddItem"), T("SqlProj.Template.Script"));
            await u.AnswerPrompt(h, "bad/name");
            tool.StatusIsError.ShouldBeTrue();
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("SqlProj.AddItem"), T("SqlProj.Template.PostDeploy"));
            await u.AnswerPrompt(h, "Seed");
            await Until(() => tool.Roots[0].Project.PostDeploy is not null, "the post-deployment script");
            File.WriteAllText(tool.Roots[0].Project.PathOf(tool.Roots[0].Project.PostDeploy!), "IF NOT EXISTS (SELECT 1 FROM dbo.Orders) INSERT INTO dbo.Orders VALUES (1, N'$(Env)');");

            // A view of a missing schema and column: the build lists the problems; one opens its file at the line.
            File.WriteAllText(tool.Roots[0].Project.PathOf("Views/Notes.sql"), "CREATE VIEW dbo.Notes\nAS\nSELECT Missing FROM dbo.Orders;");
            u.Click(u.Find<Button>(T("SqlProj.Build")));
            await Until(() => !tool.IsBusy, "the build");
            tool.StatusIsError.ShouldBeTrue();
            var problem = tool.Problems.First(p => p.IsError);
            problem.File.ShouldBe("Views/Notes.sql");
            h.Screenshot("sqlserver-project-problems");
            u.Click(u.Find<ListBox>(T("Problem.Title")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == problem.ToString()));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(tool.Roots[0].Project.PathOf("Views/Notes.sql"));

            // Left out of the build, the view no longer fails it; put back, it does again.
            u.Open("Views");
            u.ChooseFromMenu(u.TreeRow("Notes.sql"), T("SqlProj.Exclude"));
            tool.Roots[0].Project.IsExcluded("Views/Notes.sql").ShouldBeTrue();
            u.ChooseFromMenu(u.TreeRow("Shop"), T("SqlProj.Build"));
            await Done(tool);
            File.Exists(tool.Roots[0].Project.DacpacPath).ShouldBeTrue();
            u.Open("Views");
            u.ChooseFromMenu(u.TreeRow("Notes.sql"), T("SqlProj.Include"));
            tool.Roots[0].Project.IsExcluded("Views/Notes.sql").ShouldBeFalse();
            File.WriteAllText(tool.Roots[0].Project.PathOf("Views/Notes.sql"), "CREATE VIEW dbo.Notes AS SELECT Note FROM dbo.Orders;");
            u.Open("Views");
            u.DoubleClick(u.TreeRow("Notes.sql"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();

            // Properties: a SQLCMD variable, a system database reference added and removed, a connection, the platform.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Properties.Title"));
            var properties = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlProjectPropertiesViewModel>();
            u.Click(u.Find<Button>(T("SqlProj.AddVariable")));
            var variables = u.Find<DataGrid>(T("Variables.List"));
            u.EditCell(variables, 0, T("Design.Field.name"), "Env");
            u.EditCell(variables, 0, T("Design.Field.value"), "dev");
            u.Click(u.Find<Button>(T("SqlProj.AddVariable")));
            u.Click(u.Find<Button>(T("SqlProj.RemoveVariable")));
            properties.Variables.Select(v => $"{v.Name}={v.Value}").ShouldBe(["Env=dev"]);
            u.Pick(T("SqlProj.SystemDatabase"), "msdb");
            u.Click(u.Find<Button>(T("SqlProj.AddSystem")));
            properties.References.Select(r => r.Name).ShouldBe(["msdb"]);
            u.Click(u.Find<ListBox>(T("SqlProj.References")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "msdb"));
            u.Click(u.Find<Button>(T("SqlProj.RemoveReference")));
            properties.References.ShouldBeEmpty();
            u.Pick(T("SqlProj.Platform"), SqlPlatform.All[6].Name);
            u.Click(u.Find<Button>(T("SqlProj.AddSystem")));
            properties.StatusIsError.ShouldBeTrue("a Synapse pool has no system database packages");
            u.Pick(T("SqlProj.Platform"), SqlPlatform.ForMajorVersion(Server.Major).Name);
            dialogs.Files.Enqueue([Path.Combine(h.Root, "Other.dacpac")]);
            u.TypeInto(T("SqlProj.ReferenceVariable"), "OtherDb");
            u.Click(u.Find<Button>(T("SqlProj.AddDacpac")));
            dialogs.Files.Enqueue([Path.Combine(h.Root, "Other", "Other.sqlproj")]);
            u.Click(u.Find<Button>(T("SqlProj.AddProject")));
            properties.References.Select(r => (r.Kind, r.DatabaseVariable)).ShouldBe([(SqlReferenceKind.Dacpac, "OtherDb"), (SqlReferenceKind.Project, "OtherDb")]);
            properties.Variables.Select(v => v.Name).ShouldBe(["Env", "OtherDb"]);
            u.Click(u.Find<ListBox>(T("SqlProj.References")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Other"));
            u.Click(u.Find<Button>(T("SqlProj.RemoveReference")));
            u.Click(u.Find<ListBox>(T("SqlProj.References")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Other"));
            u.Click(u.Find<Button>(T("SqlProj.RemoveReference")));
            u.ClickCell(variables, 1, T("Design.Field.name"));
            u.Click(u.Find<Button>(T("SqlProj.RemoveVariable")));
            u.Pick(T("Console.DataSource"), "Ms");
            u.TypeInto(T("DataSource.Database"), database);
            u.Click(u.Find<Button>(T("SqlProj.AddConnection")));
            u.Click(u.Find<Button>(T("SqlProj.AddConnection")));
            properties.Connections.Count.ShouldBe(2);
            u.Click(u.Find<ListBox>(T("Cat.Connections")).GetVisualDescendants().OfType<TextBlock>().Last(t => t.Text == $"Ms / {database}"));
            u.Click(u.Find<Button>(T("SqlProj.RemoveConnection")));
            properties.IsModified.ShouldBeTrue();
            h.Screenshot("sqlserver-project-properties");
            u.Click(u.Find<Button>(T("SqlProj.SaveProperties")));
            properties.IsModified.ShouldBeFalse();
            var saved = SqlProject.Load(project.FilePath);
            saved.Variables.ShouldBe([new SqlCmdVariable("Env", "dev")]);
            saved.Connections.ShouldBe([new ProjectConnection(source.Id, database)]);

            // Publishing: the connection is the target, the variable gets its value, the post-deployment script runs.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("SqlProj.Publish"));
            var publish = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlPublishViewModel>();
            publish.Database.ShouldBe(database);
            u.Pick(T("Console.DataSource"), "Ms");
            u.Click(u.Find<TabItem>(T("DataSource.Options")));
            var shortest = publish.OptionRows.MinBy(o => o.Name.Length)!;
            var was = shortest.Value;
            ClickRow(u, T("SqlCmp.OptionsList"), shortest);
            shortest.Value.ShouldBe(was);
            u.Click(u.Find<TabItem>(T("Variables.List")));
            u.EditCell(u.Find<DataGrid>(T("SqlPub.VariablesGrid")), 0, T("Design.Field.value"), "prod");
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(publish);
            publish.StatusIsError.ShouldBeFalse(publish.Status);
            publish.Script.ShouldContain("CREATE TABLE [dbo].[Orders]");
            u.Click(u.Find<TabItem>(T("SchemaCompare.ScriptTab")));
            u.Click(u.Find<TextBox>(T("SchemaCompare.ScriptText")));
            u.Click(u.Find<Button>(T("SqlPub.Run")));
            await Idle(publish);
            publish.StatusIsError.ShouldBeFalse(publish.Status);
            (await Server.ScalarAsync("SELECT Note FROM dbo.Orders", database)).ShouldBe("prod");

            // The settings saved as a profile in the project, which the tree then shows and opens.
            dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "Shop", "Shop" + PublishProfile.Extension));
            u.Click(u.Find<Button>(T("SqlPub.SaveProfile")));
            File.ReadAllText(Path.Combine(h.Root, "Shop", "Shop" + PublishProfile.Extension)).ShouldContain(database);
            u.Click(u.Find<Button>(T("SqlPub.SaveProfile"))); // cancelled

            // A ".user" file beside a file (the project's own, or DUDE's notes of a profile or comparison) stays out of
            // the tree; one beside nothing is a file like any other.
            File.Exists(project.UserFile).ShouldBeTrue("the project keeps its connection");
            File.WriteAllText(project.PathOf("Shop" + PublishProfile.Extension + ".user"), "<Notes />");
            File.WriteAllText(project.PathOf("Alone.user"), "<Notes />");
            dialogs.Files.Enqueue([project.FilePath]);
            u.Click(u.Find<Button>(T("SqlProj.Open")));
            u.TreeRow("Alone.user");
            foreach (var hidden in new[] { Path.GetFileName(project.UserFile), "Shop" + PublishProfile.Extension + ".user" })
            {
                Should.Throw<InvalidOperationException>(() => u.TreeRow(hidden));
            }

            u.DoubleClick(u.TreeRow("Shop" + PublishProfile.Extension));
            var fromProfile = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlPublishViewModel>();
            fromProfile.ShouldNotBe(publish);
            fromProfile.Variables.Single(v => v.Name == "Env").Value.ShouldBe("prod");

            // Dropping a column with rows: blocked until the option allows it.
            File.WriteAllText(project.PathOf("Tables/Orders.sql"), "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY);");
            File.WriteAllText(project.PathOf("Views/Notes.sql"), "CREATE VIEW dbo.Notes AS SELECT Id FROM dbo.Orders;");
            File.WriteAllText(project.PathOf(SqlProject.Load(project.FilePath).PostDeploy!), "IF NOT EXISTS (SELECT 1 FROM dbo.Orders) INSERT INTO dbo.Orders VALUES (1);"); // the script follows the table
            u.Click(u.Find<Button>(T("SqlPub.Run")));
            await Idle(fromProfile);
            fromProfile.StatusIsError.ShouldBeTrue();
            fromProfile.Status.ShouldBe(T("SqlPub.Blocked"));
            fromProfile.Alerts.ShouldContain(a => a.IsDataLoss);
            h.Screenshot("sqlserver-publish-blocked");
            u.Click(u.Find<TabItem>(T("DataSource.Options")));
            u.TypeInto(T("SqlPub.OptionFilter"), "BlockOnPossible");
            fromProfile.VisibleOptions.Select(o => o.Name).ShouldBe(["BlockOnPossibleDataLoss"]);
            u.Check("BlockOnPossibleDataLoss", false);
            u.Click(u.Find<Button>(T("SqlPub.Run")));
            await Idle(fromProfile);
            fromProfile.StatusIsError.ShouldBeFalse(fromProfile.Status);
            (await Server.ScalarAsync("SELECT COL_LENGTH('dbo.Orders', 'Note')", database)).ShouldBeNull();

            // Profiles load into an open publish tab too; a broken one is reported.
            dialogs.Files.Enqueue([Path.Combine(h.Root, "Shop", "Shop" + PublishProfile.Extension)]);
            u.Click(u.Find<Button>(T("SqlPub.LoadProfile")));
            fromProfile.Options.Get("BlockOnPossibleDataLoss").ShouldBeTrue();
            File.WriteAllText(Path.Combine(h.Root, "broken.publish.xml"), "<Project");
            dialogs.Files.Enqueue([Path.Combine(h.Root, "broken.publish.xml")]);
            u.Click(u.Find<Button>(T("SqlPub.LoadProfile")));
            fromProfile.StatusIsError.ShouldBeTrue();

            // Without a database there is nothing to publish to; a broken file stops the build.
            u.TypeInto(T("DataSource.Database"), " ");
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            fromProfile.Status.ShouldBe(T("SqlTools.NoTarget"));
            u.TypeInto(T("DataSource.Database"), database);
            File.WriteAllText(project.PathOf("Views/Notes.sql"), "CREATE VIEW dbo.Notes AS SELECT FROM;");
            u.Click(u.Find<Button>(T("SqlPub.GenerateScript")));
            await Idle(fromProfile);
            fromProfile.StatusIsError.ShouldBeTrue();
            fromProfile.Status!.ShouldContain("Views/Notes.sql");

            // Closing the project.
            ShowProjects(h, u);
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Common.Close"));
            tool.Roots.ShouldBeEmpty();
            u.Click(u.Find<Button>(T("SqlProj.Build")));
            tool.Status.ShouldBe(T("SqlProj.NoProject"));
        }
        finally
        {
            await Server.DropDatabaseAsync(database);
        }
    }

    [AvaloniaFact]
    public async Task Project_files_written_elsewhere_open_with_their_references_connections_and_profiles()
    {
        var (h, u, dialogs, source) = Open();
        using var _ = h;
        var tool = ShowProjects(h, u);

        // A project that already has a variable, a reference and a connection to a data source this DUDE lacks.
        var project = SqlProject.Create(Path.Combine(h.Root, "Ledger"), "Ledger", SqlPlatform.ForMajorVersion(Server.Major));
        project.Variables.Add(new SqlCmdVariable("Env", "dev"));
        project.References.Add(new SqlReference(SqlReferenceKind.Dacpac, "Shared.dacpac"));
        var elsewhere = Guid.NewGuid();
        project.Connections.Add(new ProjectConnection(elsewhere, "ledger"));
        project.Save();
        var bare = SqlProject.Create(Path.Combine(h.Root, "Bare"), "Bare", SqlPlatform.ForMajorVersion(Server.Major));

        // Opened by path from Open File, like any file.
        u.RunCommand("Cmd.OpenFile");
        await u.AnswerPrompt(h, project.FilePath);
        tool.Roots.Single().Project.FilePath.ShouldBe(project.FilePath);
        u.Open("Ledger");
        u.Open(T("SqlProj.References"));
        u.TreeRow("Shared");

        // The properties show what the file holds; a connection needs a database.
        u.ChooseFromMenu(u.TreeRow("Ledger"), T("Properties.Title"));
        var properties = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlProjectPropertiesViewModel>();
        properties.Variables.Select(v => $"{v.Name}={v.Value}").ShouldBe(["Env=dev"]);
        properties.References.Select(r => r.Name).ShouldBe(["Shared"]);
        properties.Connections.Single().Label.ShouldBe($"{elsewhere} / ledger");
        u.Click(u.Find<Button>(T("SqlProj.AddConnection")));
        properties.Connections.Count.ShouldBe(1);
        dialogs.Files.Enqueue([Path.Combine(h.Root, "Plain.dacpac")]);
        u.Click(u.Find<Button>(T("SqlProj.AddDacpac")));
        properties.References.Last().DatabaseVariable.ShouldBeNull();
        u.Click(u.Find<Button>(T("SqlProj.SaveProperties")));

        // The reference removed from the tree's menu.
        ShowProjects(h, u);
        u.Open(T("SqlProj.References")); // the tree was read again after the save
        u.ChooseFromMenu(u.TreeRow("Shared"), T("SqlProj.RemoveReference"));
        SqlProject.Load(project.FilePath).References.Select(r => r.Name).ShouldBe(["Plain"]);

        // Compared: the connection's data source is unknown, so the target keeps the first one.
        u.ChooseFromMenu(u.TreeRow("Ledger"), T("SqlProj.Compare"));
        var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
        compare.Right.Source.ShouldBe(source);
        compare.Right.Schema.ShouldBe("ledger");
        ShowProjects(h, u);
        u.Click(u.Find<Button>(T("SqlProj.Compare")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>().ShouldNotBe(compare);

        // A comparison saved on another machine: its server is none of these data sources, so the first one stays.
        var foreign = Path.Combine(h.Root, "Ledger", "Far" + SqlSchemaComparison.Extension);
        new SqlSchemaComparison(new SqlEndpoint(SqlEndpointKind.Project, project.FilePath), new SqlEndpoint(SqlEndpointKind.Database, "Data Source=far.example,1500;Initial Catalog=far;User ID=x")).Save(foreign);
        u.RunCommand("Cmd.OpenFile");
        await u.AnswerPrompt(h, foreign);
        var far = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
        far.Right.Schema.ShouldBe("far");
        far.Right.Source.ShouldBe(source);

        // A profile from elsewhere: no database, an unknown data source, a switch DacFx lacks, a variable the project lacks.
        var profile = new PublishProfile { DataSourceId = Guid.NewGuid() };
        profile.Options.Flags["DropObjectsNotInSource"] = true;
        profile.Options.Flags["NoSuchSwitch"] = true;
        profile.Options.Variables["Env"] = "prod";
        profile.Options.Variables["Region"] = "eu";
        var profilePath = Path.Combine(h.Root, "Ledger", "Ledger" + PublishProfile.Extension);
        profile.Save(profilePath);
        ShowProjects(h, u);
        u.RunCommand("Cmd.OpenFile");
        await u.AnswerPrompt(h, profilePath);
        var publish = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlPublishViewModel>();
        publish.Database.ShouldBe("ledger");
        publish.Source.ShouldBe(source);
        publish.Options.Get("DropObjectsNotInSource").ShouldBeTrue();
        publish.Variables.Select(v => $"{v.Name}={v.Value}").ShouldBe(["Env=prod", "Region=eu"]);

        // A project without connections publishes to a database of its own name.
        tool.Open(bare.FilePath);
        u.ChooseFromMenu(u.TreeRow("Bare"), T("SqlProj.Publish"));
        var barePublish = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlPublishViewModel>();
        barePublish.Database.ShouldBe("Bare");
        barePublish.Source.ShouldBe(source);

        // With no project open, the toolbar says so; the profile opens as text (in the XML editor, as any .xml file); a
        // double click on nothing does nothing.
        ShowProjects(h, u);
        u.ChooseFromMenu(u.TreeRow("Bare"), T("Common.Close"));
        u.ChooseFromMenu(u.TreeRow("Ledger"), T("Common.Close"));
        tool.Roots.ShouldBeEmpty();
        u.Click(u.Find<Button>(T("SqlProj.Publish")));
        tool.Status.ShouldBe(T("SqlProj.NoProject"));
        u.DoubleClick(u.Find<TreeView>(T("SqlProj.Title")));
        u.RunCommand("Cmd.OpenFile");
        await u.AnswerPrompt(h, profilePath);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<XmlEditorViewModel>();

        // The file pickers are the window's at the time of asking: none, nothing chosen.
        h.ViewModel.FileDialogs = null;
        (await tool.Dialogs!.OpenFilesAsync("x", false)).ShouldBeEmpty();
        (await tool.Dialogs.OpenFolderAsync("x")).ShouldBeNull();
        (await tool.Dialogs.SaveFileAsync("x", "y")).ShouldBeNull();
    }

    [AvaloniaFact]
    public void Without_a_sql_server_data_source_the_tools_still_open()
    {
        using var h = new Harness(s => s.Drivers.Register(new FakeSqlServerDriver()));
        var u = new User(h);
        var tool = ShowProjects(h, u);
        var project = SqlProject.Create(Path.Combine(h.Root, "Solo"), "Solo", SqlPlatform.All[0]);
        tool.Open(project.FilePath);
        u.ChooseFromMenu(u.TreeRow("Solo"), T("Properties.Title"));
        var properties = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlProjectPropertiesViewModel>();
        u.TypeInto(T("DataSource.Database"), "solo");
        u.Click(u.Find<Button>(T("SqlProj.AddConnection")));
        properties.Connections.ShouldBeEmpty();
        u.RunCommand("SqlCmp.Command");
        var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
        compare.DataSource.Name.ShouldBe("SQL Server");
    }

    [AvaloniaFact]
    [Feature("COLB-0001", "COLB-0002", "COLB-0005")]
    public async Task Projects_come_from_databases_tables_are_designed_and_dacfx_is_downloaded_once_its_licence_is_accepted()
    {
        var database = await Server.NewDatabaseAsync("from", """
            CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY, Name NVARCHAR(40) NOT NULL);
            GO
            CREATE VIEW dbo.Names AS SELECT Name FROM dbo.Customers;
            """);
        var (h, u, dialogs, _) = Open();
        using var _h = h;
        try
        {
            var tool = ShowProjects(h, u);

            // DacFx is missing: the user declines Microsoft's licence, then accepts it and DUDE downloads it.
            var feed = Path.Combine(h.Root, "feed");
            var package = Package(feed);
            SqlServerTools.Library = new DacFxLibrary(Path.Combine(h.Root, "vendor"), feed, useBundled: false, packages: [package]);
            dialogs.Folders.Enqueue(h.Root);
            u.Click(u.Find<Button>(T("SqlProj.FromDatabase")));
            u.Answer(h, "Ms");
            await u.AnswerPrompt(h, database);
            await Until(() => h.ViewModel.Confirm.IsOpen, "the licence question");
            h.ViewModel.Confirm.Message.ShouldContain(DacFxLibrary.LicenseUrl);
            u.Click(u.Find<Button>(T("Common.No")));
            await Until(() => tool.Status == T("SqlTools.Declined"), "the declined download");

            dialogs.Folders.Enqueue(h.Root);
            u.Click(u.Find<Button>(T("SqlProj.FromDatabase")));
            u.Answer(h, "Ms");
            await u.AnswerPrompt(h, database);
            await Until(() => h.ViewModel.Confirm.IsOpen, "the licence question");
            u.Click(u.Find<Button>(T("Common.Yes")));
            await Done(tool);
            SqlServerTools.Library.IsInstalled.ShouldBeTrue();
            var project = tool.Roots.Single().Project;
            project.SqlFiles().ShouldBe(["dbo/Tables/Customers.sql", "dbo/Views/Names.sql"], ignoreOrder: true);
            project.Connections.Single().Database.ShouldBe(database);

            // Cancelled questions change nothing; without SQL Server data sources there is nothing to choose from.
            u.Click(u.Find<Button>(T("SqlProj.FromDatabase")));
            u.Answer(h, T("Common.Cancel"));
            u.Click(u.Find<Button>(T("SqlProj.New")));
            u.Click(u.Find<Button>(T("SqlProj.Open")));
            tool.Roots.Count.ShouldBe(1);
            File.WriteAllText(Path.Combine(h.Root, "broken.sqlproj"), "<Other />");
            dialogs.Files.Enqueue([Path.Combine(h.Root, "broken.sqlproj")]);
            u.Click(u.Find<Button>(T("SqlProj.Open")));
            tool.StatusIsError.ShouldBeTrue();
            dialogs.Folders.Enqueue(Path.Combine(h.Root, "broken.sqlproj"));
            u.Click(u.Find<Button>(T("SqlProj.New")));
            await u.AnswerPrompt(h, "x");
            tool.StatusIsError.ShouldBeTrue("a file is in the way of the project folder");

            // The table file in the table designer: a new column, saved back as T-SQL.
            u.Open(database);
            u.Open("dbo");
            u.Open("Tables");
            u.ChooseFromMenu(u.TreeRow("Customers.sql"), T("Files.Open"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(project.PathOf("dbo/Tables/Customers.sql"));
            ShowProjects(h, u);
            u.ChooseFromMenu(u.TreeRow("Customers.sql"), T("SqlProj.DesignTable"));
            var design = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlTableDesignViewModel>();
            design.Table.Columns.Select(c => c.Name).ShouldBe(["Id", "Name"]);
            u.Click(u.Find<Button>(T("Model.AddColumn")));
            design.IsModified.ShouldBeTrue();
            design.Script.ShouldContain(design.Table.Columns[^1].Name);
            u.Click(u.Find<TextBox>(T("SqlProj.TableScript")));
            h.Screenshot("sqlserver-project-table-designer");
            u.Click(u.Find<Button>(T("SqlProj.SaveTable")));
            design.IsModified.ShouldBeFalse();
            File.ReadAllText(project.PathOf("dbo/Tables/Customers.sql")).ShouldContain($"[{design.Table.Columns[^1].Name}]");
            File.WriteAllText(project.PathOf("dbo/Tables/Customers.sql"), "CREATE TABLE dbo.Customers (Id INT NOT NULL PRIMARY KEY,");
            ShowProjects(h, u);
            u.ChooseFromMenu(u.TreeRow("Customers.sql"), T("SqlProj.DesignTable"));
            tool.StatusIsError.ShouldBeTrue();

            // The commands of the window: the tool, a SQL Server comparison, the data-tier tasks.
            u.RunCommand("SqlProj.Title");
            u.RunCommand("SqlCmp.Command");
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>().IsSqlServer.ShouldBeTrue();
            u.RunCommand("Dac.Title");
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlDacViewModel>();
        }
        finally
        {
            SqlServerTools.Library = null;
            await Server.DropDatabaseAsync(database);
        }
    }

    /// <summary>A stand-in for the DacFx packages, published to a local feed (its hash pinned as the real ones are).</summary>
    private static VendorPackage Package(string feed)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("lib/net8.0/Vendor.Stand.In.dll").Open());
            writer.Write("x");
        }

        var bytes = memory.ToArray();
        Directory.CreateDirectory(Path.Combine(feed, "vendor.stand.in", "1.0.0"));
        File.WriteAllBytes(Path.Combine(feed, "vendor.stand.in", "1.0.0", "vendor.stand.in.1.0.0.nupkg"), bytes);
        return new VendorPackage("Vendor.Stand.In", "1.0.0", Convert.ToBase64String(SHA512.HashData(bytes)), ["lib/net8.0/Vendor.Stand.In.dll"]);
    }
}
