using System.Globalization;
using System.Net;
using System.Text;
using Dude.Sdk.Modeling;

namespace Dude.Tools.Modeling;

/// <summary>What a model report includes.</summary>
public sealed record ReportOptions
{
    public bool Columns { get; init; } = true;

    public bool Indexes { get; init; } = true;

    public bool ForeignKeys { get; init; } = true;

    public bool Triggers { get; init; } = true;

    public bool Views { get; init; } = true;

    public bool Routines { get; init; } = true;

    /// <summary>Words the built-in templates show (headings), by marker name (L_COLUMNS …).</summary>
    public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Model documentation from templates with markers: {{NAME}} is replaced by a value ({{NAME:h}} HTML-escaped,
/// {{NAME:j}} as a JSON string), {{#SECTION}} … {{/SECTION}} repeats for each item of a list (or shows once when a value
/// is set), {{^SECTION}} … {{/SECTION}} shows when it is empty, and {{! … }} is a comment. Built-in templates write HTML
/// and plain text; custom templates use the same markers (listed in docs/model-format.md).
/// </summary>
public static class ModelReport
{
    public static string Render(DataModel model, string template, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(options);
        return Expand(template, [Data(model, options)]);
    }

    /// <summary>The values a template sees: the model, its schemas, tables, columns, … (see docs/model-format.md).</summary>
    public static Dictionary<string, object?> Data(DataModel model, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["MODEL_NAME"] = model.Name,
            ["GENERATED"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ["SCHEMA_COUNT"] = model.Schemas.Count.ToString(CultureInfo.InvariantCulture),
            ["TABLE_COUNT"] = model.AllTables().Count().ToString(CultureInfo.InvariantCulture),
        };
        foreach (var (key, value) in options.Labels)
        {
            data[key] = value;
        }

        data["SCHEMAS"] = model.Schemas.Select(s => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["SCHEMA_NAME"] = s.Name,
            ["SCHEMA_CHARSET"] = s.Charset,
            ["SCHEMA_COLLATION"] = s.Collation,
            ["TABLES"] = s.Tables.Select(t => Table(t, options)).ToList(),
            ["VIEWS"] = options.Views ? s.Views.Select(v => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["VIEW_NAME"] = v.Name,
                ["VIEW_DEFINITION"] = v.Definition,
                ["VIEW_COMMENT"] = v.Comment,
            }).ToList() : null,
            ["ROUTINES"] = options.Routines ? s.Routines.Select(r => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ROUTINE_NAME"] = r.Name,
                ["ROUTINE_KIND"] = r.Kind,
                ["ROUTINE_DEFINITION"] = r.Definition,
                ["ROUTINE_COMMENT"] = r.Comment,
            }).ToList() : null,
        }).ToList();
        return data;
    }

    private static Dictionary<string, object?> Table(ModelTable t, ReportOptions options) => new(StringComparer.Ordinal)
    {
        ["TABLE_NAME"] = t.Name,
        ["TABLE_COMMENT"] = t.Comment,
        ["TABLE_ENGINE"] = t.Engine,
        ["TABLE_COLLATION"] = t.Collation,
        ["COLUMN_COUNT"] = t.Columns.Count.ToString(CultureInfo.InvariantCulture),
        ["HAS_COLUMNS"] = options.Columns && t.Columns.Count > 0 ? "1" : null,
        ["COLUMNS"] = options.Columns ? t.Columns.Select(c => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["COLUMN_NAME"] = c.Name,
            ["COLUMN_TYPE"] = c.Type + (c.Unsigned ? " UNSIGNED" : string.Empty),
            ["COLUMN_NULLABLE"] = c.NotNull ? "NO" : "YES",
            ["COLUMN_DEFAULT"] = c.Default,
            ["COLUMN_KEY"] = t.IsPrimary(c.Name) ? "PK" : t.IsForeignKey(c.Name) ? "FK" : t.IsUnique(c.Name) ? "UQ" : null,
            ["COLUMN_AUTO_INCREMENT"] = c.AutoIncrement ? "AI" : null,
            ["COLUMN_COMMENT"] = c.Comment,
        }).ToList() : null,
        ["INDEXES"] = options.Indexes ? t.Indexes.Select(i => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["INDEX_NAME"] = i.Name,
            ["INDEX_KIND"] = i.Kind.ToString().ToUpperInvariant(),
            ["INDEX_COLUMNS"] = string.Join(", ", i.Columns.Select(c => c.Column + (c.Descending ? " DESC" : string.Empty))),
            ["INDEX_COMMENT"] = i.Comment,
        }).ToList() : null,
        ["FOREIGN_KEYS"] = options.ForeignKeys ? t.ForeignKeys.Select(k => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["FK_NAME"] = k.Name,
            ["FK_COLUMNS"] = string.Join(", ", k.Columns),
            ["FK_TABLE"] = (k.ReferencedSchema is null ? string.Empty : k.ReferencedSchema + ".") + k.ReferencedTable,
            ["FK_REFERENCED_COLUMNS"] = string.Join(", ", k.ReferencedColumns),
            ["FK_ON_DELETE"] = k.OnDelete,
            ["FK_ON_UPDATE"] = k.OnUpdate,
        }).ToList() : null,
        ["TRIGGERS"] = options.Triggers ? t.Triggers.Select(g => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["TRIGGER_NAME"] = g.Name,
            ["TRIGGER_TIMING"] = g.Timing,
            ["TRIGGER_EVENT"] = g.Event,
            ["TRIGGER_BODY"] = g.Body,
        }).ToList() : null,
    };

    /// <summary>Expands a template against a stack of scopes (inner first wins).</summary>
    public static string Expand(string template, IReadOnlyList<Dictionary<string, object?>> scopes)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(scopes);
        var output = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var open = template.IndexOf("{{", i, StringComparison.Ordinal);
            if (open < 0)
            {
                output.Append(template, i, template.Length - i);
                break;
            }

            output.Append(template, i, open - i);
            var close = template.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                output.Append(template, open, template.Length - open);
                break;
            }

            var marker = template[(open + 2)..close].Trim();
            i = close + 2;
            if (marker.StartsWith('!'))
            {
                continue;
            }

            if (marker.StartsWith('#') || marker.StartsWith('^'))
            {
                var name = marker[1..].Trim();
                var end = FindEnd(template, i, name);
                var inner = template[i..end.Start];
                i = end.After;
                var value = Lookup(scopes, name);
                var empty = value is null || (value is string s && s.Length == 0) || (value is System.Collections.ICollection c && c.Count == 0);
                if (marker[0] == '^')
                {
                    output.Append(empty ? Expand(inner, scopes) : string.Empty);
                }
                else if (value is IEnumerable<Dictionary<string, object?>> items)
                {
                    foreach (var item in items)
                    {
                        output.Append(Expand(inner, [item, .. scopes]));
                    }
                }
                else if (!empty)
                {
                    output.Append(Expand(inner, scopes));
                }

                continue;
            }

            var (key, modifier) = marker.Contains(':', StringComparison.Ordinal) ? (marker[..marker.IndexOf(':', StringComparison.Ordinal)], marker[(marker.IndexOf(':', StringComparison.Ordinal) + 1)..]) : (marker, string.Empty);
            var text = Lookup(scopes, key) as string ?? string.Empty;
            output.Append(modifier switch
            {
                "h" => WebUtility.HtmlEncode(text),
                "j" => System.Text.Json.JsonSerializer.Serialize(text),
                _ => text,
            });
        }

        return output.ToString();
    }

    private static object? Lookup(IReadOnlyList<Dictionary<string, object?>> scopes, string name) =>
        scopes.FirstOrDefault(s => s.ContainsKey(name)) is { } scope ? scope[name] : null;

    /// <summary>Where the section's {{/name}} starts and where the text after it begins (nested sections of the same name count).</summary>
    private static (int Start, int After) FindEnd(string template, int from, string name)
    {
        var depth = 1;
        var at = from;
        while (true)
        {
            var open = template.IndexOf("{{", at, StringComparison.Ordinal);
            if (open < 0)
            {
                return (template.Length, template.Length);
            }

            var close = template.IndexOf("}}", open, StringComparison.Ordinal);
            if (close < 0)
            {
                return (template.Length, template.Length);
            }

            var marker = template[(open + 2)..close].Trim();
            if ((marker.StartsWith('#') || marker.StartsWith('^')) && marker[1..].Trim() == name)
            {
                depth++;
            }
            else if (marker.StartsWith('/') && marker[1..].Trim() == name && --depth == 0)
            {
                return (open, close + 2);
            }

            at = close + 2;
        }
    }

    /// <summary>The built-in HTML template.</summary>
    public const string Html = """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><title>{{MODEL_NAME:h}}</title>
        <style>body{font-family:sans-serif;margin:24px;color:#1f2328}table{border-collapse:collapse;margin:6px 0 18px}td,th{border:1px solid #d0d7de;padding:3px 8px;text-align:left}th{background:#f6f8fa}h2{border-bottom:2px solid #4f8fc0}pre{background:#f6f8fa;padding:8px}</style>
        </head><body>
        <h1>{{MODEL_NAME:h}}</h1>
        <p>{{GENERATED}}</p>
        {{#SCHEMAS}}<h2>{{SCHEMA_NAME:h}}</h2>
        {{#TABLES}}<h3 id="{{SCHEMA_NAME:h}}.{{TABLE_NAME:h}}">{{TABLE_NAME:h}}</h3>
        {{#TABLE_COMMENT}}<p>{{TABLE_COMMENT:h}}</p>{{/TABLE_COMMENT}}
        {{#HAS_COLUMNS}}<table><tr><th>{{L_COLUMN}}</th><th>{{L_TYPE}}</th><th>{{L_NULLABLE}}</th><th>{{L_DEFAULT}}</th><th>{{L_KEY}}</th><th>{{L_COMMENT}}</th></tr>
        {{#COLUMNS}}<tr><td>{{COLUMN_NAME:h}}</td><td>{{COLUMN_TYPE:h}}</td><td>{{COLUMN_NULLABLE}}</td><td>{{COLUMN_DEFAULT:h}}</td><td>{{COLUMN_KEY}} {{COLUMN_AUTO_INCREMENT}}</td><td>{{COLUMN_COMMENT:h}}</td></tr>
        {{/COLUMNS}}</table>{{/HAS_COLUMNS}}
        {{#INDEXES}}<p><b>{{L_INDEX}}</b> {{INDEX_NAME:h}} ({{INDEX_KIND}}): {{INDEX_COLUMNS:h}}</p>
        {{/INDEXES}}{{#FOREIGN_KEYS}}<p><b>{{L_FOREIGN_KEY}}</b> {{FK_NAME:h}}: ({{FK_COLUMNS:h}}) → {{FK_TABLE:h}} ({{FK_REFERENCED_COLUMNS:h}})</p>
        {{/FOREIGN_KEYS}}{{#TRIGGERS}}<p><b>{{L_TRIGGER}}</b> {{TRIGGER_NAME:h}}: {{TRIGGER_TIMING}} {{TRIGGER_EVENT}}</p><pre>{{TRIGGER_BODY:h}}</pre>
        {{/TRIGGERS}}{{/TABLES}}
        {{#VIEWS}}<h3>{{L_VIEW}} {{VIEW_NAME:h}}</h3><pre>{{VIEW_DEFINITION:h}}</pre>
        {{/VIEWS}}{{#ROUTINES}}<h3>{{ROUTINE_KIND}} {{ROUTINE_NAME:h}}</h3><pre>{{ROUTINE_DEFINITION:h}}</pre>
        {{/ROUTINES}}{{/SCHEMAS}}
        </body></html>
        """;

    /// <summary>The built-in plain text template.</summary>
    public const string Text = """
        {{MODEL_NAME}}
        {{GENERATED}}
        {{#SCHEMAS}}
        == {{SCHEMA_NAME}} ==
        {{#TABLES}}
        {{TABLE_NAME}}{{#TABLE_COMMENT}} ({{TABLE_COMMENT}}){{/TABLE_COMMENT}}
        {{#COLUMNS}}  {{COLUMN_NAME}} {{COLUMN_TYPE}}{{#COLUMN_KEY}} {{COLUMN_KEY}}{{/COLUMN_KEY}}
        {{/COLUMNS}}{{#INDEXES}}  {{L_INDEX}} {{INDEX_NAME}}: {{INDEX_COLUMNS}}
        {{/INDEXES}}{{#FOREIGN_KEYS}}  {{L_FOREIGN_KEY}} {{FK_NAME}}: ({{FK_COLUMNS}}) -> {{FK_TABLE}} ({{FK_REFERENCED_COLUMNS}})
        {{/FOREIGN_KEYS}}{{#TRIGGERS}}  {{L_TRIGGER}} {{TRIGGER_NAME}}: {{TRIGGER_TIMING}} {{TRIGGER_EVENT}}
        {{/TRIGGERS}}{{/TABLES}}{{#VIEWS}}
        {{L_VIEW}} {{VIEW_NAME}}
        {{VIEW_DEFINITION}}
        {{/VIEWS}}{{#ROUTINES}}
        {{ROUTINE_KIND}} {{ROUTINE_NAME}}
        {{/ROUTINES}}{{/SCHEMAS}}
        """;
}
