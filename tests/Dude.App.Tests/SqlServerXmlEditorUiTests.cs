using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The XML editor as a user works with a SQL Server xml column typed with a schema collection: the value checked
/// against the collection as it is typed, problems listed and underlined, a fix applied to the cell and submitted;
/// an untyped column checked with an XSD file added by hand; an XML file opened, edited and saved.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerXmlEditorUiTests(SqlServerUi ms)
{
    private const string Schema = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:orders" xmlns="urn:orders" elementFormDefault="qualified">
          <xs:element name="order">
            <xs:complexType>
              <xs:sequence><xs:element name="qty" type="xs:int" /></xs:sequence>
              <xs:attribute name="id" type="xs:int" use="required" />
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private static readonly string Setup = $"""
        CREATE XML SCHEMA COLLECTION dbo.order_schema AS N'{Schema}';
        GO
        CREATE TABLE dbo.docs (id int PRIMARY KEY, body xml(CONTENT dbo.order_schema), note xml, secret xml);
        INSERT INTO dbo.docs VALUES (1, N'<order xmlns="urn:orders" id="1"><qty>2</qty></order>', N'<note>hello</note>', N'<pin>1234</pin>');
        """;

    private static async Task<XmlEditorViewModel> OpenXml(User u, Harness h, string column)
    {
        u.ChooseFromCellMenu(h.Grid(), 0, column, T("Table.OpenSave"), T("Table.OpenXmlEditor"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is XmlEditorViewModel, "the XML editor");
        return (XmlEditorViewModel)h.ViewModel.Factory.ActiveDocument!;
    }

    /// <summary>Replaces the XML editor's text by typing.</summary>
    private static TextEditor Type(User u, string text)
    {
        var editor = u.Find<TextEditor>(T("Xml.Editor"));
        u.Click(editor);
        u.SelectAllAndType(text);
        return editor;
    }

    [AvaloniaFact]
    [Feature("EDIT-0197")]
    public async Task Xml_values_and_files_are_edited_and_checked_against_their_schemas()
    {
        var db = await ms.NewDatabaseAsync("xmled", Setup);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            ms.Add(h, database: db);
            var table = await u.OpenTable(h, "dbo", "docs");

            // The typed column brings its schema collection: the value is valid for it.
            var xml = await OpenXml(u, h, "body");
            xml.Schemas.ShouldHaveSingleItem().Name.ShouldBe("order_schema");
            xml.Issues.ShouldBeEmpty();
            xml.Status.ShouldBe(T("Xml.Valid"));
            xml.CanSave.ShouldBeTrue();

            // Typing breaks it: checked a moment later, listed and underlined; it cannot be applied.
            var editor = Type(u, "<order xmlns=\"urn:orders\" id=\"1\">\n  <qty>many</qty>\n</order>");
            await Until(() => xml.Issues.Count == 1, "the schema error");
            xml.Issues[0].Issue.Line.ShouldBe(2);
            h.Screenshot("mssql-xml-editor");
            u.Button(xml.SaveLabel);
            xml.Status.ShouldBe(string.Format(T("Xml.Problems"), 1, 0));
            u.Click(u.Find<ListBox>(T("Xml.IssueList")).ContainerFromIndex(0)!);
            editor.TextArea.Caret.Line.ShouldBe(2);

            // Fixed, formatted and applied to the cell; the data editor submits it.
            Type(u, "<order xmlns=\"urn:orders\" id=\"1\"><qty>5</qty></order>");
            u.Button(T("Xml.Format"));
            xml.Text.ShouldContain("\n  <qty>5</qty>");
            u.Button(T("Xml.Validate"));
            xml.Issues.ShouldBeEmpty();
            u.Button(xml.SaveLabel);
            xml.Status.ShouldBe(T("Xml.Applied"));
            h.ViewModel.Factory.Show(table);
            u.Button(T("Table.Submit"));
            await Until(() => table.Buffer?.HasChanges == false, "the submit");
            (await ms.ScalarAsync("SELECT body.value('declare namespace o=\"urn:orders\"; (/o:order/o:qty)[1]', 'int') FROM dbo.docs", db)).ShouldBe(5);

            // An untyped column: only well formed, until an XSD file is added; then its unknown elements are warnings.
            var note = await OpenXml(u, h, "note");
            note.Schemas.ShouldBeEmpty();
            note.Status.ShouldBe(T("Xml.WellFormed"));
            Type(u, "<note>");
            u.Button(T("Xml.Format"));
            note.Text.ShouldBe("<note>", "not well formed: nothing to indent");
            Type(u, "<note>hello</note>");
            var xsd = Path.Combine(h.Root, "orders.xsd");
            await File.WriteAllTextAsync(xsd, Schema, TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([xsd]);
            u.Button(T("Xml.AddSchema"));
            note.Schemas.ShouldHaveSingleItem().Display.ShouldBe("orders.xsd (urn:orders)");
            note.Issues.ShouldHaveSingleItem().Issue.IsWarning.ShouldBeTrue();
            u.Button(T("Xml.RemoveSchema"));
            note.Schemas.ShouldBeEmpty();

            // A schema without a namespace, and a broken one: its problem is listed, not underlined.
            var plain = Path.Combine(h.Root, "notes.xsd");
            await File.WriteAllTextAsync(plain, """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="note" type="xs:string" /></xs:schema>""", TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([plain]);
            u.Button(T("Xml.AddSchema"));
            note.Schemas.ShouldHaveSingleItem().Display.ShouldBe("notes.xsd (-)");
            note.Issues.ShouldBeEmpty();
            var broken = Path.Combine(h.Root, "broken.xsd");
            await File.WriteAllTextAsync(broken, "<xs:schema", TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([broken]);
            u.Button(T("Xml.AddSchema"));
            note.Schemas[1].Display.ShouldBe("broken.xsd");
            var schemaProblem = note.Issues.ShouldHaveSingleItem();
            schemaProblem.Issue.Line.ShouldBe(0);
            schemaProblem.Text.ShouldBe(schemaProblem.Issue.Message, "no place in the XML");
            Harness.Pump();
            u.Button(T("Xml.RemoveSchema"));
            u.Button(T("Xml.RemoveSchema"));
            note.Schemas.ShouldBeEmpty();
            u.Button(T("Xml.AddSchema")); // cancelled
            note.Schemas.ShouldBeEmpty();

            // A hidden column's value and a value cut at the length limit are shown, not applied.
            h.ViewModel.Factory.Show(table);
            (await OpenXml(u, h, "secret")).CanSave.ShouldBeFalse();
            h.Services.Settings.Current.DataEditor.MaxValueLength = 10;
            h.ViewModel.Factory.Show(table);
            await table.ReloadAsync();
            (await OpenXml(u, h, "note")).CanSave.ShouldBeFalse();

            // An XML file opens in the XML editor and is saved.
            var file = Path.Combine(h.Root, "settings.xml");
            await File.WriteAllTextAsync(file, "<settings/>", TestContext.Current.CancellationToken);
            h.ViewModel.OpenFiles([file]);
            var doc = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<XmlEditorViewModel>();
            doc.Path.ShouldBe(file);
            Type(u, "<settings><a/></settings>");
            u.Button(T("Xml.Save"));
            (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).ShouldBe("<settings><a/></settings>");
            doc.IsDirty.ShouldBeFalse();

            // A schema file opens in the XML editor too.
            h.ViewModel.OpenFiles([xsd]);
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<XmlEditorViewModel>().Path.ShouldBe(xsd);

            // Restored with the session: an XML file reopens, a cell's value does not.
            h.ViewModel.CreateDocument(XmlEditorViewModel.KindName, doc.Id).ShouldBeOfType<XmlEditorViewModel>().Path.ShouldBe(file);
            h.ViewModel.CreateDocument(XmlEditorViewModel.KindName, note.Id).ShouldBeNull();
            h.ViewModel.CreateDocument(XmlEditorViewModel.KindName, XmlEditorViewModel.KindName).ShouldBeNull();
            h.ViewModel.CreateDocument(XmlEditorViewModel.KindName, $"xml:{Uri.EscapeDataString(Path.Combine(h.Root, "gone.xml"))}:x").ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
