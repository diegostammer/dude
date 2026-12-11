using System.Text.Json.Serialization;

namespace Dude.Core.Settings;

/// <summary>The editor a file opens in.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FileEditorKind>))]
public enum FileEditorKind
{
    /// <summary>Plain text: no SQL formatting, no preview.</summary>
    Text,

    /// <summary>A SQL script: formatted, run on a data source.</summary>
    Sql,

    /// <summary>Markdown with its preview.</summary>
    Markdown,

    /// <summary>Delimited text shown as a table.</summary>
    Table,

    /// <summary>XML in the XML editor: coloured and checked against schemas.</summary>
    Xml,
}

/// <summary>
/// File extensions the user maps to an editor (Settings › Files): ".prc = sql" opens .prc files as SQL scripts. A mapped
/// extension wins over DUDE's own choice by extension.
/// </summary>
public static class FileAssociations
{
    /// <summary>An extension as stored: lower case, without the leading dot.</summary>
    public static string Key(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        return extension.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant();
    }

    /// <summary>The editor the user chose for the file's extension, or null.</summary>
    public static FileEditorKind? For(IReadOnlyDictionary<string, FileEditorKind> map, string path)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(path);
        var extension = Key(Path.GetExtension(path));
        return extension.Length > 0 && map.TryGetValue(extension, out var kind) ? kind : null;
    }

    /// <summary>"ext = kind" lines (".prc = sql"); lines without an extension or with an unknown kind are left out.</summary>
    public static Dictionary<string, FileEditorKind> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var map = new Dictionary<string, FileEditorKind>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && Key(parts[0]) is { Length: > 0 } key && Enum.TryParse<FileEditorKind>(parts[1], ignoreCase: true, out var kind) && Enum.IsDefined(kind))
            {
                map[key] = kind;
            }
        }

        return map;
    }

    /// <summary>The map as "ext = kind" lines, sorted by extension.</summary>
    public static string Format(IReadOnlyDictionary<string, FileEditorKind> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return string.Join(Environment.NewLine, map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $".{p.Key} = {p.Value.ToString().ToLowerInvariant()}"));
    }
}
