using System.Xml;
using System.Xml.Schema;
using Dude.Tools.Values;

namespace Dude.Tools.Tests;

/// <summary>XML checked against schemas: errors where it breaks them, warnings where nothing declares it, broken schemas.</summary>
public class XmlSchemasTests
{
    internal const string Orders = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:orders" xmlns="urn:orders" elementFormDefault="qualified">
          <xs:element name="order">
            <xs:complexType>
              <xs:sequence><xs:element name="qty" type="xs:int" /></xs:sequence>
              <xs:attribute name="id" type="xs:int" use="required" />
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string Notes = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="note" type="xs:string" /></xs:schema>""";

    [Fact]
    [Feature("EDIT-0197")]
    public void Xml_is_checked_against_its_schemas()
    {
        XmlSchemas.Validate("""<order xmlns="urn:orders" id="1"><qty>2</qty></order>""", [Orders]).ShouldBeEmpty();
        XmlSchemas.Validate("<a/><b/>", []).ShouldBeEmpty("content: elements side by side");

        var bad = XmlSchemas.Validate("<order xmlns=\"urn:orders\" id=\"x\">\n  <qty>many</qty>\n</order>", [Orders]);
        bad.Count.ShouldBe(2);
        bad.ShouldAllBe(i => !i.IsWarning);
        bad[1].Line.ShouldBe(2);

        var unknown = XmlSchemas.Validate("<other/>", [Orders]).ShouldHaveSingleItem();
        unknown.IsWarning.ShouldBeTrue();
        unknown.Line.ShouldBe(1);

        var broken = XmlSchemas.Validate("<order>\n<qty>", []).ShouldHaveSingleItem();
        broken.Line.ShouldBe(2);
        broken.IsWarning.ShouldBeFalse();

        // Two schemas side by side (a SQL Server schema collection), a broken one, one that does not compile.
        XmlSchemas.Read(Orders + Notes).Count.ShouldBe(2);
        XmlSchemas.Read("<other/><schema xmlns=\"urn:x\"/>").ShouldBeEmpty("not XSD schemas");
        XmlSchemas.Namespaces(Orders + Notes).ShouldBe(["urn:orders", ""]);
        XmlSchemas.Namespaces("<xs:schema").ShouldBeEmpty();
        XmlSchemas.Namespaces("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:bogus/></xs:schema>""").ShouldBeEmpty();
        XmlSchemas.Validate("<note>x</note>", ["<xs:schema"]).ShouldHaveSingleItem().Line.ShouldBe(0);
        var twice = XmlSchemas.Validate("<note>x</note>", [Notes, """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="note" type="nothing" /></xs:schema>"""]);
        twice.ShouldContain(i => i.Line == 0);
        Should.Throw<XmlException>(() => XmlSchemas.Read("<xs:schema"));
        Should.Throw<XmlSchemaException>(() => XmlSchemas.Read("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:bogus/></xs:schema>"""));
        Should.Throw<ArgumentNullException>(() => XmlSchemas.Read(null!));
        Should.Throw<ArgumentNullException>(() => XmlSchemas.Validate(null!, []));
        Should.Throw<ArgumentNullException>(() => XmlSchemas.Validate("", null!));
    }
}
