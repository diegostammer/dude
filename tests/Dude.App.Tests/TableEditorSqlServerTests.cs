using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The data editor on SQL Server, next to the other engines' data editor tests: an xml cell opens in the XML editor
/// with the column's schema collection looked up, and a foreign key's lookup reads the first rows with TOP.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class TableEditorSqlServerTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("EDIT-0197", "GRID-0259")]
    public async Task An_xml_cell_opens_in_the_xml_editor_and_a_key_is_looked_up_in_the_first_rows()
    {
        var db = await Server.NewDatabaseAsync("tedms", """
            CREATE TABLE dbo.kinds (id int PRIMARY KEY, label nvarchar(20));
            INSERT INTO dbo.kinds VALUES (1, N'small'), (2, N'large');
            CREATE TABLE dbo.items (id int PRIMARY KEY, kind int REFERENCES dbo.kinds (id), doc xml);
            INSERT INTO dbo.items VALUES (1, 2, N'<item size="2" />');
            """);
        try
        {
            var (h, u, _) = Open(db);
            using var _h = h;
            var editor = await u.OpenTable(h, "dbo", "items", source: "Ms");

            // The xml cell: untyped, so no schema collection comes with it.
            u.ChooseFromCellMenu(h.Grid(), 0, "doc", T("Table.OpenSave"), T("Table.OpenXmlEditor"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is XmlEditorViewModel, "the XML editor");
            var xml = (XmlEditorViewModel)h.ViewModel.Factory.ActiveDocument!;
            xml.Schemas.ShouldBeEmpty();
            xml.Text.ShouldContain("size=\"2\"");

            // The key column's lookup lists the referenced rows with their labels.
            var kind = editor.Columns.Single(c => c.Name == "kind").Ordinal;
            (await editor.LookupAsync(kind, string.Empty)).Select(i => i.Label).ShouldBe(["1 · small", "2 · large"]);
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
