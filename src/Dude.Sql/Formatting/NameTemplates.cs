using System.Text;

namespace Dude.Sql.Formatting;

/// <summary>
/// Names for generated keys and indexes from templates: {table}, {columns} (joined with "_"), {referenced} (the
/// referenced table) and {schema} are replaced; the result keeps letters, digits and "_" and at most 63 characters.
/// </summary>
public static class NameTemplates
{
    public static string Expand(string template, string table, IEnumerable<string> columns, string? referenced = null, string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(columns);
        var text = template
            .Replace("{table}", table, StringComparison.OrdinalIgnoreCase)
            .Replace("{columns}", string.Join('_', columns), StringComparison.OrdinalIgnoreCase)
            .Replace("{referenced}", referenced ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{schema}", schema ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var name = new StringBuilder();
        foreach (var c in text)
        {
            name.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }

        var cleaned = name.ToString().Trim('_');
        return cleaned.Length > 63 ? cleaned[..63] : cleaned;
    }
}
