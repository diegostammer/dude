using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dude.Tools.Export;

/// <summary>Export choices saved for next time, as JSON (the format, delimiters, NULL text, encoding…).</summary>
public static partial class ExportSettings
{
    /// <summary>Replaces ${name} variables (e.g. ${table}, ${date}) in a file name; unknown variables stay as written.</summary>
    public static string ExpandVariables(string text, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(values);
        return VariableRegex().Replace(text, m => values.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var value) ? value : m.Value);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\$\{(\w+)\}")]
    private static partial System.Text.RegularExpressions.Regex VariableRegex();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Encodings offered for export files, by their web name.</summary>
    public static IReadOnlyList<string> Encodings { get; } = ["utf-8", "utf-16", "utf-16BE", "iso-8859-1", "us-ascii"];

    public static string ToJson(ExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return JsonSerializer.Serialize(
            new Saved(options.Format, options.Delimiter, options.Quoting, options.Header, options.NullText, options.LineEnding, options.ByteOrderMark, options.Encoding.WebName, options.DateTimeFormat, options.Binary, options.Pretty, options.RowsPerInsert, options.NumberFormat),
            Json);
    }

    /// <summary>Options from saved JSON; null when the text is not valid saved settings.</summary>
    public static ExportOptions? FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return JsonSerializer.Deserialize<Saved>(json, Json) is { } saved
                ? new ExportOptions
                {
                    Format = saved.Format,
                    Delimiter = saved.Delimiter ?? ",",
                    Quoting = saved.Quoting,
                    Header = saved.Header,
                    NullText = saved.NullText ?? string.Empty,
                    LineEnding = saved.LineEnding ?? "\n",
                    ByteOrderMark = saved.ByteOrderMark,
                    Encoding = EncodingNamed(saved.Encoding),
                    DateTimeFormat = saved.DateTimeFormat,
                    Binary = saved.Binary,
                    Pretty = saved.Pretty,
                    RowsPerInsert = Math.Max(1, saved.RowsPerInsert),
                    NumberFormat = saved.NumberFormat,
                }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The encoding with a web name (UTF-8 without BOM for unknown names; the BOM is a separate choice).</summary>
    public static Encoding EncodingNamed(string? name) => name?.ToUpperInvariant() switch
    {
        "UTF-16" => new UnicodeEncoding(false, false),
        "UTF-16BE" => new UnicodeEncoding(true, false),
        "ISO-8859-1" => Encoding.Latin1,
        "US-ASCII" => Encoding.ASCII,
        _ => new UTF8Encoding(false),
    };

    /// <summary>The usual file extension of a format.</summary>
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Tsv => ".tsv",
        ExportFormat.Dsv or ExportFormat.Text => ".txt",
        ExportFormat.Json => ".json",
        ExportFormat.JsonLines => ".jsonl",
        ExportFormat.Markdown => ".md",
        ExportFormat.Html => ".html",
        ExportFormat.Xml => ".xml",
        ExportFormat.SqlInsert => ".sql",
        ExportFormat.Xlsx => ".xlsx",
        ExportFormat.Dude => TableDataFile.Extension,
        _ => ".csv",
    };

    private sealed record Saved(
        ExportFormat Format,
        string? Delimiter,
        QuoteMode Quoting,
        bool Header,
        string? NullText,
        string? LineEnding,
        bool ByteOrderMark,
        string? Encoding,
        string? DateTimeFormat,
        BinaryFormat Binary,
        bool Pretty,
        int RowsPerInsert,
        string? NumberFormat = null);
}
