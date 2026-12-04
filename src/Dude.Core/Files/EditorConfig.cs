using System.Text;
using System.Text.RegularExpressions;

namespace Dude.Core.Files;

/// <summary>The formatting rules for one file, as .editorconfig files give them (null: not set).</summary>
public sealed record EditorConfigRules
{
    public static EditorConfigRules None { get; } = new();

    /// <summary>"space" or "tab".</summary>
    public string? IndentStyle { get; init; }

    public int? IndentSize { get; init; }

    /// <summary>"lf", "crlf" or "cr".</summary>
    public string? EndOfLine { get; init; }

    /// <summary>"utf-8", "utf-8-bom", "latin1", "utf-16be" or "utf-16le".</summary>
    public string? Charset { get; init; }

    public bool? TrimTrailingWhitespace { get; init; }

    public bool? InsertFinalNewline { get; init; }

    /// <summary>What saving does to the text: trailing spaces, line ends and the final new line, as the rules say.</summary>
    public string Apply(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var newline = EndOfLine switch
        {
            "crlf" => "\r\n",
            "cr" => "\r",
            "lf" => "\n",
            _ => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n", // the file's own
        };
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (TrimTrailingWhitespace == true)
        {
            lines = [.. lines.Select(l => l.TrimEnd(' ', '\t'))];
        }

        var joined = string.Join(newline, lines);
        return InsertFinalNewline == true && joined.Length > 0 && !joined.EndsWith(newline, StringComparison.Ordinal) ? joined + newline : joined;
    }

    /// <summary>The indent one Tab key press inserts.</summary>
    public string Indent => IndentStyle == "tab" ? "\t" : new string(' ', IndentSize ?? 4);

    /// <summary>A short description for the status bar ("2 spaces · LF").</summary>
    public string Summary => string.Join(" · ", new[]
    {
        IndentStyle is null && IndentSize is null ? null : IndentStyle == "tab" ? "tab" : $"{IndentSize ?? 4} spaces",
        EndOfLine?.ToUpperInvariant(),
        Charset,
    }.OfType<string>());
}

/// <summary>
/// Reads .editorconfig files (https://editorconfig.org) from a file's folder up to the root, or to a file that says
/// root = true; nearer files and later sections win.
/// </summary>
public static class EditorConfig
{
    public const string FileName = ".editorconfig";

    public static EditorConfigRules Resolve(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        var full = Path.GetFullPath(file);
        var chain = new List<(string Folder, string Text)>();
        for (var folder = Path.GetDirectoryName(full); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var config = Path.Combine(folder, FileName);
            if (File.Exists(config))
            {
                var text = File.ReadAllText(config);
                chain.Add((folder, text));
                if (Regex.IsMatch(text, @"^\s*root\s*=\s*true\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
                {
                    break;
                }
            }
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (folder, text) in Enumerable.Reverse(chain))
        {
            var relative = Path.GetRelativePath(folder, full).Replace('\\', '/');
            var applies = false;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] is '#' or ';')
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    applies = Matches(line[1..^1], relative);
                    continue;
                }

                var equals = line.IndexOf('=', StringComparison.Ordinal);
                if (applies && equals > 0)
                {
                    values[line[..equals].Trim().ToLowerInvariant()] = line[(equals + 1)..].Trim().ToLowerInvariant();
                }
            }
        }

        static bool? Flag(Dictionary<string, string> v, string key) => v.TryGetValue(key, out var s) ? s == "true" : null;
        var size = values.TryGetValue("indent_size", out var indent) && int.TryParse(indent, out var n) ? n
            : values.TryGetValue("tab_width", out var width) && int.TryParse(width, out var w) ? w : (int?)null;
        return new EditorConfigRules
        {
            IndentStyle = values.GetValueOrDefault("indent_style"),
            IndentSize = size,
            EndOfLine = values.GetValueOrDefault("end_of_line"),
            Charset = values.GetValueOrDefault("charset"),
            TrimTrailingWhitespace = Flag(values, "trim_trailing_whitespace"),
            InsertFinalNewline = Flag(values, "insert_final_newline"),
        };
    }

    /// <summary>Whether a section's glob matches a path relative to its .editorconfig file.</summary>
    internal static bool Matches(string glob, string relative)
    {
        var anchored = glob.Contains('/', StringComparison.Ordinal);
        var pattern = new StringBuilder("^");
        if (!anchored)
        {
            pattern.Append("(.*/)?");
        }

        var braces = 0;
        for (var i = glob.StartsWith('/') ? 1 : 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '*' when i + 1 < glob.Length && glob[i + 1] == '*':
                    pattern.Append(".*");
                    i++;
                    break;
                case '*':
                    pattern.Append("[^/]*");
                    break;
                case '?':
                    pattern.Append("[^/]");
                    break;
                case '{':
                    braces++;
                    pattern.Append("(?:");
                    break;
                case '}' when braces > 0:
                    braces--;
                    pattern.Append(')');
                    break;
                case ',' when braces > 0:
                    pattern.Append('|');
                    break;
                case '[' or ']':
                    pattern.Append(c);
                    break;
                default:
                    pattern.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        try
        {
            return Regex.IsMatch(relative, pattern.Append('$').ToString(), RegexOptions.None, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return false; // a section header that is not a valid glob matches nothing
        }
    }
}
