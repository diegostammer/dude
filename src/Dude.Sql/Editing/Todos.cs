using System.Text.RegularExpressions;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>A TODO-style comment: its line (1-based), offset and text from the pattern on.</summary>
public sealed record TodoItem(int Line, int Offset, string Text);

/// <summary>Finds TODO, FIXME (or the user's own words) in comments, block comments spanning several lines included.</summary>
public static class Todos
{
    public static IReadOnlyList<TodoItem> Find(string sql, SqlDialect dialect, IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(patterns);
        var words = patterns.Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        if (words.Count == 0)
        {
            return [];
        }

        var pattern = new Regex(@"\b(" + string.Join('|', words.Select(Regex.Escape)) + @")\b.*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var found = new List<TodoItem>();
        foreach (var comment in SqlLexer.Tokenize(sql, dialect).Where(t => t.Kind is TokenKind.LineComment or TokenKind.BlockComment))
        {
            var lineStart = 0;
            foreach (var line in comment.Text.Split('\n'))
            {
                var match = pattern.Match(line);
                if (match.Success)
                {
                    var offset = comment.Start + lineStart + match.Index;
                    var text = match.Value.TrimEnd().TrimEnd('/').TrimEnd('*').TrimEnd();
                    found.Add(new TodoItem(sql.AsSpan(0, offset).Count('\n') + 1, offset, text));
                }

                lineStart += line.Length + 1;
            }
        }

        return found;
    }
}
