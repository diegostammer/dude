using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class ScriptTemplateTests
{
    [Fact]
    [Feature("EDIT-0229", "EDIT-0230")]
    public void Built_in_templates_are_sql_server_ones_in_folders_by_object_type()
    {
        ScriptTemplates.BuiltIn.ShouldAllBe(t => t.Dialect == "SQL Server" && t.Folder.Length > 0 && t.Name.Length > 0);
        ScriptTemplates.BuiltIn.ShouldAllBe(t => ScriptTemplates.Parameters(t.Body).Count > 0);
        var folders = ScriptTemplates.Folders(ScriptTemplates.BuiltIn, []);
        folders.ShouldContain("Table");
        folders.ShouldContain("Index");
        folders.Distinct().Count().ShouldBe(folders.Count);
    }

    [Fact]
    [Feature("EDIT-0231")]
    public void Folders_of_my_own_follow_the_built_in_ones_by_name_once_each()
    {
        var mine = new ScriptTemplate("zeta", "a", "SELECT 1;");
        ScriptTemplates.Folders([ScriptTemplates.BuiltIn[0], mine, mine with { Folder = "Alpha" }], ["ALPHA", "Beta", string.Empty, "table"])
            .ShouldBe([ScriptTemplates.BuiltIn[0].Folder, "Alpha", "Beta", "zeta"]);
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.Folders(null!, []));
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.Folders([], null!));
    }

    [Fact]
    [Feature("EDIT-0230")]
    public void Parameters_are_found_once_each_and_filled_in_everywhere()
    {
        const string script = "CREATE TABLE <schema, sysname, dbo>.<table, sysname, t> (id int); -- < Table , , other > <not a parameter> <a,b>";
        ScriptTemplates.Parameters(script).ShouldBe([new TemplateParameter("schema", "sysname", "dbo"), new TemplateParameter("table", "sysname", "t")]);
        ScriptTemplates.Fill(script, new Dictionary<string, string> { ["TABLE"] = "orders" })
            .ShouldBe("CREATE TABLE dbo.orders (id int); -- orders <not a parameter> <a,b>");
        ScriptTemplates.Parameters("<@p, int, >").ShouldBe([new TemplateParameter("@p", "int", string.Empty)]);
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.Parameters(null!));
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.Fill(null!, new Dictionary<string, string>()));
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.Fill(string.Empty, null!));
    }

    [Fact]
    [Feature("EDIT-0002", "EDIT-0232", "EDIT-0233")]
    public void T_sql_snippets_join_the_built_in_templates_and_some_surround_the_selection()
    {
        ScriptTemplates.Snippets.ShouldAllBe(s => s.Dialect == "SQL Server");
        SqlTemplates.BuiltIn.ShouldContain(t => t.Name == "sqlCreateTable");
        ScriptTemplates.Snippets.Where(ScriptTemplates.Surrounds).Select(s => s.Name).ShouldBe(["begin", "if", "while", "try", "tran"]);
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.Surrounds(null!));
    }

    [Fact]
    [Feature("EDIT-0234")]
    public void Code_snippet_files_import_with_their_literals_as_fields()
    {
        const string xml = """
            <CodeSnippets xmlns="http://schemas.microsoft.com/VisualStudio/2005/CodeSnippet">
              <CodeSnippet>
                <Header><Title>Count</Title><Shortcut>cnt</Shortcut><Description> Count rows </Description></Header>
                <Snippet>
                  <Declarations>
                    <Literal><ID>t</ID><Default>$tab$le</Default></Literal>
                    <Literal><ID>x</ID></Literal>
                    <Literal><Default>y</Default></Literal>
                  </Declarations>
                  <Code Language="sql"><![CDATA[
            SELECT COUNT(*) FROM $t$ WHERE $x$;$selected$$end$
            ]]></Code>
                </Snippet>
              </CodeSnippet>
              <CodeSnippet>
                <Header><Title>Titled</Title><Shortcut></Shortcut></Header>
                <Snippet><Code Language="CSharp">x</Code></Snippet>
              </CodeSnippet>
              <CodeSnippet>
                <Header><Title>No language</Title></Header>
                <Snippet><Code>y</Code></Snippet>
              </CodeSnippet>
              <CodeSnippet><Header><Title> </Title></Header><Snippet><Code>z</Code></Snippet></CodeSnippet>
              <CodeSnippet><Header><Title>No code</Title></Header><Snippet /></CodeSnippet>
              <CodeSnippet><Header><Title>No snippet</Title></Header></CodeSnippet>
              <CodeSnippet><Snippet><Code>no header</Code></Snippet></CodeSnippet>
              <CodeSnippet><Header><Author>No name</Author></Header><Snippet><Code>w</Code></Snippet></CodeSnippet>
            </CodeSnippets>
            """;
        ScriptTemplates.ImportSnippetXml(xml).ShouldBe(
        [
            new SqlTemplate("cnt", "Count rows", "SELECT COUNT(*) FROM $table$ WHERE $x$;$SELECTION$$END$") { Dialect = "SQL Server" },
            new SqlTemplate("Titled", string.Empty, "x"),
            new SqlTemplate("No language", string.Empty, "y"),
        ]);
        ScriptTemplates.ImportSnippetXml("not xml").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => ScriptTemplates.ImportSnippetXml(null!));
    }

    [Fact]
    [Feature("EDIT-0198")]
    public void Lines_are_commented_and_uncommented_one_level_at_a_time()
    {
        LineEditing.CommentLines("  SELECT 1;\n\n    -- old\n").ShouldBe("  -- SELECT 1;\n\n  --   -- old\n");
        LineEditing.CommentLines(" \n").ShouldBe(" \n");
        LineEditing.UncommentLines("  -- SELECT 1;\n--x\n-- -- y\nz\n--").ShouldBe("  SELECT 1;\nx\n-- y\nz\n");
        Should.Throw<ArgumentNullException>(() => LineEditing.CommentLines(null!));
        Should.Throw<ArgumentNullException>(() => LineEditing.UncommentLines(null!));
    }

    [Fact]
    [Feature("EDIT-0199", "EDIT-0209")]
    public void Lines_are_indented_outdented_tabified_and_untabified()
    {
        LineEditing.Indent("a\n\n b", "\t").ShouldBe("\ta\n\n\t b");
        LineEditing.Outdent("\ta\n      b\n  c\nd", 4).ShouldBe("a\n  b\nc\nd");
        LineEditing.Tabify("        a\n  \t b\nc\n   ", 4).ShouldBe("\t\ta\n\t b\nc\n   ");
        LineEditing.Untabify("\ta\tb\n  \tc", 4).ShouldBe("    a   b\n    c");
        Should.Throw<ArgumentNullException>(() => LineEditing.Indent(null!, "\t"));
        Should.Throw<ArgumentNullException>(() => LineEditing.Outdent(null!, 4));
        Should.Throw<ArgumentNullException>(() => LineEditing.Tabify(null!, 4));
        Should.Throw<ArgumentNullException>(() => LineEditing.Untabify(null!, 4));
    }
}
