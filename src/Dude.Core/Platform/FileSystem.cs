namespace Dude.Core.Platform;

/// <summary>The files DUDE lists in folders it does not own (a server's log folder, a share): a seam for tests.</summary>
public interface IFileSystem
{
    /// <summary>The files of a folder whose names match a pattern (any case), sorted; none when the folder is not there.</summary>
    IReadOnlyList<string> Files(string folder, string pattern);
}

/// <summary>The machine's own file system: local folders, mounted volumes and, on Windows, shares named \\server\share.</summary>
public sealed class HostFileSystem : IFileSystem
{
    public IReadOnlyList<string> Files(string folder, string pattern) => Directory.Exists(folder)
        ? [.. Directory.GetFiles(folder, pattern, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Order(StringComparer.OrdinalIgnoreCase)]
        : [];
}

/// <summary>Paths of shared folders.</summary>
public static class SharePaths
{
    /// <summary>A UNC path (\\server\share\…), which only Windows opens as a folder.</summary>
    public static bool IsUnc(string path) => path?.StartsWith(@"\\", StringComparison.Ordinal) == true && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);

    /// <summary>
    /// The folder of a file on a Windows computer as this machine reaches it: the computer's administrative share
    /// (\\computer\C$\…) for a drive path when the computer is another one; the folder itself otherwise.
    /// </summary>
    public static string FolderOn(string computer, string file)
    {
        ArgumentNullException.ThrowIfNull(computer);
        ArgumentNullException.ThrowIfNull(file);
        var separator = file.LastIndexOfAny(['\\', '/']);
        var folder = separator > 0 ? file[..separator] : file;
        var local = computer is "." or "(local)" or "" || computer.Equals("localhost", StringComparison.OrdinalIgnoreCase);
        return !local && folder.Length >= 2 && folder[1] == ':' && char.IsAsciiLetter(folder[0])
            ? $@"\\{computer}\{char.ToUpperInvariant(folder[0])}${folder[2..]}"
            : folder;
    }
}
