using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Dude.Tools.Values;

/// <summary>A node of a nested value shown as a tree: its key (property, index), its value (leaves) and its children.</summary>
public sealed record TreeNode(string Key, string? Value, IReadOnlyList<TreeNode> Children)
{
    /// <summary>"key: value" for leaves, "key {n}" or "key [n]" for objects and arrays.</summary>
    public string Label { get; init; } = Value is null ? Key : $"{Key}: {Value}";
}

/// <summary>Reads JSON and PHP-serialized values into trees of keys and values.</summary>
public static class ValueTree
{
    /// <summary>The tree of a JSON text, or null when it is not JSON.</summary>
    public static TreeNode? FromJson(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            using var document = JsonDocument.Parse(text);
            return Node("$", document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static TreeNode Node(string key, JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => Branch(key, '{', [.. element.EnumerateObject().Select(p => Node(p.Name, p.Value))]),
        JsonValueKind.Array => Branch(key, '[', [.. element.EnumerateArray().Select((e, i) => Node(i.ToString(CultureInfo.InvariantCulture), e))]),
        JsonValueKind.String => new TreeNode(key, Quote(element.GetString()!), []),
        _ => new TreeNode(key, element.GetRawText(), []),
    };

    private static string Quote(string text) => "\"" + text.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static TreeNode Branch(string key, char kind, IReadOnlyList<TreeNode> children) =>
        new(key, null, children) { Label = kind == '{' ? $"{key} {{{children.Count}}}" : $"{key} [{children.Count}]" };

    /// <summary>The tree of a PHP-serialized value (serialize()), or null when the text is not one.</summary>
    public static TreeNode? FromPhp(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        var at = 0;
        try
        {
            var node = Php("$", bytes, ref at);
            return at == bytes.Length ? node : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static TreeNode Php(string key, byte[] bytes, ref int at)
    {
        var type = Next(bytes, ref at);
        if (type == 'N')
        {
            Expect(bytes, ref at, ';');
            return new TreeNode(key, "null", []);
        }

        Expect(bytes, ref at, ':');
        switch (type)
        {
            case 'i' or 'd':
                return new TreeNode(key, Until(bytes, ref at, ';'), []);
            case 'b':
                return new TreeNode(key, Until(bytes, ref at, ';') == "1" ? "true" : "false", []);
            case 's':
                var text = Quoted(bytes, ref at);
                Expect(bytes, ref at, ';');
                return new TreeNode(key, Quote(text), []);
            case 'a':
                return Branch(key, '[', Members(bytes, ref at));
            case 'O':
                var name = Quoted(bytes, ref at);
                Expect(bytes, ref at, ':');
                return Branch($"{key} ({name})", '{', Members(bytes, ref at));
            default:
                throw new FormatException();
        }
    }

    private static List<TreeNode> Members(byte[] bytes, ref int at)
    {
        var count = int.Parse(Until(bytes, ref at, ':'), CultureInfo.InvariantCulture);
        Expect(bytes, ref at, '{');
        var members = new List<TreeNode>();
        for (var i = 0; i < count; i++)
        {
            var key = Php(string.Empty, bytes, ref at);
            members.Add(Php(key.Value!.Trim('"'), bytes, ref at));
        }

        Expect(bytes, ref at, '}');
        return members;
    }

    /// <summary>A string written as length:"bytes".</summary>
    private static string Quoted(byte[] bytes, ref int at)
    {
        var length = int.Parse(Until(bytes, ref at, ':'), CultureInfo.InvariantCulture);
        Expect(bytes, ref at, '"');
        if (at + length > bytes.Length)
        {
            throw new FormatException();
        }

        var text = Encoding.UTF8.GetString(bytes, at, length);
        at += length;
        Expect(bytes, ref at, '"');
        return text;
    }

    private static char Next(byte[] bytes, ref int at) => at < bytes.Length ? (char)bytes[at++] : throw new FormatException();

    private static void Expect(byte[] bytes, ref int at, char expected)
    {
        if (Next(bytes, ref at) != expected)
        {
            throw new FormatException();
        }
    }

    private static string Until(byte[] bytes, ref int at, char end)
    {
        var start = at;
        while (Next(bytes, ref at) != end)
        {
        }

        return Encoding.ASCII.GetString(bytes, start, at - start - 1);
    }
}
