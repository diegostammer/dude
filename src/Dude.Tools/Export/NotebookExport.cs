using System.Text.Json;
using System.Text.Json.Nodes;
using Dude.Sql.Scripts;

namespace Dude.Tools.Export;

/// <summary>
/// A script as a notebook in the Jupyter format (nbformat 4): each statement is a code cell, the comments just above a
/// statement are a Markdown cell before it, and DUDE's client commands (<c>@set</c>, <c>@include</c>…) are raw cells, as
/// a notebook's SQL kernel would not run them.
/// </summary>
public static class NotebookExport
{
    public static string FromStatements(IEnumerable<ScriptStatement> statements, string language = "sql")
    {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(language);
        var cells = new JsonArray();
        foreach (var statement in statements)
        {
            if (statement.LeadingComment is { Length: > 0 } comment && !statement.Text.Contains(comment, StringComparison.Ordinal))
            {
                cells.Add(Cell("markdown", comment));
            }

            cells.Add(statement.IsClientCommand ? Cell("raw", statement.Text) : Code(statement.Text));
        }

        var notebook = new JsonObject
        {
            ["metadata"] = new JsonObject
            {
                ["kernelspec"] = new JsonObject { ["name"] = language.ToLowerInvariant(), ["display_name"] = language.ToUpperInvariant(), ["language"] = language.ToLowerInvariant() },
                ["language_info"] = new JsonObject { ["name"] = language.ToLowerInvariant() },
            },
            ["nbformat"] = 4,
            ["nbformat_minor"] = 2,
            ["cells"] = cells,
        };
        return notebook.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The source of a cell as the format keeps it: its lines, each but the last with its line break.</summary>
    internal static JsonArray Source(string text)
    {
        var lines = text.Trim().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return [.. lines.Select((line, i) => (JsonNode)(i < lines.Length - 1 ? line + "\n" : line))];
    }

    private static JsonObject Cell(string kind, string text) => new()
    {
        ["cell_type"] = kind,
        ["metadata"] = new JsonObject(),
        ["source"] = Source(text),
    };

    private static JsonObject Code(string text)
    {
        var cell = Cell("code", text);
        cell["execution_count"] = null;
        cell["outputs"] = new JsonArray();
        return cell;
    }
}
