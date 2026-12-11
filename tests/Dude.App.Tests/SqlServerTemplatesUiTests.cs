using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>
/// Script templates and snippets on SQL Server as a user works with them: the template explorer and its folders,
/// template parameters filled in with Specify Values, T-SQL snippets from completion and the snippet list, Surround
/// With, snippet files imported in the snippet manager, and the line commands (comment, indent, tabify).
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerTemplatesUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static int Int(object? value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    [AvaloniaFact]
    [Feature("EDIT-0229", "EDIT-0230", "EDIT-0231")]
    public async Task Templates_open_from_the_template_explorer_fill_their_parameters_and_are_kept_in_folders_of_my_own()
    {
        var db = await ms.NewDatabaseAsync("tmpl");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var first = h.ViewModel.OpenConsole(ms.Add(h, database: db));

            // The template explorer lists the built-in templates by object type; a template opens in a new console.
            u.RunFromPalette(T("Templates.Title"));
            u.ToggleExpanded("Table");
            u.Click(u.TreeRow("Create Table"));
            u.Find<SelectableTextBlock>(T("Templates.Preview")).Text.ShouldStartWith("CREATE TABLE <schema_name, sysname, dbo>");
            h.Screenshot("mssql-template-explorer");
            u.Click(u.Find<Button>(T("Templates.Open")));
            var console = h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Single(c => c != first);
            console.Text.ShouldContain("<table_name, sysname, sample_table>");

            // Specify Values: every parameter once, with its type and value; the values replace each occurrence.
            u.Click(h.EditorOf(console));
            u.Press(PhysicalKey.M, Ctrl | Alt | Shift);
            console.TemplateValues.Select(v => (v.Name, v.Type, v.Value)).ShouldBe(
                [("schema_name", "sysname", "dbo"), ("table_name", "sysname", "sample_table"), ("key_column", "sysname", "id"), ("column_name", "sysname", "name"), ("column_type", string.Empty, "nvarchar(100)")]);
            u.TypeInto(h.In<TextBox>(console, "table_name"), "orders");
            u.TypeInto(h.In<TextBox>(console, "column_name"), "customer");
            h.Screenshot("mssql-template-values");
            u.Click(h.In<Button>(console, T("Templates.ApplyValues")));
            console.ShowTemplateValues.ShouldBeFalse();
            console.Text.ShouldContain("CREATE TABLE dbo.orders");
            console.Text.ShouldContain("CONSTRAINT PK_orders PRIMARY KEY");
            console.Text.ShouldContain("customer nvarchar(100) NULL");
            await Run(u, h, console, console.Text);
            Int(ms.Scalar("SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('dbo.orders')", db)).ShouldBe(2);

            // Without parameters, Specify Values says so; Cancel closes the panel unchanged.
            u.Write(h, console, "SELECT 1;");
            u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuTemplates"), T("Templates.SpecifyValues"));
            console.Output[^1].ShouldBe(T("Templates.NoParameters"));
            u.Write(h, console, "SELECT <n, int, 1>;");
            u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuTemplates"), T("Templates.SpecifyValues"));
            u.Click(h.In<Button>(console, T("Templates.CloseValues")));
            console.Text.ShouldBe("SELECT <n, int, 1>;");

            // The filter narrows the templates; "Insert" puts one into the active console at its caret.
            u.TypeInto(u.Find<TextBox>(T("Templates.Filter")), "columnstore");
            h.ViewModel.Factory.TemplateExplorer.Folders.Select(f => f.Label).ShouldBe(["Index"]);
            u.ToggleExpanded("Index");
            u.Click(u.TreeRow("Create Clustered Columnstore Index"));
            u.Write(h, console, string.Empty);
            u.Click(u.Find<Button>(T("Templates.Insert")));
            console.Text.ShouldStartWith("CREATE CLUSTERED COLUMNSTORE INDEX");
            u.TypeInto(u.Find<TextBox>(T("Templates.Filter")), string.Empty);

            // A folder of my own, a template made from the editor's text in it, then both deleted.
            u.Click(u.Find<Button>(T("Templates.NewFolder")));
            u.Answer("Team templates");
            u.Click(u.TreeRow("Team templates"));
            h.ViewModel.Factory.TemplateExplorer.Selected!.Label.ShouldBe("Team templates");
            u.Write(h, console, "SELECT name FROM sys.tables WHERE name LIKE '<pattern, nvarchar(100), %>';");
            u.Click(u.Find<Button>(T("Templates.NewTemplate")));
            u.Answer("Tables like");
            await Until(() => h.Services.Settings.Current.ScriptTemplates.Count == 1, "my template");
            h.Services.Settings.Current.ScriptTemplates[0].Folder.ShouldBe("Team templates");
            u.ToggleExpanded("Team templates");
            u.Click(u.TreeRow("Tables like"));
            u.DoubleClick(u.TreeRow("Tables like"));
            var mine = h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Last();
            mine.Text.ShouldContain("<pattern, nvarchar(100), %>");
            u.Click(u.TreeRow("Tables like"));
            u.Click(u.Find<Button>(T("Templates.Delete")));
            h.Services.Settings.Current.ScriptTemplates.ShouldBeEmpty();

            // A folder deleted with a template still in it takes the template along.
            u.Click(u.TreeRow("Team templates"));
            u.Click(u.Find<Button>(T("Templates.NewTemplate")));
            u.Answer("Kept a while");
            await Until(() => h.Services.Settings.Current.ScriptTemplates.Count == 1, "the second template");
            u.Click(u.TreeRow("Team templates"));
            u.Click(u.Find<Button>(T("Templates.Delete")));
            h.Services.Settings.Current.ScriptTemplateFolders.ShouldBeEmpty();
            h.Services.Settings.Current.ScriptTemplates.ShouldBeEmpty();

            // A folder is no template to open or insert.
            u.Click(u.TreeRow("View"));
            u.Find<Button>(T("Templates.Open")).IsEffectivelyEnabled.ShouldBeFalse();
            u.Find<Button>(T("Templates.Insert")).IsEffectivelyEnabled.ShouldBeFalse();

            // A built-in template cannot be deleted.
            u.ToggleExpanded("View");
            u.Click(u.TreeRow("Create View"));
            u.Find<Button>(T("Templates.Delete")).IsEffectivelyEnabled.ShouldBeFalse();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0002", "EDIT-0004", "EDIT-0232", "EDIT-0233", "EDIT-0234", "EDIT-0235")]
    public async Task T_sql_snippets_come_from_completion_the_snippet_list_surround_the_selection_and_are_imported_from_snippet_files()
    {
        var db = await ms.NewDatabaseAsync("snip");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));

            // Typing "sql" and completing lists the T-SQL snippets; one expands with its fields filled in with Tab.
            u.Write(h, console, "sqlCreateTab");
            u.Press(PhysicalKey.Space, Ctrl);
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldStartWith("CREATE TABLE schema.table");
            u.Type("dbo");
            u.Press(PhysicalKey.Tab);
            u.Type("items");
            u.Press(PhysicalKey.Tab);
            u.Type("label");
            u.Press(PhysicalKey.Tab);
            u.Type("nvarchar(40)");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("CREATE TABLE dbo.items\n(\n    id int IDENTITY(1, 1) NOT NULL PRIMARY KEY,\n    label nvarchar(40) NULL\n);\nGO");
            await Run(u, h, console, console.Text);
            Int(ms.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name = 'items'", db)).ShouldBe(1);

            // The snippet list (Insert snippet): index, security and AI snippets.
            u.Write(h, console, string.Empty);
            u.Press(PhysicalKey.J, Ctrl | Alt);
            u.Type("sqlCreateColumnstore");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("CREATE CLUSTERED COLUMNSTORE INDEX index ON schema.table;");
            foreach (var name in new[] { "sqlCreateLogin", "sqlCreateUser", "sqlCreateRole", "sqlGrant", "sqlCreateExternalModel", "sqlCreateVectorIndex", "sqlVectorDistance" })
            {
                console.Templates.ShouldContain(t => t.Name == name);
            }

            // The snippet panel (drag and drop or Insert) puts a snippet in with its fields ready for Tab.
            u.Write(h, console, string.Empty);
            u.Click(h.In<ToggleButton>(console, T("Snippets.Title")));
            await Until(() => console.Snippets.Any(s => s.Name == "sqlCreateLogin"), "the snippets");
            var list = h.In<ListBox>(console, T("Snippets.List"));
            list.ScrollIntoView(console.Snippets.First(s => s.Name == "sqlCreateLogin"));
            u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is SnippetItem { Name: "sqlCreateLogin" }));
            u.Click(h.In<Button>(console, T("Snippets.Insert")));
            u.Type("reporter");
            u.Press(PhysicalKey.Tab);
            u.Type("Secret-2026");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("CREATE LOGIN reporter WITH PASSWORD = N'Secret-2026';");
            u.Click(h.In<ToggleButton>(console, T("Snippets.Title")));

            // Surround With wraps the selection in a block.
            u.Write(h, console, "SELECT 1 / 0;");
            u.SelectAll();
            u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuTemplates"), T("Console.SurroundWith"));
            for (var i = 0; i < 4; i++)
            {
                u.Press(PhysicalKey.ArrowDown);
            }

            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("BEGIN TRY\n    SELECT 1 / 0;\nEND TRY\nBEGIN CATCH\n    THROW;\nEND CATCH");

            // A snippet file (code snippet XML) imported in the snippet manager becomes a snippet of mine.
            var file = Path.Combine(h.Root, "audit.snippet");
            await File.WriteAllTextAsync(file, """
                <?xml version="1.0" encoding="utf-8"?>
                <CodeSnippets xmlns="http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet">
                  <CodeSnippet Format="1.0.0">
                    <Header><Title>Audit table</Title><Shortcut>sqlAudit</Shortcut><Description>Count the audit rows</Description></Header>
                    <Snippet>
                      <Declarations><Literal><ID>t</ID><Default>audit_log</Default></Literal></Declarations>
                      <Code Language="SQL"><![CDATA[SELECT COUNT(*) FROM $t$;$end$]]></Code>
                    </Snippet>
                  </CodeSnippet>
                </CodeSnippets>
                """, TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([file]);
            u.OpenSettingsPage(T("Settings.Page.Templates"));
            u.Click(u.Find<Button>(T("Settings.ImportTemplates")));
            await Until(() => h.Services.Settings.Current.Templates.Any(t => t.Name == "sqlAudit"), "the imported snippet");
            h.Services.Settings.Current.Templates.Single(t => t.Name == "sqlAudit").ShouldBe(
                new Dude.Sql.Editing.SqlTemplate("sqlAudit", "Count the audit rows", "SELECT COUNT(*) FROM $audit_log$;$END$") { Dialect = "SQL Server" });
            h.ViewModel.Factory.Show(console);
            u.Write(h, console, "sqlAudit");
            u.Press(PhysicalKey.Tab);
            u.Type("dbo.items");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("SELECT COUNT(*) FROM dbo.items;");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0198", "EDIT-0199", "EDIT-0209")]
    public void Lines_are_commented_indented_and_tabified_from_the_toolbar_the_menu_and_chords()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(ms.Add(h));
        u.Write(h, console, "SELECT 1;\nSELECT 2;");
        u.SelectAll();

        // The toolbar's buttons.
        u.Click(h.In<Button>(console, T("Console.CommentLines")));
        console.Text.ShouldBe("-- SELECT 1;\n-- SELECT 2;");
        u.SelectAll();
        u.Click(h.In<Button>(console, T("Console.UncommentLines")));
        console.Text.ShouldBe("SELECT 1;\nSELECT 2;");
        u.SelectAll();
        u.Click(h.In<Button>(console, T("Console.IndentLines")));
        console.Text.ShouldBe("    SELECT 1;\n    SELECT 2;");
        u.SelectAll();
        u.Click(h.In<Button>(console, T("Console.OutdentLines")));
        console.Text.ShouldBe("SELECT 1;\nSELECT 2;");

        // Tabify and untabify from the editor's menu.
        u.Write(h, console, "        SELECT 1;\n    SELECT 2;");
        u.SelectAll();
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.Tabify"));
        console.Text.ShouldBe("\t\tSELECT 1;\n\tSELECT 2;");
        u.SelectAll();
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.Untabify"));
        console.Text.ShouldBe("        SELECT 1;\n    SELECT 2;");
        u.SelectAll();
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.OutdentLines"));
        u.SelectAll();
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.IndentLines"));
        console.Text.ShouldBe("        SELECT 1;\n    SELECT 2;");

        // The Studio-style keymap's chords comment and uncomment; Tab and Shift+Tab indent the selected lines.
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        u.Pick(T("Settings.KeymapPreset"), "Studio-style");
        h.ViewModel.Factory.Show(console);
        u.Write(h, console, "SELECT 1;\nSELECT 2;");
        u.SelectAll();
        u.Press(PhysicalKey.K, Ctrl);
        u.Press(PhysicalKey.C, Ctrl);
        console.Text.ShouldBe("-- SELECT 1;\n-- SELECT 2;");
        u.SelectAll();
        u.Press(PhysicalKey.K, Ctrl);
        u.Press(PhysicalKey.U, Ctrl);
        console.Text.ShouldBe("SELECT 1;\nSELECT 2;");
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.CommentLines"));
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.UncommentLines"));
        u.SelectAll();
        u.Press(PhysicalKey.Tab);
        console.Text.ShouldBe("    SELECT 1;\n    SELECT 2;");
        u.Press(PhysicalKey.Tab, Shift);
        console.Text.ShouldBe("SELECT 1;\nSELECT 2;");
    }
}
