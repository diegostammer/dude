using System.Text;
using System.Text.Json;

namespace Dude.Core.History;

/// <summary>One kept version of a console's (or file's) text.</summary>
public sealed record TextVersion(DateTimeOffset At, string Text)
{
    /// <summary>A name the user gave the version; null for automatic ones.</summary>
    public string? Label { get; init; }
}

/// <summary>
/// Local history: versions of each console's text, kept on disk per console so earlier versions can be compared and
/// restored, also after the console was closed. Identical consecutive versions are not kept twice; the oldest
/// unlabelled ones go first when there are more than allowed.
/// </summary>
public sealed class LocalHistory(string folder, Func<int> keep)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private string FileOf(string key) => Path.Combine(folder, Convert.ToHexString(Encoding.UTF8.GetBytes(key)) + ".json");

    public IReadOnlyList<TextVersion> Versions(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        try
        {
            return JsonSerializer.Deserialize<List<TextVersion>>(File.ReadAllText(FileOf(key)), Json) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Keeps a version (unless it equals the newest one); returns the versions, newest first.</summary>
    public IReadOnlyList<TextVersion> Save(string key, string text, DateTimeOffset at, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var versions = Versions(key).ToList();
        if (versions.Count > 0 && versions[0].Text == text && label is null)
        {
            return versions;
        }

        versions.Insert(0, new TextVersion(at, text) { Label = label });
        while (versions.Count > Math.Max(1, keep()) && versions.FindLastIndex(v => v.Label is null) is var oldest and > 0)
        {
            versions.RemoveAt(oldest);
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(FileOf(key), JsonSerializer.Serialize(versions, Json));
        return versions;
    }

    /// <summary>
    /// The 0-based lines of <paramref name="after"/> that are new or changed since <paramref name="before"/>; where lines
    /// were only removed, the line that follows the gap. Empty when either text has more than <paramref name="maxLines"/> lines.
    /// </summary>
    public static IReadOnlySet<int> ChangedLines(string before, string after, int maxLines = 5000)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var changed = new HashSet<int>();
        if (before.Count(c => c == '\n') >= maxLines || after.Count(c => c == '\n') >= maxLines)
        {
            return changed;
        }

        var line = 0;
        var afterCount = after.Split('\n').Length;
        var removed = false; // a run of removed lines with nothing added: the line after the gap is marked
        var added = false;
        foreach (var entry in Compare(before, after).Split('\n').Append("  "))
        {
            if (entry[0] == '+')
            {
                changed.Add(line++);
                added = true;
            }
            else if (entry[0] == '-')
            {
                removed = true;
            }
            else
            {
                if (removed && !added)
                {
                    changed.Add(Math.Min(line, afterCount - 1));
                }

                (removed, added) = (false, false);
                line++;
            }
        }

        return changed;
    }

    /// <summary>A line-by-line comparison: unchanged lines start with two spaces, removed ones with "- ", added ones with "+ ".</summary>
    public static string Compare(string before, string after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var a = before.Split('\n');
        var b = after.Split('\n');
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var lines = new List<string>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                lines.Add("  " + a[x++]);
                y++;
            }
            else if (y < b.Length && (x == a.Length || lcs[x, y + 1] >= lcs[x + 1, y]))
            {
                lines.Add("+ " + b[y++]);
            }
            else
            {
                lines.Add("- " + a[x++]);
            }
        }

        return string.Join('\n', lines);
    }
}
