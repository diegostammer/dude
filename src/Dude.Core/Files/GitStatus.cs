using Dude.Core.Secrets;

namespace Dude.Core.Files;

/// <summary>The Git state of a file in a linked folder.</summary>
public enum GitState
{
    Modified,
    Added,
    Untracked,
    Deleted,
    Renamed,
    Conflicted,
}

/// <summary>Reads "git status" for a folder: which files are changed, new or untracked.</summary>
public static class GitStatus
{
    /// <summary>
    /// The state of every changed file under <paramref name="folder"/> (full paths), or an empty map when the folder
    /// is not in a Git repository or git is not installed.
    /// </summary>
    public static IReadOnlyDictionary<string, GitState> Read(string folder, IProcessRunner runner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(runner);
        var top = runner.Run("git", ["-C", folder, "rev-parse", "--show-toplevel"]);
        if (top is not (0, { } root) || root.Trim().Length == 0)
        {
            return new Dictionary<string, GitState>();
        }

        var status = runner.Run("git", ["-C", folder, "status", "--porcelain=v1", "--untracked-files=all"]);
        return status is (0, { } output) ? Parse(output, root.Trim()) : new Dictionary<string, GitState>();
    }

    /// <summary>Parses "git status --porcelain=v1" output; paths become full paths under <paramref name="root"/>.</summary>
    public static IReadOnlyDictionary<string, GitState> Parse(string porcelain, string root)
    {
        ArgumentNullException.ThrowIfNull(porcelain);
        var result = new Dictionary<string, GitState>(StringComparer.Ordinal);
        foreach (var line in porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.Length > 3))
        {
            var code = line[..2];
            var path = line[3..].TrimEnd('\r');
            var arrow = path.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0)
            {
                path = path[(arrow + 4)..];
            }

            path = path.Trim('"');
            result[Path.GetFullPath(Path.Combine(root, path))] = code switch
            {
                "??" => GitState.Untracked,
                _ when code.Contains('U', StringComparison.Ordinal) || code is "AA" or "DD" => GitState.Conflicted,
                _ when code.Contains('R', StringComparison.Ordinal) => GitState.Renamed,
                _ when code.Contains('D', StringComparison.Ordinal) => GitState.Deleted,
                _ when code[0] == 'A' => GitState.Added,
                _ => GitState.Modified,
            };
        }

        return result;
    }
}
