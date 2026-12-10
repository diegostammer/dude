using System.Text;
using System.Text.RegularExpressions;

namespace Dude.Tools.Backup;

/// <summary>
/// Removes the DEFINER clauses of a MySQL dump (views, routines, triggers, events), so the objects restore under the
/// account that runs the restore instead of failing when the original account does not exist there.
/// </summary>
public static partial class DefinerStripper
{
    [GeneratedRegex(@"DEFINER\s*=\s*(`(?:[^`]|``)*`|'(?:[^'\\]|\\.|'')*'|[^\s@*/]+)\s*@\s*(`(?:[^`]|``)*`|'(?:[^'\\]|\\.|'')*'|[^\s*/]+)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Definer();

    /// <summary>The line without its DEFINER clauses (and without comments they leave empty, like "/*!50017 */").</summary>
    public static string Strip(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var stripped = Definer().Replace(line, string.Empty);
        return stripped.Length == line.Length ? line : EmptyComment().Replace(stripped, string.Empty);
    }

    [GeneratedRegex(@"/\*!\d+\s*\*/\s?")]
    private static partial Regex EmptyComment();

    /// <summary>Rewrites the dump file in place; returns how many clauses were removed.</summary>
    public static async Task<int> StripFileAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var temporary = path + ".dude-tmp";
        var removed = 0;
        using (var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        await using (var writer = new StreamWriter(temporary, false, new UTF8Encoding(false)))
        {
            writer.NewLine = "\n";
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                var stripped = Strip(line);
                removed += Definer().Count(line);
                await writer.WriteLineAsync(stripped.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        File.Move(temporary, path, overwrite: true);
        return removed;
    }
}
