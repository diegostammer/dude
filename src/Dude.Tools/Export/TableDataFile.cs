using System.Globalization;
using System.Text;
using System.Text.Json;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;

namespace Dude.Tools.Export;

/// <summary>
/// DUDE's own table data file (.dudedata, see docs/table-data-format.md): a header line naming the columns and their
/// types, then one JSON array per row. Values keep their kind: NULL, booleans, numbers, text, and binary as base64, so a
/// table exported and imported again holds the same data.
/// </summary>
public static class TableDataFile
{
    public const string Extension = ".dudedata";

    /// <summary>The "format" the header line carries.</summary>
    public const string Format = "dude-table-data";

    private static readonly JsonWriterOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static async Task<long> WriteAsync(StreamWriter writer, IReadOnlyList<ColumnInfo> columns, IReadOnlyList<int> selected, IAsyncEnumerable<object?[]> rows)
    {
        await writer.WriteLineAsync(Line(json =>
        {
            json.WriteStartObject();
            json.WriteString("format", Format);
            json.WriteNumber("version", 1);
            json.WriteStartArray("columns");
            foreach (var i in selected)
            {
                json.WriteStartObject();
                json.WriteString("name", columns[i].Name);
                json.WriteString("type", columns[i].TypeName);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        })).ConfigureAwait(false);
        long count = 0;
        await foreach (var row in rows.ConfigureAwait(false))
        {
            await writer.WriteLineAsync(Line(json =>
            {
                json.WriteStartArray();
                foreach (var i in selected)
                {
                    Value(json, row[i]);
                }

                json.WriteEndArray();
            })).ConfigureAwait(false);
            count++;
        }

        return count;
    }

    private static string Line(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            write(json);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Value(Utf8JsonWriter json, object? value)
    {
        switch (value)
        {
            case null or DBNull:
                json.WriteNullValue();
                break;
            case bool b:
                json.WriteBooleanValue(b);
                break;
            case decimal m:
                json.WriteNumberValue(m);
                break;
            case double d when double.IsFinite(d):
                json.WriteNumberValue(d);
                break;
            case float f when float.IsFinite(f):
                json.WriteNumberValue(f);
                break;
            case sbyte or byte or short or ushort or int or uint or long:
                json.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong u:
                json.WriteNumberValue(u);
                break;
            case byte[] bytes:
                json.WriteStartObject();
                json.WriteBase64String("base64", bytes);
                json.WriteEndObject();
                break;
            case DateTime t:
                json.WriteStringValue(t.ToString(t.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset o:
                json.WriteStringValue(o.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                break;
            case IFormattable formattable:
                json.WriteStringValue(formattable.ToString(null, CultureInfo.InvariantCulture));
                break;
            default:
                json.WriteStringValue(value.ToString());
                break;
        }
    }

    /// <summary>Reads a table data file: its columns, and its rows with NULLs, booleans, numbers, text and bytes.</summary>
    public static TabularData Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0)
        {
            throw new FormatException("The file is empty.");
        }

        using var header = JsonDocument.Parse(lines[0]);
        var root = header.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.GetString() != Format)
        {
            throw new FormatException("The file is not DUDE table data.");
        }

        if (root.TryGetProperty("version", out var version) && version.GetInt32() > 1)
        {
            throw new FormatException("The file was written by a newer DUDE.");
        }

        var columns = root.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()!).ToList();
        var rows = new List<object?[]>();
        foreach (var line in lines.Skip(1))
        {
            using var document = JsonDocument.Parse(line);
            var values = document.RootElement.EnumerateArray().Select(Read).ToArray();
            if (values.Length != columns.Count)
            {
                throw new FormatException($"Row {rows.Count + 1} has {values.Length} values for {columns.Count} columns.");
            }

            rows.Add(values);
        }

        return new TabularData(columns, rows);
    }

    private static object? Read(JsonElement value)
    {
        var kind = value.ValueKind;
        if (kind == JsonValueKind.Null)
        {
            return null;
        }

        if (kind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        if (kind == JsonValueKind.Number)
        {
            return value.TryGetInt64(out var whole) ? whole : value.TryGetDecimal(out var exact) ? exact : value.GetDouble();
        }

        if (kind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return kind == JsonValueKind.Object && value.TryGetProperty("base64", out var bytes) ? bytes.GetBytesFromBase64() : value.GetRawText();
    }
}
