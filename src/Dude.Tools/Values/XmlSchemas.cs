using System.Xml;
using System.Xml.Schema;

namespace Dude.Tools.Values;

/// <summary>A problem of an XML text: where it is (1-based; 0 when it is about a schema) and what; warnings do not stop it from being saved.</summary>
public sealed record XmlIssue(int Line, int Column, string Message, bool IsWarning);

/// <summary>
/// XML checked against XML schemas (XSD): a text is read as content (elements side by side, as SQL Server's xml type
/// allows), every element and attribute that a schema declares is checked against it, and the rest is reported as a
/// warning.
/// </summary>
public static class XmlSchemas
{
    public const string XsdNamespace = "http://www.w3.org/2001/XMLSchema";

    private static XmlReaderSettings Plain() => new() { ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>
    /// The schemas in a text: one schema document, or several side by side (as SQL Server's XML_SCHEMA_NAMESPACE
    /// returns a schema collection). Throws <see cref="XmlException"/> or <see cref="XmlSchemaException"/> when broken.
    /// </summary>
    public static IReadOnlyList<XmlSchema> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var schemas = new List<XmlSchema>();
        using var reader = XmlReader.Create(new StringReader(text), Plain());
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "schema" && reader.NamespaceURI == XsdNamespace)
            {
                using var schema = reader.ReadSubtree();
                schemas.Add(XmlSchema.Read(schema, null)!);
            }
        }

        return schemas;
    }

    /// <summary>The target namespaces of the schemas in a text ("" for a schema without one); empty when it is broken.</summary>
    public static IReadOnlyList<string> Namespaces(string text)
    {
        try
        {
            return [.. Read(text).Select(s => s.TargetNamespace ?? string.Empty)];
        }
        catch (Exception e) when (e is XmlException or XmlSchemaException)
        {
            return [];
        }
    }

    /// <summary>
    /// The problems of <paramref name="xml"/>: where it is not well formed, and with schemas, where it breaks them
    /// (errors) or has elements and attributes no schema declares (warnings). Broken schemas are problems too.
    /// </summary>
    public static IReadOnlyList<XmlIssue> Validate(string xml, IEnumerable<string> schemas)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(schemas);
        var issues = new List<XmlIssue>();
        var set = new XmlSchemaSet { XmlResolver = null };
        set.ValidationEventHandler += (_, e) => issues.Add(new XmlIssue(0, 0, e.Message, e.Severity == XmlSeverityType.Warning));
        foreach (var text in schemas)
        {
            try
            {
                foreach (var schema in Read(text))
                {
                    set.Add(schema);
                }
            }
            catch (Exception e) when (e is XmlException or XmlSchemaException)
            {
                issues.Add(new XmlIssue(0, 0, e.Message, false));
            }
        }

        set.Compile();
        var settings = Plain();
        if (set.Count > 0)
        {
            settings.ValidationType = ValidationType.Schema;
            settings.Schemas = set;
            settings.ValidationFlags |= XmlSchemaValidationFlags.ReportValidationWarnings;
            settings.ValidationEventHandler += (_, e) => issues.Add(new XmlIssue(e.Exception.LineNumber, e.Exception.LinePosition, e.Message, e.Severity == XmlSeverityType.Warning));
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            while (reader.Read())
            {
            }
        }
        catch (XmlException e)
        {
            issues.Add(new XmlIssue(e.LineNumber, e.LinePosition, e.Message, false));
        }

        return issues;
    }
}
