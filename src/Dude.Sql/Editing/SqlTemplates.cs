using System.Text;
using System.Text.Json;

namespace Dude.Sql.Editing;

/// <summary>
/// A live template (snippet): typed by its name and expanded with Tab, or picked from a list. The body is SQL with
/// fields: <c>$name$</c> is a field to fill in (every <c>$name$</c> with the same name takes the same value),
/// <c>$END$</c> is where the caret ends, <c>$SELECTION$</c> the text that was selected, and <c>$DATE$</c>,
/// <c>$TIME$</c>, <c>$USER$</c>, <c>$SCHEMA$</c> are filled in automatically. <c>$$</c> is a dollar sign.
/// </summary>
public sealed record SqlTemplate(string Name, string Description, string Body)
{
    /// <summary>The dialect the template is for (e.g. "postgresql"); null for every dialect.</summary>
    public string? Dialect { get; init; }

    public bool AppliesTo(string dialect) => Dialect is null || string.Equals(Dialect, dialect, StringComparison.OrdinalIgnoreCase);
}

/// <summary>What a template part is.</summary>
public enum TemplatePartKind
{
    Text,

    /// <summary>A field to fill in; repeated names share the value.</summary>
    Field,

    /// <summary>Where the caret ends.</summary>
    End,

    /// <summary>The selected text.</summary>
    Selection,
}

public sealed record TemplatePart(TemplatePartKind Kind, string Text);

/// <summary>Values the automatic variables take when a template expands.</summary>
public sealed record TemplateContext(DateTimeOffset Now, string User, string? Schema);

/// <summary>The built-in templates, parsing of bodies, and import/export as JSON.</summary>
public static class SqlTemplates
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static IReadOnlyList<SqlTemplate> BuiltIn { get; } =
    [
        new("sel", "SELECT * FROM a table", "SELECT * FROM $table$$END$;"),
        new("selw", "SELECT with WHERE", "SELECT *\nFROM $table$\nWHERE $condition$$END$;"),
        new("cnt", "Count the rows of a table", "SELECT count(*) FROM $table$$END$;"),
        new("ins", "INSERT a row", "INSERT INTO $table$ ($columns$)\nVALUES ($values$)$END$;"),
        new("upd", "UPDATE rows", "UPDATE $table$\nSET $column$ = $value$\nWHERE $condition$$END$;"),
        new("del", "DELETE rows", "DELETE FROM $table$\nWHERE $condition$$END$;"),
        new("join", "SELECT from two joined tables", "SELECT *\nFROM $left$ a\nJOIN $right$ b ON b.$key$ = a.$key$$END$;"),
        new("cte", "WITH query", "WITH $name$ AS (\n    $SELECTION$$END$\n)\nSELECT * FROM $name$;"),
        new("case", "CASE expression", "CASE WHEN $condition$ THEN $result$ ELSE $other$ END$END$"),
        new("crt", "CREATE TABLE", "CREATE TABLE $table$ (\n    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    $END$\n);"),
        new("hdr", "Script header", "-- $title$\n-- $USER$, $DATE$ $TIME$\nSET search_path = $SCHEMA$;\n$END$"),
        new("do", "Anonymous code block", "DO $$$$\nBEGIN\n    $END$\nEND\n$$$$;") { Dialect = "postgresql" },
        .. ScriptTemplates.Snippets,
    ];

    /// <summary>The templates to offer: the user's (which replace built-ins of the same name), then the built-in ones.</summary>
    public static IReadOnlyList<SqlTemplate> All(IEnumerable<SqlTemplate> user, string dialect)
    {
        ArgumentNullException.ThrowIfNull(user);
        var mine = user.Where(t => t.AppliesTo(dialect)).ToList();
        return [.. mine, .. BuiltIn.Where(b => b.AppliesTo(dialect) && mine.All(m => !string.Equals(m.Name, b.Name, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>Splits a body into text, fields, the end position and the selection, with the automatic variables filled in.</summary>
    public static IReadOnlyList<TemplatePart> Parse(string body, TemplateContext context)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(context);
        var parts = new List<TemplatePart>();
        var text = new StringBuilder();
        void Flush()
        {
            if (text.Length > 0)
            {
                parts.Add(new TemplatePart(TemplatePartKind.Text, text.ToString()));
                text.Clear();
            }
        }

        for (var i = 0; i < body.Length; i++)
        {
            var close = body[i] == '$' ? body.IndexOf('$', i + 1) : -1;
            if (close < 0)
            {
                text.Append(body[i]);
                continue;
            }

            var name = body[(i + 1)..close];
            i = close;
            switch (name)
            {
                case "":
                    text.Append('$');
                    break;
                case "END":
                    Flush();
                    parts.Add(new TemplatePart(TemplatePartKind.End, string.Empty));
                    break;
                case "SELECTION":
                    Flush();
                    parts.Add(new TemplatePart(TemplatePartKind.Selection, string.Empty));
                    break;
                case "DATE":
                    text.Append(context.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "TIME":
                    text.Append(context.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "USER":
                    text.Append(context.User);
                    break;
                case "SCHEMA":
                    text.Append(context.Schema ?? "public");
                    break;
                default:
                    Flush();
                    parts.Add(new TemplatePart(TemplatePartKind.Field, name));
                    break;
            }
        }

        Flush();
        return parts;
    }

    /// <summary>The text a template produces with every field left at its name (for previews and plain inserts).</summary>
    public static string Preview(IReadOnlyList<TemplatePart> parts, string selection = "") =>
        string.Concat(parts.Select(p => p.Kind switch
        {
            TemplatePartKind.Field => p.Text,
            TemplatePartKind.Selection => selection,
            TemplatePartKind.End => string.Empty,
            _ => p.Text,
        }));

    /// <summary>The template whose name ends the text before <paramref name="caret"/> (a word on its own), or null.</summary>
    public static (SqlTemplate Template, int Start)? AtCaret(string text, int caret, IReadOnlyList<SqlTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(templates);
        if (SqlEditing.WordAt(text, caret) is not { } word || word.Start + word.Length != caret)
        {
            return null;
        }

        var name = text.Substring(word.Start, word.Length);
        return templates.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found ? (found, word.Start) : null;
    }

    public static string Export(IEnumerable<SqlTemplate> templates) => JsonSerializer.Serialize(templates, Json);

    /// <summary>Templates from JSON written by <see cref="Export"/>; blank or nameless entries are skipped.</summary>
    public static IReadOnlyList<SqlTemplate> Import(string json)
    {
        var read = JsonSerializer.Deserialize<List<SqlTemplate>>(json, Json) ?? [];
        return [.. read.Where(t => !string.IsNullOrWhiteSpace(t.Name) && t.Body is not null)];
    }
}
