using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Dude.Tools.Values;

/// <summary>What a cell holds, so the value panel can pick a fitting viewer.</summary>
public enum ValueKind
{
    Null,
    Text,
    Json,
    Xml,
    Binary,
    Image,
    Number,
    Boolean,
    Temporal,
    Array,
    Url,
}

/// <summary>Image formats recognised by their leading bytes.</summary>
public enum ImageFormat
{
    Png,
    Jpeg,
    Gif,
    Bmp,
    Webp,
    Ico,
    Tiff,
}

/// <summary>Result of checking text as JSON or XML: the formatted document, or where it is broken.</summary>
public sealed record DocumentCheck(bool IsValid, string? Formatted, string? Error, int? Line, int? Column);

/// <summary>Text encodings offered for viewing binary values.</summary>
public enum BinaryEncoding
{
    Utf8,
    Latin1,
    Ascii,
    Utf16LittleEndian,
    Utf16BigEndian,
}

/// <summary>Inspects and formats cell values for the value panel: kind detection, JSON/XML formatting, hex dumps, images.</summary>
public static class CellValues
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The kind of a value, from its .NET type, its server type name (json, xml, bytea…) and, for text, its content:
    /// text that parses as a JSON object or array is JSON (columns often keep JSON in text), "&lt;" … "&gt;" that parses
    /// is XML, and an absolute http(s) URL is a URL.
    /// </summary>
    /// <param name="jsonInText">Whether text that parses as JSON counts as JSON (off: only json columns are).</param>
    public static ValueKind Detect(object? value, string? typeName = null, bool jsonInText = true)
    {
        var type = (typeName ?? string.Empty).ToLowerInvariant();
        return value switch
        {
            null or DBNull => ValueKind.Null,
            byte[] bytes => DetectImage(bytes) is null ? ValueKind.Binary : ValueKind.Image,
            bool => ValueKind.Boolean,
            string when type is "json" or "jsonb" => ValueKind.Json,
            string when type == "xml" => ValueKind.Xml,
            string text => DetectText(text, jsonInText),
            DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan => ValueKind.Temporal,
            byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or System.Numerics.BigInteger => ValueKind.Number,
            IEnumerable => ValueKind.Array,
            _ => ValueKind.Text,
        };
    }

    private static ValueKind DetectText(string text, bool json)
    {
        var trimmed = text.AsSpan().Trim();
        if (json && trimmed.Length >= 2 && ((trimmed[0] == '{' && trimmed[^1] == '}') || (trimmed[0] == '[' && trimmed[^1] == ']')) && CheckJson(text).IsValid)
        {
            return ValueKind.Json;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '<' && trimmed[^1] == '>' && CheckXml(text).IsValid)
        {
            return ValueKind.Xml;
        }

        return IsUrl(text) ? ValueKind.Url : ValueKind.Text;
    }

    /// <summary>True for an absolute http, https, ftp or mailto URL without spaces (cells offer to open it).</summary>
    public static bool IsUrl(string? text) =>
        text is { Length: > 0 } && !text.Any(char.IsWhiteSpace) && Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" or "ftp" or "mailto";

    /// <summary>Parses JSON; when valid, returns it indented (or compact when <paramref name="indent"/> is false).</summary>
    public static DocumentCheck CheckJson(string text, bool indent = true)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false });
            var formatted = node is null ? "null" : node.ToJsonString(indent ? Indented : new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            return new DocumentCheck(true, formatted, null, null, null);
        }
        catch (JsonException e)
        {
            return new DocumentCheck(false, null, e.Message, (int)e.LineNumber.GetValueOrDefault() + 1, (int)e.BytePositionInLine.GetValueOrDefault() + 1);
        }
    }

    /// <summary>Parses XML; when valid, returns it indented.</summary>
    public static DocumentCheck CheckXml(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var document = XDocument.Parse(text, LoadOptions.None);
            return new DocumentCheck(true, document.ToString(SaveOptions.None), null, null, null);
        }
        catch (XmlException e)
        {
            return new DocumentCheck(false, null, e.Message, e.LineNumber, e.LinePosition);
        }
    }

    /// <summary>The image format of <paramref name="bytes"/> from its signature, or null.</summary>
    public static ImageFormat? DetectImage(ReadOnlySpan<byte> bytes)
    {
        foreach (var (signature, minimum, format) in Signatures)
        {
            if (bytes.Length >= minimum && bytes.StartsWith(signature))
            {
                return format;
            }
        }

        return bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8) ? ImageFormat.Webp : null;
    }

    /// <summary>Leading bytes of image formats, with the shortest length a file of that format can have.</summary>
    private static readonly (byte[] Signature, int Minimum, ImageFormat Format)[] Signatures =
    [
        ([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], 8, ImageFormat.Png),
        ([0xFF, 0xD8, 0xFF], 3, ImageFormat.Jpeg),
        ("GIF87a"u8.ToArray(), 6, ImageFormat.Gif),
        ("GIF89a"u8.ToArray(), 6, ImageFormat.Gif),
        ([0x42, 0x4D], 14, ImageFormat.Bmp),
        ([0x00, 0x00, 0x01, 0x00], 6, ImageFormat.Ico),
        ([0x49, 0x49, 0x2A, 0x00], 4, ImageFormat.Tiff),
        ([0x4D, 0x4D, 0x00, 0x2A], 4, ImageFormat.Tiff),
    ];

    /// <summary>
    /// A classic hex dump: offset, <paramref name="width"/> bytes in hex, and their printable ASCII. Stops after
    /// <paramref name="maxBytes"/> bytes with a line telling how many more there are.
    /// </summary>
    public static string HexDump(byte[] bytes, int width = 16, int maxBytes = 64 * 1024)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 0);
        var shown = Math.Min(bytes.Length, maxBytes);
        var text = new StringBuilder();
        for (var offset = 0; offset < shown; offset += width)
        {
            var count = Math.Min(width, shown - offset);
            text.Append(offset.ToString("X8", CultureInfo.InvariantCulture)).Append("  ");
            for (var i = 0; i < width; i++)
            {
                text.Append(i < count ? bytes[offset + i].ToString("X2", CultureInfo.InvariantCulture) + " " : "   ");
            }

            text.Append(" |");
            for (var i = 0; i < count; i++)
            {
                var b = bytes[offset + i];
                text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            }

            text.Append("|\n");
        }

        if (bytes.Length > shown)
        {
            text.Append("… ").Append((bytes.Length - shown).ToString("N0", CultureInfo.InvariantCulture)).Append(" more bytes\n");
        }

        return text.ToString();
    }

    /// <summary>Reads hex typed by the user: optional "0x" or "\x" prefix, spaces, dashes and line breaks ignored.</summary>
    public static byte[]? ParseHex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("\\x", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        var digits = new string([.. trimmed.Where(c => !char.IsWhiteSpace(c) && c != '-' && c != ':')]);
        if (digits.Length % 2 != 0 || !digits.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        return Convert.FromHexString(digits);
    }

    /// <summary>Binary shown as text in the chosen encoding; invalid sequences become U+FFFD.</summary>
    public static string Decode(byte[] bytes, BinaryEncoding encoding)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return EncodingOf(encoding).GetString(bytes);
    }

    /// <summary>Text turned into bytes in the chosen encoding (for editing binary as text).</summary>
    public static byte[] Encode(string text, BinaryEncoding encoding)
    {
        ArgumentNullException.ThrowIfNull(text);
        return EncodingOf(encoding).GetBytes(text);
    }

    private static Encoding EncodingOf(BinaryEncoding encoding) => encoding switch
    {
        BinaryEncoding.Latin1 => Encoding.Latin1,
        BinaryEncoding.Ascii => Encoding.ASCII,
        BinaryEncoding.Utf16LittleEndian => Encoding.Unicode,
        BinaryEncoding.Utf16BigEndian => Encoding.BigEndianUnicode,
        _ => Encoding.UTF8,
    };

    /// <summary>
    /// A number read as a UNIX timestamp: seconds, or milliseconds when it is too large to be seconds (beyond year
    /// 5138), or null when out of range.
    /// </summary>
    public static DateTimeOffset? FromUnixTime(long value)
    {
        const long maxSeconds = 100_000_000_000; // 5138-11-16
        try
        {
            return value is > -maxSeconds and < maxSeconds ? DateTimeOffset.FromUnixTimeSeconds(value) : DateTimeOffset.FromUnixTimeMilliseconds(value);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>A short, human size such as "1.5 KB".</summary>
    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (Math.Abs(size) >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? bytes.ToString(CultureInfo.InvariantCulture) + " B" : size.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    /// <summary>The full text of a value for the value panel (arrays as {a,b}, binary as hex, dates in ISO form).</summary>
    public static string FullText(object? value) => value switch
    {
        null or DBNull => string.Empty,
        string s => s,
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        bool b => b ? "true" : "false",
        DateTime d => d.ToString(d.TimeOfDay == TimeSpan.Zero && d.Kind == DateTimeKind.Unspecified ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable items => "{" + string.Join(",", items.Cast<object?>().Select(i => i is null ? "NULL" : Quote(FullText(i)))) + "}",
        _ => value.ToString() ?? string.Empty,
    };

    private static string Quote(string item) =>
        item.Length == 0 || item.Any(c => c is ',' or '{' or '}' or '"' or '\\' || char.IsWhiteSpace(c)) || item.Equals("NULL", StringComparison.OrdinalIgnoreCase)
            ? "\"" + item.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : item;

    /// <summary>The items of an array value (for the array editor); null when the value is not an array.</summary>
    public static IReadOnlyList<object?>? Items(object? value) =>
        value is IEnumerable items and not string and not byte[]? [.. items.Cast<object?>()] : null;

    /// <summary>
    /// Reads one-dimensional array text such as {a,"b c",NULL} (as typed or staged); null when the text is not one.
    /// Quoted items keep their spaces and commas; backslash escapes the next character.
    /// </summary>
    public static IReadOnlyList<string?>? ParseArray(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var body = text.Trim();
        if (body.Length < 2 || body[0] != '{' || body[^1] != '}')
        {
            return null;
        }

        var items = new List<string?>();
        if (body.Length == 2)
        {
            return items;
        }

        var item = new StringBuilder();
        var quoted = false;
        var wasQuoted = false;
        for (var i = 1; i < body.Length - 1; i++)
        {
            var c = body[i];
            if (c == '\\' && i + 1 < body.Length - 1)
            {
                item.Append(body[++i]);
            }
            else if (c == '"')
            {
                if (!quoted && string.IsNullOrWhiteSpace(item.ToString()))
                {
                    item.Clear(); // spaces before an opening quote are not part of the item
                }

                quoted = !quoted;
                wasQuoted = true;
            }
            else if (!quoted && wasQuoted && char.IsWhiteSpace(c))
            {
                // spaces after a closing quote are not part of the item either
            }
            else if (c == ',' && !quoted)
            {
                items.Add(Item(item, wasQuoted));
                item.Clear();
                wasQuoted = false;
            }
            else
            {
                item.Append(c);
            }
        }

        items.Add(Item(item, wasQuoted));
        return items;
    }

    private static string? Item(StringBuilder item, bool quoted)
    {
        var text = quoted ? item.ToString() : item.ToString().Trim();
        return !quoted && text.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    /// <summary>Builds array text (PostgreSQL literal form) from item texts; a null item is NULL.</summary>
    public static string ArrayText(IEnumerable<string?> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return "{" + string.Join(",", items.Select(i => i is null ? "NULL" : Quote(i))) + "}";
    }
}
