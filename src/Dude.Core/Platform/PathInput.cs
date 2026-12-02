using System.Text;

namespace Dude.Core.Platform;

/// <summary>
/// Turns what people type into path fields into real paths: <c>~</c> and <c>~/x</c> become the home
/// folder, and <c>$VAR</c>, <c>${VAR}</c> and <c>%VAR%</c> are replaced by environment variables
/// (unknown variables stay as typed). Quotes pasted around a path are removed.
/// </summary>
public static class PathInput
{
    public static string Expand(string input, IPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(platform);
        var text = input.Trim();
        if (text.Length >= 2 && text[0] == text[^1] && text[0] is '"' or '\'')
        {
            text = text[1..^1];
        }

        if (text == "~")
        {
            return platform.HomeDirectory;
        }

        if (text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
        {
            text = Path.Combine(platform.HomeDirectory, text[2..]);
        }

        return ExpandVariables(text, platform);
    }

    private static string ExpandVariables(string text, IPlatform platform)
    {
        var result = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var (name, length) = VariableAt(text, i);
            if (length > 0 && platform.GetEnvironmentVariable(name) is { } value)
            {
                result.Append(value);
                i += length;
            }
            else
            {
                result.Append(text[i]);
                i++;
            }
        }

        return result.ToString();
    }

    /// <summary>The variable name starting at <paramref name="i"/> and the length of its reference, or length 0.</summary>
    private static (string Name, int Length) VariableAt(string text, int i)
    {
        if (text[i] == '%')
        {
            var end = text.IndexOf('%', i + 1);
            return end > i + 1 ? (text[(i + 1)..end], end - i + 1) : (string.Empty, 0);
        }

        if (text[i] != '$' || i + 1 >= text.Length)
        {
            return (string.Empty, 0);
        }

        if (text[i + 1] == '{')
        {
            var end = text.IndexOf('}', i + 2);
            return end > i + 2 ? (text[(i + 2)..end], end - i + 1) : (string.Empty, 0);
        }

        var j = i + 1;
        while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_'))
        {
            j++;
        }

        return j > i + 1 ? (text[(i + 1)..j], j - i) : (string.Empty, 0);
    }
}
