using System.Text.RegularExpressions;
using System.Xml.Linq;
using Dude.Sdk.Metadata;

namespace Dude.App.ViewModels;

/// <summary>A foreign key that exists only in DUDE (for navigation, completion and diagrams).</summary>
public sealed record VirtualForeignKey(string Name, string Schema, string Table, IReadOnlyList<string> Columns, string RefSchema, string RefTable, IReadOnlyList<string> RefColumns);

/// <summary>A column computed by an expression, shown with its table.</summary>
public sealed record VirtualColumn(string Schema, string Table, string Name, string Expression, string Type);

/// <summary>A saved query shown as a view (any statement, e.g. a process list); empty schema: at the database level.</summary>
public sealed record VirtualView(string Schema, string Name, string Sql);

/// <summary>A rule making virtual foreign keys: columns matching a pattern refer to the table and column its replacement names.</summary>
public sealed record ForeignKeyRule(string ColumnPattern, string Target);

/// <summary>What a rule did with one column: the target it named and whether that target exists.</summary>
public sealed record RuleMatch(ForeignKeyRule Rule, string Table, string Column, string Target, bool Found);

/// <summary>The virtual objects of one data source, kept in an XML file of their own.</summary>
public sealed class VirtualObjectSet
{
    public List<VirtualForeignKey> Keys { get; } = [];

    public List<VirtualColumn> Columns { get; } = [];

    public List<VirtualView> Views { get; } = [];

    public List<ForeignKeyRule> Rules { get; } = [];

    public bool IsEmpty => Keys.Count + Columns.Count + Views.Count + Rules.Count == 0;

    private static IReadOnlyList<string> List(XElement e, string attribute) =>
        ((string?)e.Attribute(attribute) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Text(XElement e, string attribute) => (string?)e.Attribute(attribute) ?? string.Empty;

    /// <summary>Reads a file; a missing file is an empty set.</summary>
    public static VirtualObjectSet Load(string file)
    {
        var set = new VirtualObjectSet();
        if (!File.Exists(file))
        {
            return set;
        }

        var root = XDocument.Load(file).Root!;
        foreach (var e in root.Elements("foreign-key"))
        {
            set.Keys.Add(new VirtualForeignKey(Text(e, "name"), Text(e, "schema"), Text(e, "table"), List(e, "columns"), Text(e, "ref-schema"), Text(e, "ref-table"), List(e, "ref-columns")));
        }

        foreach (var e in root.Elements("column"))
        {
            set.Columns.Add(new VirtualColumn(Text(e, "schema"), Text(e, "table"), Text(e, "name"), Text(e, "expression"), Text(e, "type")));
        }

        foreach (var e in root.Elements("view"))
        {
            set.Views.Add(new VirtualView(Text(e, "schema"), Text(e, "name"), e.Value));
        }

        foreach (var e in root.Elements("rule"))
        {
            set.Rules.Add(new ForeignKeyRule(Text(e, "columns"), Text(e, "target")));
        }

        return set;
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        new XDocument(new XElement("virtual-objects",
            Keys.Select(k => new XElement("foreign-key", new XAttribute("name", k.Name), new XAttribute("schema", k.Schema), new XAttribute("table", k.Table),
                new XAttribute("columns", string.Join(',', k.Columns)), new XAttribute("ref-schema", k.RefSchema), new XAttribute("ref-table", k.RefTable),
                new XAttribute("ref-columns", string.Join(',', k.RefColumns)))),
            Columns.Select(c => new XElement("column", new XAttribute("schema", c.Schema), new XAttribute("table", c.Table), new XAttribute("name", c.Name),
                new XAttribute("expression", c.Expression), new XAttribute("type", c.Type))),
            Views.Select(v => new XElement("view", new XAttribute("schema", v.Schema), new XAttribute("name", v.Name), v.Sql)),
            Rules.Select(r => new XElement("rule", new XAttribute("columns", r.ColumnPattern), new XAttribute("target", r.Target))))).Save(file);
    }

    /// <summary>
    /// What the rules make of a database's columns: a column whose name matches a rule's pattern refers to the
    /// replacement ("$1s.id" → table and column, "schema.table.column" with a schema), when that table and column exist.
    /// </summary>
    public IReadOnlyList<RuleMatch> Evaluate(DbObject database)
    {
        var matches = new List<RuleMatch>();
        foreach (var rule in Rules)
        {
            Regex pattern;
            try
            {
                pattern = new Regex(rule.ColumnPattern, RegexOptions.None, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException)
            {
                continue; // a broken rule makes nothing
            }

            foreach (var column in database.Descendants().Where(o => o.Kind == ObjectKind.Column && o.Parent!.Kind == ObjectKind.Table && !o.Properties.ContainsKey(VirtualObjects.Marker)))
            {
                var match = pattern.Match(column.Name);
                if (!match.Success)
                {
                    continue;
                }

                var target = match.Result(rule.Target);
                var parts = target.Split('.');
                var schemaName = parts.Length == 3 ? parts[0] : column.Ancestor(ObjectKind.Schema)!.Name;
                var found = parts.Length >= 2
                    && database.Find(ObjectKind.Schema, schemaName)?.Find(ObjectKind.Table, parts[^2])?.Find(ObjectKind.Column, parts[^1]) is not null;
                matches.Add(new RuleMatch(rule, $"{column.Ancestor(ObjectKind.Schema)!.Name}.{column.Parent!.Name}", column.Name, parts.Length == 3 ? target : $"{schemaName}.{target}", found));
            }
        }

        return matches;
    }
}

/// <summary>Puts a data source's virtual objects into its loaded metadata (marked as virtual), and takes them out again.</summary>
public static class VirtualObjects
{
    /// <summary>Property marking a virtual object.</summary>
    public const string Marker = "dude.virtual";

    /// <summary>Removes earlier virtual objects and adds the set's: keys and columns on their tables, views in their schema (or the database).</summary>
    public static void Apply(DbObject database, VirtualObjectSet set)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(set);
        foreach (var old in database.Descendants().Where(o => o.Properties.ContainsKey(Marker)).ToList())
        {
            old.Parent!.Remove(old);
        }

        DbObject? Table(string schema, string table) => database.Find(ObjectKind.Schema, schema)?.Find(ObjectKind.Table, table)
            ?? database.Find(ObjectKind.Schema, schema)?.Find(ObjectKind.View, table);

        static DbObject Mark(DbObject o)
        {
            o.Properties[Marker] = "true";
            return o;
        }

        foreach (var column in set.Columns)
        {
            Table(column.Schema, column.Table)?.Add(Mark(new DbObject(ObjectKind.Column, column.Name)
            {
                Column = new ColumnDetails(column.Type.Length == 0 ? "virtual" : column.Type, true, int.MaxValue) { GeneratedExpression = column.Expression },
                Comment = column.Expression,
            }));
        }

        var generated = set.Evaluate(database).Where(m => m.Found).Select(m =>
        {
            var target = m.Target.Split('.');
            var source = m.Table.Split('.');
            return new VirtualForeignKey($"{source[1]}_{m.Column}_vfk", source[0], source[1], [m.Column], target[0], target[1], [target[2]]);
        });
        foreach (var key in set.Keys.Concat(generated))
        {
            Table(key.Schema, key.Table)?.Add(Mark(new DbObject(ObjectKind.ForeignKey, key.Name)
            {
                Key = new KeyDetails(key.Columns) { ReferencedSchema = key.RefSchema, ReferencedTable = key.RefTable, ReferencedColumns = key.RefColumns },
            }));
        }

        foreach (var view in set.Views)
        {
            var parent = view.Schema.Length == 0 ? database : database.Find(ObjectKind.Schema, view.Schema);
            parent?.Add(Mark(new DbObject(ObjectKind.View, view.Name) { Source = view.Sql, Comment = view.Sql }));
        }
    }
}
