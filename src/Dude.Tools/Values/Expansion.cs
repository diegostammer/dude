using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Dude.Tools.Values;

/// <summary>
/// Splits nested values into parts for extra grid columns: array items ("[1]"), JSON object members (".name") or
/// array items, and the fields of a composite (row) value written as "(a,b)" ("(1)").
/// </summary>
public static class Expansion
{
    /// <summary>The part keys found in the values, in first-seen order, at most <paramref name="limit"/>.</summary>
    public static IReadOnlyList<string> Keys(IEnumerable<object?> values, int limit = 30)
    {
        ArgumentNullException.ThrowIfNull(values);
        var keys = new List<string>();
        foreach (var value in values)
        {
            foreach (var key in KeysOf(value).Where(k => !keys.Contains(k)))
            {
                if (keys.Count == limit)
                {
                    return keys;
                }

                keys.Add(key);
            }
        }

        return keys;
    }

    /// <summary>The part of a value under a key, or null when the value has no such part.</summary>
    public static object? Part(object? value, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        switch (value is Sdk.Sessions.UnreadableValue unreadable ? unreadable.Text : value)
        {
            case Array array when value is not byte[]:
                return Index(key, '[', ']') is { } i && i < array.Length ? array.GetValue(i) : null;
            case string text when Json(text) is { } json:
                using (json)
                {
                    var root = json.RootElement;
                    JsonElement part;
                    if (root.ValueKind == JsonValueKind.Object && key.StartsWith('.'))
                    {
                        if (!root.TryGetProperty(key[1..], out part))
                        {
                            return null;
                        }
                    }
                    else if (root.ValueKind == JsonValueKind.Array && Index(key, '[', ']') is { } item && item < root.GetArrayLength())
                    {
                        part = root[item];
                    }
                    else
                    {
                        return null;
                    }

                    return part.ValueKind switch
                    {
                        JsonValueKind.String => part.GetString(),
                        JsonValueKind.Null => null,
                        _ => part.GetRawText(),
                    };
                }

            case string text when Fields(text) is { } fields:
                return Index(key, '(', ')') is { } f && f < fields.Count ? fields[f] : null;
            default:
                return null;
        }
    }

    private static IEnumerable<string> KeysOf(object? value)
    {
        switch (value is Sdk.Sessions.UnreadableValue unreadable ? unreadable.Text : value)
        {
            case Array array when value is not byte[]:
                return Enumerable.Range(1, array.Length).Select(i => $"[{i}]");
            case string text when Json(text) is { } json:
                using (json)
                {
                    return json.RootElement.ValueKind == JsonValueKind.Object // JSON text starting with { or [
                        ? [.. json.RootElement.EnumerateObject().Select(p => "." + p.Name)]
                        : [.. Enumerable.Range(1, json.RootElement.GetArrayLength()).Select(i => $"[{i}]")];
                }

            case string text when Fields(text) is { } fields:
                return Enumerable.Range(1, fields.Count).Select(i => $"({i})");
            default:
                return [];
        }
    }

    /// <summary>The zero-based index written as "[n]" or "(n)" (one-based), or null.</summary>
    private static int? Index(string key, char open, char close) =>
        key.Length > 2 && key[0] == open && key[^1] == close && int.TryParse(key[1..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n - 1 : null;

    private static JsonDocument? Json(string text)
    {
        var start = text.TrimStart();
        if (!start.StartsWith('{') && !start.StartsWith('['))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The fields of a composite value's text, "(1,"a b",)": quoted fields unquoted, empty ones NULL.</summary>
    internal static List<string?>? Fields(string text)
    {
        var body = text.Trim();
        if (body.Length < 2 || body[0] != '(' || body[^1] != ')')
        {
            return null;
        }

        var fields = new List<string?>();
        var field = new StringBuilder();
        var quoted = false;
        var wasQuoted = false;
        for (var i = 1; i < body.Length - 1; i++)
        {
            var c = body[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < body.Length - 1)
                {
                    field.Append(body[++i]);
                }
                else if (c == '"' && body[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = wasQuoted = true;
            }
            else if (c == ',')
            {
                fields.Add(field.Length == 0 && !wasQuoted ? null : field.ToString());
                field.Clear();
                wasQuoted = false;
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.Length == 0 && !wasQuoted ? null : field.ToString());
        return fields;
    }
}
