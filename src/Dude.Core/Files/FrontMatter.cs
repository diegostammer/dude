namespace Dude.Core.Files;

/// <summary>
/// A header of "key: value" lines at the top of a SQL file, in a block comment (<c>/*--- … ---*/</c>) or in line
/// comments between <c>-- ---</c> markers. It names the file (title, description, icon), attaches it (data source,
/// database, schema) and can ask for it to run when opened.
/// </summary>
public sealed record FrontMatter
{
    public static FrontMatter Empty { get; } = new();

    /// <summary>Every key in the header (lower case) with its value.</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();

    public string? Title => Get("title");

    public string? Description => Get("description");

    public string? Icon => Get("icon");

    /// <summary>The data source to attach the file to (by name).</summary>
    public string? DataSource => Get("datasource");

    public string? Database => Get("database");

    public string? Schema => Get("schema");

    /// <summary>Where the file runs, as a bookmark list shows it: "data source · database · schema" (the parts given); null without any.</summary>
    public string? Location => string.Join(" · ", new[] { DataSource, Database, Schema }.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } location ? location : null;

    /// <summary>Run the file when it opens (on the attached data source).</summary>
    public bool Run => Get("run") is { } run && (run.Equals("true", StringComparison.OrdinalIgnoreCase) || run == "yes");

    public bool IsEmpty => Values.Count == 0;

    private string? Get(string key) => Values.TryGetValue(key, out var value) ? value : null;

    /// <summary>Reads the header at the top of <paramref name="text"/>; <see cref="Empty"/> when there is none.</summary>
    public static FrontMatter Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var first = lines.Select((l, i) => (Line: l.Trim(), Index: i)).FirstOrDefault(l => l.Line.Length > 0);
        List<string> body;
        if (first.Line is "/*---" or "/* ---")
        {
            body = [.. lines.Skip(first.Index + 1).TakeWhile(l => l.Trim() is not ("---*/" or "--- */"))];
        }
        else if (first.Line is "-- ---" or "-----")
        {
            body = [.. lines.Skip(first.Index + 1).TakeWhile(l => l.Trim() is not ("-- ---" or "-----")).Select(l => l.TrimStart().StartsWith("--", StringComparison.Ordinal) ? l.TrimStart()[2..] : l)];
        }
        else
        {
            return Empty;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in body)
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                values[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim().Trim('"', '\'');
            }
        }

        return new FrontMatter { Values = values };
    }

    /// <summary>A block-comment header for these values, followed by a new line.</summary>
    public static string Write(IEnumerable<KeyValuePair<string, string?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var lines = values.Where(v => !string.IsNullOrWhiteSpace(v.Value)).Select(v => $"{v.Key}: {v.Value}");
        return "/*---" + Environment.NewLine + string.Concat(lines.Select(l => l + Environment.NewLine)) + "---*/" + Environment.NewLine;
    }
}
