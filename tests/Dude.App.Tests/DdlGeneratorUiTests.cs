using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The DDL generator for selected objects, its file layouts, and the schema export, on a real server.</summary>
[Collection(PostgresUiCollection.Name)]
public class DdlGeneratorUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static Task Schema(PostgresUi pg, string schema) => ExplorerUiTests.Sql(pg, $"""
        CREATE SCHEMA {schema};
        CREATE TABLE {schema}.b_parent (id int PRIMARY KEY, name text);
        CREATE INDEX parent_name ON {schema}.b_parent (name);
        COMMENT ON TABLE {schema}.b_parent IS 'parents';
        CREATE TABLE {schema}.a_child (id int PRIMARY KEY, parent_id int REFERENCES {schema}.b_parent);
        INSERT INTO {schema}.b_parent VALUES (1, 'one'), (2, 'two');
        CREATE VIEW {schema}.v AS SELECT id FROM {schema}.b_parent;
        """);

    private static string Folder() => Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "ddlgen", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Selects both tables in the tree and opens the generator for them.</summary>
    private static async Task<DdlGeneratorViewModel> Generator(User u, Harness h, PostgresUi pg, string schema)
    {
        pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Open(schema);
        u.Open(T("Explorer.Tables"));
        u.Click(u.TreeRow("a_child"));
        u.Click(u.TreeRow("b_parent"), MouseButton.Left, RawInputModifiers.Control);
        u.ChooseFromMenu(u.TreeRow("b_parent"), T("DdlGen.Menu"));
        var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DdlGeneratorViewModel>();
        await Until(() => generator.Sql.Contains("a_child", StringComparison.Ordinal) && generator.Sql.Contains("b_parent", StringComparison.Ordinal), "the DDL");
        return generator;
    }

    [AvaloniaFact]
    [Feature("IOEX-0017")]
    public async Task Ddl_of_selected_objects_with_options_goes_to_a_console_the_clipboard_or_a_file()
    {
        var schema = Unique("ddl");
        await Schema(pg, schema);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var generator = await Generator(u, h, pg, schema);
            generator.Items.Select(i => i.Node.Model.Name).ShouldBe(["a_child", "b_parent"], ignoreOrder: true);
            generator.Sql.IndexOf($"CREATE TABLE {schema}.b_parent", StringComparison.Ordinal)
                .ShouldBeLessThan(generator.Sql.IndexOf($"CREATE TABLE {schema}.a_child", StringComparison.Ordinal), "the referenced table comes first");
            generator.Sql.ShouldContain("COMMENT ON TABLE");
            generator.Sql.ShouldContain("OWNER TO");
            generator.Sql.ShouldContain("CREATE INDEX parent_name");
            h.Screenshot("ddl-generator");
            u.Click(u.Find<ListBox>(T("DdlGen.Objects")));
            u.Click(u.Find<TextBox>(T("Generate.Sql")));
            u.Press(PhysicalKey.A, RawInputModifiers.Control);
            u.Find<TextBox>(T("Generate.Sql")).SelectedText.ShouldBe(generator.Sql);

            u.Check(T("DdlGen.Drop"));
            await Until(() => generator.Sql.StartsWith($"DROP TABLE IF EXISTS {schema}.b_parent;", StringComparison.Ordinal), "the drop statements");
            u.Check(T("DdlGen.IfNotExists"));
            await Until(() => generator.Sql.Contains($"CREATE TABLE IF NOT EXISTS {schema}.a_child", StringComparison.Ordinal), "IF NOT EXISTS");
            generator.Sql.ShouldContain("CREATE INDEX IF NOT EXISTS parent_name");
            u.Check(T("DdlGen.Comments"), false);
            await Until(() => !generator.Sql.Contains("COMMENT ON", StringComparison.Ordinal), "no comments");
            u.Check(T("DdlGen.Owners"), false);
            await Until(() => !generator.Sql.Contains("OWNER TO", StringComparison.Ordinal), "no owners");
            u.Check(T("DdlGen.Dependents"), false);
            await Until(() => !generator.Sql.Contains("CREATE INDEX", StringComparison.Ordinal), "no indexes");
            u.Check($"Table  {schema}.a_child", false);
            await Until(() => !generator.Sql.Contains("a_child", StringComparison.Ordinal), "the child left out");
            u.Check($"Table  {schema}.a_child");
            await Until(() => generator.Sql.Contains("a_child", StringComparison.Ordinal), "the child back");

            // The four destinations.
            u.Click(u.Find<Button>(T("Generate.ToClipboard")));
            (await h.ClipboardText()).ShouldBe(generator.Sql);
            var file = Path.Combine(Folder(), "out.sql");
            dialogs.SaveAs.Enqueue(file);
            u.Click(u.Find<Button>(T("Generate.ToFile")));
            await Until(() => File.Exists(file), "the file");
            (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe(generator.Sql);
            u.Click(u.Find<Button>(T("Generate.ToCurrentConsole")));
            generator.Status.ShouldBe(T("Generate.NoConsole"));
            u.Click(u.Find<Button>(T("Generate.ToNewConsole")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldBe(generator.Sql);
            u.Click(u.Find<TextBlock>(generator.Title));
            u.Click(u.Find<Button>(T("Generate.ToCurrentConsole")));
            console.Text.ShouldContain(generator.Sql + generator.Sql);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0018")]
    public async Task Generated_ddl_is_written_in_each_file_layout()
    {
        var schema = Unique("lay");
        await Schema(pg, schema);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var generator = await Generator(u, h, pg, schema);
            string Write(string layout)
            {
                var folder = Folder();
                u.Pick(T("DdlGen.Layout"), layout);
                dialogs.Folders.Enqueue(folder);
                u.Click(u.Find<Button>(T("DdlGen.ToFolder")));
                return folder;
            }

            var one = Write(T("Enum.DdlLayout.OneFile"));
            await Until(() => generator.Status?.Contains(one, StringComparison.Ordinal) == true, "one file");
            Directory.GetFiles(one).Select(Path.GetFileName).ShouldBe([generator.Title + ".sql"]);

            var each = Write(T("Enum.DdlLayout.FilePerObject"));
            await Until(() => Directory.GetFiles(each).Length == 2, "a file per object");
            Directory.GetFiles(each).Select(Path.GetFileName).ShouldBe([$"{schema}.a_child.sql", $"{schema}.b_parent.sql"], ignoreOrder: true);

            var numbered = Write(T("Enum.DdlLayout.Numbered"));
            await Until(() => Directory.GetFiles(numbered).Length == 2, "numbered files");
            Directory.GetFiles(numbered).Select(Path.GetFileName).Order().ShouldBe([$"001_{schema}.b_parent.sql", $"002_{schema}.a_child.sql"]);

            var folders = Write(T("Enum.DdlLayout.Folders"));
            await Until(() => File.Exists(Path.Combine(folders, schema, "Table", "a_child.sql")), "folders by schema and kind");
            (await File.ReadAllTextAsync(Path.Combine(folders, schema, "Table", "b_parent.sql"), TestContext.Current.CancellationToken)).ShouldContain("CREATE TABLE");
            generator.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("DdlGen.Written", 2, folders));
            h.Screenshot("ddl-layouts");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0053")]
    public async Task A_schema_is_exported_as_ddl_and_data_into_a_folder()
    {
        var schema = Unique("exp");
        await Schema(pg, schema);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromMenu(u.TreeRow(schema), T("DdlGen.ExportMenu"));
            var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DdlGeneratorViewModel>();
            export.Items.Select(i => i.Node.Model.Name).ShouldBe(["a_child", "b_parent", "v"], ignoreOrder: true);
            export.IncludeData.ShouldBeTrue();
            await Until(() => export.Sql.Contains("CREATE OR REPLACE VIEW", StringComparison.Ordinal), "the schema's DDL");

            u.Pick(T("DdlGen.DataFormat"), "CSV");
            var folder = Folder();
            dialogs.Folders.Enqueue(folder);
            u.Click(u.Find<Button>(T("DdlGen.ToFolder")));
            await Until(() => export.Status?.Contains(folder, StringComparison.Ordinal) == true, "the export");
            (await File.ReadAllTextAsync(Path.Combine(folder, "data", $"{schema}.b_parent.csv"), TestContext.Current.CancellationToken)).ShouldBe("id,name\n1,one\n2,two\n");
            File.Exists(Path.Combine(folder, "data", $"{schema}.v.csv")).ShouldBeTrue("views' rows too");
            Directory.GetFiles(folder).Single().ShouldEndWith(".sql");
            h.Screenshot("export-schema");

            // Data only, in another format.
            u.Check(T("DdlGen.IncludeDdl"), false);
            u.Pick(T("DdlGen.DataFormat"), "JSON");
            var dataOnly = Folder();
            dialogs.Folders.Enqueue(dataOnly);
            u.Click(u.Find<Button>(T("DdlGen.ToFolder")));
            await Until(() => export.Status?.Contains(dataOnly, StringComparison.Ordinal) == true, "the data export");
            Directory.GetFiles(dataOnly).ShouldBeEmpty();
            (await File.ReadAllTextAsync(Path.Combine(dataOnly, "data", $"{schema}.b_parent.json"), TestContext.Current.CancellationToken)).ShouldContain("\"two\"");
            u.Check(T("DdlGen.IncludeData"), false);
            dialogs.Folders.Enqueue(null);
            u.Click(u.Find<Button>(T("DdlGen.ToFolder")));
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }
}

/// <summary>The DDL script's options, order and layouts, and the generator without a window.</summary>
public class DdlScriptTests
{
    private static readonly Dude.Sdk.Dialects.SqlDialect D = Dude.Drivers.PostgreSql.PostgresDialect.Instance;

    private static Dude.Sdk.Metadata.DbObject Table(Dude.Sdk.Metadata.DbObject schema, string name, params (string? Schema, string? Table)[] references)
    {
        var table = schema.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, name));
        foreach (var (s, t) in references)
        {
            table.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.ForeignKey, name + "_" + t) { Key = new Dude.Sdk.Metadata.KeyDetails(["x"]) { ReferencedSchema = s, ReferencedTable = t } });
        }

        return table;
    }

    [Fact]
    public void Options_order_and_layouts()
    {
        var schema = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "db").Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s"));
        var none = new DdlOptions(false, true, true, true, false);
        DdlScript.Apply(schema, "CREATE SCHEMA s;\r\n", none with { Drop = true, IfNotExists = true }, D).ShouldBe("DROP SCHEMA IF EXISTS s CASCADE;\nCREATE SCHEMA IF NOT EXISTS s;\n");
        var publication = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Publication, "p");
        DdlScript.Apply(publication, "CREATE PUBLICATION p;", none with { Drop = true }, D).ShouldBe("CREATE PUBLICATION p;\n", "no DROP for a kind without one");
        Should.Throw<ArgumentNullException>(() => DdlScript.Apply(null!, string.Empty, none, D));
        Should.Throw<ArgumentNullException>(() => DdlScript.Apply(schema, null!, none, D));
        Should.Throw<ArgumentNullException>(() => DdlScript.Apply(schema, string.Empty, null!, D));
        Should.Throw<ArgumentNullException>(() => DdlScript.Ordered(null!));

        // Tables after what they refer to; a cycle and references to other schemas or missing names do not stop the order.
        var a = Table(schema, "a", ("s", "b"));
        var b = Table(schema, "b", (null, "b"));
        var c = Table(schema, "c", ("other", "x"), (null, null));
        var x = Table(schema, "x", ("s", "y"));
        var y = Table(schema, "y", ("s", "x"));
        var loose = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Index, "loose");
        var items = new[] { a, b, c, x, y, loose, schema }.Select(m => new GeneratedDdl(m, m.Name + ";\n")).ToList();
        DdlScript.Ordered(items).Select(i => i.Model.Name).ShouldBe(["s", "b", "a", "c", "x", "y", "loose"]);
        new GeneratedDdl(loose, string.Empty).FileName.ShouldBe("loose.sql");
        new GeneratedDdl(a, string.Empty).FileName.ShouldBe("s.a.sql");
        DdlScript.Apply(a, "CREATE TABLE s.a ();", none, D).ShouldBe("CREATE TABLE s.a ();\n", "no DROP unless asked");
        DdlScript.Ordered([new GeneratedDdl(loose, string.Empty)]).ShouldHaveSingleItem();
        DdlScript.Files(items, DdlLayout.Folders, "all.sql").Last().Path.ShouldBe(Path.Combine("_", "Index", "loose.sql"));
        DdlScript.Safe("a/b").ShouldBe("a_b");
    }

    [Fact]
    public void MySql_ddl_takes_the_options_its_own_way()
    {
        var my = Dude.Drivers.MySql.MySqlDialect.Instance;
        var table = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "shop").Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "t"));
        var sql = DdlScript.Apply(table, "CREATE TABLE `t` (\r\n  `id` int\r\n);", new DdlOptions(false, true, true, true, false) with { Drop = true, IfNotExists = true }, my);
        sql.ShouldStartWith("DROP TABLE IF EXISTS ");
        sql.ShouldContain("CREATE TABLE IF NOT EXISTS `t` (\n  `id` int\n);");
    }

    [AvaloniaFact]
    public async Task The_generator_without_a_window_and_with_a_folder_it_cannot_write()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, new Dude.Core.Connections.DataSource { Name = "S", SingleDatabase = true });
        var table = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "db")
            .Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "s"))
            .Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Table, "t"));
        table.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Column, "plain"));
        var generator = new DdlGeneratorViewModel(h.Services, node.Source, "t", [new ObjectNode(node, null, table)], _ => Task.FromResult<string?>(null));
        await Until(() => generator.Sql == "\n", "the empty DDL");
        generator.ToNewConsole();
        generator.ToCurrentConsole();
        generator.ToClipboard();

        // With a window listening, the script goes to a new console, the current one (when there is one) or the clipboard.
        var sent = new List<string>();
        generator.OpenConsole = (_, sql) => sent.Add("new:" + sql);
        generator.ToNewConsole();
        generator.InsertIntoConsole = (_, _) => false;
        generator.ToCurrentConsole();
        generator.Status.ShouldBe(T("Generate.NoConsole"));
        generator.InsertIntoConsole = (_, sql) =>
        {
            sent.Add("current:" + sql);
            return true;
        };
        generator.ToCurrentConsole();
        generator.Status.ShouldBe(T("Generate.Inserted"));
        generator.Copy = sql => sent.Add("copy:" + sql);
        generator.ToClipboard();
        sent.ShouldBe(["new:\n", "current:\n", "copy:\n"]);
        await generator.ToFile();
        await generator.ToFolder();
        generator.PickFolder = _ => Task.FromResult<string?>(null);
        await generator.ToFolder();
        var blocked = Path.Combine(Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "ddlgen")).FullName, Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocked, "a file, not a folder");
        generator.PickFolder = _ => Task.FromResult<string?>(blocked);
        await generator.ToFolder();
        generator.Status.ShouldNotBe(Dude.App.Localization.Loc.Instance.Format("DdlGen.Written", 1, blocked), "the error says why");
        generator.IsIdle.ShouldBeTrue();
        generator.IncludeDdl = false;
        generator.IncludeData = true;
        var folder = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "ddlgen", Guid.NewGuid().ToString("N"))).FullName;
        generator.PickFolder = _ => Task.FromResult<string?>(folder);
        await generator.ToFolder();
        generator.PickFile = _ => Task.FromResult<string?>(null);
        await generator.ToFile();
        generator.IsIdle.ShouldBeTrue("a table without column details is read through the export engine (and fails without a server)");
        // The explorer: nothing selected opens nothing; one object names the tab; a schema's virtual objects are left out; no window listens.
        explorer.Selected = null;
        explorer.GenerateDdl();
        explorer.Selected = new ObjectNode(node, null, table);
        explorer.GenerateDdl();
        table.Parent!.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Collation, "c"));
        var view = table.Parent!.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.View, "virtual"));
        view.Properties[VirtualObjects.Marker] = "true";
        DdlGeneratorViewModel? opened = null;
        explorer.DdlGeneratorRequested += (_, d) => opened = d;
        explorer.Selected = new ObjectNode(node, null, table.Parent!);
        explorer.ExportSchema();
        opened.ShouldNotBeNull().Items.Select(i => i.Node.Model.Name).ShouldBe(["t"]);
        explorer.Selected = new ObjectNode(node, null, table);
        explorer.GenerateDdl();
        opened.Title.ShouldBe(Dude.App.Localization.Loc.Instance.Format("DdlGen.TitleFor", "t"));
        explorer.ExportSchema(); // a table is no schema
        explorer.Selected = null;
        explorer.ExportSchema(); // nothing selected
        explorer.Selected = node;
        explorer.ExportSchema(); // a data source is no schema either
        opened = null;
        explorer.Selected = new ObjectNode(node, "other_db", table);
        explorer.GenerateDdl(); // an object of another database of the server
        opened.ShouldNotBeNull().Title.ShouldBe(Dude.App.Localization.Loc.Instance.Format("DdlGen.TitleFor", "t"));

        // The main window without file dialogs: no folder is asked.
        h.ViewModel.FileDialogs = null;
        h.ViewModel.Factory.Explorer.Selected = new ObjectNode(node, null, table);
        h.ViewModel.Factory.Explorer.GenerateDdl();
        var main = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DdlGeneratorViewModel>();
        await main.ToFolder();
        await main.ToFile();
        main.Status.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => new DdlGeneratorViewModel(null!, node.Source, "t", [], _ => Task.FromResult<string?>(null)));
        Should.Throw<ArgumentNullException>(() => new DdlGeneratorViewModel(h.Services, node.Source, "t", null!, _ => Task.FromResult<string?>(null)));
    }
}
